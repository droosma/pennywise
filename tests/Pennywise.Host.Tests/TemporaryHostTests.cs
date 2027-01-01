using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Pennywise.Data;

namespace Pennywise.Host.Tests;

public sealed class TemporaryHostTests
{
    [Fact]
    public void A_test_host_does_not_watch_its_settings_files()
    {
        using var host = new TemporaryHost();

        var settings = (IConfigurationRoot)host.Services.GetRequiredService<IConfiguration>();
        var files = settings.Providers.OfType<FileConfigurationProvider>().ToList();

        Assert.NotEmpty(files);
        Assert.All(files, file => Assert.False(file.Source.ReloadOnChange, file.Source.Path));
    }

    [Fact]
    public async Task A_start_that_fails_stops_the_host_and_keeps_its_error()
    {
        var host = new TemporaryHost();
        IServiceProvider? services = null;

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StopWhenStartFails(() =>
        {
            services = host.Services;
            return Task.FromException(new InvalidOperationException("no browser"));
        }));

        Assert.Equal("no browser", error.Message);
        Assert.Throws<ObjectDisposedException>(() => services!.GetRequiredService<Users>());
        Assert.False(Directory.Exists(host.Folder));
    }
}
