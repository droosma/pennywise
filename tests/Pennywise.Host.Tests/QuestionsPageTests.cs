using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Tests;

public sealed partial class QuestionsPageTests : IDisposable
{
    private const string Listed = "22222222-2222-2222-2222-222222222222";
    private const string Page = "/transacties/vragen";
    private const string ImportPage = "/transacties/inlezen";
    private const string Bills = "NL00TEST0123456789";
    private const string Water = "NL00TEST0000000003";
    private const string Town = "NL00TEST0000000005";
    private const string User = "aad:test:sam";

    private const string Header =
        "Rekeningnummer;Transactiedatum;Valutacode;CreditDebet;Bedrag;Tegenrekeningnummer;Tegenrekeninghouder;" +
        "Betaalwijze;Omschrijving;Machtigingsnummer;Incassant ID;Referentie";

    private readonly TemporaryHost _host = new();

    public QuestionsPageTests() => _host.Settings["Auth:AllowedUsers:0"] = $"aad:{FakeMicrosoft.Tenant}:{Listed}";

    public void Dispose() => _host.Dispose();

    private TransactionStore Store => _host.Services.GetRequiredService<TransactionStore>();

    private RuleStore RuleStore => _host.Services.GetRequiredService<RuleStore>();

    [Fact]
    public async Task Twelve_monthly_payments_are_one_question_and_one_answer_with_a_rule_places_them_all()
    {
        var browser = await SignedIn();
        var line = AddLine("Water", 20m);
        await Import(browser, [.. Enumerable.Range(1, 12).Select(month => Row($"W{month}", $"01-{month:00}-2026", "20,00", Water))]);

        var asked = await Read(await browser.GetAsync(Page));

        Assert.Contains("12 betalingen, samen <strong>-€ 240,00</strong>", asked);
        Assert.Contains("Eerdere betalingen: 9", asked);
        Assert.Contains("Vragen (1)</a>", asked);
        Assert.Contains($"Voortaan: geld dat je betaalt aan rekening {Water}", asked);

        var saved = await Answer(browser, Ids(), ("Kind", "lines"), ("Lines", $"{line}"), ("Always", "true"));

        Assert.Contains("Opgeslagen: 12 betalingen geplaatst.", saved);
        Assert.Contains("gaat naar Wonen · Water.", saved);
        Assert.Contains("Er zijn geen open vragen.", saved);
        Assert.Contains("Vragen (0)</a>", saved);
        Assert.Empty(Store.Unplaced());

        await Import(browser, Row("W13", "01-01-2027", "20,00", Water));

        Assert.Empty(Store.Unplaced());
    }

    [Fact]
    public async Task An_answer_without_a_rule_places_only_these_payments_and_the_next_import_asks_again()
    {
        var browser = await SignedIn();
        var line = AddLine("Water", 20m);
        await Import(browser, Row("W1", "01-11-2026", "20,00", Water), Row("T1", "02-11-2026", "5,00", Town));
        var water = Store.Unplaced().Where(row => row.Transaction.Reference == "W1").Select(row => row.Id).ToList();

        var saved = await Answer(browser, water, ("Kind", "lines"), ("Lines", $"{line}"));

        Assert.Contains("Vragen (1)</a>", saved);
        Assert.Empty(RuleStore.All());

        await Import(browser, Row("W2", "01-12-2026", "20,00", Water));

        Assert.Contains("Vragen (2)</a>", await Read(await browser.GetAsync(Page)));
    }

    [Fact]
    public async Task Several_lines_show_the_split_first_and_a_split_that_does_not_add_up_is_refused()
    {
        var browser = await SignedIn();
        var property = AddLine("Onroerendezaakbelasting", 300m);
        var sewer = AddLine("Rioolheffing", 200m);
        var waste = AddLine("Afvalstoffenheffing", 100m);
        await Import(browser, Row("T1", "02-12-2026", "660,00", Town));
        var ids = Ids();
        (string, string)[] chosen =
            [("Kind", "lines"), ("Lines", $"{property}"), ("Lines", $"{sewer}"), ("Lines", $"{waste}")];

        var split = await Answer(browser, ids, chosen);

        Assert.Contains("Verdeling van € 660,00 op 2 december 2026", split);
        Assert.Contains($"name=\"Parts[{property}]\" value=\"330,00\"", split);
        Assert.Contains($"name=\"Parts[{sewer}]\" value=\"220,00\"", split);
        Assert.Contains($"name=\"Parts[{waste}]\" value=\"110,00\"", split);
        Assert.Single(Store.Unplaced());

        var sentence = await Answer(browser, ids, [.. chosen, ("Always", "true")]);

        Assert.Contains(
            "verdeeld over Wonen · Afvalstoffenheffing, Wonen · Onroerendezaakbelasting en Wonen · Rioolheffing,", sentence);

        var refused = await Answer(browser, ids,
            [.. chosen, ($"Parts[{property}]", "330,00"), ($"Parts[{sewer}]", "220,00"), ($"Parts[{waste}]", "100,00")]);

        Assert.Contains("samen € 650,00, maar de betaling is € 660,00. Het verschil is € 10,00 te weinig.", refused);
        Assert.Contains($"name=\"Parts[{waste}]\" value=\"100,00\"", refused);
        Assert.Single(Store.Unplaced());

        var unreadable = await Answer(browser, ids,
            [.. chosen, ($"Parts[{property}]", "veel"), ($"Parts[{sewer}]", "220,00"), ($"Parts[{waste}]", "110,00")]);

        Assert.Contains("Vul bij elke post een bedrag in", unreadable);

        var negative = await Answer(browser, ids,
            [.. chosen, ($"Parts[{property}]", "-330,00"), ($"Parts[{sewer}]", "880,00"), ($"Parts[{waste}]", "110,00")]);

        Assert.Contains("Vul bij elke post een bedrag in", negative);
        Assert.Single(Store.Unplaced());

        var saved = await Answer(browser, ids,
            [.. chosen, ($"Parts[{property}]", "340,00"), ($"Parts[{sewer}]", "220,00"), ($"Parts[{waste}]", "100,00")]);

        Assert.Contains("Opgeslagen: 1 betaling geplaatst.", saved);
        Assert.Empty(Store.Unplaced());
        Assert.Equal($"T1 {property} -34000,T1 {sewer} -22000,T1 {waste} -10000", Allocations());
    }

    [Fact]
    public async Task A_changed_split_divides_the_other_payments_in_the_same_proportion_and_the_rule_keeps_all_lines()
    {
        var browser = await SignedIn();
        var property = AddLine("Onroerendezaakbelasting", 300m);
        var sewer = AddLine("Rioolheffing", 200m);
        var waste = AddLine("Afvalstoffenheffing", 100m);
        await Import(browser, Row("T1", "02-11-2026", "330,00", Town), Row("T2", "02-12-2026", "660,00", Town));

        var saved = await Answer(browser, Ids(), ("Kind", "lines"), ("Lines", $"{property}"), ("Lines", $"{sewer}"),
            ("Lines", $"{waste}"), ($"Parts[{property}]", "340,00"), ($"Parts[{sewer}]", "220,00"),
            ($"Parts[{waste}]", "100,00"), ("Always", "true"));

        Assert.Contains("Opgeslagen: 2 betalingen geplaatst.", saved);
        Assert.DoesNotContain("Let op", saved);
        Assert.Equal(
            $"T1 {property} -17000,T1 {sewer} -11000,T1 {waste} -5000," +
            $"T2 {property} -34000,T2 {sewer} -22000,T2 {waste} -10000",
            Allocations());
        Assert.Equal(new RuleTarget.Lines([property, sewer, waste]), Assert.Single(RuleStore.All()).Target);
    }

    [Fact]
    public async Task An_unchanged_split_follows_the_budget_at_the_date_of_each_payment()
    {
        var browser = await SignedIn();
        var property = AddLine("Onroerendezaakbelasting", 300m);
        var sewer = AddLine("Rioolheffing", 200m);
        var waste = AddLine("Afvalstoffenheffing", 100m);
        _host.Services.GetRequiredService<BudgetStore>().ChangeAmount(
            property, new AmountVersion(600m, Rhythm.EveryMonths(12), new DateOnly(2026, 12, 1)), null, User);
        await Import(browser, Row("T1", "02-11-2026", "660,00", Town), Row("T2", "02-12-2026", "900,00", Town));
        var ids = Ids();
        (string, string)[] chosen =
            [("Kind", "lines"), ("Lines", $"{property}"), ("Lines", $"{sewer}"), ("Lines", $"{waste}")];

        var split = await Answer(browser, ids, chosen);

        Assert.Contains("dan volgt elke andere betaling het budget op haar eigen datum.", split);
        Assert.Contains($"name=\"Parts[{property}]\" value=\"600,00\"", split);

        await Answer(browser, ids,
            [.. chosen, ($"Parts[{property}]", "600,00"), ($"Parts[{sewer}]", "200,00"), ($"Parts[{waste}]", "100,00")]);

        Assert.Equal(
            $"T1 {property} -33000,T1 {sewer} -22000,T1 {waste} -11000," +
            $"T2 {property} -60000,T2 {sewer} -20000,T2 {waste} -10000",
            Allocations());
    }

    [Fact]
    public async Task A_rule_that_another_rule_contradicts_warns_that_the_payment_will_be_asked_again()
    {
        var browser = await SignedIn();
        var old = AddLine("Oud water", 20m);
        var current = AddLine("Water", 20m);
        RuleStore.Add(new Rule(0, null, null, null, "Voorbeeld", false, new RuleTarget.Lines([old])), User);
        _host.Services.GetRequiredService<BudgetStore>().StopLine(old, new DateOnly(2026, 1, 1), User);
        await Import(browser, Row("W1", "01-12-2026", "20,00", Water));

        var saved = await Answer(browser, Ids(), ("Kind", "lines"), ("Lines", $"{current}"), ("Always", "true"));

        Assert.Contains("Let op: een andere regel zegt iets anders. Pennywise vraagt dit de volgende keer weer.", saved);

        await Import(browser, Row("W2", "02-12-2026", "20,00", Water));

        Assert.Single(Store.Unplaced());
    }

    [Fact]
    public async Task A_new_rule_also_places_the_other_open_questions_that_it_matches()
    {
        var browser = await SignedIn();
        var line = AddLine("Water", 20m);
        await Import(browser, Row("W1", "01-11-2026", "20,00", Water), Row("W2", "01-12-2026", "20,00", Water, "NL00ZZZ000000000000"));
        Assert.Contains("Vragen (2)</a>", await Read(await browser.GetAsync(Page)));
        var first = Store.Unplaced().Where(row => row.Transaction.Reference == "W1").Select(row => row.Id).ToList();

        var saved = await Answer(browser, first, ("Kind", "lines"), ("Lines", $"{line}"), ("Always", "true"));

        Assert.Contains("Opgeslagen: 1 betaling geplaatst.", saved);
        Assert.Contains("Meteen ook geplaatst uit andere open vragen: 1 betaling.", saved);
        Assert.Contains("Er zijn geen open vragen.", saved);
        Assert.Contains("Vragen (0)</a>", saved);
        Assert.Empty(Store.Unplaced());
    }

    [Fact]
    public async Task The_second_person_to_answer_sees_that_it_was_answered()
    {
        var first = await SignedIn();
        var second = await SignedIn();
        await Import(first, Row("T1", "02-12-2026", "5,00", Town));
        var ids = Ids();

        await Answer(first, ids, ("Kind", "outside"), ("Reason", "cadeau"));
        var page = await Answer(second, ids, ("Kind", "outside"), ("Reason", "iets anders"), ("Always", "true"));

        Assert.Contains("Deze vraag is al beantwoord. Er is niets opgeslagen.", page);
        Assert.Empty(RuleStore.All());
    }

    [Fact]
    public async Task A_new_rule_replaces_an_older_one_that_could_not_place_the_payment()
    {
        var browser = await SignedIn();
        var old = AddLine("Oud water", 20m);
        var current = AddLine("Water", 20m);
        var oldRule = RuleStore.Add(new Rule(0, Water, null, null, null, false, new RuleTarget.Lines([old])), User);
        _host.Services.GetRequiredService<BudgetStore>().StopLine(old, new DateOnly(2026, 1, 1), User);
        await Import(browser, Row("W0", "01-12-2025", "20,00", Water), Row("W1", "01-12-2026", "20,00", Water));
        Assert.Equal($"W0 {old} -2000", Allocations());

        var saved = await Answer(browser, Ids(), ("Kind", "lines"), ("Lines", $"{current}"), ("Always", "true"));

        Assert.Contains("Dit vervangt een eerdere regel", saved);
        Assert.DoesNotContain("Let op", saved);
        Assert.Equal(new RuleTarget.Lines([current]), Assert.Single(RuleStore.All()).Target);
        Assert.Equal($"W0 {old} -2000,W1 {current} -2000", Allocations());
        Assert.NotEqual(oldRule, Assert.Single(RuleStore.All()).Id);
        Assert.Equal(oldRule, Scalar("SELECT placed_by_rule FROM allocation WHERE line_id = $line", ("$line", old)));
    }

    [Fact]
    public async Task A_transfer_answer_places_the_payment_on_the_other_account()
    {
        var browser = await SignedIn();
        await Import(browser, Row("T1", "02-12-2026", "5,00", Town));
        var savings = Store.AddAccount("1000001", "Sparen", AccountKind.Pot, "joint");

        var saved = await Answer(browser, Ids(), ("Kind", "transfer"), ("Account", $"{savings}"), ("Always", "true"));

        Assert.Contains("telt als overboeking tussen eigen rekeningen (Sparen).", saved);
        Assert.Empty(Store.Unplaced());
    }

    [Theory]
    [InlineData("lines", "Kies minstens één post.")]
    [InlineData("transfer", "Kies de eigen rekening van deze overboeking.")]
    [InlineData("outside", "Vul een reden in")]
    [InlineData("", "Kies wat voor betaling dit is.")]
    public async Task An_incomplete_answer_says_what_is_missing(string kind, string message)
    {
        var browser = await SignedIn();
        await Import(browser, Row("T1", "02-12-2026", "5,00", Town));

        var page = await Answer(browser, Ids(), ("Kind", kind));

        Assert.Contains(message, page);
        Assert.Single(Store.Unplaced());
    }

    [Fact]
    public async Task A_question_with_more_than_a_thousand_payments_can_be_answered()
    {
        var browser = await SignedIn();
        await Import(browser, [.. Enumerable.Range(1, 1100).Select(number => Row($"T{number}", "02-12-2026", "1,00", Town))]);

        var page = await Answer(browser, Ids(), ("Kind", "outside"), ("Reason", "cadeau"));

        Assert.Contains("Opgeslagen: 1100 betalingen geplaatst.", page);
        Assert.Empty(Store.Unplaced());
    }

    [Fact]
    public async Task An_expired_form_says_to_try_again()
    {
        var browser = await SignedIn();

        var response = await browser.PostAsync(Page, new FormUrlEncodedContent(new Dictionary<string, string>()));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("De pagina was verlopen", await Read(await browser.GetAsync(response.Headers.Location)));
    }

    private long AddLine(string name, decimal yearly) => _host.Services.GetRequiredService<BudgetStore>().AddLine(
        new NewLine("joint", "Wonen", name, null, LineKind.Bill, new AmountVersion(yearly, Rhythm.EveryMonths(12), null)),
        User);

    private string Allocations() => (string)Scalar(
        "SELECT group_concat(part) FROM (SELECT t.reference || ' ' || a.line_id || ' ' || a.cents AS part " +
        "FROM allocation a JOIN bank_transaction t ON t.id = a.transaction_id ORDER BY t.reference, a.line_id)");

    private object Scalar(string sql, params (string Name, object Value)[] values)
    {
        using var connection = _host.Services.GetRequiredService<Database>().Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in values)
            command.Parameters.AddWithValue(name, value);

        return command.ExecuteScalar()!;
    }

    private List<long> Ids() => Store.Unplaced().Select(row => row.Id).ToList();

    private async Task Import(HttpClient browser, params string[] rows)
    {
        if (Store.Accounts().Count == 0)
            Store.AddAccount(Bills, "Lasten", AccountKind.Bills, "joint");

        await Read(await TemporaryHost.Upload(browser, ImportPage, string.Join('\n', [Header, .. rows])));
    }

    private static string Row(string reference, string date, string amount, string counter, string creditor = "") =>
        $"{Bills};{date};EUR;Afschrijvingen;{amount};{counter};Voorbeeld;Incasso;Termijn;;{creditor};{reference}";

    private static async Task<string> Answer(HttpClient browser, List<long> ids, params (string, string)[] fields)
    {
        var html = await browser.GetStringAsync(ImportPage);
        var token = Token().Match(html);
        var form = fields.Select(field => KeyValuePair.Create(field.Item1, field.Item2))
            .Append(KeyValuePair.Create("ids", string.Join(',', ids)))
            .Append(KeyValuePair.Create("__RequestVerificationToken", token.Groups[1].Value));

        return await Read(await browser.PostAsync(Page, new FormUrlEncodedContent(form)));
    }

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

    [GeneratedRegex("name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"")]
    private static partial Regex Token();
}
