using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Tests;

public sealed partial class RowEditTests
{
    [Fact]
    public async Task A_row_starts_with_the_name_and_the_groups_of_its_budget_and_ends_with_a_new_group()
    {
        var browser = await SignedIn();
        var id = In("Car", "Theatre", 150, Rhythm.Yearly);
        In("Going out", "Cinema", 10);
        In("Hobby", "Paint", 10, owner: "Kim");

        var row = await Row(browser, id);

        Assert.Matches("(?s)name=\"Name\"[^>]*value=\"Theatre\".*name=\"Group\".*name=\"Amount\"", row);
        Assert.Equal(["Car", "Going out", ":new"],
            Regex.Matches(Regex.Match(row, "(?s)<select name=\"Group\">.*?</select>").Value, "value=\"([^\"]*)\"")
                .Select(option => option.Groups[1].Value));
        Assert.Contains(">Stop, note, history</a>", row);
        Assert.DoesNotContain("parts move", row);
    }

    [Fact]
    public async Task Another_group_moves_the_line_with_its_payments_and_rules_and_Undo_puts_it_back()
    {
        var browser = await SignedIn();
        var id = In("Car", "Theatre", 150, Rhythm.Yearly);
        In("Going out", "Cinema", 10);
        var transactions = _host.Services.GetRequiredService<TransactionStore>();
        transactions.AddAccount("NL00TEST0123456789", "Household", AccountKind.Bills, BudgetView.Joint);
        transactions.Import([new BankTransaction("NL00TEST0123456789", "T1", new(2026, 12, 1), -150m,
            "NL00TEST0000000001", "Voorbeeld Theatre", "Incasso", "Term", null, null)], "knab.csv", User);
        transactions.Place(transactions.Payments().Single().Id, new Placement.OnLines([(id, -150m)]), new PlacedBy.Person(User));
        var rules = _host.Services.GetRequiredService<RuleStore>();
        rules.Add(new Rule(0, "Voorbeeld Theatre", null, null, null, false, new RuleTarget.Lines([id])), User);
        var (versions, total) = (Line(id).Versions.ToList(), Total());

        var response = await Save(browser, id, ("Group", "Going out"), ("Amount", "150"), ("From", "2000-01-01"));

        Assert.EndsWith($"#regel-{id}", response.Headers.Location!.ToString());
        var page = await Page(browser, response.Headers.Location!.ToString());
        Assert.Equal("Theatre is now in Going out. Undo", Message(page));
        Assert.Contains("<details data-group=\"Going out\" open=\"open\">", page);
        Assert.DoesNotContain("data-group=\"Car\"", page);
        Assert.Equal("Going out", Line(id).Group);
        Assert.Equal(versions, Line(id).Versions);
        Assert.Equal(total, Total());
        Assert.Equal(id, Assert.Single(transactions.Payments().Single().Parts).LineId);
        Assert.Equal(new RuleTarget.Lines([id]), Assert.Single(rules.All()).Target);
        Assert.DoesNotContain(Store.Changes(), change => change.Kind == ChangeKind.AmountChanged);

        var undone = await Undo(browser, page);

        var back = await Page(browser, undone.Headers.Location!.ToString());
        Assert.Equal("Undone: Theatre is now in Car. Undo", Message(back));
        Assert.Equal("Car", Line(id).Group);

        await Undo(browser, back);
        Assert.Equal("Going out", Line(id).Group);
    }

    [Fact]
    public async Task The_name_of_a_new_group_the_name_and_the_amount_are_saved_in_one_change_and_undone_together()
    {
        var browser = await SignedIn();
        var id = In("Car", "Theatre", 150, Rhythm.Yearly);

        var response = await Save(browser, id,
            ("Group", ":new"), ("NewGroup", " Culture "), ("Name", "Shows"), ("Amount", "180"));

        var page = await Page(browser, response.Headers.Location!.ToString());
        Assert.StartsWith("Saved: Shows € 150,00 → € 180,00 per year", Message(page));
        Assert.Contains("Theatre is now called Shows, in Culture.", Message(page));
        Assert.Equal(("Culture", "Shows", 180m), (Line(id).Group, Line(id).Name, Amount(id)));

        var undone = await Undo(browser, page);

        Assert.Equal(("Car", "Theatre", 150m), (Line(id).Group, Line(id).Name, Amount(id)));
        Assert.StartsWith("Undone: Theatre € 180,00 → € 150,00 per year",
            Message(await Page(browser, undone.Headers.Location!.ToString())));
    }

    [Fact]
    public async Task A_new_name_alone_asks_about_no_date_and_changes_no_other_line()
    {
        var browser = await SignedIn();
        var (kim, sam) = Insurance();

        var response = await Save(browser, kim, ("Name", "Care"), ("Also", $"{sam}"));

        Assert.Equal("Health insurance is now called Care. Undo",
            Message(await Page(browser, response.Headers.Location!.ToString())));
        Assert.Equal(("Care", "Care"), (Line(kim).Name, Line(sam).Name));
        Assert.DoesNotContain(Store.Changes(), change => change.Kind == ChangeKind.AmountChanged);
    }

    [Fact]
    public async Task A_part_says_that_all_parts_move_and_takes_them_along()
    {
        var browser = await SignedIn();
        var parts = new[] { "car", "home", "travel" }.Select(part => In("Car", "Insurance", 20, part: part)).ToList();
        In("Home", "Water", 10);

        Assert.Contains("all 3 parts move", await Row(browser, parts[1]));
        var response = await Save(browser, parts[1], ("Group", "Home"));

        Assert.All(parts, id => Assert.Equal("Home", Line(id).Group));
        var page = await Page(browser, response.Headers.Location!.ToString());
        Assert.Equal("Insurance is now in Home. Undo", Message(page));
        await Undo(browser, page);
        Assert.All(parts, id => Assert.Equal("Car", Line(id).Group));
    }

    [Theory]
    [InlineData("Kim", null)]
    [InlineData(BudgetView.Joint, "2027-06-01")]
    public async Task A_personal_line_and_a_line_that_starts_later_move_too(string owner, string? start)
    {
        var browser = await SignedIn();
        var id = In("Car", "Theatre", 150, owner: owner,
            from: start is null ? null : DateOnly.ParseExact(start, "yyyy-MM-dd"));
        In("Going out", "Cinema", 10, owner: owner);
        var shown = $"/budget?van={owner}&datum=2027-07-01";
        var page = await Page(browser, shown);
        var fields = With(FieldsOf(Block(page, id)), ("Group", "Going out"));

        var response = await TemporaryHost.Submit(browser, shown, $"{shown}#regel-{id}", [.. fields]);

        Assert.Equal("Theatre is now in Going out. Undo",
            Message(await Page(browser, response.Headers.Location!.ToString())));
        Assert.Equal("Going out", Line(id).Group);
    }

    [Fact]
    public async Task A_reserve_keeps_what_is_set_aside()
    {
        var browser = await SignedIn();
        var id = In("Home", "Repairs", 600, Rhythm.Yearly, kind: LineKind.Reserve);
        var balances = _host.Services.GetRequiredService<BalanceStore>();
        balances.Save(new PotSettings(null, new Dictionary<long, ReserveStart> { [id] = new(new(2026, 12, 1), 600m) },
            new Dictionary<long, int?>()), balances.Revision);

        var response = await Save(browser, id, ("Group", ":new"), ("NewGroup", "Upkeep"));

        Assert.Equal("Repairs is now in Upkeep. Undo",
            Message(await Page(browser, response.Headers.Location!.ToString())));
        Assert.Equal(new ReserveStart(new(2026, 12, 1), 600m), balances.ReserveStarts()[id]);
    }

    [Fact]
    public async Task A_calculated_line_has_the_name_and_group_in_its_row_and_keeps_its_calculation()
    {
        var browser = await SignedIn();
        var id = In("Home", "Water", 150);
        In("Going out", "Cinema", 10);
        Store.UseCalculation(id, new Calculation(
                [new CalcRow("Water", "Used", null, CalcKind.Usage, 1.50m, 100m, "m³", null, null)],
                new Dictionary<string, decimal>()),
            Rhythm.Monthly, January, User);
        var row = await Row(browser, id);
        var action = Regex.Match(row, "action=\"([^\"]*)\"").Groups[1].Value;
        Assert.Contains("name=\"Name\"", row);
        Assert.Contains("Stop, note, history", Block(await Page(browser, "/budget"), id, "</details>"));

        var response = await TemporaryHost.Submit(browser, "/budget", action,
            [.. With(FieldsOf(row), ("Group", "Going out"))]);

        var page = await Page(browser, response.Headers.Location!.ToString());
        Assert.Equal("Water is now in Going out. Undo", Message(page));
        Assert.Equal("Going out", Line(id).Group);
        Assert.NotNull(Store.CalculationOf(id, January));
        await Undo(browser, page);
        Assert.Equal("Home", Line(id).Group);
    }

    [Theory]
    [InlineData("Name", "Cinema", "Cinema is already in Car. Choose another name or group.")]
    [InlineData("Group", "Going out", "theatre is already in Going out. Choose another name or group.")]
    [InlineData("Name", "", "Enter a name.")]
    [InlineData("Group", ":new", "Enter a name for the group.")]
    public async Task A_name_or_group_that_cannot_be_is_refused_in_the_row(string field, string value, string message)
    {
        var browser = await SignedIn();
        var id = In("Car", "Theatre", 150);
        In("Car", "Cinema", 10);
        In("Going out", "theatre", 10);
        var changes = Store.Changes().Count;

        var row = Block(await Html(await Save(browser, id, (field, value))), id);

        Assert.Contains("open=\"open\"", row);
        Assert.Contains($"<span class=\"error\">{message}</span>", TemporaryHost.WithoutLinks(row));
        Assert.Equal(changes, Store.Changes().Count);
    }

    [Fact]
    public async Task A_refused_name_keeps_the_other_lines_in_the_row()
    {
        var browser = await SignedIn();
        var (kim, sam) = Insurance();
        Add("Care", null, 10);

        var row = Block(await Html(await Save(browser, kim, ("Name", "Care"))), kim);

        Assert.Contains("Care is already in People.", TemporaryHost.WithoutLinks(row));
        Assert.Contains($"name=\"Offered\" value=\"{sam}\"", row);
        Assert.Contains($"name=\"Also\" value=\"{sam}\" checked=\"checked\"> Same for Sam", row);
    }

    [Fact]
    public async Task A_move_with_another_set_aside_amount_saves_both_and_Undo_puts_both_back()
    {
        var browser = await SignedIn();
        var id = Reserve();

        var response = await Save(browser, id, ("Group", "Going out"), ("SetAside", "250"));

        var page = await Page(browser, response.Headers.Location!.ToString());
        Assert.StartsWith("Repairs is now in Going out.", Message(page));
        Assert.Contains("250,00", Message(page));
        Assert.Equal(("Going out", 250m), (Line(id).Group, Balances.ReserveStarts()[id].Amount));

        var undone = await Undo(browser, page);

        Assert.Equal(("Home", 600m), (Line(id).Group, Balances.ReserveStarts()[id].Amount));
        var back = Message(await Page(browser, undone.Headers.Location!.ToString()));
        Assert.StartsWith("Undone: Repairs is now in Home.", back);
        Assert.Contains("The next Undo does not bring back the month or the set aside amount.", back);
    }

    [Fact]
    public async Task A_move_with_a_set_aside_amount_that_was_changed_meanwhile_saves_nothing()
    {
        var browser = await SignedIn();
        var id = Reserve();
        var fields = await Fields(browser, id);
        SetAside(id, 500);

        var page = await Html(await Post(browser, id, With(fields, ("Group", "Going out"), ("SetAside", "250"))));

        Assert.Contains("A month or a set aside amount was changed while you were busy. Nothing is saved.", page);
        Assert.Equal(("Home", 500m), (Line(id).Group, Balances.ReserveStarts()[id].Amount));
    }

    [Theory]
    [InlineData(null, "Water is now in Going out. Undo", "Going out")]
    [InlineData("3", "A month or a set aside amount was changed while you were busy. Nothing is saved.", "Home")]
    public async Task A_move_of_a_calculated_line_minds_a_newer_month_only_when_it_changes_the_month(
        string? month, string said, string group)
    {
        var browser = await SignedIn();
        var id = In("Home", "Water", 150, Rhythm.Yearly);
        In("Going out", "Cinema", 10);
        Store.UseCalculation(id, new Calculation(
                [new CalcRow("Water", "Used", null, CalcKind.Usage, 1.50m, 100m, "m³", null, null)],
                new Dictionary<string, decimal>()),
            Rhythm.Yearly, January, User);
        var row = await Row(browser, id);
        var action = Regex.Match(row, "action=\"([^\"]*)\"").Groups[1].Value;
        Balances.Save(new PotSettings(null, new Dictionary<long, ReserveStart>(),
            new Dictionary<long, int?> { [id] = 5 }), Balances.Revision);
        List<(string Name, string Value)> fields = With(FieldsOf(row), ("Group", "Going out"));
        if (month is not null)
            fields = With(fields, ("Month", month));

        var response = await TemporaryHost.Submit(browser, "/budget", action, [.. fields]);

        var page = response.Headers.Location is { } location
            ? Message(await Page(browser, location.ToString()))
            : await Html(response);
        Assert.Contains(said, page);
        Assert.Equal(group, Line(id).Group);
    }

    [Fact]
    public async Task A_drop_moves_the_line_and_saves_nothing_else_that_the_row_shows()
    {
        var browser = await SignedIn();
        var id = In("Car", "Theatre", 150);
        In("Going out", "Cinema", 10);

        var response = await Save(browser, id,
            ("Group", "Going out"), ("Name", "Shows"), ("Amount", "180"), ("Dragged", "true"));

        Assert.Equal("Theatre is now in Going out. Undo",
            Message(await Page(browser, response.Headers.Location!.ToString())));
        Assert.Equal(("Going out", "Theatre", 150m), (Line(id).Group, Line(id).Name, Amount(id)));
    }

    [Fact]
    public async Task A_move_of_a_line_that_somebody_else_changed_overwrites_nothing()
    {
        var browser = await SignedIn();
        var id = In("Car", "Theatre", 150);
        In("Going out", "Cinema", 10);
        var fields = await Fields(browser, id);
        Store.Rename(id, "Car", "Concert", null, User);

        var page = await Html(await Post(browser, id, With(fields, ("Group", "Going out"))));

        Assert.Contains("Sam changed Concert while you were busy. Nothing is saved.", page);
        Assert.Equal(("Car", "Concert"), (Line(id).Group, Line(id).Name));
    }

    [Fact]
    public async Task Undo_of_a_move_is_refused_when_the_old_place_is_taken()
    {
        var browser = await SignedIn();
        var id = In("Car", "Theatre", 150);
        var response = await Save(browser, id, ("Group", ":new"), ("NewGroup", "Culture"));
        var page = await Page(browser, response.Headers.Location!.ToString());
        In("Car", "Theatre", 10);

        var refused = await Html(await Undo(browser, page));

        Assert.Contains("Another line called Theatre is in Car now. Nothing is undone.", refused);
        Assert.Equal("Culture", Line(id).Group);
    }

    private BalanceStore Balances => _host.Services.GetRequiredService<BalanceStore>();

    private long Reserve()
    {
        var id = In("Home", "Repairs", 600, Rhythm.Yearly, kind: LineKind.Reserve);
        In("Going out", "Cinema", 10);
        SetAside(id, 600);
        return id;
    }

    private void SetAside(long id, decimal amount) => Balances.Save(new PotSettings(null,
        new Dictionary<long, ReserveStart> { [id] = new(new(2026, 12, 1), amount) },
        new Dictionary<long, int?>()), Balances.Revision);

    private long In(string group, string name, decimal amount, Rhythm? rhythm = null, string? part = null,
        string owner = BudgetView.Joint, DateOnly? from = null, LineKind kind = LineKind.Bill) => Store.AddLine(
        new NewLine(owner, group, name, part, kind, new AmountVersion(amount, rhythm ?? Rhythm.Monthly, from)), User);

    private BudgetLine Line(long id) => Store.Lines().Single(line => line.Id == id);

    private decimal Total() =>
        BudgetView.Of(Store.Lines(), Store.Incomes(), BudgetView.Joint, January).All.Total.PerYear;
}
