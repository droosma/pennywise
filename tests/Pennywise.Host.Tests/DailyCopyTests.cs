using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Pennywise.Data;

namespace Pennywise.Host.Tests;

public sealed class DailyCopyTests : IDisposable
{
    private const string Listed = "22222222-2222-2222-2222-222222222222";

    private readonly string _root = Directory.CreateTempSubdirectory("pennywise-test-").FullName;
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2027, 1, 4, 9, 0, 0, TimeSpan.Zero));
    private readonly Errors _errors = new();
    private readonly Copies _copies;

    public DailyCopyTests()
    {
        var database = new Database(_root);
        Migrator.Run(database, development: true);
        _copies = Copies.Beside(database);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public async Task A_copy_is_made_at_the_start_and_then_once_a_day()
    {
        using var service = new DailyCopy(_copies, _time, _errors);

        await service.StartAsync(CancellationToken.None);
        Assert.Equal(["2027-01-04-daily.db"], Names());

        _time.Advance(TimeSpan.FromDays(1));
        await Until(() => _copies.Has(Copies.Daily, _time.GetUtcNow()));

        Assert.Equal(["2027-01-04-daily.db", "2027-01-05-daily.db"], Names());
        await service.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task A_start_with_a_copy_of_today_keeps_that_copy()
    {
        var copy = _copies.Make(Copies.Daily, _time.GetUtcNow());
        var written = new DateTime(2027, 1, 4, 1, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(copy, written);
        using var service = new DailyCopy(_copies, _time, _errors);

        await service.StartAsync(CancellationToken.None);

        Assert.Equal(written, File.GetLastWriteTimeUtc(copy));
        await service.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task A_failed_copy_is_logged_and_tried_again()
    {
        File.WriteAllText(_copies.Folder, "");
        using var service = new DailyCopy(_copies, _time, _errors);

        await service.StartAsync(CancellationToken.None);

        Assert.Equal(new DateOnly(2027, 1, 4), service.FailedOn);
        Assert.Contains(_copies.Folder, Assert.Single(_errors.Messages));

        File.Delete(_copies.Folder);
        _time.Advance(TimeSpan.FromHours(1));
        await Until(() => service.FailedOn is null);

        Assert.Equal(["2027-01-04-daily.db"], Names());
        await service.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task A_folder_without_rights_is_logged_and_leaves_no_half_copy()
    {
        if (OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess)
            return;

        Directory.CreateDirectory(_copies.Folder, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        using var service = new DailyCopy(_copies, _time, _errors);

        await service.StartAsync(CancellationToken.None);

        Assert.NotNull(service.FailedOn);
        Assert.Single(_errors.Messages);
        Assert.Empty(Names());
        await service.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task The_start_page_shows_a_failed_copy_and_the_app_keeps_working()
    {
        using var host = new TemporaryHost();
        host.Settings["Auth:AllowedUsers:0"] = $"aad:{FakeMicrosoft.Tenant}:{Listed}";
        File.WriteAllText(Path.Combine(host.Folder, "copies"), "");
        var configured = host.WithWebHostBuilder(builder => builder.ConfigureTestServices(
            services => services.AddSingleton<TimeProvider>(_time)));
        var browser = configured.CreateClient(new() { AllowAutoRedirect = false, BaseAddress = new Uri("https://localhost") });
        await host.SignIn(browser, Listed);

        var page = await browser.GetStringAsync("/");

        Assert.Contains("role=\"alert\"", page);
        Assert.Contains("The copy did not work", page);
        Assert.Contains("No copy of the data was made on 4 January 2027.", page);
        Assert.Contains("Make a budget first", page);
    }

    [Fact]
    public async Task The_start_page_says_nothing_about_a_copy_that_worked()
    {
        using var host = new TemporaryHost();
        host.Settings["Auth:AllowedUsers:0"] = $"aad:{FakeMicrosoft.Tenant}:{Listed}";
        var browser = host.CreateBrowser();
        await host.SignIn(browser, Listed);

        var page = await browser.GetStringAsync("/");

        Assert.DoesNotContain("kopie", page);
        Assert.Single(Directory.GetFiles(Path.Combine(host.Folder, "copies"), "*-daily.db"));
    }

    private List<string> Names() => Directory.Exists(_copies.Folder)
        ? Directory.GetFiles(_copies.Folder).Select(file => Path.GetFileName(file)).Order().ToList()
        : [];

    private static async Task Until(Func<bool> done)
    {
        for (var attempt = 0; attempt < 12_000 && !done(); attempt++)
            await Task.Delay(10);

        Assert.True(done());
    }

    private sealed class Errors : ILogger<DailyCopy>
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Error)
                Messages.Add(formatter(state, exception));
        }
    }
}
