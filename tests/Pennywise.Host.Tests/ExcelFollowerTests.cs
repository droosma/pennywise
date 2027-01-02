using System.Net;
using ClosedXML.Excel;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Tests;

public sealed class ExcelFollowerTests : IDisposable
{
    private const string Listed = "22222222-2222-2222-2222-222222222222";

    private readonly string _root = TemporaryFolders.Create("test");
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2027, 1, 4, 9, 0, 0, TimeSpan.Zero));
    private readonly Database _database;
    private readonly BudgetStore _store;
    private readonly string _folder;

    public ExcelFollowerTests()
    {
        _database = new Database(_root);
        Migrator.Run(_database, development: true);
        _store = new BudgetStore(_database, _time);
        _folder = Path.Combine(_root, "excel");
    }

    private string Written => Path.Combine(_folder, "Pennywise.xlsx");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public async Task Three_changes_within_two_seconds_give_one_write()
    {
        using var follower = Follower();
        await follower.StartAsync(CancellationToken.None);

        foreach (var name in new[] { "Huur", "Water", "Stroom" })
        {
            Add(name);
            _time.Advance(TimeSpan.FromMilliseconds(500));
        }

        _time.Advance(TimeSpan.FromMilliseconds(1400));
        Assert.False(File.Exists(Written));
        _time.Advance(TimeSpan.FromMilliseconds(100));
        Assert.Equal(["Huur", "Stroom", "Water"], Names().Order());

        File.Delete(Written);
        _time.Advance(TimeSpan.FromMinutes(30));
        Assert.False(File.Exists(Written));
    }

    [Fact]
    public async Task A_calculated_amount_is_written_with_the_sheet_that_calculates_it()
    {
        using var follower = Follower();
        await follower.StartAsync(CancellationToken.None);
        var line = Add("Water");
        var calculation = new Calculation(
            [new CalcRow("Water", "Used", null, CalcKind.Usage, 1.50m, 100m, "m³", null, null)],
            new Dictionary<string, decimal>());

        _store.UseCalculation(line, calculation, Rhythm.Monthly, new DateOnly(2027, 1, 1), "Sam");
        _time.Advance(TimeSpan.FromSeconds(2));

        using var workbook = new XLWorkbook(Written);
        Assert.Contains(workbook.Worksheet("Berekening 1").CellsUsed(), cell => cell.GetString() == "Used");
        Assert.Contains(workbook.Worksheet("Budget").CellsUsed(),
            cell => cell.HasFormula && cell.FormulaA1.StartsWith("'Berekening 1'!", StringComparison.Ordinal));
        Assert.Contains(workbook.Worksheet("Geschiedenis").CellsUsed(),
            cell => cell.GetString().StartsWith("Calculated: ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_blocked_file_stays_whole_and_a_later_try_succeeds()
    {
        using var follower = Follower();
        await follower.StartAsync(CancellationToken.None);
        Add("Huur");
        _time.Advance(TimeSpan.FromSeconds(2));
        var old = File.ReadAllBytes(Written);

        using (Block())
        {
            var changed = _time.GetUtcNow();
            Add("Water");
            _time.Advance(TimeSpan.FromSeconds(2));

            Assert.NotNull(follower.State.LastError);
            Assert.Equal(changed, follower.State.BehindSince);
            _time.Advance(TimeSpan.FromMinutes(1));
            Assert.Equal(changed, follower.State.BehindSince);
            Assert.Equal(old, File.ReadAllBytes(Written));
        }

        _time.Advance(TimeSpan.FromMinutes(1));

        Assert.Equal(new FollowState(_time.GetUtcNow(), null, null), follower.State);
        Assert.Equal(["Huur", "Water"], Names().Order());
        Assert.Equal([Written], Directory.GetFiles(_folder));
    }

    [Fact]
    public async Task A_new_day_writes_the_file_again_with_the_amounts_of_that_day()
    {
        using var follower = Follower();
        await follower.StartAsync(CancellationToken.None);
        var id = Add("Huur");
        _store.ChangeAmount(id, new AmountVersion(900m, Rhythm.Monthly, new DateOnly(2027, 1, 5)), null, "test");
        _time.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(800d, Amount());

        for (var hour = 0; hour < 16; hour++)
            _time.Advance(TimeSpan.FromHours(1));

        Assert.Equal(900d, Amount());
    }

    [Fact]
    public async Task A_stop_writes_the_last_change_first()
    {
        using var follower = Follower();
        await follower.StartAsync(CancellationToken.None);
        Add("Huur");

        await follower.StopAsync(CancellationToken.None);

        Assert.Equal(["Huur"], Names());
    }

    [Fact]
    public async Task An_empty_database_leaves_an_existing_file_alone()
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(Written, "from before");
        using var follower = Follower();

        await follower.StartAsync(CancellationToken.None);
        await follower.StopAsync(CancellationToken.None);

        Assert.Equal("from before", File.ReadAllText(Written));
    }

    [Fact]
    public async Task The_history_names_the_line_and_the_person()
    {
        using var follower = Follower();
        await follower.StartAsync(CancellationToken.None);
        var id = Add("Huur");
        _store.StopLine(id, new DateOnly(2027, 2, 1), "test", "verhuisd");
        _time.Advance(TimeSpan.FromSeconds(2));

        using var workbook = new XLWorkbook(Written);
        var newest = workbook.Worksheet("Geschiedenis").Row(4);

        Assert.Equal(
            ["4 January 2027", "test", "Gezamenlijk / Wonen / Huur", "Stops from 1 February 2027", "verhuisd"],
            Enumerable.Range(1, 5).Select(column => newest.Cell(column).GetString()));
    }

    [Fact]
    public async Task The_file_is_in_the_data_folder_when_no_folder_is_set()
    {
        using var host = new TemporaryHost();
        host.Settings["Auth:AllowedUsers:0"] = $"aad:{FakeMicrosoft.Tenant}:{Listed}";
        var configured = Configured(host);
        var browser = configured.CreateClient(new() { AllowAutoRedirect = false, BaseAddress = new Uri("https://localhost") });
        await host.SignIn(browser, Listed);

        Add(configured.Services.GetRequiredService<BudgetStore>(), "Huur");
        _time.Advance(TimeSpan.FromSeconds(2));

        Assert.True(File.Exists(Path.Combine(host.Folder, "Pennywise.xlsx")));
    }

    [Fact]
    public async Task The_start_page_shows_that_the_file_is_behind_and_a_budget_change_still_works()
    {
        using var host = new TemporaryHost();
        host.Settings["Auth:AllowedUsers:0"] = $"aad:{FakeMicrosoft.Tenant}:{Listed}";
        host.Settings["Excel:Folder"] = _folder;
        File.WriteAllText(_folder, "");
        var configured = Configured(host);
        var browser = configured.CreateClient(new() { AllowAutoRedirect = false, BaseAddress = new Uri("https://localhost") });
        await host.SignIn(browser, Listed);
        Assert.DoesNotContain("Excel file is behind", await browser.GetStringAsync("/"));

        var saved = await TemporaryHost.Submit(browser, "/budget/regel", "/budget/regel",
            ("Owner", "joint"), ("Group", "Wonen"), ("Name", "Huur"), ("Kind", "Bill"), ("Amount", "800"),
            ("Every", "1"), ("Unit", "months"), ("From", "2027-01-01"), ("Seen", "0"));
        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        _time.Advance(TimeSpan.FromSeconds(2));

        var page = await browser.GetStringAsync("/");
        Assert.Contains("role=\"alert\"", page);
        Assert.Contains("The Excel file is behind", page);
        Assert.Contains("since 4 January 2027 at 09:00", page);

        File.Delete(_folder);
        _time.Advance(TimeSpan.FromMinutes(1));

        Assert.DoesNotContain("Excel file is behind", await browser.GetStringAsync("/"));
        Assert.Equal(["Huur"], Names());
    }

    private Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> Configured(TemporaryHost host) =>
        host.WithWebHostBuilder(builder => builder.ConfigureTestServices(
            services => services.AddSingleton<TimeProvider>(_time)));

    private ExcelFollower Follower() =>
        new(_folder, _store, new Users(_database), new BalanceStore(_database), new TransactionStore(_database),
            new ExtraStore(_database), _time,
            NullLogger<ExcelFollower>.Instance);

    private long Add(string name) => Add(_store, name);

    private static long Add(BudgetStore store, string name) => store.AddLine(
        new NewLine("joint", "Wonen", name, null, LineKind.Bill, new AmountVersion(800m, Rhythm.Monthly, null)), "test");

    private List<string> Names()
    {
        using var workbook = new XLWorkbook(Written);
        return workbook.Worksheet("Budget").RowsUsed()
            .Where(row => row.Cell(10).HasFormula && !row.Cell(3).IsEmpty())
            .Select(row => row.Cell(3).GetString())
            .ToList();
    }

    private double Amount()
    {
        using var workbook = new XLWorkbook(Written);
        return workbook.Worksheet("Budget").Cell(4, 6).GetDouble();
    }

    private IDisposable Block()
    {
        if (OperatingSystem.IsWindows())
            return new FileStream(Written, FileMode.Open, FileAccess.Read, FileShare.None);

        File.SetUnixFileMode(_folder, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        return new Writable(_folder);
    }

    private sealed class Writable(string folder) : IDisposable
    {
        public void Dispose()
        {
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }
}
