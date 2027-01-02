using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Tests;

public sealed class BalancePageTests : IDisposable
{
    private const string Asks = "<a href=\"/transacties/rekeningen\\?change=[0-9]+#for-[0-9]+\">What is it for\\?</a>";

    private const string Listed = "22222222-2222-2222-2222-222222222222";
    private const string User = $"aad:{FakeMicrosoft.Tenant}:{Listed}";
    private const string Joint = "NL00TEST0123456789";
    private const string Page = "/rekeningen";
    private const string TypePage = "/rekeningen/saldi";

    private static readonly DateOnly Today = new(2026, 12, 31);

    private readonly TemporaryHost _host = new();
    private readonly TestClock _clock = new();
    private long _joint;
    private long _savings;
    private long _food;

    public BalancePageTests()
    {
        _host.Settings["Auth:AllowedUsers:0"] = User;
        _host.Time = _clock;
    }

    public void Dispose() => _host.Dispose();

    private TransactionStore Transactions => _host.Services.GetRequiredService<TransactionStore>();

    private BalanceStore Balances => _host.Services.GetRequiredService<BalanceStore>();

    [Fact]
    public async Task Three_typed_balances_are_saved_at_once_and_undo_takes_them_away()
    {
        var browser = await SignedIn();

        Balances.Add(new Balance(_joint, new(2025, 12, 31), 1000, User));
        Balances.Add(new Balance(_savings, new(2025, 12, 31), 500, User));
        Balances.Add(new Balance(_food, new(2025, 12, 31), 20, User));

        var saved = await Save(browser, "2026-12-31", "1.000,00", "500,00", "20");

        var page = await Get(browser, saved.Headers.Location!.OriginalString);
        Assert.Contains("Saved: 3 balances of 31 December 2026.", page);
        Assert.Contains("€ 1.520<small>,00</small> on 1 January, € 1.520<small>,00</small> now", page);
        Assert.Equal(6, Balances.Typed().Count);
        Assert.Matches("<section class=\"saved\" role=\"status\">\\s*<div>\\s*<p>Saved: 3 balances of 31 December 2026\\.</p>\\s*</div>\\s*<form", page);

        var key = Regex.Match(page, "name=\"key\" value=\"([^\"]+)\"").Groups[1].Value;
        var undone = await TemporaryHost.Submit(browser, Page, "/rekeningen?handler=Undo", ("key", key));

        Assert.Contains("Undone: 3 balances of 31 December 2026 are removed.",
            await Get(browser, undone.Headers.Location!.OriginalString));
        Assert.Equal(3, Balances.Typed().Count);
    }

    [Fact]
    public async Task An_empty_field_is_left_out_and_the_sum_says_so()
    {
        var browser = await SignedIn();
        Import((new(2026, 1, 2), 300m), (new(2026, 12, 28), -120m));

        Balances.Add(new Balance(_savings, new(2025, 12, 31), 500, User));

        await Save(browser, "2026-12-31", "1.000,00", "500,00", "");
        var page = await Get(browser, Page);

        Assert.Equal(3, Balances.Typed().Count);
        Assert.Contains("1 account has no balance and is not in the sum.", page);
        Assert.Contains($"<a href=\"/rekeningen/saldi?rekening={_food}\">Type a balance</a>", page);
        Assert.Matches("<span class=\"nm\">Joint account<small>pays the bills</small></span><small class=\"said\">statement until 28 December</small><span class=\"n was\">€ 820<small>,00</small></span><span class=\"n now\">€ 1.000<small>,00</small></span><span class=\"n diff\">\\+ € 180<small>,00</small></span>", page);
        Assert.Contains("€ 1.320<small>,00</small> on 1 January, € 1.500<small>,00</small> now", page);
    }

    [Fact]
    public async Task A_second_balance_is_shown_with_what_has_no_payment_and_a_wrong_one_can_be_removed()
    {
        var browser = await SignedIn();
        Balances.Add(new Balance(_joint, new(2026, 1, 31), 1000, User));
        Balances.Add(new Balance(_joint, new(2026, 7, 1), 1012.40m, User));

        var page = await Get(browser, Page);

        Assert.Contains("counted € 1.000,00, so € 12,40 has no payment", page);
        var wrong = Balances.Typed()[1].Id;
        var removed = await TemporaryHost.Submit(browser, Page, "/rekeningen?handler=Remove", ("id", $"{wrong}"));
        page = await Get(browser, removed.Headers.Location!.OriginalString);
        Assert.Contains("Removed: the balance of Joint account of 1 July 2026, € 1.012,40.", page);
        Assert.DoesNotContain("has no payment", page);
        Assert.Single(Balances.Typed());

        var key = Regex.Match(page, "name=\"key\" value=\"([^\"]+)\"").Groups[1].Value;
        await TemporaryHost.Submit(browser, Page, "/rekeningen?handler=Undo", ("key", key));

        Assert.Equal(2, Balances.Typed().Count);
    }

    [Theory]
    [InlineData("Remove", "id", "This balance is already removed. Nothing is changed.")]
    [InlineData("Undo", "key", "This can no longer be undone here. Nothing is changed.")]
    public async Task A_remove_or_undo_that_is_too_late_is_refused_and_the_page_says_so(string handler, string field, string said)
    {
        var browser = await SignedIn();

        var response = await TemporaryHost.Submit(browser, TypePage, $"{Page}?handler={handler}", (field, "99"));

        Assert.Contains($"<section class=\"notice\" role=\"status\">\n<div>\n<p>{said}</p>",
            (await Get(browser, response.Headers.Location!.OriginalString)).ReplaceLineEndings("\n"));
    }

    [Fact]
    public async Task With_two_balances_in_one_year_each_amount_says_what_it_is_counted_from()
    {
        var browser = await SignedIn();
        Import((new(2026, 3, 1), 100m), (new(2026, 8, 1), 10m));
        Balances.Add(new Balance(_joint, new(2025, 12, 31), 1000, User));
        Balances.Add(new Balance(_joint, new(2026, 7, 1), 1100, User));

        var page = await Get(browser, Page);

        Assert.Contains("<p>Counted from the balance of 1 July 2026 and 1 payment of the statement.</p>", page);
        Assert.Contains("<p>€ 1.000,00 on 1 January is counted from the balance of 31 December 2025. No payment is counted with it.</p>", page);
    }

    [Fact]
    public async Task An_account_without_a_statement_and_one_with_a_gap_say_so_in_their_row()
    {
        var browser = await SignedIn();
        Import((new(2026, 1, 5), 10m));
        Import((new(2026, 12, 28), 10m));
        Balances.Add(new Balance(_joint, new(2025, 12, 31), 1000, User));
        Balances.Add(new Balance(_savings, new(2025, 12, 31), 500, User));

        var page = await Get(browser, Page);

        Assert.Contains("<p>The statement has no payments from 5 January 2026 to 28 December 2026. In that time Pennywise " +
            "counts the transfers that the other statements show, so interest and other payments are not in it.</p>", page);
        Assert.DoesNotContain("does not cover the whole period", page);
        Assert.Contains("<p>There is no statement of this account for this period.", page);
    }

    [Fact]
    public async Task A_time_without_payments_inside_one_file_is_not_a_gap()
    {
        var browser = await SignedIn();
        Import((new(2026, 1, 5), 10m));
        Import((new(2026, 1, 5), 10m), (new(2026, 6, 1), 20m), (new(2026, 12, 28), 30m));
        Balances.Add(new Balance(_joint, new(2025, 12, 31), 1000, User));

        var page = await Get(browser, Page);

        Assert.DoesNotContain("The statement has no payments", page);
    }

    [Fact]
    public async Task A_quiet_account_in_a_file_with_several_accounts_is_covered_to_the_end_of_the_file()
    {
        var browser = await SignedIn();
        Transactions.Import(
            [
                Row(Joint, new(2026, 1, 2), 10m), Row(Joint, new(2026, 12, 28), 10m),
                Row("1000001", new(2026, 12, 1), 5m),
            ],
            "knab.csv", User);
        Balances.Add(new Balance(_savings, new(2026, 11, 1), 500, User));

        var page = await Get(browser, Page);
        var start = await Get(browser, "/");

        Assert.DoesNotContain("does not cover the whole period", page + start);
        Assert.DoesNotContain("The statement has no payments", page + start);
    }

    [Fact]
    public async Task Remove_and_undo_stay_in_the_chosen_year()
    {
        var browser = await SignedIn();
        Balances.Add(new Balance(_joint, new(2025, 6, 1), 1000, User));
        var id = Balances.Typed()[0].Id;
        Balances.Add(new Balance(_joint, new(2025, 7, 1), 1100, User));

        var removed = await TemporaryHost.Submit(browser, Page, "/rekeningen?handler=Remove", ("id", $"{id}"), ("jaar", "2025"));
        var location = removed.Headers.Location!.OriginalString;
        var page = await Get(browser, location);
        var key = Regex.Match(page, "name=\"key\" value=\"([^\"]+)\"").Groups[1].Value;
        var undone = await TemporaryHost.Submit(browser, location, "/rekeningen?handler=Undo", ("key", key), ("jaar", "2025"));

        Assert.Contains("jaar=2025", location);
        Assert.Contains("jaar=2025", undone.Headers.Location!.OriginalString);
        Assert.Contains("<input type=\"hidden\" name=\"jaar\" value=\"2025\">", page);
    }

    [Theory]
    [InlineData("2026-12-31", "much", "This is not an amount. Type for example 1.234,50.")]
    [InlineData("2026-12-31", "", "Type at least one balance.")]
    [InlineData("2027-01-01", "10", "Choose a date that is not after today.")]
    public async Task A_form_that_cannot_be_saved_keeps_what_was_typed_and_says_why(string date, string typed, string message)
    {
        var browser = await SignedIn();

        var response = await Save(browser, date, typed, "", "");

        var page = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
        Assert.Contains($"role=\"alert\">{message}</p>", page);
        if (typed.Length > 0)
            Assert.Contains($"value=\"{typed}\"", page);
        Assert.Empty(Balances.Typed());
    }

    [Fact]
    public async Task The_form_shows_what_is_counted_for_the_chosen_date()
    {
        var browser = await SignedIn();
        Import((new(2026, 6, 1), 300m));
        Balances.Add(new Balance(_joint, Today, 1000, User));

        var page = await Get(browser, TypePage);

        Assert.Contains("<small>counted: € 1.000,00</small>", page);
        var earlier = await TemporaryHost.Submit(browser, TypePage, "/rekeningen/saldi?handler=Count", ("date", "2026-01-01"));
        Assert.Contains("<small>counted: € 700,00</small>",
            WebUtility.HtmlDecode(await earlier.Content.ReadAsStringAsync()));
    }

    [Fact]
    public async Task An_expired_form_saves_nothing_and_says_so()
    {
        var browser = await SignedIn();

        var response = await browser.PostAsync(TypePage,
            new FormUrlEncodedContent(new Dictionary<string, string> { [$"amounts[{_joint}]"] = "10" }));

        Assert.Equal("/rekeningen/saldi?fout=verlopen", response.Headers.Location!.OriginalString);
        Assert.Contains("The page had expired, so nothing is saved. Try again.", await Get(browser, "/rekeningen/saldi?fout=verlopen"));
        Assert.Empty(Balances.Typed());
    }

    [Fact]
    public async Task An_account_without_a_statement_and_one_balance_shows_only_now_and_is_not_in_the_sum()
    {
        var browser = await SignedIn();
        Import((new(2026, 1, 2), 300m), (new(2026, 12, 31), -100m));
        Balances.Add(new Balance(_joint, Today, 1000, User));
        Balances.Add(new Balance(_savings, Today, 500, User));
        Balances.Add(new Balance(_food, Today, -12.30m, User));

        var page = await Get(browser, Page);

        Assert.Matches($"<span class=\"nm\">Savings<small>{Asks}</small></span><span class=\"was\">payments not known</span>" +
            "<span class=\"n now\">€ 500<small>,00</small></span><span class=\"diff\"><a href=\"/transacties/inlezen\">Import</a></span>", page);
        Assert.Contains("<p class=\"big\">+ € 200<small>,00</small></p>", page);
        Assert.Contains("2 accounts are not in it: their payments are not known", page);
        Assert.Contains("<span>Together</span><span class=\"n was\">€ 800<small>,00</small></span><span class=\"n now\">€ 1.000<small>,00</small></span><span class=\"n diff\">+ € 200<small>,00</small></span>", page);
        Assert.Contains("<span>Not in the year</span><span class=\"n was\"></span><span class=\"n now\">€ 487<small>,70</small></span>", page);
        Assert.Contains("<span class=\"n now\">− € 12<small>,30</small></span>", page);
        Assert.DoesNotContain("€ 500,00 on 1 January is counted", page);
    }

    [Fact]
    public async Task Balances_of_1_January_and_today_make_a_year_without_a_statement()
    {
        var browser = await SignedIn();
        Balances.Add(new Balance(_savings, new(2026, 1, 1), 300, User));
        Balances.Add(new Balance(_savings, Today, 500, User));

        var page = await Get(browser, Page);

        Assert.Contains("<p class=\"big\">+ € 200<small>,00</small></p>", page);
        Assert.DoesNotContain("payments not known", page);
    }

    [Fact]
    public async Task A_statement_of_a_part_of_the_year_says_from_when_and_is_not_in_the_sum()
    {
        var browser = await SignedIn();
        Import((new(2026, 3, 1), 10m), (new(2026, 12, 31), 10m));
        Balances.Add(new Balance(_joint, Today, 1000, User));

        var page = await Get(browser, Page);

        Assert.Contains("<small class=\"said\">payments from 1 March</small>", page);
        Assert.Contains("No account has a known year: their payments are not known.", page);
        Assert.DoesNotContain("class=\"big\"", page);
    }

    [Fact]
    public async Task A_statement_that_ends_a_few_days_before_the_balance_keeps_the_year_and_says_until_when()
    {
        var browser = await SignedIn();
        Import((new(2026, 1, 2), 10m), (new(2026, 11, 27), 10m));
        Balances.Add(new Balance(_joint, new(2026, 11, 30), 1000, User));

        var page = await Get(browser, Page);

        Assert.Contains("<small>pays the bills</small></span><small class=\"said\">statement until 27 November</small><span class=\"n was\">", page);
    }

    [Fact]
    public async Task An_amount_that_is_counted_with_transfers_says_since_when_in_its_row()
    {
        var browser = await SignedIn();
        Balances.Add(new Balance(_savings, new(2026, 1, 1), 300, User));
        Balances.Add(new Balance(_savings, new(2026, 7, 1), 500, User));

        var page = await Get(browser, Page);

        Assert.Matches($"<span class=\"nm\">Savings<small>{Asks}</small></span><small class=\"said\">transfers only since 1 July</small>", page);
    }

    [Fact]
    public async Task A_1_January_that_is_counted_with_transfers_says_so_in_the_row()
    {
        var browser = await SignedIn();
        Balances.Add(new Balance(_savings, new(2025, 12, 24), 300, User));
        Balances.Add(new Balance(_savings, Today, 500, User));

        var page = await Get(browser, Page);

        Assert.Contains("<small class=\"said\">1 January: transfers only since 24 December 2025</small>", page);
    }

    [Fact]
    public async Task A_note_about_the_statement_does_not_hide_that_an_amount_is_counted_with_transfers()
    {
        var browser = await SignedIn();
        Import((new(2025, 3, 1), 10m), (new(2026, 6, 30), 10m));
        Balances.Add(new Balance(_joint, Today, 1000, User));

        var page = await Get(browser, $"{Page}?jaar=2025");

        Assert.Contains("<small class=\"said\">payments from 1 March, in part transfers only, counted back from " +
            "31 December 2026</small>", page);
    }

    [Fact]
    public async Task A_statement_that_ends_before_today_does_not_hide_that_an_older_balance_uses_transfers()
    {
        var browser = await SignedIn();
        Import((new(2026, 1, 2), 10m), (new(2026, 12, 28), 10m));
        Balances.Add(new Balance(_joint, new(2025, 6, 1), 1000, User));

        var page = await Get(browser, Page);

        Assert.Contains("<small class=\"said\">statement until 28 December, in part transfers only since 1 June 2025</small>", page);
    }

    [Fact]
    public async Task A_statement_with_a_gap_inside_the_year_names_it_in_the_row()
    {
        var browser = await SignedIn();
        Import((new(2026, 1, 2), 10m), (new(2026, 3, 1), 10m));
        Import((new(2026, 9, 1), 10m), (new(2026, 12, 31), 10m));
        Balances.Add(new Balance(_joint, Today, 1000, User));

        var page = await Get(browser, Page);

        Assert.Contains("<small class=\"said\">no payments from 1 March to 1 September</small>", page);
    }

    [Fact]
    public async Task A_past_year_with_only_a_balance_of_today_says_it_is_counted_back_with_transfers()
    {
        var browser = await SignedIn();
        Import((new(2025, 6, 1), 10m));
        Balances.Add(new Balance(_savings, Today, 500, User));

        var page = await Get(browser, $"{Page}?jaar=2025");

        Assert.Contains("<small class=\"said\">transfers only, counted back from 31 December 2026</small>", page);
    }

    [Fact]
    public async Task A_bank_that_cannot_be_imported_gets_no_import_link()
    {
        var browser = await SignedIn();
        var other = Transactions.AddAccount("NL00TEST0123456780", "Other bank", AccountKind.Pot, "joint");
        Balances.Add(new Balance(other, Today, 100, User));

        var page = await Get(browser, Page);

        Assert.Matches($"Other bank<small>{Asks}</small></span><span class=\"was\">payments not known</span><span class=\"n now\">€ 100<small>,00</small></span><span class=\"diff\"></span>", page);
    }

    private Task<HttpResponseMessage> Save(HttpClient browser, string date, string joint, string savings, string food) =>
        TemporaryHost.Submit(browser, TypePage, TypePage, ("date", date), ($"amounts[{_joint}]", joint),
            ($"amounts[{_savings}]", savings), ($"amounts[{_food}]", food));

    private void Import(params (DateOnly Date, decimal Amount)[] rows) => Transactions.Import(
        rows.Select(row => Row(Joint, row.Date, row.Amount)).ToList(), "knab.csv", User);

    private static BankTransaction Row(string account, DateOnly date, decimal amount) => new(
        account, $"ref-{date:yyyyMMdd}", date, amount, "NL00TEST0000000001", "Sample shop", "Card", "Sample", null, null);

    private static async Task<string> Get(HttpClient browser, string path) =>
        WebUtility.HtmlDecode(await browser.GetStringAsync(path));

    private async Task<HttpClient> SignedIn()
    {
        var browser = _host.CreateBrowser();
        await _host.SignIn(browser, Listed);
        _clock.Fixed = new DateTimeOffset(Today, new TimeOnly(12, 0), TimeSpan.Zero);
        _joint = Transactions.AddAccount(Joint, "Joint account", AccountKind.Joint, "joint");
        _savings = Transactions.AddAccount("1000001", "Savings", AccountKind.Pot, "joint");
        _food = Transactions.AddAccount("1000002", "Food", AccountKind.Pot, "joint");
        return browser;
    }
}
