using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Tests;

public sealed class EventPageTests : IDisposable
{
    private const string Listed = "22222222-2222-2222-2222-222222222222";
    private const string NewPage = "/transacties/gebeurtenis";
    private const string Together = "/transacties/samen";
    private const string Joint = "NL00TEST0123456789";
    private const string User = "aad:test:sam";

    private const string Header =
        "Rekeningnummer;Transactiedatum;Valutacode;CreditDebet;Bedrag;Tegenrekeningnummer;Tegenrekeninghouder;" +
        "Betaalwijze;Omschrijving;Machtigingsnummer;Incassant ID;Referentie";

    private readonly TemporaryHost _host = new();
    private int _references;

    public EventPageTests() => _host.Settings["Auth:AllowedUsers:0"] = $"aad:{FakeMicrosoft.Tenant}:{Listed}";

    public void Dispose() => _host.Dispose();

    private TransactionStore Store => _host.Services.GetRequiredService<TransactionStore>();

    private BudgetStore Budget => _host.Services.GetRequiredService<BudgetStore>();

    [Fact]
    public async Task Ticked_payments_become_one_event_that_counts_only_the_rest_and_can_be_taken_apart()
    {
        var browser = await SignedIn();
        var holiday = Line("Holiday");
        await Import(browser,
            Row("03-10-2026", "Afschrijvingen", "103,80", "Beach cafe"),
            Row("04-10-2026", "Afschrijvingen", "212,77", "Theme park"),
            Row("01-10-2026", "Bijschrijvingen", "300,00", "Somebody"));
        var ids = Ids();

        var ticked = await TemporaryHost.Submit(browser, "/transacties", "/transacties?handler=Tick",
            [.. Store.Payments().Select(payment => ("Chosen", Ticking.Value(payment))), ("event", "true"), ("line", "")]);
        Assert.Equal($"{NewPage}?payments={string.Join(',', ids.Order())}", ticked.Headers.Location!.ToString());
        var opened = await Read(await browser.GetAsync(ticked.Headers.Location));
        Assert.Contains("What it cost", opened);
        Assert.Contains("Left for the budget", opened);
        Assert.Contains("− € 16<small>,57", await browser.GetStringAsync(ticked.Headers.Location));

        var saved = await Save(browser, NewPage, "Weekend by the sea", holiday, ids);

        Assert.Contains("Saved. Weekend by the sea: € 16,57 counts on Holiday.", saved);
        var id = Assert.Single(Store.Events()).Id;
        var line = await Read(await browser.GetAsync($"/budget/regel/{holiday}"));
        Assert.Single(Regex.Matches(line, "<small>3 payments together</small>"));
        Assert.Contains("Beach cafe", line);
        var list = await Read(await browser.GetAsync($"/transacties?evenement={id}"));
        Assert.Contains("part of Weekend by the sea", list);
        Assert.Contains("You only see the payments of", list);
        Assert.Contains("part of Weekend by the sea", await Read(await browser.GetAsync("/transacties/tijdlijn")));
        var place = await browser.GetAsync($"/transacties/anders/{ids[0]}");
        Assert.Equal($"{NewPage}/{id}", place.Headers.Location!.ToString());

        var apart = await Follow(browser, await TemporaryHost.Submit(browser, $"{NewPage}/{id}", $"{NewPage}/{id}?handler=Apart"));

        Assert.Contains("Weekend by the sea is taken apart. Each payment has what it had.", apart);
        Assert.Empty(Store.Events());
        Assert.Equal(3, Store.Unplaced().Count);
    }

    [Fact]
    public async Task A_refused_save_and_an_unknown_event_say_what_is_wrong()
    {
        var browser = await SignedIn();
        var holiday = Line("Holiday");
        await Import(browser,
            Row("03-10-2026", "Afschrijvingen", "10,00", "Beach cafe"),
            Row("04-10-2026", "Bijschrijvingen", "10,00", "Somebody"));
        var ids = Ids();

        Assert.Contains("Give the event a name. Nothing is saved.", await Save(browser, NewPage, "", holiday, ids));
        Assert.Contains("Choose a budget line for the rest. Nothing is saved.", await Save(browser, NewPage, "A", null, ids));
        var money = Store.Payments().Single(payment => payment.Transaction.Amount > 0).Id;
        Assert.Contains("An event needs at least one cost. Nothing is saved.", await Save(browser, NewPage, "A", holiday, [money]));
        Assert.Empty(Store.Events());
        Assert.Contains("No payment is chosen.", await Read(await browser.GetAsync(NewPage)));
        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync($"{NewPage}/99")).StatusCode);
        Assert.Contains("This event does not exist.", await Read(await browser.GetAsync("/transacties?evenement=99")));
    }

    [Fact]
    public async Task A_trip_is_proposed_with_its_reason_and_a_later_payment_of_it_too()
    {
        var browser = await SignedIn();
        var holiday = Line("Holiday");
        await Import(browser, Abroad("03-10-2026", "Beach cafe"), Abroad("03-10-2026", "Sea market"),
            Abroad("04-10-2026", "Theme park"), Abroad("05-10-2026", "Fuel station"));

        var proposed = await Read(await browser.GetAsync(Together));

        Assert.Contains("<strong>A trip?</strong> 4 card payments abroad on following days.", proposed);
        Assert.Contains("1 question.", proposed);
        Assert.Contains($"{NewPage}?payments={string.Join(',', Ids().Order())}", proposed);
        Assert.Empty(Store.Events());

        await Save(browser, NewPage, "Trip", holiday, Ids());
        await Import(browser, Abroad("06-10-2026", "Ferry"));

        var more = await Read(await browser.GetAsync(Together));
        Assert.Contains("<strong>Trip</strong> 1 more payment near it looks like a part of it.", more);
        var key = Regex.Match(more, "name=\"key\" value=\"([^\"]+)\"").Groups[1].Value;

        var said = await Follow(browser,
            await TemporaryHost.Submit(browser, Together, $"{Together}?handler=NotEvent", ("key", key)));

        Assert.Contains("Trip is not proposed again.", said);
        Assert.DoesNotContain("1 more payment", await Read(await browser.GetAsync(Together)));
    }

    [Fact]
    public async Task The_line_of_an_event_changes_through_the_list_of_other_lines()
    {
        var browser = await SignedIn();
        var holiday = Line("Holiday");
        var presents = Line("Presents");
        var id = await Weekend(browser, holiday);

        await Change(browser, id, Ids(), ("line", $"{holiday}"), ("other", $"{presents}"));

        Assert.Equal(presents, Assert.Single(Store.Events()).LineId);
    }

    [Fact]
    public async Task A_payment_that_is_left_out_is_not_proposed_again_and_undo_takes_that_back()
    {
        var browser = await SignedIn();
        var holiday = Line("Holiday");
        var id = await Weekend(browser, holiday);
        var left = Ids().Max();
        var settlements = _host.Services.GetRequiredService<SettlementStore>();

        var saved = await Change(browser, id, [.. Ids().Where(one => one != left)], ("line", $"{holiday}"));

        Assert.Equal([Events.MoreKey(id, left)], settlements.Declined());
        Assert.Single(Assert.Single(Store.Events()).Members);

        var undone = await Undo(browser, saved);

        Assert.Contains("Undone.", undone);
        Assert.Empty(settlements.Declined());
        Assert.Equal(2, Assert.Single(Store.Events()).Members.Count);
    }

    [Fact]
    public async Task A_new_name_is_saved_and_an_empty_one_is_refused()
    {
        var browser = await SignedIn();
        var id = await Weekend(browser, Line("Holiday"));
        var page = $"{NewPage}/{id}";

        Task<HttpResponseMessage> Rename(string name) =>
            TemporaryHost.Submit(browser, page, $"{page}?handler=Name", ("name", name));

        Assert.Contains("Saved. It is now called Sea.", await Follow(browser, await Rename("Sea")));
        Assert.Contains("Give the event a name. Nothing is saved.", await Follow(browser, await Rename(" ")));
        Assert.Equal("Sea", Assert.Single(Store.Events()).Name);
    }

    [Fact]
    public async Task An_undo_that_is_no_longer_possible_says_so()
    {
        var browser = await SignedIn();
        var id = await Weekend(browser, Line("Holiday"));
        var apart = await Follow(browser,
            await TemporaryHost.Submit(browser, $"{NewPage}/{id}", $"{NewPage}/{id}?handler=Apart"));
        Store.SaveEvent(null, "Other", Budget.Lines()[0].Id, false, Ids(), User);

        var refused = await Undo(browser, apart);

        Assert.Contains("This can no longer be undone here. Nothing is changed.", refused);
        Assert.Equal("Other", Assert.Single(Store.Events()).Name);
    }

    [Fact]
    public async Task A_save_from_a_page_that_is_old_is_refused()
    {
        var browser = await SignedIn();
        var holiday = Line("Holiday");
        var id = await Weekend(browser, holiday);
        var first = Ids().Min();

        var refused = await Follow(browser, await TemporaryHost.Submit(browser, $"{NewPage}/{id}", $"{NewPage}/{id}",
            ("members", $"{first}"), ("line", $"{holiday}"), ("payment", $"{first}")));

        Assert.Contains("The event changed after you opened this page, so nothing is saved.", refused);
        Assert.Equal(2, Assert.Single(Store.Events()).Members.Count);
        Assert.Empty(_host.Services.GetRequiredService<SettlementStore>().Declined());
    }

    [Fact]
    public async Task The_link_to_add_payments_opens_the_list_of_the_other_payments()
    {
        var browser = await SignedIn();
        var id = await Weekend(browser, Line("Holiday"));

        Assert.Contains($"href=\"{NewPage}/{id}?add=true#add\"", await Read(await browser.GetAsync($"{NewPage}/{id}")));
    }

    [Fact]
    public async Task A_proposal_that_was_refused_can_be_proposed_again()
    {
        var browser = await SignedIn();
        await Import(browser, Abroad("03-10-2026", "Beach cafe"), Abroad("03-10-2026", "Sea market"),
            Abroad("04-10-2026", "Theme park"), Abroad("05-10-2026", "Fuel station"));
        var key = Regex.Match(await Read(await browser.GetAsync(Together)), "name=\"key\" value=\"([^\"]+)\"").Groups[1].Value;
        var said = await Follow(browser,
            await TemporaryHost.Submit(browser, Together, $"{Together}?handler=NotEvent", ("key", key)));
        Assert.DoesNotContain("A trip?</strong>", said);

        var again = await Follow(browser, await TemporaryHost.Submit(browser, Together, $"{Together}?handler=EventAgain",
            ("keys", Regex.Match(said, "name=\"keys\" value=\"([^\"]+)\"").Groups[1].Value)));

        Assert.Contains("It is proposed again.", again);
        Assert.Contains("A trip?</strong>", again);
    }

    private async Task<long> Weekend(HttpClient browser, long line)
    {
        await Import(browser,
            Row("03-10-2026", "Afschrijvingen", "103,80", "Beach cafe"),
            Row("04-10-2026", "Afschrijvingen", "212,77", "Theme park"));
        await Save(browser, NewPage, "Weekend", line, Ids());
        return Assert.Single(Store.Events()).Id;
    }

    private static async Task<string> Change(
        HttpClient browser, long id, IReadOnlyList<long> ticked, params (string, string)[] fields)
    {
        var page = $"{NewPage}/{id}";
        var html = await Read(await browser.GetAsync(page));
        var members = Regex.Match(html, "name=\"members\" value=\"([^\"]*)\"").Groups[1].Value;
        var offered = Regex.Match(html, "name=\"offered\" value=\"([^\"]*)\"").Groups[1].Value;
        return await Follow(browser, await TemporaryHost.Submit(browser, page, page,
            [("members", members), ("offered", offered), .. fields, .. ticked.Select(one => ("payment", $"{one}"))]));
    }

    private static async Task<string> Undo(HttpClient browser, string page) =>
        await Follow(browser, await TemporaryHost.Submit(browser, Together, $"{NewPage}?handler=Undo",
            ("key", Regex.Match(page, "name=\"key\" value=\"([^\"]+)\"").Groups[1].Value)));

    private static string Abroad(string date, string name) =>
        $"{Joint};{date};EUR;Afschrijvingen;25,00;;{name};Betaalautomaat;Oostende BEL;;;A{name.Replace(" ", "")}";

    private string Row(string date, string direction, string amount, string name) =>
        $"{Joint};{date};EUR;{direction};{amount};NL00TEST{++_references:0000000000};{name};Online bankieren;{name};;;R{_references}";

    private List<long> Ids() => Store.Payments().Select(payment => payment.Id).ToList();

    private long Line(string name) => Budget.AddLine(
        new NewLine("joint", "Saving", name, null, LineKind.Saving, new AmountVersion(100m, Rhythm.Monthly, null), false), User);

    private static async Task<string> Save(HttpClient browser, string page, string name, long? line, IReadOnlyList<long> ids) =>
        await Follow(browser, await TemporaryHost.Submit(browser, $"{page}?payments={string.Join(',', ids)}", page,
            [("name", name), ("other", $"{line}"), .. ids.Select(id => ("payment", $"{id}"))]));

    private async Task Import(HttpClient browser, params string[] rows)
    {
        if (Store.Accounts().All(account => account.Number != Joint))
            Store.AddAccount(Joint, "Household", AccountKind.Joint, "joint");

        await Read(await TemporaryHost.Upload(browser, "/transacties/inlezen", string.Join('\n', [Header, .. rows])));
    }

    private static async Task<string> Follow(HttpClient browser, HttpResponseMessage response) =>
        await Read(response.StatusCode == HttpStatusCode.Redirect
            ? await browser.GetAsync(response.Headers.Location)
            : response);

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
}
