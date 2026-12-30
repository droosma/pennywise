using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Pennywise.Model;
using Pennywise.Model.Tests;

namespace Pennywise.Host.Tests;

public sealed class ModelSetupTests : IDisposable
{
    private const string WithoutModel = "Pennywise works without a model: ";

    private readonly TemporaryHost _host = new();

    public void Dispose() => _host.Dispose();

    [Fact]
    public async Task Without_an_address_there_is_no_model_and_nothing_about_it()
    {
        var response = await _host.CreateClient().GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Null(_host.Services.GetService<ModelClient>());
        Assert.DoesNotContain(_host.Log, entry => entry.Message.Contains(WithoutModel));
    }

    [Theory]
    [InlineData("http://8.8.8.8/v1", "test-model", "", "Model:Url is not in a private network")]
    [InlineData("http://0.0.0.0:8080/v1", "test-model", "", "Model:Url is not the address of a server")]
    [InlineData("http://[::]:8080/v1", "test-model", "", "Model:Url is not the address of a server")]
    [InlineData("127.0.0.1:8080", "test-model", "", "Model:Url is not an http or https address")]
    [InlineData("http://127.0.0.1:8080/v1", "", "", "Model:Name is missing")]
    [InlineData("http://127.0.0.1:8080/v1", "test-model", "yes", "Model:Think is not true or false")]
    [InlineData("http://127.0.0.1:8080/v1", "test-model", "", "Model:Limit is not a number from 0 to 100", "101")]
    public async Task A_wrong_setting_is_logged_and_the_app_works_without_a_model(
        string url, string name, string think, string problem, string limit = "")
    {
        _host.Settings["Model:Url"] = url;
        _host.Settings["Model:Name"] = name;
        _host.Settings["Model:Think"] = think;
        _host.Settings["Model:Limit"] = limit;

        var response = await _host.CreateClient().GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Null(_host.Services.GetService<ModelClient>());
        Assert.Contains((LogLevel.Error, WithoutModel + problem), _host.Log);
    }

    [Fact]
    public async Task A_name_that_cannot_be_resolved_at_the_start_keeps_the_model()
    {
        _host.Settings["Model:Url"] = "http://model.invalid/v1";
        _host.Settings["Model:Name"] = "test-model";

        var response = await _host.CreateClient().GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.NotNull(_host.Services.GetService<ModelClient>());
        Assert.DoesNotContain(_host.Log, entry => entry.Level >= LogLevel.Error);
    }

    [Theory]
    [InlineData(200)]
    [InlineData(401)]
    [InlineData(503)]
    public async Task The_log_has_no_key_and_no_question(int status)
    {
        using var server = new FakeModelServer();
        if (status != 200)
            server.Response = FakeModelServer.Http(status, "");
        _host.Settings["Model:Url"] = server.Url.AbsoluteUri;
        _host.Settings["Model:Name"] = "test-model";
        _host.Settings["Model:Key"] = "made-up-key";
        _host.CreateClient();
        var client = _host.Services.GetRequiredService<ModelClient>();

        await client.Ask(
            "made-up instruction", "made-up payment", JsonDocument.Parse("""{"type":"object"}""").RootElement,
            CancellationToken.None);

        Assert.Single(server.Requests);
        Assert.DoesNotContain(_host.Log, entry => entry.Message.Contains("made-up"));
    }
}
