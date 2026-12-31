using Pennywise.Demo;

namespace Pennywise.Host.Tests;

public sealed class SharedBrowser : IAsyncLifetime
{
    private Browser? _browser;

    public Browser Browser => _browser!;

    public async Task InitializeAsync() => _browser = await Browser.Start();

    public async Task DisposeAsync()
    {
        if (_browser is not null)
            await _browser.DisposeAsync();
    }
}

[CollectionDefinition(nameof(BrowserTests), DisableParallelization = true)]
public sealed class BrowserTests : ICollectionFixture<SharedBrowser>;
