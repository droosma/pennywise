using Pennywise.Demo;

namespace Pennywise.Host.Tests;

[Collection(nameof(BrowserTests))]
public sealed class BrowserTabTests(SharedBrowser shared) : IAsyncLifetime
{
    private readonly TemporaryHost _host = new();
    private string _address = "";

    public Task InitializeAsync()
    {
        _host.StopWhenStartFails(() =>
        {
            _host.Settings["Auth:FakeLogin:Enabled"] = "true";
            _host.UseKestrel(0);
            _host.StartServer();
            _address = _host.ClientOptions.BaseAddress.ToString().TrimEnd('/');
        });
        return Task.CompletedTask;
    }

    public Task DisposeAsync()
    {
        _host.Dispose();
        return Task.CompletedTask;
    }

    [Fact]
    public async Task A_new_tab_does_not_have_the_sign_in_or_the_storage_of_another()
    {
        const string Stored = "`${document.cookie.includes('seen')} ${localStorage.getItem('seen')}`";
        await using var first = await shared.Browser.NewTab();
        await first.SignIn(_address);
        await first.Text("document.cookie = 'seen=1', localStorage.setItem('seen', '1')");
        Assert.Equal("true 1", await first.Text(Stored));
        await using var second = await shared.Browser.NewTab();

        await second.Open($"{_address}/budget");

        Assert.Equal("/aanmelden", await second.Text("location.pathname"));
        Assert.Equal("false null", await second.Text(Stored));
    }

    [Fact]
    public async Task A_browser_that_does_not_answer_names_the_command()
    {
        await using var tab = await shared.Browser.NewTab();
        tab.Patience = TimeSpan.FromSeconds(1);

        var error = await Assert.ThrowsAsync<TimeoutException>(() => tab.Evaluate("new Promise(() => {}), (() => { for (;;); })()"));

        Assert.Equal("The browser did not answer Runtime.evaluate in 1 seconds.", error.Message);
    }
}
