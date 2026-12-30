using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;

namespace Pennywise.Model;

public sealed class ModelClient : IDisposable
{
    private const int ThinkingTokens = 3000;

    private readonly ModelOptions _options;
    private readonly Func<string, CancellationToken, Task<IPAddress[]>> _resolve;
    private readonly HttpClient _http;
    private readonly Uri _completions;

    public ModelClient(ModelOptions options)
        : this(options, Dns.GetHostAddressesAsync)
    {
    }

    internal ModelClient(
        ModelOptions options, Func<string, CancellationToken, Task<IPAddress[]>> resolve, TimeSpan? timeout = null)
    {
        _options = options;
        _resolve = resolve;
        _completions = new Uri(options.Url.AbsoluteUri.TrimEnd('/') + "/chat/completions");
        _http = new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseProxy = false,
            UseCookies = false,
            ConnectCallback = Connect,
            SslOptions = new SslClientAuthenticationOptions
            {
                CertificateChainPolicy = new X509ChainPolicy
                {
                    DisableCertificateDownloads = true,
                    RevocationMode = X509RevocationMode.NoCheck,
                },
            },
        })
        {
            Timeout = timeout ?? TimeSpan.FromSeconds(options.Think ? 300 : 120),
        };
    }

    internal TimeSpan Timeout => _http.Timeout;

    public async Task<ModelAnswer> Ask(string system, string user, JsonElement schema, CancellationToken stop)
    {
        SchemaCheck.EnsureSupported(schema);
        using var request = new HttpRequestMessage(HttpMethod.Post, _completions)
        {
            Content = new StringContent(Body(system, user, schema), Encoding.UTF8, "application/json"),
        };
        if (!string.IsNullOrWhiteSpace(_options.Key))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.Key);

        try
        {
            using var response = await _http.SendAsync(request, stop);
            var status = (int)response.StatusCode;
            if (status is 408 or 429 or >= 500)
                return new ModelAnswer.Away($"the model is not ready ({status})");
            if (status is 401 or 403)
                return new ModelAnswer.Unusable($"the model refused the key ({status})");
            if (!response.IsSuccessStatusCode)
                return new ModelAnswer.Unusable($"the model refused the question ({status})");

            return Read(await response.Content.ReadAsStringAsync(stop), schema);
        }
        catch (HttpRequestException failure)
        {
            return new ModelAnswer.Away(failure.InnerException is NotPrivateException
                ? "the address of the model is not in a private network"
                : "the model cannot be reached");
        }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested)
        {
            return new ModelAnswer.Away("the model did not answer in time");
        }
    }

    public void Dispose() => _http.Dispose();

    private string Body(string system, string user, JsonElement schema)
    {
        var body = new Dictionary<string, object>
        {
            ["model"] = _options.Name,
            ["temperature"] = 0,
            ["messages"] = new[]
            {
                new { role = "system", content = system },
                new { role = "user", content = user },
            },
            ["response_format"] = new
            {
                type = "json_schema",
                json_schema = new { name = "answer", strict = true, schema },
            },
            ["chat_template_kwargs"] = new { enable_thinking = _options.Think },
        };
        if (_options.Think)
            body["max_tokens"] = ThinkingTokens;

        return JsonSerializer.Serialize(body);
    }

    private static ModelAnswer Read(string body, JsonElement schema)
    {
        try
        {
            using var reply = JsonDocument.Parse(body);
            var choice = reply.RootElement.GetProperty("choices")[0];
            if (choice.TryGetProperty("finish_reason", out var finish) && finish.ValueEquals("length"))
                return new ModelAnswer.Unusable("the answer of the model was cut off");

            var content = choice.GetProperty("message").GetProperty("content").GetString();
            using var answer = JsonDocument.Parse(content ?? "");
            return SchemaCheck.Fits(answer.RootElement, schema)
                ? new ModelAnswer.Json(answer.RootElement.Clone())
                : new ModelAnswer.Unusable("the answer of the model does not fit the schema");
        }
        catch (Exception failure) when (failure is JsonException or KeyNotFoundException
            or InvalidOperationException or IndexOutOfRangeException)
        {
            return new ModelAnswer.Unusable("the answer of the model cannot be read");
        }
    }

    private async ValueTask<Stream> Connect(SocketsHttpConnectionContext context, CancellationToken stop)
    {
        var addresses = await _resolve(context.DnsEndPoint.Host, stop);
        if (addresses.Length == 0 || !addresses.All(PrivateAddress.IsPrivate))
            throw new NotPrivateException();

        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(addresses, context.DnsEndPoint.Port, stop);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private sealed class NotPrivateException : Exception;
}
