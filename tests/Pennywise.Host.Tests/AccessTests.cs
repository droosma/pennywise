using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Pennywise.Core;
using Pennywise.Data;
using Pennywise.Host.Pages.Settings;

namespace Pennywise.Host.Tests;

public sealed class AccessTests : IDisposable
{
    private const string Page = "/instellingen/toegang";
    private const string Owner = "22222222-2222-2222-2222-222222222222";
    private const string Stranger = "33333333-3333-3333-3333-333333333333";
    private const string OwnerId = $"aad:{FakeMicrosoft.Tenant}:{Owner}";
    private const string StrangerId = $"aad:{FakeMicrosoft.Tenant}:{Stranger}";

    private readonly TemporaryHost _host = new();

    public AccessTests() => _host.Settings["Auth:AllowedUsers:0"] = OwnerId;

    public void Dispose() => _host.Dispose();

    [Fact]
    public async Task A_refused_account_waits_once_and_gets_in_after_Add_without_a_new_sign_in()
    {
        var owner = await SignedIn(Owner, "Robin Voorbeeld");
        Assert.DoesNotContain("waiting for access", await owner.GetStringAsync("/"));
        var stranger = await Refused("Kim Voorbeeld");
        for (var load = 0; load < 10; load++)
            await stranger.GetStringAsync("/geen-toegang");

        var start = await owner.GetStringAsync("/");
        var waiting = await owner.GetStringAsync(Page);
        var question = await owner.GetStringAsync($"{Page}?toevoegen={StrangerId}");

        Assert.Contains("Somebody is waiting for access", start);
        Assert.Contains($"href=\"{Page}\" title=\"Access\"", start);
        Assert.Single(Regex.Matches(waiting, "name=\"toevoegen\""));
        Assert.Contains("can then see everything, also the personal budgets.", question);
        Assert.Contains("May come in", question);
        Assert.Contains(">Let in</button>", question);
        Assert.Null(Users.Find(StrangerId));

        var added = await Post(owner, "Toevoegen", StrangerId);

        Assert.Equal(Page, added.Headers.Location!.OriginalString);
        Assert.Equal(new User(StrangerId, "Kim Voorbeeld", null), Users.Find(StrangerId));
        Assert.Empty(Requests.Waiting);
        Assert.Equal(HttpStatusCode.OK, (await stranger.GetAsync("/")).StatusCode);
    }

    [Fact]
    public async Task A_post_from_a_refused_account_or_without_the_token_adds_nobody()
    {
        var owner = await SignedIn(Owner);
        var stranger = await Refused();

        var fromStranger = await TemporaryHost.Submit(
            stranger, "/geen-toegang", $"{Page}?handler=Toevoegen", ("id", StrangerId));
        var withoutToken = await owner.PostAsync(
            $"{Page}?handler=Toevoegen", new FormUrlEncodedContent([KeyValuePair.Create("id", StrangerId)]));

        Assert.Equal("/geen-toegang", fromStranger.Headers.Location!.AbsolutePath);
        Assert.Equal($"{Page}?fout=verlopen", withoutToken.Headers.Location!.OriginalString);
        Assert.Contains(
            "The page had expired, so nothing changed.",
            await Text(await owner.GetAsync(withoutToken.Headers.Location)));
        Assert.Null(Users.Find(StrangerId));
    }

    [Fact]
    public async Task A_made_up_id_cannot_be_added()
    {
        var owner = await SignedIn(Owner);
        await Refused();
        const string madeUp = "aad:44444444-4444-4444-4444-444444444444:55555555-5555-5555-5555-555555555555";

        var response = await Post(owner, "Toevoegen", madeUp);

        Assert.Contains("This account is not waiting for access.", await Text(response));
        Assert.Null(Users.Find(madeUp));
        Assert.Single(Users.All());
    }

    [Fact]
    public async Task Decline_only_removes_the_waiting_entry()
    {
        var owner = await SignedIn(Owner);
        var stranger = await Refused();

        await Post(owner, "Weigeren", StrangerId);
        await stranger.GetStringAsync("/geen-toegang");

        Assert.Empty(Requests.Waiting);
        Assert.Single(Users.All());
    }

    [Fact]
    public void The_21st_request_removes_the_oldest()
    {
        var requests = new AccessRequests(TimeProvider.System);

        for (var number = 1; number <= 21; number++)
            requests.Refused(new CurrentUser($"id-{number}", "Kim"));

        Assert.Equal(Enumerable.Range(2, 20).Select(number => $"id-{number}"), requests.Waiting.Select(request => request.Id));
    }

    [Fact]
    public async Task A_name_with_markup_is_shown_as_text()
    {
        var owner = await SignedIn(Owner);
        await Refused("<script>alert(1)</script>");

        var page = await owner.GetStringAsync(Page);

        Assert.Equal(["<script src=\"/menu.js\"", "<script src=\"/drop.js\""],
            Regex.Matches(page, "<script[^>]*?(?=(?: defer)?></script>)|<script").Select(match => match.Value));
        Assert.Contains("&lt;script&gt;", page);
    }

    [Fact]
    public async Task A_long_name_is_cut_at_60_characters_above_the_id()
    {
        var owner = await SignedIn(Owner);
        await Refused(new string('k', 500));

        var page = await owner.GetStringAsync(Page);

        var name = Assert.Single(Requests.Waiting).Name;
        Assert.Equal(60, name.Length);
        Assert.DoesNotContain(new string('k', 60), page);
        Assert.True(page.IndexOf("kkk", StringComparison.Ordinal) < page.IndexOf(StrangerId, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Removing_your_own_account_is_refused_with_a_message()
    {
        var owner = await SignedIn(Owner);

        var response = await Post(owner, "Verwijderen", OwnerId);

        Assert.Contains("You cannot remove your own account.", await Text(response));
        Assert.NotNull(Users.Find(OwnerId));
    }

    [Fact]
    public async Task The_owner_sees_no_Remove_at_the_own_account()
    {
        var owner = await SignedIn(Owner, "Robin Voorbeeld");

        var alone = await owner.GetStringAsync(Page);
        var asked = await owner.GetStringAsync($"{Page}?verwijderen={OwnerId}");

        Assert.DoesNotContain(">Remove</button>", alone);
        Assert.DoesNotContain(">Remove</button>", asked);
    }

    [Fact]
    public async Task Remove_asks_first()
    {
        var owner = await SignedIn(Owner);
        Users.Add(StrangerId, "Kim Voorbeeld", DateTimeOffset.UnixEpoch);

        var list = await owner.GetStringAsync(Page);
        var question = await owner.GetStringAsync($"{Page}?verwijderen={StrangerId}");

        Assert.Single(Regex.Matches(list, ">Remove</button>"));
        Assert.DoesNotContain("handler=Verwijderen", list);
        Assert.Contains("Remove <bdi>Kim Voorbeeld</bdi>?", question);
        Assert.Contains("handler=Verwijderen", question);
        Assert.NotNull(Users.Find(StrangerId));
    }

    [Fact]
    public async Task A_removed_account_is_refused_on_its_next_request()
    {
        var owner = await SignedIn(Owner);
        Users.Add(StrangerId, "Kim Voorbeeld", DateTimeOffset.UnixEpoch);
        var other = await SignedIn(Stranger);
        Assert.Equal(HttpStatusCode.OK, (await other.GetAsync("/")).StatusCode);

        await Post(owner, "Verwijderen", StrangerId);

        Assert.Equal("/geen-toegang", (await other.GetAsync("/")).Headers.Location!.AbsolutePath);
        Assert.Null(Users.Find(StrangerId));
    }

    [Fact]
    public async Task After_choosing_a_person_an_account_and_a_budget_line_of_that_person_have_the_same_owner()
    {
        var owner = await SignedIn(Owner, "Robin Voorbeeld");
        AddLine("Sam");
        AddLine("Kim");
        var start = await owner.GetStringAsync("/");

        var chosen = await TemporaryHost.Submit(
            owner, "/", $"{Page}?handler=Persoon", ("id", OwnerId), ("person", "Sam"), ("van", "start"));
        var added = await TemporaryHost.Submit(
            owner, "/transacties/rekeningen", "/transacties/rekeningen",
            ("Number", "NL00TEST0123456789"), ("Name", "Eigen"), ("Kind", "Personal"), ("Owner", "Sam"));
        await TemporaryHost.Submit(
            owner, "/transacties/rekeningen", "/transacties/rekeningen",
            ("Number", "1000001"), ("Name", "Van Kim"), ("Kind", "Personal"), ("Owner", "Kim"));

        Assert.Contains("Who are you?", start);
        Assert.Equal("/", chosen.Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.Redirect, added.StatusCode);
        Assert.DoesNotContain("Who are you?", await owner.GetStringAsync("/"));
        Assert.Contains("value=\"Sam\" selected", await owner.GetStringAsync(Page));
        var accounts = _host.Services.GetRequiredService<TransactionStore>().Accounts();
        Assert.Equal(["Sam", "Kim"], accounts.Select(account => account.Owner));
        Assert.Equal(["Sam", "Kim"], _host.Services.GetRequiredService<BudgetStore>().Lines().Select(line => line.Owner));
    }

    [Fact]
    public async Task A_person_who_is_taken_is_refused_with_the_reason()
    {
        var owner = await SignedIn(Owner, "Robin Voorbeeld");
        AddLine("Sam");
        AddLine("Kim");
        Users.Add(StrangerId, "Kim Voorbeeld", DateTimeOffset.UnixEpoch);
        await Choose(owner, OwnerId, "Sam");
        var other = await SignedIn(Stranger, "Kim Voorbeeld");
        var start = await other.GetStringAsync("/");

        var response = await Choose(other, StrangerId, "Sam");

        Assert.DoesNotContain("value=\"Sam\"", start);
        Assert.Contains("Robin Voorbeeld already chose Sam, and a person belongs to one account.", await Text(response));
        Assert.Null(Users.Find(StrangerId)!.Person);
    }

    [Theory]
    [InlineData(OwnerId, "Noor", "Choose a person from the budget.")]
    [InlineData(OwnerId, "joint", "Choose a person from the budget.")]
    [InlineData(StrangerId, "Sam", "This account is not on the list any more.")]
    public async Task A_choice_that_cannot_be_made_changes_nothing(string id, string person, string message)
    {
        var owner = await SignedIn(Owner);
        AddLine("Sam");

        var response = await Choose(owner, id, person);

        Assert.Contains(message, await Text(response));
        Assert.Null(Users.Find(OwnerId)!.Person);
    }

    [Fact]
    public async Task An_empty_budget_asks_nothing_on_the_start_page()
    {
        var owner = await SignedIn(Owner);

        Assert.DoesNotContain("Who are you?", await owner.GetStringAsync("/"));
        Assert.DoesNotContain("This is", await owner.GetStringAsync(Page));
    }

    [Fact]
    public async Task The_account_page_says_that_the_budget_needs_a_person_first()
    {
        var owner = await SignedIn(Owner);
        const string Hint = "A personal account needs that person in the budget first.";

        Assert.Contains(Hint, await owner.GetStringAsync("/transacties/rekeningen"));
        AddLine("Sam");
        Assert.DoesNotContain(Hint, await owner.GetStringAsync("/transacties/rekeningen"));
    }

    [Fact]
    public async Task A_new_person_gets_in_with_an_empty_budget_and_a_tab_and_the_amounts_stay_the_same()
    {
        var owner = await SignedIn(Owner);
        AddLine("Sam");
        AddLine(BudgetView.Joint);
        Budget.AddIncome(new Income("Sam", 3000m, null), OwnerId);
        var before = View();
        var deposit = await Sheet(owner, "/budget/inleg");
        Assert.Contains("<bdi>Sam</bdi>", deposit);
        var start = await owner.GetStringAsync("/");
        var stranger = await Refused("Robin Voorbeeld");

        var added = await LetIn(owner, AccessModel.NewPerson, " Robin ");

        Assert.Equal(Page, added.Headers.Location!.OriginalString);
        Assert.Equal(new User(StrangerId, "Robin Voorbeeld", "Robin"), Users.Find(StrangerId));
        Assert.Equal(HttpStatusCode.OK, (await stranger.GetAsync("/")).StatusCode);
        Assert.DoesNotContain("Who are you?", await stranger.GetStringAsync("/"));
        var budget = await owner.GetStringAsync("/budget?van=Robin");
        Assert.Contains("<a href=\"/budget?van=Robin\" aria-current=\"page\">Robin</a>", budget);
        Assert.Contains("This budget has nothing on this date.", budget);
        Assert.Contains("No income yet", await owner.GetStringAsync("/budget"));
        var after = await owner.GetStringAsync("/");
        Assert.Single(Regex.Matches(after, "Robin has no income yet"));
        Assert.Contains("href=\"/budget/inkomen?van=Robin\"", after);
        Assert.DoesNotContain("has no income yet", start);
        Assert.Equal(before, View());
        Assert.Equal(deposit, await Sheet(owner, "/budget/inleg"));
    }

    [Theory]
    [InlineData("sam", "There is already a person Sam. Choose that name in the list.")]
    [InlineData("", "Type a name.")]
    [InlineData("Joint", "Joint is the budget of both.")]
    [InlineData("gezamenlijk", "Joint is the budget of both.")]
    public async Task A_new_name_that_is_not_right_is_refused_in_the_row_and_nobody_gets_in(string name, string message)
    {
        var owner = await SignedIn(Owner);
        AddLine("Sam");
        await Refused();

        var page = await Text(await LetIn(owner, AccessModel.NewPerson, name));

        var row = Card(page);
        Assert.Contains(message, row);
        Assert.Contains($"value=\"{AccessModel.NewPerson}\" selected", row);
        AssertNameIsWrong(row, name);
        Assert.Null(Users.Find(StrangerId));
        Assert.Single(Requests.Waiting);
        Assert.Equal(["Sam"], Users.Persons());
    }

    [Theory]
    [InlineData("sam", "There is already a person Sam. Choose that name in the list.")]
    [InlineData("", "Type a name.")]
    public async Task A_new_name_that_is_not_right_is_refused_in_the_row_of_an_account_that_may_come_in(
        string name, string message)
    {
        var owner = await SignedIn(Owner);
        AddLine("Sam");

        var page = await Text(await TemporaryHost.Submit(owner, Page, $"{Page}?handler=Persoon",
            ("id", OwnerId), ("person", AccessModel.NewPerson), ("newName", name)));

        var row = ListedRow(page, OwnerId);
        Assert.Contains(message, row);
        Assert.Contains($"value=\"{AccessModel.NewPerson}\" selected", row);
        AssertNameIsWrong(row, name);
        Assert.Null(Users.Find(OwnerId)!.Person);
        Assert.Equal(["Sam"], Users.Persons());
    }

    [Fact]
    public async Task A_choice_is_required_for_an_account_that_may_come_in_and_not_for_a_request()
    {
        var owner = await SignedIn(Owner);
        await Refused();

        var list = await owner.GetStringAsync(Page);
        var question = await owner.GetStringAsync($"{Page}?toevoegen={StrangerId}");

        Assert.Contains("<select name=\"person\" required", ListedRow(list, OwnerId));
        Assert.DoesNotContain("required", Card(question));
    }

    [Fact]
    public async Task The_second_answer_to_the_same_request_gets_a_message_and_makes_no_person()
    {
        var owner = await SignedIn(Owner);
        await Refused("Robin Voorbeeld");
        await LetIn(owner, AccessModel.NewPerson, "Robin");

        var second = await Text(await LetIn(owner, AccessModel.NewPerson, "Noor"));

        Assert.Contains("Robin Voorbeeld is already let in. Nothing changed.", second);
        Assert.Equal(["Robin"], Users.Persons());
    }

    [Fact]
    public async Task A_person_of_the_budget_can_be_chosen_while_letting_somebody_in()
    {
        var owner = await SignedIn(Owner);
        AddLine("Kim");
        await Refused();

        await LetIn(owner, "Kim", "");

        Assert.Equal("Kim", Users.Find(StrangerId)!.Person);
    }

    [Fact]
    public async Task A_new_person_can_be_made_for_somebody_who_may_come_in_already()
    {
        var owner = await SignedIn(Owner);
        AddLine("Sam");

        await TemporaryHost.Submit(owner, Page, $"{Page}?handler=Persoon",
            ("id", OwnerId), ("person", AccessModel.NewPerson), ("newName", "Robin"));

        Assert.Equal("Robin", Users.Find(OwnerId)!.Person);
        Assert.Equal(["Robin", "Sam"], Users.Persons());
    }

    [Fact]
    public async Task A_new_person_can_be_made_on_the_own_account_when_there_is_no_person_yet()
    {
        var owner = await SignedIn(Owner);
        Assert.Contains("New person…", WebUtility.HtmlDecode(await owner.GetStringAsync(Page)));

        await TemporaryHost.Submit(owner, Page, $"{Page}?handler=Persoon",
            ("id", OwnerId), ("person", AccessModel.NewPerson), ("newName", "Robin"));

        Assert.Equal("Robin", Users.Find(OwnerId)!.Person);
    }

    [Fact]
    public async Task A_taken_person_is_refused_in_the_row_of_the_request_and_nobody_gets_in()
    {
        var owner = await SignedIn(Owner, "Robin Voorbeeld");
        AddLine("Sam");
        await Choose(owner, OwnerId, "Sam");
        await Refused();

        var page = await Text(await LetIn(owner, "Sam", ""));

        var row = Card(page);
        Assert.Contains("Robin Voorbeeld already chose Sam, and a person belongs to one account.", row);
        Assert.Matches("<select[^>]*aria-invalid=\"true\"", row);
        Assert.DoesNotMatch("<input type=\"text\"[^>]*aria-invalid", row);
        Assert.Null(Users.Find(StrangerId));
        Assert.Single(Requests.Waiting);
    }

    [Fact]
    public async Task A_person_who_only_has_budget_lines_is_not_asked_for_an_income()
    {
        var owner = await SignedIn(Owner);
        AddLine("Noor");

        Assert.DoesNotContain("Noor has no income yet", await owner.GetStringAsync("/"));
    }

    [Fact]
    public async Task Two_new_persons_without_an_income_get_one_message_with_both_names()
    {
        var owner = await SignedIn(Owner);
        await Refused();
        await LetIn(owner, AccessModel.NewPerson, "Robin");
        await TemporaryHost.Submit(owner, Page, $"{Page}?handler=Persoon",
            ("id", OwnerId), ("person", AccessModel.NewPerson), ("newName", "Noor"));

        var start = await owner.GetStringAsync("/");

        Assert.Contains("2 persons have no income yet", start);
        Assert.Contains("<bdi>Noor</bdi>", start);
        Assert.Contains("<bdi>Robin</bdi>", start);
        Assert.Contains("href=\"/budget/inkomen\"", start);
        Assert.DoesNotContain("/budget/inkomen?van=", start);
    }

    [Fact]
    public async Task The_income_of_a_new_person_can_be_typed_from_the_start_page_message()
    {
        var owner = await SignedIn(Owner);
        AddLine("Sam");
        await Refused();
        await LetIn(owner, AccessModel.NewPerson, "Robin");
        const string Incomes = "/budget/inkomen?van=Robin";
        Assert.Contains($"href=\"{Incomes}\"", await owner.GetStringAsync("/"));

        var form = await owner.GetStringAsync(Incomes);
        Assert.Contains("<option value=\"Robin\" selected=\"selected\">Robin</option>", form);
        var saved = await TemporaryHost.Submit(owner, Incomes, "/budget/inkomen",
            ("Seen", Regex.Match(form, "name=\"Seen\" value=\"(\\d+)\"").Groups[1].Value),
            ("Owner", "Robin"), ("Amount", "2000"), ("From", "2027-02-01"));

        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        Assert.Equal(new Income("Robin", 2000m, new DateOnly(2027, 2, 1)), Assert.Single(Budget.Incomes()));
        Assert.DoesNotContain("has no income yet", await owner.GetStringAsync("/"));
    }

    [Theory]
    [InlineData("/budget/geschiedenis", "href=\"/budget/geschiedenis?van=Robin\"")]
    [InlineData("/budget/regel/1", "<option value=\"Robin\">Robin</option>")]
    [InlineData("/budget/bijwerken?van=Robin", "href=\"/budget?van=Robin\"")]
    public async Task A_new_person_without_lines_or_income_can_be_chosen_on_the_pages_of_the_budget(
        string address, string shown)
    {
        var owner = await SignedIn(Owner);
        AddLine("Sam");
        await Refused();
        await LetIn(owner, AccessModel.NewPerson, "Robin");

        Assert.Contains(shown, await owner.GetStringAsync(address));
    }

    private static string Card(string page) =>
        Regex.Match(page, "<section class=\"card\">.*?</section>", RegexOptions.Singleline).Value;

    private static string ListedRow(string page, string id) =>
        Regex.Matches(page, "<form class=\"person-of who\".*?</form>", RegexOptions.Singleline)
            .Select(form => form.Value).Single(form => form.Contains($"value=\"{id}\""));

    private static void AssertNameIsWrong(string row, string name)
    {
        var field = Regex.Match(row, "<input type=\"text\" name=\"newName\"[^>]*>").Value;
        Assert.Contains("aria-invalid=\"true\"", field);
        Assert.Contains("autofocus", field);
        Assert.Contains(name.Length == 0 ? "autocomplete=\"off\"" : $"value=\"{name}\"", field);
        Assert.Equal(name.Length > 0, field.Contains("value="));
        Assert.DoesNotMatch("<select[^>]*(aria-invalid|autofocus)", row);
    }

    private BudgetStore Budget => _host.Services.GetRequiredService<BudgetStore>();

    private static async Task<string> Sheet(HttpClient browser, string address) =>
        Regex.Replace(
            Regex.Match(await browser.GetStringAsync(address), "<div class=\"sheet\">.*</main>", RegexOptions.Singleline).Value,
            "<input name=\"__RequestVerificationToken\"[^>]*>", "");

    private (decimal, string) View()
    {
        var view = BudgetView.Of(Budget.Lines(), Budget.Incomes(), BudgetView.Joint, new DateOnly(2027, 1, 1));
        return (view.JointPerMonth, string.Join(";", view.Members.Where(member => member.Share is not null)
            .Select(member => member.Share!.ToString())));
    }

    private static Task<HttpResponseMessage> LetIn(HttpClient browser, string person, string name) =>
        TemporaryHost.Submit(browser, Page, $"{Page}?handler=Toevoegen",
            ("id", StrangerId), ("person", person), ("newName", name));

    private void AddLine(string person) => _host.Services.GetRequiredService<BudgetStore>().AddLine(
        new NewLine(person, "Vrij", "Hobby", null, LineKind.Bill, new AmountVersion(10m, Rhythm.EveryMonths(1), null)),
        OwnerId);

    private static Task<HttpResponseMessage> Choose(HttpClient browser, string id, string person) =>
        TemporaryHost.Submit(browser, Page, $"{Page}?handler=Persoon", ("id", id), ("person", person));

    private async Task<HttpClient> SignedIn(string objectId, string name = "Sam Voorbeeld")
    {
        var browser = _host.CreateBrowser();
        _host.Microsoft.Claims["name"] = name;
        await _host.SignIn(browser, objectId);
        return browser;
    }

    private async Task<HttpClient> Refused(string name = "Kim Voorbeeld")
    {
        var browser = await SignedIn(Stranger, name);
        await browser.GetStringAsync("/geen-toegang");
        return browser;
    }

    private static Task<HttpResponseMessage> Post(HttpClient browser, string handler, string id) =>
        TemporaryHost.Submit(browser, Page, $"{Page}?handler={handler}", ("id", id));

    private static async Task<string> Text(HttpResponseMessage response) =>
        WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());

    private Users Users => _host.Services.GetRequiredService<Users>();

    private AccessRequests Requests => _host.Services.GetRequiredService<AccessRequests>();
}
