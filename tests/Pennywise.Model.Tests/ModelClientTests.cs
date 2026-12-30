using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

namespace Pennywise.Model.Tests;

public sealed class ModelClientTests : IDisposable
{
    private const string Away = "the model cannot be reached";
    private const string Outside = "the address of the model is not in a private network";

    private static readonly JsonElement Schema = JsonDocument.Parse("""
        {
          "type": "object",
          "properties": { "line": { "type": "string", "enum": ["food", "unknown"] } },
          "required": ["line"],
          "additionalProperties": false
        }
        """).RootElement;

    private readonly FakeModelServer _server = new();

    public void Dispose() => _server.Dispose();

    [Fact]
    public async Task A_good_answer_is_given_back_as_json()
    {
        var answer = await Ask(Options());

        var json = Assert.IsType<ModelAnswer.Json>(answer);
        Assert.Equal("food", json.Value.GetProperty("line").GetString());
        var (head, body) = Assert.Single(_server.Requests);
        Assert.StartsWith("POST /v1/chat/completions HTTP/1.1", head);
        Assert.Contains("Authorization: Bearer test-key", head);
        var sent = JsonDocument.Parse(body).RootElement;
        Assert.Equal("test-model", sent.GetProperty("model").GetString());
        Assert.Equal(0, sent.GetProperty("temperature").GetInt32());
        Assert.Equal("json_schema", sent.GetProperty("response_format").GetProperty("type").GetString());
        Assert.True(JsonElement.DeepEquals(
            Schema, sent.GetProperty("response_format").GetProperty("json_schema").GetProperty("schema")));
        Assert.True(sent.GetProperty("chat_template_kwargs").GetProperty("enable_thinking").GetBoolean());
        Assert.Equal(3000, sent.GetProperty("max_tokens").GetInt32());
    }

    [Fact]
    public async Task Without_thinking_the_request_says_so_and_no_key_sends_no_authorization()
    {
        await Ask(new ModelOptions { Url = _server.Url, Name = "test-model", Think = false });

        var (head, body) = Assert.Single(_server.Requests);
        Assert.DoesNotContain("Authorization", head);
        var sent = JsonDocument.Parse(body).RootElement;
        Assert.False(sent.GetProperty("chat_template_kwargs").GetProperty("enable_thinking").GetBoolean());
        Assert.False(sent.TryGetProperty("max_tokens", out _));
    }

    [Theory]
    [InlineData(true, 300)]
    [InlineData(false, 120)]
    public void The_time_out_depends_on_thinking(bool think, int seconds)
    {
        using var client = new ModelClient(new ModelOptions { Url = _server.Url, Name = "test-model", Think = think });

        Assert.Equal(TimeSpan.FromSeconds(seconds), client.Timeout);
    }

    [Theory]
    [InlineData("""{"line":"rent"}""")]
    [InlineData("""{"row":"food"}""")]
    [InlineData("""{"line":"food","amount":12}""")]
    [InlineData("""["food"]""")]
    public async Task A_wrong_shape_is_unusable(string content)
    {
        _server.Response = FakeModelServer.Reply(content);

        Assert.Equal(
            new ModelAnswer.Unusable("the answer of the model does not fit the schema"), await Ask(Options()));
    }

    [Theory]
    [InlineData("""{"line":""")]
    [InlineData("I do not know")]
    public async Task Half_an_answer_is_unusable(string content)
    {
        _server.Response = FakeModelServer.Reply(content);

        Assert.Equal(new ModelAnswer.Unusable("the answer of the model cannot be read"), await Ask(Options()));
    }

    [Fact]
    public async Task An_answer_that_ran_out_of_tokens_is_unusable()
    {
        _server.Response = FakeModelServer.Reply("""{"line":"food"}""", finish: "length");

        Assert.Equal(new ModelAnswer.Unusable("the answer of the model was cut off"), await Ask(Options()));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"choices":[]}""")]
    [InlineData("<html></html>")]
    public async Task A_reply_of_another_kind_is_unusable(string body)
    {
        _server.Response = FakeModelServer.Http(200, body);

        Assert.Equal(new ModelAnswer.Unusable("the answer of the model cannot be read"), await Ask(Options()));
    }

    [Fact]
    public async Task A_broken_connection_is_away()
    {
        _server.Response = "HTTP/1.1 200 OK\r\nContent-Length: 500\r\nConnection: close\r\n\r\n{\"choices\":[";

        Assert.Equal(new ModelAnswer.Away(Away), await Ask(Options()));
    }

    [Fact]
    public async Task A_refused_key_is_unusable()
    {
        _server.Response = FakeModelServer.Http(401, "");

        Assert.Equal(new ModelAnswer.Unusable("the model refused the key (401)"), await Ask(Options()));
    }

    [Fact]
    public async Task A_busy_model_is_away()
    {
        _server.Response = FakeModelServer.Http(503, "");

        Assert.Equal(new ModelAnswer.Away("the model is not ready (503)"), await Ask(Options()));
    }

    [Fact]
    public async Task No_answer_in_time_is_away()
    {
        _server.Response = null;
        using var client = new ModelClient(Options(), Dns.GetHostAddressesAsync, TimeSpan.FromMilliseconds(200));

        Assert.Equal(
            new ModelAnswer.Away("the model did not answer in time"),
            await client.Ask("system", "user", Schema, CancellationToken.None));
    }

    [Fact]
    public async Task A_refused_connection_is_away()
    {
        var options = Options();
        _server.Dispose();

        Assert.Equal(new ModelAnswer.Away(Away), await Ask(options));
    }

    [Fact]
    public async Task A_stopped_question_is_not_an_answer()
    {
        using var client = new ModelClient(Options());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => client.Ask("system", "user", Schema, new CancellationToken(canceled: true)));
    }

    [Fact]
    public async Task A_schema_that_cannot_be_checked_is_not_sent()
    {
        var schema = JsonDocument.Parse("""{"type":"string","pattern":"a"}""").RootElement;
        using var client = new ModelClient(Options());

        await Assert.ThrowsAsync<NotSupportedException>(
            () => client.Ask("system", "user", schema, CancellationToken.None));
        Assert.Equal(0, _server.Connections);
    }

    [Fact]
    public async Task A_public_address_is_refused()
    {
        var options = new ModelOptions { Url = new Uri("http://8.8.8.8/v1"), Name = "test-model" };

        Assert.Equal(new ModelAnswer.Away(Outside), await Ask(options));
    }

    [Theory]
    [InlineData("8.8.8.8")]
    [InlineData("127.0.0.1", "8.8.8.8")]
    [InlineData("8.8.8.8", "127.0.0.1")]
    public async Task A_name_with_a_public_address_is_refused_before_a_byte_is_sent(params string[] addresses)
    {
        using var client = new ModelClient(Named(), Resolves(addresses));

        Assert.Equal(
            new ModelAnswer.Away(Outside), await client.Ask("system", "user", Schema, CancellationToken.None));
        Assert.Equal(0, _server.Connections);
    }

    [Fact]
    public async Task A_name_that_points_to_the_internet_later_is_refused()
    {
        var address = IPAddress.Loopback;
        using var client = new ModelClient(Named(), (_, _) => Task.FromResult(new[] { address }));
        Assert.IsType<ModelAnswer.Json>(await client.Ask("system", "user", Schema, CancellationToken.None));

        address = IPAddress.Parse("8.8.8.8");

        Assert.Equal(
            new ModelAnswer.Away(Outside), await client.Ask("system", "user", Schema, CancellationToken.None));
        Assert.Single(_server.Requests);
    }

    [Fact]
    public async Task A_redirect_is_not_followed()
    {
        using var other = new FakeModelServer();
        _server.Response = FakeModelServer.Http(307, "", $"Location: {other.Url}\r\n");

        Assert.Equal(new ModelAnswer.Unusable("the model refused the question (307)"), await Ask(Options()));
        Assert.Equal(0, other.Connections);
    }

    [Fact]
    public async Task A_proxy_is_not_used()
    {
        using var proxy = new FakeModelServer();
        var before = HttpClient.DefaultProxy;
        HttpClient.DefaultProxy = new WebProxy(new Uri($"http://127.0.0.1:{proxy.Port}"));
        try
        {
            using var client = new ModelClient(Named(), Resolves("127.0.0.1"));

            Assert.IsType<ModelAnswer.Json>(await client.Ask("system", "user", Schema, CancellationToken.None));
            Assert.Equal(0, proxy.Connections);
        }
        finally
        {
            HttpClient.DefaultProxy = before;
        }
    }

    [Fact]
    public async Task A_number_that_is_too_large_is_unusable()
    {
        var schema = JsonDocument.Parse("""{"type":"number","maximum":1}""").RootElement;
        _server.Response = FakeModelServer.Reply("1e40");
        using var client = new ModelClient(Options());

        Assert.Equal(
            new ModelAnswer.Unusable("the answer of the model does not fit the schema"),
            await client.Ask("system", "user", schema, CancellationToken.None));
    }

    [Fact]
    public async Task A_missing_certificate_is_not_downloaded()
    {
        using var issuerServer = new FakeModelServer();
        using var rootKey = RSA.Create(2048);
        using var issuerKey = RSA.Create(2048);
        using var serverKey = RSA.Create(2048);
        var from = DateTimeOffset.UtcNow.AddDays(-1);
        var until = from.AddDays(2);
        using var root = Authority("CN=Made-up root", rootKey).CreateSelfSigned(from, until);
        using var issuer = Authority("CN=Made-up issuer", issuerKey).Create(root, from, until, [1]);
        using var issuerWithKey = issuer.CopyWithPrivateKey(issuerKey);
        var request = new CertificateRequest(
            "CN=127.0.0.1", serverKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509AuthorityInformationAccessExtension(
            null, [new Uri(issuerServer.Url, "issuer.cer").AbsoluteUri]));
        using var unsigned = request.Create(issuerWithKey, from, until, [2]);
        using var certificate = unsigned.CopyWithPrivateKey(serverKey);
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var serving = Serve(listener, certificate);
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        var answer = await Ask(new ModelOptions { Url = new Uri($"https://127.0.0.1:{port}/v1"), Name = "test-model" });
        await serving;
        listener.Stop();

        Assert.Equal(new ModelAnswer.Away(Away), answer);
        Assert.Equal(0, issuerServer.Connections);
    }

    [Fact]
    public async Task An_ipv6_address_works()
    {
        using var server = new FakeModelServer(IPAddress.IPv6Loopback);

        Assert.IsType<ModelAnswer.Json>(await Ask(new ModelOptions { Url = server.Url, Name = "test-model" }));
    }

    private static CertificateRequest Authority(string name, RSA key)
    {
        var request = new CertificateRequest(name, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        return request;
    }

    private static async Task Serve(TcpListener listener, X509Certificate2 certificate)
    {
        using var connection = await listener.AcceptTcpClientAsync();
        await using var tls = new SslStream(connection.GetStream());
        try
        {
            await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
            {
                ServerCertificateContext = SslStreamCertificateContext.Create(certificate, null, offline: true),
            });
            await tls.ReadAtLeastAsync(new byte[1], 1, throwOnEndOfStream: false);
        }
        catch (IOException)
        {
        }
    }

    private ModelOptions Options() => new() { Url = _server.Url, Name = "test-model", Key = "test-key" };

    private ModelOptions Named() => new() { Url = new Uri($"http://model.test:{_server.Port}/v1"), Name = "test-model" };

    private static Func<string, CancellationToken, Task<IPAddress[]>> Resolves(params string[] addresses) =>
        (_, _) => Task.FromResult(addresses.Select(IPAddress.Parse).ToArray());

    private static async Task<ModelAnswer> Ask(ModelOptions options)
    {
        using var client = new ModelClient(options);
        return await client.Ask("system", "user", Schema, CancellationToken.None);
    }
}
