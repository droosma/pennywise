using System.Buffers.Binary;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Pennywise.Core;
using Pennywise.Data;
using Pennywise.Demo;

namespace Pennywise.Host.Tests;

public sealed class MeasuredHousehold(SharedBrowser shared) : IAsyncLifetime
{
    public static readonly DateOnly Today = new(2026, 12, 15);

    public TemporaryHost Host { get; } = new();

    public Dictionary<(string Page, int Width), Measured> Pages { get; } = [];

    public Task InitializeAsync() => Host.StopWhenStartFails(async () =>
    {
        Household.Fill(Host.Folder, Today, "Development");
        Host.Time = new FakeTimeProvider(new DateTimeOffset(Today, new TimeOnly(12, 0), TimeSpan.Zero));
        Host.Settings["Auth:FakeLogin:Enabled"] = "true";
        Host.Settings["Model:Url"] = "http://127.0.0.1:9";
        Host.Settings["Model:Name"] = Household.ModelName;
        Host.UseKestrel(0);
        Host.StartServer();
        var address = Host.ClientOptions.BaseAddress.ToString().TrimEnd('/');

        await using var browser = await shared.Browser.NewTab();
        await browser.SignIn(address);
        foreach (var width in new[] { 1280, 390 })
        {
            await browser.Look(width, dark: false);
            foreach (var page in Demo.Pages.Of(Host.Folder))
            {
                await browser.Open(address + page);
                Pages.Add((page, width), await browser.Read(width));
            }
        }
    });

    public Task DisposeAsync()
    {
        Host.Dispose();
        return Task.CompletedTask;
    }
}

[Collection(nameof(BrowserTests))]
public sealed partial class HouseholdPagesTests(MeasuredHousehold household, SharedBrowser shared) : IClassFixture<MeasuredHousehold>
{
    private const string Sideways = "scrolls sideways";
    private const string Repeats = "repeats a text";
    private const string TooHigh = "is higher than 4000 at 1280";
    private const int MostRepeats = 20;
    private const int HighestPage = 4000;

    private static readonly (string Page, string Rule, int Task)[] Broken =
    [
        ("/transacties", TooHigh, 230),
        ("/transacties", Repeats, 230),
    ];

    [Fact]
    public void Every_page_answers_200_with_the_household()
    {
        var failed = household.Pages
            .Where(found => found.Value.Status != 200 || found.Value.Path != found.Key.Page)
            .Select(found => $"{found.Key.Page}: status {found.Value.Status}, at {found.Value.Path}");

        Assert.Empty(failed);
    }

    [Fact]
    public void No_page_breaks_a_rule_unless_it_is_in_the_list_of_broken_pages()
    {
        var names = Names();
        var found = household.Pages
            .SelectMany(page => Breaks(page.Value, names)
                .Select(broken => (Page: Ids().Replace(page.Key.Page, "{id}"), broken.Rule, broken.Detail)))
            .DistinctBy(broken => (broken.Page, broken.Rule))
            .ToList();

        var fresh = found.Where(broken => !Broken.Any(known => (known.Page, known.Rule) == (broken.Page, broken.Rule)))
            .Select(broken => $"{broken.Page} {broken.Rule}: {broken.Detail}");
        var repaired = Broken.Where(known => !found.Any(broken => (broken.Page, broken.Rule) == (known.Page, known.Rule)))
            .Select(known => $"{known.Page} no longer {known.Rule}: take it off the list (task #{known.Task})");

        var wrong = string.Join('\n', fresh.Concat(repaired));
        Assert.True(wrong.Length == 0, wrong);
    }

    [Fact]
    public void The_history_of_the_budget_is_at_most_2000_pixels_high() =>
        Assert.InRange(household.Pages[("/budget/geschiedenis", 1280)].Height, 1, 2000);

    [Theory]
    [InlineData(1280, 420)]
    [InlineData(390, 560)]
    public async Task The_first_answers_of_a_question_are_near_the_top(int width, int lowest)
    {
        var address = household.Host.ClientOptions.BaseAddress.ToString().TrimEnd('/');
        var pages = Demo.Pages.Of(household.Host.Folder)
            .Where(page => page == "/transacties/vragen" || page.StartsWith("/transacties/anders/", StringComparison.Ordinal))
            .ToList();
        await using var browser = await shared.Browser.NewTab();
        await browser.SignIn(address);
        await browser.Look(width, dark: false);

        Assert.Equal(2, pages.Count);
        foreach (var page in pages)
        {
            await browser.Open(address + page);
            var found = await browser.Evaluate(
                "({ top: [...document.querySelectorAll('h2')].find(h => h.textContent === 'Fits best').getBoundingClientRect().top + scrollY, " +
                "bar: document.querySelector('.savebar').checkVisibility() })");

            var top = found["top"]!.GetValue<double>();
            Assert.True(top <= lowest, $"Fits best starts at {top} on {page}");
            Assert.False(found["bar"]!.GetValue<bool>());
        }
    }

    [Fact]
    public async Task The_money_for_bills_is_near_the_top_of_the_start_page()
    {
        var address = household.Host.ClientOptions.BaseAddress.ToString().TrimEnd('/');
        await using var browser = await shared.Browser.NewTab();
        await browser.SignIn(address);
        await browser.Look(1280, dark: false);
        await browser.Open(address + "/");

        var found = await browser.Evaluate(
            "({ top: document.querySelector('.pot h1').getBoundingClientRect().top + scrollY, " +
            "messages: [...document.querySelectorAll('main > .news h3')].map(h => h.textContent).join('|') })");

        var messages = found["messages"]!.GetValue<string>();
        Assert.StartsWith("Not received yet: ", messages);
        Assert.Contains("standing orders", messages);
        Assert.Contains("Can go to ", messages);
        var top = found["top"]!.GetValue<double>();
        Assert.True(top <= 420, $"The money for bills starts at {top}");
    }

    [Theory]
    [InlineData(1100)]
    [InlineData(1280)]
    public async Task The_menu_the_name_and_Sign_out_are_one_row_on_a_wide_screen(int width)
    {
        var address = household.Host.ClientOptions.BaseAddress.ToString().TrimEnd('/');
        await using var browser = await shared.Browser.NewTab();
        await browser.SignIn(address);
        await browser.Look(width, dark: false);
        await browser.Open(address + "/");

        var found = await browser.Evaluate("({ height: document.querySelector('.top').offsetHeight })");

        var height = found["height"]!.GetValue<int>();
        Assert.True(height <= 64, $"The menu is {height} high at {width}");
    }

    [Fact]
    public async Task On_a_phone_the_lines_that_fit_best_stand_beside_each_other_in_the_bar()
    {
        var address = household.Host.ClientOptions.BaseAddress.ToString().TrimEnd('/');
        await using var browser = await shared.Browser.NewTab();
        await browser.SignIn(address);
        await browser.Look(390, dark: false);
        await browser.Open(address + "/transacties?toon=te-doen");

        var found = await browser.Evaluate(
            "(() => { for (const box of [...document.querySelectorAll('.duerow > .tickbox input')].slice(0, 3)) box.click(); " +
            "const buttons = [...document.querySelectorAll('.many .best button')]; " +
            "return { count: buttons.length, tops: new Set(buttons.map(b => b.offsetTop)).size, " +
            "width: document.documentElement.scrollWidth }; })()");

        Assert.Equal(2, found["count"]!.GetValue<int>());
        Assert.Equal(1, found["tops"]!.GetValue<int>());
        Assert.Equal(390, found["width"]!.GetValue<int>());
    }

    [Theory]
    [InlineData(390)]
    [InlineData(1280)]
    public async Task Ticked_shops_are_put_on_a_line_from_the_bar(int width)
    {
        var address = household.Host.ClientOptions.BaseAddress.ToString().TrimEnd('/');
        var page = Demo.Pages.Of(household.Host.Folder)
            .Single(listed => listed.StartsWith("/transacties/rekeningen?look=", StringComparison.Ordinal));
        await using var browser = await shared.Browser.NewTab();
        await browser.SignIn(address);
        await browser.Look(width, dark: false);
        await browser.Open(address + page);

        var found = await browser.Evaluate(
            "(() => { const bar = document.querySelector('.savebar.many'), hidden = bar.hidden; " +
            "for (const box of [...document.querySelectorAll('#many .mq input')].slice(0, 2)) box.click(); " +
            "const button = bar.querySelector('.best button'); " +
            "const sent = [...new FormData(document.querySelector('#many'), button)]; " +
            "return { hidden, shown: !bar.hidden, chosen: bar.querySelector('.sum strong').textContent, " +
            "shops: sent.filter(f => f[0] === 'payment').length, choice: sent.find(f => f[0] === 'choice')[1], " +
            "open: document.querySelector('.mq .open1').checkVisibility(), " +
            "width: document.documentElement.scrollWidth }; })()");

        Assert.True(found["hidden"]!.GetValue<bool>());
        Assert.True(found["shown"]!.GetValue<bool>());
        Assert.Equal("2 chosen", found["chosen"]!.GetValue<string>());
        Assert.Equal(2, found["shops"]!.GetValue<int>());
        Assert.StartsWith("line:", found["choice"]!.GetValue<string>());
        Assert.True(found["open"]!.GetValue<bool>());
        Assert.Equal(width, found["width"]!.GetValue<int>());
    }

    [Fact]
    public void The_list_of_broken_pages_only_gets_shorter() => Assert.True(Broken.Length <= 2);

    [Fact]
    public async Task A_page_with_the_same_link_25_times_fails()
    {
        await using var browser = await shared.Browser.NewTab();
        var links = string.Concat(Enumerable.Repeat("<p><a href=x>Place differently</a></p>", 25));
        await browser.Look(390, dark: false);
        await browser.Open("data:text/html,<meta name=viewport content='width=device-width'>" + Uri.EscapeDataString(links));

        var broken = Breaks(await browser.Read(390), new HashSet<string>());

        var repeat = Assert.Single(broken);
        Assert.Equal((Repeats, "25 × Place differently"), repeat);
    }

    [Theory]
    [InlineData(390)]
    [InlineData(1280)]
    public async Task A_page_that_is_wider_than_the_screen_fails(int width)
    {
        await using var browser = await shared.Browser.NewTab();
        await browser.Look(width, dark: false);
        await browser.Open($"data:text/html,<div style='width:{width + 110}px'>wide</div>");

        var broken = Breaks(await browser.Read(width), new HashSet<string>());

        var sideways = Assert.Single(broken);
        Assert.Equal(Sideways, sideways.Rule);
        Assert.EndsWith($" wide at {width}", sideways.Detail);
    }

    [Fact]
    public async Task The_command_takes_a_picture_of_every_page_at_both_widths_dark_and_light()
    {
        var pictures = new DirectoryInfo(TemporaryFolders.Create("look"));
        try
        {
            var output = new StringWriter();
            var address = household.Host.ClientOptions.BaseAddress.ToString();

            var result = await Command.Run(
                ["shoot", household.Host.Folder, address, pictures.FullName], null, output, TextWriter.Null, browser: shared.Browser);

            Assert.True(result == 0, output.ToString());
            var pages = Demo.Pages.Of(household.Host.Folder);
            var files = pictures.GetFiles().Select(file => file.Name).ToHashSet();
            Assert.Equal(pages.Count * 4, files.Count);
            Assert.Contains("overview-1280-dark.png", files);
            Assert.Contains("budget-390-light.png", files);
            Assert.Contains("budget-van-joint-390-dark.png", files);
            foreach (var dark in files.Where(file => file.EndsWith("-dark.png", StringComparison.Ordinal)))
            {
                var picture = File.ReadAllBytes(Path.Combine(pictures.FullName, dark));
                var light = File.ReadAllBytes(Path.Combine(pictures.FullName, dark.Replace("-dark.png", "-light.png")));
                Assert.False(picture.SequenceEqual(light), $"{dark} is the same as the light picture");
                Assert.Equal(dark.EndsWith("-390-dark.png", StringComparison.Ordinal) ? 390 : 1280,
                    BinaryPrimitives.ReadInt32BigEndian(picture.AsSpan(16)));
            }
        }
        finally
        {
            pictures.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task The_command_names_a_page_that_does_not_open()
    {
        using var empty = new TemporaryHost();
        empty.Settings["Auth:FakeLogin:Enabled"] = "true";
        empty.UseKestrel(0);
        empty.StartServer();
        var pictures = new DirectoryInfo(TemporaryFolders.Create("look"));
        try
        {
            var output = new StringWriter();

            var result = await Command.Run(
                ["shoot", household.Host.Folder, empty.ClientOptions.BaseAddress.ToString(), pictures.FullName],
                null, output, TextWriter.Null, browser: shared.Browser);

            Assert.Equal(1, result);
            Assert.Contains("/budget did not open: status 200, at /geen-toegang?returnUrl=%2Fbudget", output.ToString());
        }
        finally
        {
            pictures.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task The_command_names_a_page_that_does_not_finish_loading()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var app = builder.Build();
        app.MapGet("/aanmelden", () => Results.Content("<form action=/in><button name=nep>In</button></form>", "text/html"));
        app.MapGet("/in", () => "signed in");
        app.MapGet("/", (CancellationToken gone) => Task.Delay(Timeout.Infinite, gone));
        await app.StartAsync();
        var pictures = new DirectoryInfo(TemporaryFolders.Create("look"));
        try
        {
            var error = new StringWriter();

            var result = await Command.Run(["shoot", household.Host.Folder, app.Urls.Single(), pictures.FullName],
                null, TextWriter.Null, error, TimeSpan.FromSeconds(5), shared.Browser);

            Assert.Equal(1, result);
            Assert.Matches(@"^/ did not load at (1280|390) pixels within 5 seconds\.", error.ToString());
        }
        finally
        {
            pictures.Delete(recursive: true);
        }
    }

    [Fact]
    public void In_January_the_deposits_page_is_that_of_the_year_with_payments()
    {
        using var empty = new TemporaryHost();

        Household.Fill(empty.Folder, new DateOnly(2027, 1, 10), "Development");

        Assert.Contains("/budget/inleg?jaar=2026", Demo.Pages.Of(empty.Folder));
    }

    [Fact]
    public void Amounts_dates_and_names_may_repeat()
    {
        var texts = new[] { "€ 1.234", ",50", "24 February 2026", "December", "Kim", "Groceries · Kim", "45,2%" }
            .SelectMany(text => Enumerable.Repeat(text, 25))
            .ToList();

        Assert.Empty(Breaks(new Measured("/", 200, 1280, 1280, 800, texts), new HashSet<string> { "Kim", "Groceries" }));
    }

    [Fact]
    public void Every_page_of_the_app_is_in_the_list_of_pages()
    {
        var listed = household.Pages.Keys.Select(key => key.Page.Split('?')[0]).Distinct().ToList();
        var missing = household.Host.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(endpoint => endpoint.Metadata.GetMetadata<PageActionDescriptor>() is not null)
            .Select(endpoint => endpoint.RoutePattern)
            .Where(pattern => pattern.RawText is { } route && route != "transacties/naam"
                && !route.EndsWith("Index", StringComparison.Ordinal) && !listed.Any(path => Fits(pattern, path)))
            .Select(pattern => pattern.RawText)
            .Distinct();

        Assert.Empty(missing);
    }

    [Fact]
    public void The_household_is_as_full_as_that_of_the_owner()
    {
        var services = household.Host.Services;
        var lines = services.GetRequiredService<BudgetStore>().Lines();
        var transactions = services.GetRequiredService<TransactionStore>();

        Assert.Equal(55, lines.Count);
        Assert.Equal(3, lines.Select(line => line.Owner).Distinct().Count());
        Assert.Equal(14, lines.Select(line => (line.Owner, line.Group)).Distinct().Count());
        Assert.Equal(6, transactions.Accounts().Count);
        Assert.Equal(472, transactions.Payments().Count);
        Assert.Equal(117, services.GetRequiredService<OpenQuestions>().ToDo());
        Assert.Equal(12, services.GetRequiredService<TogetherProposals>().Read().Count);
        Assert.Equal(6, services.GetRequiredService<OpenQuestions>().Ready());
        Assert.Equal(24, transactions.Payments().Count(payment => payment.Parts is [{ DepositPerson: not null }]));
    }

    [Fact]
    public void The_household_gives_the_same_numbers_on_every_run()
    {
        using var first = new TemporaryHost();
        using var second = new TemporaryHost();

        Household.Fill(first.Folder, MeasuredHousehold.Today, "Development");
        Household.Fill(second.Folder, MeasuredHousehold.Today, "Development");

        Assert.Equal(Numbers(first.Folder), Numbers(second.Folder));
    }

    [Fact]
    public async Task The_command_fills_a_folder_once_and_then_refuses_it()
    {
        using var empty = new TemporaryHost();
        var error = new StringWriter();

        var first = await Command.Run(["fill", empty.Folder], "Development", TextWriter.Null, error);
        var before = Numbers(empty.Folder);
        var second = await Command.Run(["fill", empty.Folder], "Development", TextWriter.Null, error);

        Assert.Equal((0, 1), (first, second));
        Assert.Contains("is not empty", error.ToString());
        Assert.Equal(before, Numbers(empty.Folder));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Production")]
    public async Task The_command_makes_nothing_outside_Development(string? environment)
    {
        using var empty = new TemporaryHost();
        var error = new StringWriter();

        var result = await Command.Run(["fill", empty.Folder], environment, TextWriter.Null, error);

        Assert.Equal(1, result);
        Assert.Contains("only made in Development", error.ToString());
        Assert.Empty(Directory.EnumerateFileSystemEntries(empty.Folder));
    }

    private static IEnumerable<(string Rule, string Detail)> Breaks(Measured page, IReadOnlySet<string> names)
    {
        if (page.ScrollsSideways)
            yield return (Sideways, $"{page.ScrollWidth} wide at {page.Width}");
        if (page.Width == 1280 && page.Height > HighestPage)
            yield return (TooHigh, $"{page.Height} high");

        var repeated = page.Texts.Where(text => !MayRepeat(text, names))
            .GroupBy(text => text)
            .Where(same => same.Count() > MostRepeats)
            .Select(same => $"{same.Count()} × {same.Key}")
            .ToList();
        if (repeated.Count > 0)
            yield return (Repeats, string.Join("; ", repeated));
    }

    private static bool MayRepeat(string text, IReadOnlySet<string> names)
    {
        var rest = names.OrderByDescending(name => name.Length)
            .Aggregate(text, (left, name) => left.Replace(name, "", StringComparison.Ordinal));
        return !Dates().Replace(rest, "").Any(char.IsLetter);
    }

    private HashSet<string> Names()
    {
        var services = household.Host.Services;
        var lines = services.GetRequiredService<BudgetStore>().Lines();
        var transactions = services.GetRequiredService<TransactionStore>();

        return lines.SelectMany(line => new[] { line.Name, line.Part, line.Title, line.Group, line.Owner })
            .Concat(transactions.Accounts().Select(account => account.Name))
            .Concat(transactions.Payments().Select(payment => payment.Transaction.CounterName))
            .Concat(services.GetRequiredService<ScenarioStore>().All().Select(scenario => scenario.Name))
            .Append("Joint")
            .OfType<string>()
            .Where(name => name.Length > 0 && name != BudgetView.Joint)
            .ToHashSet();
    }

    private static string Numbers(string folder)
    {
        var database = new Database(folder);
        var budget = new BudgetStore(database, TimeProvider.System);
        var transactions = new TransactionStore(database);
        var balances = new BalanceStore(database);

        return JsonSerializer.Serialize(new
        {
            Lines = budget.Lines().Select(line => new
            {
                line.Id, line.Owner, line.Group, line.Title, Kind = line.Kind.ToString(),
                Versions = line.Versions.Select(version => $"{version.Amount} {version.Rhythm} {version.From}"),
            }),
            Incomes = budget.Incomes(),
            Payments = transactions.Payments().Select(payment => new
            {
                payment.Id, payment.AccountId, payment.Transaction,
                Parts = payment.Parts.Select(part => $"{part.LineId} {part.Amount} {part.DepositPerson}"),
            }),
            Balances = transactions.Accounts().SelectMany(account => balances.All(account.Id)),
            Scenarios = new ScenarioStore(database, TimeProvider.System).All(),
        });
    }

    private static bool Fits(RoutePattern pattern, string path)
    {
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var segments = pattern.PathSegments;
        var required = segments.Count(segment => segment.Parts is not [RoutePatternParameterPart { IsOptional: true }]);

        return parts.Length >= required && parts.Length <= segments.Count && parts.Zip(segments).All(pair =>
            pair.Second.Parts is not [RoutePatternLiteralPart literal]
            || literal.Content.Equals(pair.First, StringComparison.OrdinalIgnoreCase));
    }

    [GeneratedRegex(@"(?<=/)\d+")]
    private static partial Regex Ids();

    [GeneratedRegex(@"\b(January|February|March|April|May|June|July|August|September|October|November|December)\b")]
    private static partial Regex Dates();
}
