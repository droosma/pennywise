using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Tests;

public sealed class BudgetEditTests : IDisposable
{
    private const string Listed = "22222222-2222-2222-2222-222222222222";
    private const string User = $"aad:{FakeMicrosoft.Tenant}:{Listed}";

    private readonly TemporaryHost _host = new();

    public BudgetEditTests() => _host.Settings["Auth:AllowedUsers:0"] = User;

    public void Dispose() => _host.Dispose();

    [Fact]
    public async Task A_new_line_form_starts_on_the_first_day_of_the_next_month()
    {
        var browser = await SignedIn();

        var page = await Page(browser, "/budget/regel");

        var next = BudgetForms.Input(BudgetForms.FirstOfNextMonth(TimeProvider.System));
        Assert.Contains($"name=\"From\" value=\"{next}\"", page);
        Assert.Contains("Regel toevoegen", page);
        Assert.DoesNotContain("Stop de regel", page);
    }

    [Fact]
    public async Task A_new_line_is_saved_and_the_message_shows_how_the_amount_was_read()
    {
        var browser = await SignedIn();

        var page = await Saved(browser, "/budget/regel", Fields(0, "1.234", "2027-03-01", note: "Nieuw contract"));

        var line = Assert.Single(Store.Lines());
        Assert.Equal(1234m, line.On(new DateOnly(2027, 3, 1))!.Amount);
        Assert.Null(line.On(new DateOnly(2027, 2, 28)));
        Assert.Contains("Je typte “1.234”. Gelezen als € 1.234,00 per maand.", page);
        Assert.Contains("Verschil voor deze regel: +€ 1.234,00 per maand, +€ 14.808,00 per jaar.", page);
        Assert.Contains("Verschil voor het totaal (Gezamenlijk): +€ 1.234,00 per maand", page);
        Assert.Contains("Regel toegevoegd: € 1.234,00 per maand, vanaf 1 maart 2027. Notitie: Nieuw contract", page);
    }

    [Fact]
    public async Task A_new_amount_from_March_leaves_February_and_is_in_the_history_with_name_date_and_note()
    {
        var browser = await SignedIn();
        var id = Add(20);

        var page = await Saved(browser, $"/budget/regel/{id}", Fields(Seen(id), "35,50", "2027-03-01", note: "Hoger tarief"));

        var line = Assert.Single(Store.Lines());
        Assert.Equal(20m, line.On(new DateOnly(2027, 2, 28))!.Amount);
        Assert.Equal(35.5m, line.On(new DateOnly(2027, 3, 1))!.Amount);
        var today = Dutch.Date(BudgetForms.Today(TimeProvider.System));
        Assert.Contains(
            $"{today}, Sam: Bedrag: € 20,00 per maand → € 35,50 per maand, vanaf 1 maart 2027. Notitie: Hoger tarief", page);
        Assert.Contains("Dit verandert de periode vanaf 1 maart 2027.", page);
        Assert.Contains("Verschil voor deze regel: +€ 15,50 per maand, +€ 186,00 per jaar.", page);
        Assert.Contains("Het totaal is dan € 35,50 per maand, € 426,00 per jaar.", page);
    }

    [Fact]
    public async Task A_date_before_the_last_version_says_which_period_changes()
    {
        var browser = await SignedIn();
        var id = Add(20);
        Store.ChangeAmount(id, new AmountVersion(50, Rhythm.Monthly, new DateOnly(2027, 7, 1)), null, User);

        var page = await Saved(browser, $"/budget/regel/{id}", Fields(Seen(id), "10", "2027-03-01"));

        Assert.Contains("Dit verandert de periode van 1 maart 2027 tot en met 30 juni 2027.", page);
        Assert.Contains("Vanaf 1 juli 2027 geldt € 50,00 per maand.", page);
        Assert.Contains("Verschil voor deze regel: -€ 10,00 per maand, -€ 120,00 per jaar.", page);
    }

    [Theory]
    [InlineData("abc", "Dit is geen bedrag.")]
    [InlineData("-5", "Een bedrag kan niet onder nul zijn.")]
    [InlineData("", "Vul een bedrag in.")]
    [InlineData("12,345", "Dit is geen bedrag.")]
    public async Task A_wrong_amount_changes_nothing_and_keeps_what_was_typed(string amount, string message)
    {
        var browser = await SignedIn();
        var id = Add(20);
        var changes = Store.Changes().Count;

        var response = await Post(browser, $"/budget/regel/{id}", Fields(Seen(id), amount, "2027-03-01", name: "Drinkwater"));
        var page = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains($"<p class=\"error\">{message}", page);
        Assert.Contains($"name=\"Amount\" value=\"{amount}\" aria-invalid=\"true\"", page);
        Assert.Contains("name=\"Name\" value=\"Drinkwater\"", page);
        Assert.Equal(changes, Store.Changes().Count);
        Assert.Equal("Water", Assert.Single(Store.Lines()).Name);
    }

    [Theory]
    [InlineData("Every", "0", "Vul een heel getal in van 1 tot en met 600.")]
    [InlineData("From", "1-3-2027", "Vul een geldige datum in.")]
    [InlineData("Group", " ", "Vul een groep in.")]
    [InlineData("Name", "", "Vul een naam in.")]
    public async Task A_wrong_field_shows_a_message_and_saves_nothing(string field, string value, string message)
    {
        var browser = await SignedIn();
        var fields = Fields(0, "10", "2027-03-01").Where(pair => pair.Name != field).Append((field, value)).ToArray();

        var response = await Post(browser, "/budget/regel", fields);

        Assert.Contains(message, WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync()));
        Assert.Empty(Store.Lines());
    }

    [Fact]
    public async Task A_line_changed_by_somebody_else_shows_the_new_value_and_asks_again()
    {
        var browser = await SignedIn();
        var id = Add(20);
        var seen = Seen(id);
        Store.ChangeAmount(id, new AmountVersion(30, Rhythm.Monthly, new DateOnly(2000, 1, 1)), null, User);

        var response = await Post(browser, $"/budget/regel/{id}", Fields(seen, "40", "2027-03-01"));
        var page = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());

        Assert.Contains("Sam heeft deze regel gewijzigd terwijl je bezig was. Er is niets opgeslagen.", page);
        Assert.Contains("name=\"Amount\" value=\"30,00\"", page);
        Assert.Contains("Je had als bedrag ingevuld: “40”.", page);
        Assert.Contains($"name=\"Seen\" value=\"{Seen(id)}\"", page);
        Assert.Equal(30m, Assert.Single(Store.Lines()).On(new DateOnly(2027, 3, 1))!.Amount);
    }

    [Fact]
    public async Task A_new_name_alone_adds_no_amount()
    {
        var browser = await SignedIn();
        var id = Add(20);

        var page = await Saved(browser, $"/budget/regel/{id}", Fields(Seen(id), "20,00", "2027-03-01", name: "Drinkwater"));

        Assert.Contains("De naam is aangepast, ook voor eerdere datums.", page);
        Assert.Single(Assert.Single(Store.Lines()).Versions);
    }

    [Fact]
    public async Task A_form_without_a_change_says_that_nothing_is_saved()
    {
        var browser = await SignedIn();
        var id = Add(20);
        var changes = Store.Changes().Count;

        var response = await Post(browser, $"/budget/regel/{id}", Fields(Seen(id), "20", "2027-03-01"));

        Assert.Contains("Er is niets veranderd", WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync()));
        Assert.Equal(changes, Store.Changes().Count);
    }

    [Fact]
    public async Task Stopping_keeps_the_line_before_the_date_and_shows_the_difference()
    {
        var browser = await SignedIn();
        var id = Add(20);

        var page = await Saved(browser, $"/budget/regel/{id}", $"/budget/regel/{id}?handler=Stop",
            ("Seen", $"{Seen(id)}"), ("StopFrom", "2027-03-01"), ("StopNote", "Opgezegd"));

        var line = Assert.Single(Store.Lines());
        Assert.NotNull(line.On(new DateOnly(2027, 2, 28)));
        Assert.Null(line.On(new DateOnly(2027, 3, 1)));
        Assert.Contains("Verschil voor deze regel: -€ 20,00 per maand, -€ 240,00 per jaar.", page);
        Assert.Contains("Stopt vanaf 1 maart 2027. Notitie: Opgezegd", page);
    }

    [Fact]
    public async Task A_new_amount_after_the_stop_date_is_refused_at_the_date()
    {
        var browser = await SignedIn();
        var id = Add(20);
        Store.StopLine(id, new DateOnly(2027, 3, 1), User);

        var response = await Post(browser, $"/budget/regel/{id}", Fields(Seen(id), "25", "2027-04-01"));

        Assert.Contains("Een nieuw bedrag moet eerder beginnen.",
            WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync()));
        Assert.Single(Assert.Single(Store.Lines()).Versions);
    }

    [Theory]
    [InlineData("/budget/regel")]
    [InlineData("/budget/inkomen")]
    public async Task A_form_without_the_antiforgery_token_is_refused(string path)
    {
        var browser = await SignedIn();

        var response = await browser.PostAsync(path, new FormUrlEncodedContent(
            Fields(0, "10", "2027-03-01").ToDictionary(pair => pair.Name, pair => pair.Value)));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var page = await browser.GetStringAsync(response.Headers.Location);
        Assert.Contains("De pagina was verlopen. Er is niets opgeslagen.", WebUtility.HtmlDecode(page));
        Assert.Empty(Store.Changes());
    }

    [Fact]
    public async Task A_line_that_does_not_exist_says_so()
    {
        var browser = await SignedIn();

        var response = await browser.GetAsync("/budget/regel/99");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("Deze budgetregel bestaat niet.", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task An_income_is_saved_from_a_date_with_the_difference_and_the_note()
    {
        var browser = await SignedIn();
        Store.AddIncome(new Income("Robin", 3000, null), User);
        Store.AddIncome(new Income("Kim", 2000, null), User);

        var page = await Saved(browser, "/budget/inkomen", ("Seen", $"{LastIncome()}"), ("Owner", "Robin"),
            ("Amount", "3.250,00"), ("From", "2027-03-01"), ("Note", "Loonsverhoging"));

        Assert.Contains("Gelezen als € 3.250,00 per maand.", page);
        Assert.Contains("Verschil voor Robin: +€ 250,00 per maand, +€ 3.000,00 per jaar.", page);
        Assert.Contains("Het totale inkomen is dan € 5.250,00 per maand", page);
        Assert.Contains("vanaf 1 maart 2027. Notitie: Loonsverhoging", page);
    }

    [Fact]
    public async Task A_wrong_or_stale_income_saves_nothing()
    {
        var browser = await SignedIn();
        Store.AddIncome(new Income("Robin", 3000, null), User);

        var wrong = await Post(browser, "/budget/inkomen", ("Seen", $"{LastIncome()}"), ("Owner", "Robin"),
            ("Amount", "abc"), ("From", "2027-03-01"));
        var stale = await Post(browser, "/budget/inkomen", ("Seen", "0"), ("Owner", "Robin"),
            ("Amount", "10"), ("From", "2027-03-01"));

        var wrongPage = WebUtility.HtmlDecode(await wrong.Content.ReadAsStringAsync());
        Assert.Contains("Dit is geen bedrag.", wrongPage);
        Assert.Contains("name=\"Amount\" value=\"abc\"", wrongPage);
        var stalePage = WebUtility.HtmlDecode(await stale.Content.ReadAsStringAsync());
        Assert.Contains("Sam heeft een inkomen gewijzigd terwijl je bezig was.", stalePage);
        Assert.Contains("€ 3.000,00 per maand", stalePage);
        Assert.Single(Store.Incomes());
    }

    private BudgetStore Store => _host.Services.GetRequiredService<BudgetStore>();

    private long Add(decimal amount) => Store.AddLine(
        new NewLine(BudgetView.Joint, "Wonen", "Water", null, LineKind.Bill, new AmountVersion(amount, Rhythm.Monthly, null)),
        User);

    private long Seen(long id) => Store.Changes().Where(change => change.LineId == id).Max(change => change.Id);

    private long LastIncome() => Store.Changes().Where(change => change.Kind == ChangeKind.IncomeAdded).Max(change => change.Id);

    private static (string Name, string Value)[] Fields(
        long seen, string amount, string from, string name = "Water", string note = "") =>
    [
        ("Seen", $"{seen}"), ("Amount", amount), ("Every", "1"), ("Unit", "months"), ("Kind", "Bill"), ("Group", "Wonen"),
        ("Name", name), ("Owner", "joint"), ("From", from), ("Note", note),
    ];

    private static Task<HttpResponseMessage> Post(HttpClient browser, string path, params (string Name, string Value)[] fields) =>
        TemporaryHost.Submit(browser, "/budget/regel", path, fields);

    private static Task<string> Saved(HttpClient browser, string path, params (string Name, string Value)[] fields) =>
        Saved(browser, path, path, fields);

    private static async Task<string> Saved(
        HttpClient browser, string page, string action, params (string Name, string Value)[] fields)
    {
        var response = await TemporaryHost.Submit(browser, page, action, fields);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return await Page(browser, response.Headers.Location!.ToString());
    }

    private static async Task<string> Page(HttpClient browser, string path) =>
        WebUtility.HtmlDecode(await browser.GetStringAsync(path));

    private async Task<HttpClient> SignedIn()
    {
        var browser = _host.CreateBrowser();
        await _host.SignIn(browser, Listed);
        _host.Services.GetRequiredService<Users>().Rename(User, "Sam");
        return browser;
    }
}
