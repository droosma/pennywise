using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Pennywise.Core;
using Pennywise.Data;
using Pennywise.Demo;

namespace Pennywise.Host.Tests;

public sealed partial class BankWordsPageTests
{
    private const string Person = "NL00TEST0000000233";

    private static string Transfer(string reference, string name, string text) =>
        $"{Bills};01-12-2026;EUR;Afschrijvingen;25,00;{Person};{name};Overschrijving;{text};;;{reference}";

    [Fact]
    public async Task An_account_that_is_seen_often_can_be_named_renamed_and_forgotten()
    {
        var browser = await SignedIn();
        await Import(browser,
            Transfer("R1", "Mw A de Jong", "Piano lesson"), Transfer("R2", "Mw A de Jong", ""),
            Transfer("R3", "Mw A de Jong", ""));

        var asked = await Get(browser, "/transacties/rekeningen");
        var named = await NameAccount(browser, Person, "Anne");
        var list = WebUtility.HtmlDecode(await Get(browser, "/transacties"));
        var renamed = await NameAccount(browser, Person, "Anne de Jong");
        var forgotten = await NameAccount(browser, Person, " ");
        var after = WebUtility.HtmlDecode(await Get(browser, "/transacties"));

        Assert.Contains("Who is this?", asked);
        Assert.Contains("Saved: the account is now called Anne.", named);
        Assert.Contains("<strong>To Anne</strong>", list);
        Assert.Matches("<strong>Piano lesson</strong>\\s*<span class=\"fam\" data-d=\"→\"><span class=\"unseen\">to </span><bdi>Anne</bdi>", list);
        Assert.Contains("What the bank says", list);
        Assert.Contains("Saved: the account is now called Anne de Jong.", renamed);
        Assert.Contains("Saved: your name is taken away.", forgotten);
        Assert.Contains("<strong>Mw A de Jong</strong>", after);
        Assert.DoesNotContain("data-d=\"→\"", after);
    }

    [Theory]
    [InlineData("/transacties/tijdlijn")]
    [InlineData("/transacties?toon=te-doen")]
    public async Task The_label_of_a_familiar_account_is_on_the_page(string path)
    {
        var browser = await SignedIn();
        await Import(browser, Transfer("R1", "Mw A de Jong", "Piano lesson"));
        await NameAccount(browser, Person, "Anne");

        var page = WebUtility.HtmlDecode(await Get(browser, path));

        Assert.Contains("<span class=\"unseen\">to </span><bdi>Anne</bdi>", page);
    }

    [Fact]
    public async Task A_question_with_different_descriptions_is_named_after_the_account()
    {
        var browser = await SignedIn();
        await Import(browser,
            Transfer("R1", "Mw A de Jong", "Piano lesson"), Transfer("R2", "Mw A de Jong", "Birthday present"));
        await NameAccount(browser, Person, "Anne");

        var page = WebUtility.HtmlDecode(await Get(browser, "/transacties?toon=te-doen"));

        Assert.Contains("<span class=\"nm\">To Anne<span", page);
    }

    [Fact]
    public async Task The_timeline_hides_the_label_on_a_deposit_of_that_person()
    {
        var browser = await SignedIn();
        _host.Services.GetRequiredService<BudgetStore>().AddIncome(new Income("Kim", 3000, null), "aad:test:sam");
        Store.ChangeAccount(Store.Accounts().Single().Id, "Joint", AccountKind.Joint, "joint");
        Store.KeepPersonAccount(Person, "Kim", "aad:test:sam");
        await Import(browser, $"{Bills};01-12-2026;EUR;Bijschrijvingen;600,00;{Person};Kim Voorbeeld;Overschrijving;Deposit;;;R1");
        var payment = Store.Payments().Single();
        var before = WebUtility.HtmlDecode(await Get(browser, "/transacties/tijdlijn"));

        Store.Place(payment.Id, new Placement.Deposit("Kim", new(2026, 12, 1)), new PlacedBy.Person("aad:test:sam"));
        var after = WebUtility.HtmlDecode(await Get(browser, "/transacties/tijdlijn"));

        Assert.Contains("<bdi>Kim</bdi>", before);
        Assert.DoesNotContain("<bdi>Kim</bdi>", after);
    }

    [Fact]
    public async Task An_account_can_be_named_from_an_opened_payment()
    {
        var browser = await SignedIn();
        await Import(browser, Transfer("R1", "Mw A de Jong", "Piano lesson"));

        var opened = await Get(browser, "/transacties");
        var response = await TemporaryHost.Submit(browser, "/transacties", "/transacties/naam?handler=Account",
            ("id", $"{FirstId()}"), ("name", "Anne"), ("back", "/transacties"));
        var list = WebUtility.HtmlDecode(await Get(browser, response.Headers.Location!.OriginalString));

        Assert.Contains("Name the account", opened);
        Assert.Contains("Saved: the account is now called Anne.", list);
        Assert.Contains("<bdi>Anne</bdi>", list);
    }

    [Fact]
    public async Task Taking_away_the_name_of_an_account_of_the_household_says_what_it_is_still_called()
    {
        var browser = await SignedIn();
        await Import(browser, Transfer("R1", "Hr S Voorbeeld", "Piano lesson"));

        await NameAccount(browser, Person, "Anne");
        var forgotten = await NameAccount(browser, Person, "");

        Assert.Contains("Saved: your name is taken away. The account is still called Sam Voorbeeld.", forgotten);
    }

    [Fact]
    public async Task Saving_no_name_where_there_was_none_says_that_nothing_changed()
    {
        var browser = await SignedIn();
        await Import(browser, Transfer("R1", "Mw A de Jong", "Piano lesson"));

        var page = await NameAccount(browser, Person, " ");

        Assert.Contains("Nothing changed: there was no name here to take away.", page);
    }

    [Fact]
    public async Task An_account_that_is_not_in_a_payment_cannot_get_a_name()
    {
        var browser = await SignedIn();
        await Import(browser, Transfer("R1", "Mw A de Jong", "Piano lesson"));

        var response = await TemporaryHost.Submit(browser, "/transacties/rekeningen",
            "/transacties/rekeningen?handler=Familiar", ("number", "NL00TEST0000000999"), ("name", "Anne"));
        var page = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());

        Assert.Contains("This account cannot get a name. Nothing is saved.", page);
        Assert.Empty(Store.FamiliarNames());
    }

    [Fact]
    public void Every_payment_of_the_demo_household_with_a_description_is_named_after_more_than_a_bank_or_the_household()
    {
        Household.Fill(_host.Folder, new DateOnly(2026, 12, 15), "Development");
        var naming = _host.Services.GetRequiredService<BankNames>().Read();

        var wrong = Store.Payments()
            .Select(payment => payment.Transaction)
            .Where(row => BankWords.Words(row).Length > 0
                && (BankWords.IsBank(row.CounterName)
                    || naming.Household.Contains(row.CounterName, StringComparer.OrdinalIgnoreCase)
                    || naming.Familiar.Of(row.CounterAccount) is not null))
            .Where(row => naming.Of(row).Title.Equals(row.CounterName, StringComparison.OrdinalIgnoreCase))
            .Select(row => $"{row.CounterName}: {row.Description}");

        Assert.Empty(wrong);
        Assert.Contains(Store.Payments(), payment => naming.Of(payment.Transaction).Title == "R. de Vries");
        Assert.Contains(Store.Payments(), payment => naming.Of(payment.Transaction).Title == "Interest");
        Assert.Contains(naming.Familiar.Unknown, unknown => unknown.Holder == "Mw A de Jong");
    }

    [Fact]
    public void No_offered_rule_of_the_demo_household_fits_an_open_question_with_another_rule()
    {
        Household.Fill(_host.Folder, new DateOnly(2026, 12, 15), "Development");
        var questions = Core.Questions.Group(Store.Unplaced()
            .Select(payment => new OpenPayment(payment.Id, payment.AccountId, payment.Transaction)));

        var offered = questions.Where(question => question.Conditions is not null).ToList();

        Assert.NotEmpty(offered);
        Assert.All(offered, question => Assert.All(
            questions
                .Where(other => other.Conditions is null || !Rules.SameConditions(other.Conditions, question.Conditions!))
                .SelectMany(other => other.Payments),
            payment => Assert.Null(Rules.Match(
                payment.Transaction, [], [question.Conditions! with { Id = 1 }]))));
    }

    [Theory]
    [InlineData("S. Voorbeeld", "Incasso", "NL00ZZZ000000000001", "Premie", "Premie woning", "Premie", false)]
    [InlineData("S. Voorbeeld", "Incasso", "NL00ZZZ000000000001", "Premie", "Premie woning", "Premie woning", true)]
    [InlineData("Voorbeeldbank", "Overschrijving", "", "Cadeau", "Cadeau van Oma", "Cadeau", false)]
    [InlineData("Voorbeeldbank", "Overschrijving", "", "Cadeau", "Cadeau van Oma", "Cadeau van Oma", true)]
    public async Task An_answer_for_one_payment_offers_no_rule_that_places_another_question(
        string name, string how, string creditor, string first, string second, string answered, bool offered)
    {
        var browser = await SignedIn();
        string Paid(string reference, string text) =>
            $"{Bills};01-12-2026;EUR;Afschrijvingen;25,00;{Person};{name};{how};{text};;{creditor};{reference}";
        await Import(browser, Paid("R1", first), Paid("R2", second));
        var line = _host.Services.GetRequiredService<BudgetStore>().AddLine(
            new NewLine("joint", "Wonen", "Water", null, LineKind.Bill,
                new AmountVersion(300m, Rhythm.EveryMonths(12), null)),
            "aad:test:sam");
        var id = Store.Payments().Single(payment => payment.Transaction.Description == answered).Id;
        var url = $"/transacties/anders/{id}";

        var asked = await Get(browser, url);
        var seen = Regex.Match(asked, "name=\"seen\" value=\"([^\"]*)\"").Groups[1].Value;
        var refused = await TemporaryHost.Submit(browser, url, url, ("seen", seen), ("Always", "true"));
        var again = await refused.Content.ReadAsStringAsync();
        var response = await TemporaryHost.Submit(browser, url, url,
            ("seen", seen), ("Lines", $"{line}"), ("Always", "true"));

        Assert.All([asked, again], page => Assert.Equal(offered, page.Contains("name=\"Always\" value=\"true\"")));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(id, Assert.Single(Store.Payments(), payment => payment.Parts.Count > 0).Id);
        Assert.Equal(offered ? 1 : 0, _host.Services.GetRequiredService<RuleStore>().All().Count);
    }

    private async Task<string> NameAccount(HttpClient browser, string number, string name)
    {
        var response = await TemporaryHost.Submit(browser, "/transacties/rekeningen",
            "/transacties/rekeningen?handler=Familiar", ("number", number), ("name", name));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return WebUtility.HtmlDecode(await Get(browser, response.Headers.Location!.OriginalString));
    }
}
