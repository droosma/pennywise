using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Tests;

public sealed partial class TransactionsPageTests : IDisposable
{
    private const string Listed = "22222222-2222-2222-2222-222222222222";
    private const string Page = "/transacties";
    private const string RulesPage = "/transacties/regels";
    private const string Bills = "NL00TEST0123456789";
    private const string Shop = "NL00TEST0000000001";
    private const string User = "aad:test:sam";

    private readonly TemporaryHost _host = new();

    public TransactionsPageTests()
    {
        _host.Settings["Auth:AllowedUsers:0"] = $"aad:{FakeMicrosoft.Tenant}:{Listed}";
    }

    public void Dispose() => _host.Dispose();

    private TransactionStore Store => _host.Services.GetRequiredService<TransactionStore>();

    private RuleStore Rules => _host.Services.GetRequiredService<RuleStore>();

    [Fact]
    public async Task A_line_shows_only_its_part_of_a_split_payment_and_the_total_counts_that_part()
    {
        var browser = await SignedIn();
        var water = AddLine("Water");
        var sewer = AddLine("Riool");
        var split = Add("2026-03-01", -30m, "Gemeente Voorbeeld");
        var whole = Add("2026-04-01", -5m, "Waterbedrijf Voorbeeld");
        var earlier = Add("2025-04-01", -100m, "Vorig jaar");
        Store.Place(split, new Placement.OnLines([(water, -10m), (sewer, -20m)]), new PlacedBy.Person(User));
        Store.Place(whole, new Placement.OnLines([(water, -5m)]), new PlacedBy.Person(User));
        Store.Place(earlier, new Placement.OnLines([(water, -100m)]), new PlacedBy.Person(User));

        var page = await Get(browser, $"{Page}?regel={water}&van=2026-01-01&tot=2026-12-31");

        Assert.Contains("2 betalingen op Wonen · Water</span><strong>Samen -€ 15,00</strong>", page);
        Assert.Contains("Deel van -€ 30,00", page);
        Assert.DoesNotContain("Wonen · Riool:", page);
        Assert.DoesNotContain("Vorig jaar", page);
        Assert.Contains($"href=\"/transacties?regel={water}\">Betalingen van deze regel</a>", await Get(browser, $"/budget/regel/{water}"));
    }

    [Fact]
    public async Task A_corrected_payment_is_on_the_new_line_and_no_longer_on_the_old_one()
    {
        var browser = await SignedIn();
        var water = AddLine("Water");
        var sewer = AddLine("Riool");
        var rule = Rules.Add(new Rule(0, Shop, null, null, null, false, new RuleTarget.Lines([water])), User);
        var payment = Add("2026-03-01", -30m, "Gemeente Voorbeeld");
        var other = Add("2026-02-01", -30m, "Gemeente Voorbeeld");
        Store.Place(payment, new Placement.OnLines([(water, -30m)]), new PlacedBy.Rule(rule));
        Store.Place(other, new Placement.OnLines([(water, -30m)]), new PlacedBy.Rule(rule));
        var list = await Get(browser, $"{Page}?regel={water}");
        Assert.Contains($"Door de regel: geld dat je betaalt aan rekening {Shop}", list);
        var link = Link().Match(list).Groups[1].Value;
        Assert.StartsWith($"/transacties/anders/{payment}?", link);

        var saved = await Place(browser, link, ("Kind", "lines"), ("Lines", $"{sewer}"));

        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        var after = await Get(browser, saved.Headers.Location!.ToString());
        Assert.Contains("staat nu op: Wonen · Riool.", after);
        Assert.Contains("De regel die deze betaling eerst plaatste, bestaat nog", after);
        Assert.Contains("1 betaling op Wonen · Water", after);
        var moved = await Get(browser, $"{Page}?regel={sewer}");
        Assert.Contains("1 betaling op Wonen · Riool</span><strong>Samen -€ 30,00</strong>", moved);
        Assert.Contains("Geplaatst door", moved);
    }

    [Fact]
    public async Task A_correction_that_is_always_so_replaces_the_rule()
    {
        var browser = await SignedIn();
        var water = AddLine("Water");
        var sewer = AddLine("Riool");
        var old = Rules.Add(new Rule(0, Shop, null, null, null, false, new RuleTarget.Lines([water])), User);
        var payment = Add("2026-03-01", -30m, "Gemeente Voorbeeld");
        Store.Place(payment, new Placement.OnLines([(water, -30m)]), new PlacedBy.Rule(old));

        var saved = await Place(browser, $"/transacties/anders/{payment}", ("Kind", "lines"), ("Lines", $"{sewer}"), ("Always", "true"));

        var after = await Get(browser, saved.Headers.Location!.ToString());
        Assert.Contains("Dit vervangt een eerdere regel", after);
        Assert.Contains("Andere betalingen die al geplaatst waren, blijven staan.", after);
        Assert.Equal(new RuleTarget.Lines([sewer]), Assert.Single(Rules.All()).Target);
    }

    [Fact]
    public async Task A_split_made_by_hand_is_shown_again_and_stays_when_it_is_not_changed()
    {
        var browser = await SignedIn();
        var water = AddLine("Water");
        var sewer = AddLine("Riool");
        var payment = Add("2026-03-01", -30m, "Gemeente Voorbeeld");
        Store.Place(payment, new Placement.OnLines([(water, -7m), (sewer, -23m)]), new PlacedBy.Person(User));
        var url = $"/transacties/anders/{payment}";
        (string, string)[] chosen = [("Kind", "lines"), ("Lines", $"{water}"), ("Lines", $"{sewer}")];

        var split = await Read(await Place(browser, url, chosen));

        Assert.Contains($"name=\"Parts[{water}]\" value=\"7,00\"", split);
        Assert.Contains($"name=\"Parts[{sewer}]\" value=\"23,00\"", split);

        await Place(browser, url, [.. chosen, ($"Parts[{water}]", "7,00"), ($"Parts[{sewer}]", "23,00")]);

        Assert.Equal([-7m, -23m], Store.Payments().Single().Parts.Select(part => part.Amount));
    }

    [Fact]
    public async Task A_payment_that_was_placed_differently_meanwhile_is_not_overwritten()
    {
        var browser = await SignedIn();
        var water = AddLine("Water");
        var payment = Add("2026-03-01", -30m, "Gemeente Voorbeeld");
        Store.Place(payment, new Placement.Outside("cadeau"), new PlacedBy.Person(User));
        var url = $"/transacties/anders/{payment}";
        var form = await browser.GetStringAsync(url);
        Store.Place(payment, new Placement.Outside("feest"), new PlacedBy.Person(User));

        var page = await Read(await Post(browser, url, form, ("Kind", "lines"), ("Lines", $"{water}")));

        Assert.Contains("Deze betaling is intussen anders geplaatst. Er is niets opgeslagen.", page);
        Assert.Contains("Buiten het budget: feest", page);
        Assert.Equal("feest", Store.Payments().Single().Parts.Single().Reason);
    }

    [Fact]
    public async Task The_list_of_a_rule_shows_and_counts_only_what_the_rule_placed()
    {
        var browser = await SignedIn();
        var rule = Rules.Add(new Rule(0, Shop, null, null, null, false, new RuleTarget.Outside("cadeau")), User);
        var byRule = Add("2026-03-01", -30m, "Door regel");
        var byHand = Add("2026-02-01", -20m, "Met de hand");
        Store.Place(byRule, new Placement.Outside("cadeau"), new PlacedBy.Rule(rule));
        Store.Place(byHand, new Placement.Outside("cadeau"), new PlacedBy.Person(User));

        var page = await Get(browser, $"{Page}?door={rule}");

        Assert.Contains("1 betaling</span><strong>Samen -€ 30,00</strong>", page);
        Assert.Contains("Door regel", page);
        Assert.DoesNotContain("Met de hand", page);
    }

    [Fact]
    public async Task A_payment_to_an_own_account_cannot_be_made_into_a_rule()
    {
        const string savings = "NL00TEST0000000002";
        var browser = await SignedIn();
        var bills = Store.AddAccount(Bills, "Lasten", AccountKind.Bills, "joint");
        Store.AddAccount(savings, "Sparen", AccountKind.Pot, "joint");
        var row = new BankTransaction(Bills, "S1", new DateOnly(2026, 3, 1), -30m, savings, "Sparen", "Overschrijving",
            "Inleg", null, null);
        var payment = Store.Import([row], "knab.csv", User).Added.Single().Id;
        Assert.Equal(bills, Store.Payments().Single().AccountId);
        var url = $"/transacties/anders/{payment}";

        var form = await Get(browser, url);

        Assert.Contains("Pennywise herkent de eigen rekening en ziet zulke betalingen als overboeking.", form);
        Assert.DoesNotContain("name=\"Always\"", form);
        Assert.DoesNotContain("Voortaan altijd zo", form);

        var saved = await Place(browser, url, ("Kind", "outside"), ("Reason", "cadeau"), ("Always", "true"));

        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        Assert.Empty(Rules.All());
        Assert.Equal("cadeau", Store.Payments().Single().Parts.Single().Reason);
    }

    [Fact]
    public async Task After_saving_an_address_outside_the_list_is_not_followed()
    {
        var browser = await SignedIn();
        var payment = Add("2026-03-01", -30m, "Gemeente Voorbeeld");

        var saved = await Place(browser, $"/transacties/anders/{payment}?terug=https%3A%2F%2Fexample.com",
            ("Kind", "outside"), ("Reason", "cadeau"));

        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        Assert.StartsWith("/transacties?melding=", saved.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task Removing_a_rule_with_back_to_the_questions_puts_exactly_its_payments_there()
    {
        var browser = await SignedIn();
        var water = AddLine("Water");
        var rule = Rules.Add(new Rule(0, Shop, null, null, null, false, new RuleTarget.Lines([water])), User);
        var byRule = Add("2026-03-01", -30m, "Gemeente Voorbeeld");
        var byHand = Add("2026-02-01", -20m, "Gemeente Voorbeeld");
        Store.Place(byRule, new Placement.OnLines([(water, -30m)]), new PlacedBy.Rule(rule));
        Store.Place(byHand, new Placement.OnLines([(water, -20m)]), new PlacedBy.Person(User));
        var hand = Store.Payments().Single(payment => payment.Id == byHand).Parts;

        var confirm = await Get(browser, $"{RulesPage}?weg={rule}");
        Assert.Contains($"Geld dat je betaalt aan rekening {Shop}, gaat naar Wonen · Water.", confirm);
        Assert.Contains($"href=\"/transacties?door={rule}\">Gebruikt voor 1 betaling</a>", confirm);
        Assert.Contains("Moeten de betalingen van deze regel terug naar de vragen?", confirm);

        var after = await Remove(browser, rule, "true");

        Assert.Contains("Terug naar de vragen: 1 betaling.", after);
        Assert.Contains("Er zijn nog geen regels.", after);
        Assert.Equal([byRule], Store.Unplaced().Select(row => row.Id));
        Assert.Equal(hand, Store.Payments().Single(payment => payment.Id == byHand).Parts);
    }

    [Fact]
    public async Task Removing_a_rule_can_leave_its_payments_where_they_are()
    {
        var browser = await SignedIn();
        var rule = Rules.Add(new Rule(0, Shop, null, null, null, false, new RuleTarget.Outside("cadeau")), User);
        var payment = Add("2026-03-01", -30m, "Gemeente Voorbeeld");
        Store.Place(payment, new Placement.Outside("cadeau"), new PlacedBy.Rule(rule));

        var after = await Remove(browser, rule, "false");

        Assert.Contains("Blijven staan waar ze stonden: 1 betaling.", after);
        Assert.Empty(Rules.All());
        Assert.Empty(Store.Unplaced());
        Assert.Contains("Door een regel die er niet meer is", await Get(browser, Page));
        Assert.Contains("Deze regel is al verwijderd.", await Get(browser, $"{RulesPage}?weg={rule}"));
    }

    [Fact]
    public async Task Removing_a_rule_says_when_another_rule_will_place_its_payments_again()
    {
        var browser = await SignedIn();
        var rule = Rules.Add(new Rule(0, Shop, null, null, null, false, new RuleTarget.Outside("cadeau")), User);
        Rules.Add(new Rule(0, null, null, null, "Voorbeeld", false, new RuleTarget.Outside("feest")), User);
        var payment = Add("2026-03-01", -30m, "Gemeente Voorbeeld");
        Store.Place(payment, new Placement.Outside("cadeau"), new PlacedBy.Rule(rule));

        var after = await Remove(browser, rule, "true");

        Assert.Contains("een andere regel past ook bij 1 betaling hiervan.", after);
        Assert.Single(Store.Unplaced());
    }

    [Theory]
    [InlineData("%25", "10% korting")]
    [InlineData("_", "order_1")]
    public async Task A_search_for_a_percent_or_underscore_finds_that_sign(string search, string found)
    {
        var browser = await SignedIn();
        Add("2026-03-01", -1m, "10% korting");
        Add("2026-03-02", -2m, "order_1");
        Add("2026-03-03", -4m, "gewoon");

        var page = await Get(browser, $"{Page}?zoek={search}");

        Assert.Contains(found, page);
        Assert.Contains("1 betaling</span>", page);
        Assert.DoesNotContain("gewoon", page);
        Assert.Contains("Daarvan nog niet geplaatst: 1 betaling", page);
    }

    [Fact]
    public async Task A_page_has_fifty_rows_and_the_total_is_of_the_whole_list()
    {
        var browser = await SignedIn();
        foreach (var number in Enumerable.Range(1, 51))
            Add("2026-03-01", -1m, $"Winkel {number}");

        var first = await Get(browser, Page);
        var second = await Get(browser, $"{Page}?pagina=2");

        Assert.Contains("51 betalingen</span><strong>Samen -€ 51,00</strong>", first);
        Assert.Equal(50, Row().Count(first));
        Assert.Contains("href=\"/transacties?pagina=2\">Volgende</a>", first);
        Assert.Equal(1, Row().Count(second));
        Assert.Contains("Samen -€ 51,00", second);
    }

    [Fact]
    public async Task A_filter_that_cannot_be_read_is_named()
    {
        var browser = await SignedIn();
        Add("2026-03-01", -1m, "Winkel");

        var page = await Get(browser, $"{Page}?regel=99&van=morgen");

        Assert.Contains("Deze budgetregel bestaat niet.", page);
        Assert.Contains("Die datum klopt niet: “morgen”.", page);
        Assert.Contains("1 betaling</span>", page);
    }

    [Fact]
    public async Task Without_payments_the_page_points_to_the_import()
    {
        var browser = await SignedIn();

        Assert.Contains("Er zijn nog geen betalingen.", await Get(browser, Page));
    }

    private long AddLine(string name) => _host.Services.GetRequiredService<BudgetStore>().AddLine(
        new NewLine("joint", "Wonen", name, null, LineKind.Bill, new AmountVersion(100m, Rhythm.EveryMonths(12), null)),
        User);

    private long Add(string date, decimal amount, string party)
    {
        if (Store.Accounts().Count == 0)
            Store.AddAccount(Bills, "Lasten", AccountKind.Bills, "joint");

        var row = new BankTransaction(Bills, Guid.NewGuid().ToString("N"), DateOnly.Parse(date, System.Globalization.CultureInfo.InvariantCulture),
            amount, Shop, party, "Incasso", "Termijn", null, null);
        return Store.Import([row], "knab.csv", User).Added.Single().Id;
    }

    private static async Task<string> Get(HttpClient browser, string url) => await Read(await browser.GetAsync(url));

    private static async Task<HttpResponseMessage> Place(HttpClient browser, string url, params (string, string)[] fields) =>
        await Post(browser, url, await browser.GetStringAsync(url), fields);

    private static async Task<HttpResponseMessage> Post(
        HttpClient browser, string url, string html, params (string, string)[] fields)
    {
        var form = fields.Select(field => KeyValuePair.Create(field.Item1, field.Item2))
            .Append(KeyValuePair.Create("seen", Hidden(html, "seen")))
            .Append(KeyValuePair.Create("__RequestVerificationToken", Hidden(html, "__RequestVerificationToken")));

        return await browser.PostAsync(url, new FormUrlEncodedContent(form));
    }

    private static async Task<string> Remove(HttpClient browser, long rule, string back)
    {
        var response = await TemporaryHost.Submit(
            browser, $"{RulesPage}?weg={rule}", RulesPage, ("id", $"{rule}"), ("back", back));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return await Get(browser, response.Headers.Location!.ToString());
    }

    private static string Hidden(string html, string name) => WebUtility.HtmlDecode(
        Regex.Match(html, $"name=\"{name}\"(?: type=\"hidden\")? value=\"([^\"]*)\"").Groups[1].Value);

    private static async Task<string> Read(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
    }

    private async Task<HttpClient> SignedIn()
    {
        var browser = _host.CreateBrowser();
        await _host.SignIn(browser, Listed);
        return browser;
    }

    [GeneratedRegex("href=\"(/transacties/anders/[^\"]+)\"")]
    private static partial Regex Link();

    [GeneratedRegex("<li class=\"card\">")]
    private static partial Regex Row();
}
