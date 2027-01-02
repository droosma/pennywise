using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Tests;

public sealed class AddLinePageTests : IDisposable
{
    private const string Listed = "22222222-2222-2222-2222-222222222222";
    private const string User = $"aad:{FakeMicrosoft.Tenant}:{Listed}";

    private readonly TemporaryHost _host = new();

    public AddLinePageTests() => _host.Settings["Auth:AllowedUsers:0"] = User;

    public void Dispose() => _host.Dispose();

    [Fact]
    public async Task The_form_asks_in_the_order_of_thinking_and_explains_each_field_and_kind()
    {
        var browser = await SignedIn();
        Store.AddIncome(new Income("Kim", 3000, null), User);

        var page = await Page(browser, "/budget/regel");

        var order = new[]
        {
            "What is it?", "For whom, or which part?", "Amount", "Every", "Counts from", "When the money is there",
            "Keep saving: each month its amount is added, and what is paid is taken off",
            "Stop saving: nothing per month until something is bought", "It is a bill: it comes anyway, with a fixed amount",
            "<summary>More</summary>", "Saving: goes to another account", "Refund: money that comes back", "There now", "In which group?", "Who pays?", "Note (can be empty)",
        }.Select(text => page.IndexOf(text, StringComparison.Ordinal)).ToList();
        Assert.DoesNotContain(-1, order);
        Assert.Equal(order.Order(), order);
        Assert.Contains("For example Kim, or Interest. Leave it empty when there is only one.", page);
        Assert.Contains(">Joint</option>", page);
        Assert.Contains(">Kim, from their own account</option>", page);
        Assert.DoesNotContain("Or a new name", page);
        Assert.Contains("data-preview hidden></p>", page);
    }

    [Fact]
    public async Task The_lists_offer_the_names_of_the_group_and_the_persons_and_parts_of_the_name()
    {
        var browser = await SignedIn();
        Store.AddIncome(new Income("Kim", 3000, null), User);
        Add("People", "Medicines", "Glasses");
        Add("Home", "Water", "Meter");
        var id = Add("People", "Food", null);

        var page = await Page(browser, "/budget/regel?groep=People&van=joint");
        var refused = await Html(await Post(browser, ("Seen", $"{Seen(id)}"), ("Name", "Medicines"), ("Group", "People")));

        Assert.Equal(["Food", "Medicines"], Options(page, "names").Order());
        Assert.Equal(["Kim"], Options(page, "parts"));
        Assert.Equal(["Kim", "Glasses"], Options(refused, "parts"));
    }

    [Fact]
    public async Task A_new_part_of_a_name_is_shown_below_that_name_beside_the_other_parts()
    {
        var browser = await SignedIn();
        Add("People", "Medicines", "Sam");

        await Post(browser, Fields("medicines", "Kim", "people"));

        var rows = Rows(await Page(browser, "/budget?datum=2027-03-01"));
        Assert.Equal(["Medicines", "Sam", "Kim", "Total"], rows);
    }

    [Fact]
    public async Task The_first_part_of_a_name_makes_the_old_line_Other_and_counts_each_once()
    {
        var browser = await SignedIn();
        Add("People", "Medicines", null);

        await Post(browser, Fields("Medicines", "Kim", "People"));

        var page = await Page(browser, "/budget?datum=2027-03-01");
        Assert.Equal(["Medicines", "Other", "Kim", "Total"], Rows(page));
        Assert.Contains("Total</span><span></span><span class=\"n\">€ 30<small>,00</small>", page);
        Assert.Null(Store.Lines()[0].Part);
    }

    [Fact]
    public async Task Add_to_a_group_fills_in_the_group_and_comes_back_to_it()
    {
        var browser = await SignedIn();
        Add("People", "Food", null);

        var budget = await Page(browser, "/budget");
        var form = await Page(browser, "/budget/regel?groep=People&van=joint");
        var response = await Post(browser, [.. Fields("Medicines", "Kim", "People"), ("Back", "budget")]);
        var back = await Page(browser, response.Headers.Location!.ToString());

        Assert.Contains("<a href=\"/budget/regel?groep=People&van=joint\">Add to People</a>", budget);
        Assert.Contains("name=\"Group\" list=\"groups\" autocomplete=\"off\" value=\"People\"", form);
        Assert.Contains("href=\"/budget?van=joint&open=People#group-People\">Back to the budget", form);
        Assert.StartsWith("/budget?van=joint&open=People&melding=", response.Headers.Location!.ToString());
        Assert.EndsWith("#group-People", response.Headers.Location!.ToString());
        Assert.Contains("<details data-group=\"People\" open=\"open\">", back);
        Assert.Contains("<summary class=\"r\" id=\"group-People\">", back);
        Assert.Contains("Added: Medicines, Kim", back);
    }

    [Fact]
    public async Task A_line_that_counts_already_comes_back_to_the_line_itself()
    {
        var browser = await SignedIn();
        Add("People", "Food", null);

        var response = await Post(browser, [.. Fields("Medicines", "Kim", "People"), ("From", "2020-01-01"), ("Back", "budget")]);
        var address = response.Headers.Location!.ToString();
        var back = await Page(browser, address);

        var id = Store.Lines().Single(line => line.Name == "Medicines").Id;
        Assert.EndsWith($"#regel-{id}", address);
        Assert.Contains($"<details class=\"edit\" id=\"regel-{id}\"", back);
        Assert.Contains("<details data-group=\"People\" open=\"open\">", back);
    }

    [Theory]
    [InlineData("Kim", "Kim")]
    [InlineData("Nobody", "joint")]
    public async Task Add_to_a_group_fills_in_the_budget_that_it_comes_from(string van, string owner)
    {
        var browser = await SignedIn();
        Store.AddIncome(new Income("Kim", 3000, null), User);

        var form = await Page(browser, $"/budget/regel?groep=People&van={van}");

        var label = owner == "joint" ? "Joint" : $"{owner}, from their own account";
        Assert.Contains($"<option value=\"{owner}\" selected=\"selected\">{label}</option>", form);
        Assert.Contains($"href=\"/budget?van={owner}&open=People#group-People\">Back to the budget", form);
    }

    [Theory]
    [InlineData("", "Kim", "Name", "Enter a name.")]
    [InlineData("medicines", "kim", "Part", "Medicines, Kim is already in People. Fill in somebody or something else.")]
    [InlineData("Food", "", "Part", "Food is already in People. Fill in for whom, or which part, this one is.")]
    public async Task A_refused_line_has_a_message_at_the_field_and_keeps_what_was_typed(
        string name, string part, string field, string message)
    {
        var browser = await SignedIn();
        Add("People", "Medicines", "Kim");
        Add("People", "Food", null);

        var page = await Html(await Post(browser,
            [.. Fields(name, part, "People"), ("Kind", "Refund"), ("Note", "Typed note")]));

        Assert.Matches($"name=\"{field}\"[^>]*aria-invalid=\"true\" autofocus=\"autofocus\">\\s*</label>[\\s\\S]*?<p class=\"error\">{Regex.Escape(message)}</p>", TemporaryHost.WithoutLinks(page));
        Assert.Equal(message.Contains(" is already in "), Regex.IsMatch(page, "<p class=\"error\"><a href=\"/budget/regel/\\d+\">"));
        Assert.Equal(name, Typed(page, "Name"));
        Assert.Equal(part, Typed(page, "Part"));
        Assert.Contains("name=\"Amount\" value=\"10\"", page);
        Assert.Contains("value=\"2027-03-01\"", page);
        Assert.Contains("value=\"Refund\" checked=\"checked\"", page);
        Assert.Contains("<details open=\"open\">", page);
        Assert.Contains(">Typed note</textarea>", page);
        Assert.Equal(2, Store.Lines().Count);
    }

    [Theory]
    [InlineData("250", "1", "years", "Bill", "Kim", "People > Medicines > Kim, €\u00a0250,00 per year")]
    [InlineData("10,50", "1", "months", "Bill", "", "People > Medicines, €\u00a0126,00 per year")]
    [InlineData("28", "4", "weeks", "Bill", "", "People > Medicines, €\u00a0365,25 per year")]
    [InlineData("1.200", "2", "years", "Refund", "", "People > Medicines, -€\u00a0600,00 per year")]
    [InlineData("abc", "1", "years", "Bill", "Kim", null)]
    public async Task The_script_shows_where_the_line_goes_and_what_it_costs_per_year(
        string amount, string every, string unit, string kind, string part, string? preview)
    {
        var shown = await Script(new()
        {
            ["Name"] = "Medicines", ["Part"] = part, ["Group"] = "People", ["Amount"] = amount, ["Every"] = every,
            ["Unit"] = unit, ["Kind"] = kind,
        });

        Assert.Equal(preview ?? "", shown.Preview);
    }

    [Fact]
    public async Task The_script_offers_the_names_of_the_typed_group_and_the_persons_and_parts_of_the_typed_name()
    {
        var browser = await SignedIn();
        Store.AddIncome(new Income("Kim", 3000, null), User);
        Add("People", "Medicines", "Glasses");
        Add("People", "Food", null);
        Add("Home", "Water", "Meter");
        var page = await browser.GetStringAsync("/budget/regel");

        var shown = await Script(new()
        {
            ["Name"] = "medicines", ["Part"] = "", ["Group"] = "people", ["Amount"] = "", ["Every"] = "1",
            ["Unit"] = "months", ["Kind"] = "Bill",
        }, Data(page, "lines"), Data(page, "persons"));

        Assert.Equal(["Food", "Medicines"], shown.Names.Order());
        Assert.Equal(["Kim", "Glasses"], shown.Parts);
    }

    private sealed record Shown(string Preview, string[] Names, string[] Parts);

    private static async Task<Shown> Script(Dictionary<string, string> typed, string lines = "[]", string persons = "[]")
    {
        var start = new ProcessStartInfo("node")
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardInputEncoding = new UTF8Encoding(false),
            ArgumentList = { Path.Combine(AppContext.BaseDirectory, "add-page.js"), Path.Combine(AppContext.BaseDirectory, "edit.js") },
        };
        using var node = Process.Start(start)!;
        node.StandardInput.Write(JsonSerializer.Serialize(new { typed, lines, persons }));
        node.StandardInput.Close();
        var error = node.StandardError.ReadToEndAsync();
        var output = await node.StandardOutput.ReadToEndAsync();
        await node.WaitForExitAsync();

        Assert.True(node.ExitCode == 0, await error);
        return JsonSerializer.Deserialize<Shown>(output, JsonSerializerOptions.Web)!;
    }

    private static string Data(string page, string name) =>
        WebUtility.HtmlDecode(Regex.Match(page, $" data-{name}=\"([^\"]*)\"").Groups[1].Value);

    private static string Typed(string page, string field) =>
        Regex.Match(page, $"name=\"{field}\"[^>]*?>").Value is var input
            ? Regex.Match(input, " value=\"([^\"]*)\"").Groups[1].Value
            : "";

    private static (string Name, string Value)[] Fields(string name, string part, string group) =>
    [
        ("Seen", "0"), ("Name", name), ("Part", part), ("Amount", "10"), ("Every", "1"), ("Unit", "months"),
        ("From", "2027-03-01"), ("Kind", "Bill"), ("Group", group), ("Owner", "joint"),
    ];

    private static Task<HttpResponseMessage> Post(HttpClient browser, params (string Name, string Value)[] fields) =>
        TemporaryHost.Submit(browser, "/budget/regel", "/budget/regel",
            [.. fields.GroupBy(field => field.Name).Select(group => group.Last())]);

    private static async Task<string> Page(HttpClient browser, string path) =>
        WebUtility.HtmlDecode(await browser.GetStringAsync(path));

    private static async Task<string> Html(HttpResponseMessage response) =>
        WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());

    private static IReadOnlyList<string> Options(string page, string list) =>
        Regex.Matches(Regex.Match(page, $"<datalist id=\"{list}\">(.*?)</datalist>", RegexOptions.Singleline).Value,
            "<option value=\"([^\"]*)\"").Select(match => match.Groups[1].Value).ToList();

    private static IReadOnlyList<string> Rows(string page) =>
        Regex.Matches(page[page.IndexOf("<div class=\"ledger when\">", StringComparison.Ordinal)..],
                "<(?:div|summary) class=\"r (?:line|part|leaf|sum)\"><span class=\"name\">([^<]*)</span>")
            .Select(match => match.Groups[1].Value).ToList();

    private BudgetStore Store => _host.Services.GetRequiredService<BudgetStore>();

    private long Add(string group, string name, string? part) => Store.AddLine(
        new NewLine(BudgetView.Joint, group, name, part, LineKind.Bill, new AmountVersion(20, Rhythm.Monthly, null)), User);

    private long Seen(long id) => Store.Changes().Where(change => change.LineId == id).Max(change => change.Id);

    private async Task<HttpClient> SignedIn()
    {
        var browser = _host.CreateBrowser();
        await _host.SignIn(browser, Listed);
        return browser;
    }
}
