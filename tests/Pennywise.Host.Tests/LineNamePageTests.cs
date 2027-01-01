using System.Net;
using ClosedXML.Excel;
using Microsoft.Extensions.DependencyInjection;
using Pennywise.Core;
using Pennywise.Data;
using Pennywise.Excel;

namespace Pennywise.Host.Tests;

public sealed class LineNamePageTests : IDisposable
{
    private const string Listed = "22222222-2222-2222-2222-222222222222";
    private const string User = $"aad:{FakeMicrosoft.Tenant}:{Listed}";

    private static readonly DateOnly June = new(2031, 6, 1);

    private readonly TemporaryHost _host = new();

    public LineNamePageTests() => _host.Settings["Auth:AllowedUsers:0"] = User;

    public void Dispose() => _host.Dispose();

    [Fact]
    public async Task The_same_line_is_added_again_only_from_the_stop_date_of_the_first()
    {
        var browser = await SignedIn();
        var id = In("Home", "Water");
        Store.StopLine(id, June, User);

        var refused = await Html(await Add(browser, "Home", "Water", "2031-05-31"));
        var added = await Add(browser, "Home", "Water", "2031-06-01");

        Assert.Contains($"<a href=\"/budget/regel/{id}\">Water is already in Home</a>", refused);
        Assert.Equal(HttpStatusCode.Redirect, added.StatusCode);
        Assert.Equal(2, Store.Lines().Count);
    }

    [Theory]
    [InlineData(" home ", "Gas", "Home")]
    [InlineData("CAR", "Tyres", "Car")]
    public async Task A_typed_group_gets_the_spelling_of_the_group_that_runs(string typed, string name, string spelled)
    {
        var browser = await SignedIn();
        var stopped = In("car", "Fuel");
        Store.StopLine(stopped, new DateOnly(2020, 1, 1), User);
        In("Car", "Parking");
        In("Home", "Water");

        await Add(browser, typed, name, "2031-01-01");

        Assert.Equal(spelled, Store.Lines().Single(line => line.Name == name).Group);
    }

    [Theory]
    [InlineData("Home", "water")]
    [InlineData("home", "Water")]
    public async Task The_page_of_a_line_refuses_a_name_that_a_line_has(string group, string name)
    {
        var browser = await SignedIn();
        var water = In("Home", "Water");
        var id = In("Car", "Fuel");

        var page = await Html(await Change(browser, id, ("Group", group), ("Name", name)));

        Assert.Contains(
            "<p class=\"error\">Water is already in Home. Choose another name, group or part.</p>",
            TemporaryHost.WithoutLinks(page));
        Assert.Matches("name=\"Name\"[^>]*aria-invalid=\"true\"", page);
        Assert.Contains($"<a href=\"/budget/regel/{water}\">", page);
        Assert.Equal(("Car", "Fuel"), (Line(id).Group, Line(id).Name));
    }

    [Fact]
    public async Task The_page_of_a_line_gives_a_typed_group_the_spelling_that_is_there()
    {
        var browser = await SignedIn();
        In("Home", "Water");
        var id = In("Car", "Fuel");

        await Change(browser, id, ("Group", "HOME"));

        Assert.Equal(("Home", "Fuel"), (Line(id).Group, Line(id).Name));
    }

    [Fact]
    public async Task A_line_that_changes_only_its_group_takes_the_spelling_of_the_name_there()
    {
        var browser = await SignedIn();
        In("Home", "Water", part: "Kim");
        var id = In("Car", "water", part: "Sam");

        await Change(browser, id, ("Group", "Home"));

        Assert.Equal(("Home", "Water", "Sam"), (Line(id).Group, Line(id).Name, Line(id).Part));
    }

    [Fact]
    public async Task A_line_that_gets_a_later_stop_takes_the_spelling_of_the_group_that_runs()
    {
        var browser = await SignedIn();
        var id = In("car", "Fuel");
        Store.StopLine(id, new DateOnly(2020, 1, 1), User);
        In("Car", "Parking");

        await Send(browser, id, "Stop", ("StopFrom", "2031-07-01"));

        Assert.Equal(("Car", new DateOnly(2031, 7, 1)), (Line(id).Group, Line(id).StoppedFrom));
    }

    [Fact]
    public void An_undone_rename_takes_the_spelling_of_the_group_that_runs_by_then()
    {
        var id = In("Car", "Fuel");
        var changes = Store.ChangeAmounts([], [], null, User, Seen(id), [new NewName(id, "Home", "Fuel")]);
        In("car", "Parking");

        Store.Undo(changes, User);

        Assert.Equal(("car", "Fuel"), (Line(id).Group, Line(id).Name));
    }

    [Fact]
    public async Task An_earlier_start_that_meets_the_line_before_is_refused()
    {
        var browser = await SignedIn();
        var old = In("Home", "Water");
        Store.StopLine(old, June, User);
        var id = In("Home", "Water", from: June);

        var page = await Html(await Change(browser, id, ("Amount", "30"), ("From", "2031-05-01")));

        Assert.Contains("Water is already in Home. Choose a later date.", TemporaryHost.WithoutLinks(page));
        Assert.Equal(June, Line(id).Start);
    }

    [Fact]
    public async Task A_later_stop_that_meets_the_line_after_is_refused()
    {
        var browser = await SignedIn();
        var old = In("Home", "Water");
        Store.StopLine(old, June, User);
        In("Home", "Water", from: June);

        var page = await Html(await Send(browser, old, "Stop", ("StopFrom", "2031-07-01")));

        Assert.Contains("Water is already in Home. Choose an earlier date.", TemporaryHost.WithoutLinks(page));
        Assert.Equal(June, Line(old).StoppedFrom);
    }

    [Fact]
    public async Task A_line_does_not_move_to_a_budget_that_has_it()
    {
        var browser = await SignedIn();
        In("Home", "Water", owner: "Kim");
        var id = In("Home", "Water");

        var page = await Html(await Send(browser, id, "Correct", ("Kind", "Bill"), ("Owner", "Kim")));

        Assert.Contains("Water is already in Home. Choose another owner.", TemporaryHost.WithoutLinks(page));
        Assert.Equal(BudgetView.Joint, Line(id).Owner);
    }

    [Fact]
    public async Task A_line_that_moves_to_another_budget_takes_the_spelling_of_the_group_there()
    {
        var browser = await SignedIn();
        In("Home", "Gas", owner: "Kim");
        var id = In("home", "Water");

        await Send(browser, id, "Correct", ("Kind", "Bill"), ("Owner", "Kim"));

        Assert.Equal(("Kim", "Home"), (Line(id).Owner, Line(id).Group));
    }

    [Fact]
    public async Task A_line_that_is_kept_takes_the_spelling_of_the_group_that_runs()
    {
        var browser = await SignedIn();
        var id = In("car", "Fuel");
        Store.StopLine(id, new DateOnly(2020, 1, 1), User);
        In("Car", "Parking");

        await Send(browser, id, "Keep");

        Assert.Equal(("Car", null), (Line(id).Group, Line(id).StoppedFrom));
    }

    [Theory]
    [InlineData("Water", null, "water", null, true)]
    [InlineData("Water", null, "Water", "Other", true)]
    [InlineData("Water", null, "Water", "Meter", false)]
    public async Task The_start_sheet_and_the_form_give_the_same_answer(
        string name, string? part, string again, string? otherPart, bool refused)
    {
        var browser = await SignedIn();
        In("Home", name, part: part);

        var form = await Add(browser, "home", again, "2031-01-01", otherPart ?? "");
        var sheet = Read(["Gezamenlijk", "Home", name, part], ["Gezamenlijk", "home", again, otherPart]);

        Assert.Equal(refused, form.StatusCode == HttpStatusCode.OK);
        Assert.Equal(refused, sheet.Errors.Count == 1);
        Assert.Equal(refused ? ["Home"] : ["Home", "Home"], sheet.Rows.Select(row => row.Group));
        Assert.Equal(refused ? 1 : 2, Store.Lines().Count(line => line.Group == "Home"));
    }

    private static StartResult Read(params string?[][] rows)
    {
        using var workbook = new XLWorkbook(new MemoryStream(StartSheet.Template()));
        var sheet = workbook.Worksheet("Budget");
        for (var row = 0; row < rows.Length; row++)
        {
            string?[] cells = [.. rows[row], "Rekening", null, null, "maand"];
            for (var column = 0; column < cells.Length; column++)
                sheet.Cell(row + 2, column + 1).Value = column == 5 ? 10 : cells[column] ?? "";
        }

        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        stream.Position = 0;
        return StartSheet.Read(stream);
    }

    private BudgetStore Store => _host.Services.GetRequiredService<BudgetStore>();

    private BudgetLine Line(long id) => Store.Lines().Single(line => line.Id == id);

    private long In(string group, string name, string owner = BudgetView.Joint, DateOnly? from = null, string? part = null) =>
        Store.AddLine(new NewLine(owner, group, name, part, LineKind.Bill, new AmountVersion(20, Rhythm.Monthly, from)), User);

    private long Seen(long id) => Store.Changes().Where(change => change.LineId == id).Max(change => change.Id);

    private static Task<HttpResponseMessage> Add(
        HttpClient browser, string group, string name, string from, string part = "") =>
        TemporaryHost.Submit(browser, "/budget/regel", "/budget/regel",
            ("Seen", "0"), ("Name", name), ("Part", part), ("Amount", "10"), ("Every", "1"), ("Unit", "months"),
            ("From", from), ("Kind", "Bill"), ("Group", group), ("Owner", BudgetView.Joint));

    private Task<HttpResponseMessage> Change(HttpClient browser, long id, params (string Name, string Value)[] changed)
    {
        var line = Line(id);
        (string Name, string Value)[] fields =
        [
            ("Seen", $"{Seen(id)}"), ("Amount", "20"), ("Every", "1"), ("Unit", "months"), ("From", "2031-06-01"),
            ("Group", line.Group), ("Name", line.Name), ("Part", line.Part ?? ""),
        ];
        return TemporaryHost.Submit(browser, $"/budget/regel/{id}", $"/budget/regel/{id}",
            [.. fields.Where(field => changed.All(other => other.Name != field.Name)), .. changed]);
    }

    private Task<HttpResponseMessage> Send(
        HttpClient browser, long id, string handler, params (string Name, string Value)[] fields) =>
        TemporaryHost.Submit(browser, $"/budget/regel/{id}", $"/budget/regel/{id}?handler={handler}",
            [("Seen", $"{Seen(id)}"), .. fields]);

    private static async Task<string> Html(HttpResponseMessage response) =>
        WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());

    private async Task<HttpClient> SignedIn()
    {
        var browser = _host.CreateBrowser();
        await _host.SignIn(browser, Listed);
        _host.Services.GetRequiredService<Users>().Rename(User, "Sam");
        return browser;
    }
}
