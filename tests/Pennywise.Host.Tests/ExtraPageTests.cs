using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Tests;

public sealed class ExtraPageTests : IDisposable
{
    private const string Listed = "22222222-2222-2222-2222-222222222222";
    private const string User = $"aad:{FakeMicrosoft.Tenant}:{Listed}";
    private const string Own = "NL00TEST0123456789";
    private const string Savings = "NL00TEST0123456780";

    private static readonly DateOnly Today = new(2026, 12, 15);

    private readonly TemporaryHost _host = new();
    private readonly TestClock _clock = new();
    private long _own;
    private long _savings;
    private int _reference;

    public ExtraPageTests()
    {
        _host.Settings["Auth:AllowedUsers:0"] = User;
        _host.Time = _clock;
    }

    public void Dispose() => _host.Dispose();

    private BalanceStore Balances => _host.Services.GetRequiredService<BalanceStore>();

    private BudgetStore Budget => _host.Services.GetRequiredService<BudgetStore>();

    private TransactionStore Transactions => _host.Services.GetRequiredService<TransactionStore>();

    private ExtraStore Extra => _host.Services.GetRequiredService<ExtraStore>();

    [Fact]
    public async Task The_extra_of_three_lines_goes_to_savings_in_one_step_and_says_what_to_do_at_the_bank()
    {
        var browser = await SignedIn();
        var (coat, shoes, shirts) = Three();
        var page = await Page(browser, "/budget/extra?van=Sam");

        var saved = await Use(browser, (coat, "48,00", $"account:{_savings}"), (shoes, "35,00", $"account:{_savings}"),
            (shirts, "22,50", $"account:{_savings}"));
        var after = await Page(browser, saved.Headers.Location!.OriginalString);

        Assert.Contains("value=\"48,00\"", page);
        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        Assert.Contains("Move € 105,50 from Sam's account to Savings.", after);
        Assert.Contains("handler=Undo", after);
        Assert.DoesNotContain("Use € 105,50 extra", after);
        Assert.DoesNotContain("extra</span>", after);
        Assert.Contains("€ 105,50 of it is still to move to Savings.", after);
    }

    [Fact]
    public async Task The_budget_and_the_overview_say_how_much_is_extra_and_ask_nothing()
    {
        var browser = await SignedIn();
        Three();

        var budget = await Page(browser, "/budget?van=Sam");
        var overview = await Page(browser, "/");
        var todo = await Page(browser, "/transacties?toon=te-doen");

        Assert.Contains("Use € 105,50 extra", budget);
        Assert.Contains("<h2>Extra</h2>", overview);
        Assert.Contains("Coat, Shoes, Shirts", overview);
        Assert.DoesNotContain("extra", todo, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task More_than_the_extra_can_be_used_and_the_page_says_what_is_left()
    {
        var browser = await SignedIn();
        var (coat, _, _) = Three();

        var saved = await Use(browser, (coat, "100,00", $"account:{_savings}"));

        Assert.Contains("Coat has left", await Page(browser, saved.Headers.Location!.OriginalString));
        Assert.Contains("€ 308,00", await Page(browser, $"/budget/regel/{coat}"));
    }

    [Theory]
    [InlineData("500", "There is only € 408,00 on this line.")]
    [InlineData("much", "This is not an amount.")]
    [InlineData("-1", "An amount cannot be below zero.")]
    public async Task A_wrong_amount_is_refused_in_the_row(string amount, string said)
    {
        var browser = await SignedIn();
        var (coat, _, _) = Three();

        var page = await Read(await Use(browser, (coat, amount, $"account:{_savings}")));

        Assert.Contains($"<p class=\"error\">{said}", page);
        Assert.Empty(Extra.All());
    }

    [Fact]
    public async Task A_purchase_after_the_page_was_opened_is_said_and_nothing_is_saved()
    {
        var browser = await SignedIn();
        var (coat, _, _) = Three();
        var opened = await Page(browser, "/budget/extra?van=Sam");
        Pay(coat, -20m);

        var page = await Read(await Use(browser, "408,00", (coat, "48,00", $"account:{_savings}")));

        Assert.Contains("value=\"408,00\"", opened);
        Assert.Contains("This line changed after you opened the page: there is now € 388,00", page);
        Assert.Empty(Extra.All());
    }

    [Fact]
    public async Task Money_to_another_line_changes_only_the_two_lines()
    {
        var browser = await SignedIn();
        var (coat, shoes, _) = Three();

        var saved = await Use(browser, (coat, "48,00", $"line:{shoes}"));
        var after = await Page(browser, saved.Headers.Location!.OriginalString);

        Assert.Contains("€ 48,00 of Coat is now on Shoes.", after);
        Assert.DoesNotContain("still to move", after);
        Assert.Contains("€ 83,00 extra", after);
    }

    [Theory]
    [InlineData("32,40", "Fill up from the extra of Coat", "32,40")]
    [InlineData("100,00", "Fill up from the extra of Coat", "48,00")]
    public async Task A_line_below_zero_is_filled_up_with_one_click(string below, string button, string moved)
    {
        var browser = await SignedIn();
        var (coat, _, _) = Three();
        var gifts = Add("Gifts", LineKind.Keep, 20m, 1);
        There(gifts, 0m);
        Pay(gifts, -decimal.Parse(below, System.Globalization.CultureInfo.GetCultureInfo("nl-NL")));
        var page = await Page(browser, "/budget?van=Sam");

        var saved = await TemporaryHost.Submit(browser, "/budget?van=Sam", "/budget/extra?van=Sam&handler=FillUp",
            ("from", $"{coat}"), ("to", $"{gifts}"), ("amount", moved), ("seen", "0"));

        Assert.Contains(button, page);
        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        Assert.Contains($"€ {moved} of Coat is now on Gifts.", await Page(browser, saved.Headers.Location!.OriginalString));
    }

    [Theory]
    [InlineData(1, -105.50, true)]
    [InlineData(20, -105.50, false)]
    [InlineData(1, -100, false)]
    public async Task The_transfer_at_the_bank_is_recognised_and_is_not_a_question(int days, double amount, bool seen)
    {
        var browser = await SignedIn();
        var (coat, shoes, shirts) = Three();
        await Use(browser, (coat, "48,00", $"account:{_savings}"), (shoes, "35,00", $"account:{_savings}"),
            (shirts, "22,50", $"account:{_savings}"));

        Later(days);
        var transfer = Import(Today.AddDays(days), (decimal)amount, Savings);
        Import(Today.AddDays(days), -(decimal)amount, "NL00TEST0999999999");
        var page = await Page(browser, "/rekeningen");
        var proposed = _host.Services.GetRequiredService<TogetherProposals>().Read();

        Assert.Equal(!seen, page.Contains("€ 105,50 from Sam's account to Savings"));
        if (seen)
            Assert.DoesNotContain(transfer, proposed.Payments);
    }

    [Fact]
    public async Task After_14_days_the_page_of_the_accounts_asks_if_the_transfer_is_still_coming()
    {
        var browser = await SignedIn();
        var (coat, _, _) = Three();
        await Use(browser, (coat, "48,00", $"account:{_savings}"));
        var expected = await Page(browser, "/rekeningen");
        Later(15);
        var asked = await Page(browser, "/rekeningen");
        var id = Extra.All().Single().Id;

        var saved = await TemporaryHost.Submit(browser, "/rekeningen", "/rekeningen?handler=Expected",
            ("move", $"{id}"), ("answer", "coming"));

        Assert.Contains("€ 48,00 from Sam's account to Savings is expected.", expected);
        Assert.Contains("still coming?", asked);
        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        Assert.DoesNotContain("still coming?", await Page(browser, "/rekeningen"));
    }

    [Theory]
    [InlineData("done", "Saved: € 48,00 from Sam's account to Savings is made.", false)]
    [InlineData("undo", "Undone: € 48,00 is back on the lines.", true)]
    public async Task The_question_about_a_late_transfer_can_be_answered_with_made_or_undone(
        string answer, string said, bool undone)
    {
        var browser = await SignedIn();
        var (coat, _, _) = Three();
        await Use(browser, (coat, "48,00", $"account:{_savings}"));
        Later(15);
        var id = Extra.All().Single().Id;

        var saved = await TemporaryHost.Submit(browser, "/rekeningen", "/rekeningen?handler=Expected",
            ("move", $"{id}"), ("answer", answer));
        var accounts = await Page(browser, saved.Headers.Location!.OriginalString);
        var line = await Page(browser, $"/budget/regel/{coat}");

        Assert.Contains(said, accounts);
        Assert.DoesNotContain("still coming?", accounts);
        Assert.DoesNotContain("€ 48,00 from Sam's account to Savings is expected.", accounts);
        Assert.Equal(!undone, Extra.All().Single().Done);
        Assert.Equal(undone, Extra.All().Single().UndoneOn is not null);
        Assert.Equal(undone, line.Contains("<h2>€ 48,00 extra</h2>"));
    }

    [Fact]
    public async Task The_account_of_the_money_stays_chosen_after_a_refused_save_and_is_used()
    {
        var browser = await SignedIn();
        var (coat, _, _) = Three();
        var other = Transactions.AddAccount("NL00TEST0123456781", "Sam's second account", AccountKind.Personal, "Sam");
        Balances.SetSavedIn("Sam", null);

        var refused = await Read(await UseFrom(browser, other, coat, "much"));
        var saved = await UseFrom(browser, other, coat, "48,00");

        Assert.Contains($"<option value=\"{other}\" selected=\"selected\">Sam's second account</option>", refused);
        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        Assert.Equal(other, Extra.All().Single().FromAccountId);
        Assert.Equal(other, Balances.SavedIn("Sam"));
    }

    [Fact]
    public async Task What_is_there_typed_on_the_day_of_a_move_into_the_line_is_what_the_line_shows()
    {
        var browser = await SignedIn();
        var (coat, shoes, _) = Three();
        await Use(browser, (coat, "48,00", $"line:{shoes}"));
        var line = Budget.Lines().Single(line => line.Id == shoes);

        var book = _host.Services.GetRequiredService<ReserveReader>().Read();
        There(shoes, book.StartFor(line, 155m, Today));

        Assert.Equal(155m, _host.Services.GetRequiredService<ReserveReader>().Read().StateOf(line, Today).Balance);
    }

    [Theory]
    [InlineData(false, "Do not move it to Savings.")]
    [InlineData(true, "The money is in Savings")]
    public async Task Undo_brings_the_money_back_to_the_line_and_keeps_the_history(bool transferred, string said)
    {
        var browser = await SignedIn();
        var (coat, _, _) = Three();
        await Use(browser, (coat, "48,00", $"account:{_savings}"));
        if (transferred)
            Import(Today, -48m, Savings);
        var id = Extra.All().Single().Id;

        var saved = await TemporaryHost.Submit(browser, $"/budget/regel/{coat}", "/budget/extra?van=Sam&handler=Undo",
            ("move", $"{id}"), ("regel", $"{coat}"));
        var page = await Page(browser, saved.Headers.Location!.OriginalString);

        Assert.Contains(said, page);
        Assert.Contains("€ 48,00 to Savings.", page);
        Assert.Contains("Undone on 15 December 2026", page);
        Assert.Contains("€ 48,00 extra", page);
    }

    [Fact]
    public async Task The_start_page_keeps_joint_money_apart_until_the_transfer_is_seen()
    {
        var browser = await SignedIn();
        Transactions.AddAccount(Own, "Savings for bills", AccountKind.Bills, "joint");
        _savings = Transactions.AddAccount(Savings, "Holiday", AccountKind.Pot, "joint");
        _own = Transactions.Accounts().Single(account => account.Number == Own).Id;
        Balances.Add(new Balance(_own, Today, 900m, User));
        var repairs = Budget.AddLine(new NewLine("joint", "Home", "Repairs", null, LineKind.Reserve,
            new AmountVersion(120m, Rhythm.Yearly, null)), User);
        There(repairs, 150m);

        await TemporaryHost.Submit(browser, "/budget/extra?van=joint", "/budget/extra?van=joint", ("rows[0].Line", $"{repairs}"),
            ("rows[0].Amount", "30,00"), ("rows[0].To", $"account:{_savings}"), ("rows[0].There", "150,00"), ("seen", "0"));
        var before = await Page(browser, "/");
        Later(1);
        Import(Today.AddDays(1), -30m, Savings);
        var after = await Page(browser, "/");

        Assert.Contains("To move to Holiday", before);
        Assert.DoesNotContain("To move to Holiday", after);
    }

    private (long Coat, long Shoes, long Shirts) Three()
    {
        _own = Transactions.AddAccount(Own, "Sam's account", AccountKind.Personal, "Sam");
        _savings = Transactions.AddAccount(Savings, "Savings", AccountKind.Pot, "Sam");
        Balances.SetSavedIn("Sam", _own);
        var coat = Add("Coat", LineKind.Reserve, 360m, 48);
        var shoes = Add("Shoes", LineKind.Reserve, 120m, 12);
        var shirts = Add("Shirts", LineKind.Keep, 15m, 3);
        There(coat, 408m);
        There(shoes, 155m);
        There(shirts, 82.50m);
        return (coat, shoes, shirts);
    }

    private long Add(string name, LineKind kind, decimal amount, int months) => Budget.AddLine(
        new NewLine("Sam", "Looks", name, null, kind, new AmountVersion(amount, Rhythm.EveryMonths(months), null)), User);

    private void There(long line, decimal amount) => Balances.Save(new PotSettings(null,
        new Dictionary<long, ReserveStart> { [line] = new(Today, amount) }, new Dictionary<long, int?>()), Balances.Revision);

    private long Import(DateOnly date, decimal amount, string counter)
    {
        var reference = $"{++_reference}";
        return Transactions.Import([new BankTransaction(Own, reference, date, amount, counter, "Made Up Party", "", "", null,
            null)], "sam.csv", User).Added.Single().Id;
    }

    private void Pay(long line, decimal amount) =>
        Transactions.Place(Import(Today, amount, ""), new Placement.OnLines([(line, amount)]), new PlacedBy.Person(User));

    private void Later(int days) => _clock.Fixed = new DateTimeOffset(Today.AddDays(days), new TimeOnly(12, 0), TimeSpan.Zero);

    private Task<HttpResponseMessage> Use(HttpClient browser, params (long Line, string Amount, string To)[] rows) =>
        Use(browser, null, rows);

    private async Task<HttpResponseMessage> Use(HttpClient browser, string? there,
        params (long Line, string Amount, string To)[] rows)
    {
        var page = await Page(browser, "/budget/extra?van=Sam");
        var seen = Regex.Match(page, "name=\"seen\" value=\"(\\d+)\"").Groups[1].Value;
        var shown = rows.Select(row => there
            ?? Regex.Match(page, $"value=\"{row.Line}\">\\s*<input type=\"hidden\" name=\"rows\\[\\d+\\].There\" value=\"([^\"]*)\"")
                .Groups[1].Value).ToList();
        return await TemporaryHost.Submit(browser, "/budget/extra?van=Sam", "/budget/extra?van=Sam",
            [.. rows.SelectMany((row, index) => new[]
            {
                ($"rows[{index}].Line", $"{row.Line}"), ($"rows[{index}].Amount", row.Amount), ($"rows[{index}].To", row.To),
                ($"rows[{index}].There", shown[index]),
            }), ("seen", seen)]);
    }

    private Task<HttpResponseMessage> UseFrom(HttpClient browser, long account, long line, string amount) =>
        TemporaryHost.Submit(browser, "/budget/extra?van=Sam", "/budget/extra?van=Sam", ("moneyIn", $"{account}"),
            ("rows[0].Line", $"{line}"), ("rows[0].Amount", amount), ("rows[0].To", $"account:{_savings}"),
            ("rows[0].There", "408,00"), ("seen", "0"));

    private static async Task<string> Page(HttpClient browser, string path) => await Read(await browser.GetAsync(path));

    private static async Task<string> Read(HttpResponseMessage response)
    {
        var html = await response.Content.ReadAsStringAsync();
        return WebUtility.HtmlDecode(html).Replace("&#x27;", "'");
    }

    private async Task<HttpClient> SignedIn()
    {
        var browser = _host.CreateBrowser();
        await _host.SignIn(browser, Listed);
        _clock.Fixed = new DateTimeOffset(Today, new TimeOnly(12, 0), TimeSpan.Zero);
        return browser;
    }
}
