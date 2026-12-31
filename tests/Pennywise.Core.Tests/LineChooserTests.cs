namespace Pennywise.Core.Tests;

public sealed class LineChooserTests
{
    private static readonly DateOnly Date = new(2026, 12, 1);

    private static readonly IReadOnlyList<BudgetLine> Lines =
    [
        Line(1, "joint", "Home", "Mortgage", "Interest"),
        Line(2, "joint", "Home", "Mortgage", "Repayment"),
        Line(3, "joint", "Home", "Insurance"),
        Line(4, "Sam", "Motorcycle", "Insurance"),
        Line(5, "Kim", "Phone", "Subscription"),
        Line(6, "joint", "Home", "Gas") with { StoppedFrom = new DateOnly(2026, 6, 1) },
    ];

    [Fact]
    public void Joint_comes_first_then_each_person_with_the_lines_by_group()
    {
        var tabs = LineChooser.Tabs(Lines, Date);

        Assert.Equal(["joint", "Kim", "Sam"], tabs.Select(tab => tab.Owner));
        var home = Assert.Single(tabs[0].Groups);
        Assert.Equal(["Mortgage, all 2 parts", "Insurance"], home.Lines.Select(line => line.Name));
        Assert.Equal([1L, 2L], home.Lines[0].Ids);
        Assert.Equal(["Interest", "Repayment"], home.Lines[0].Parts.Select(part => part.Name));
        Assert.Equal(2, tabs[0].Count);
    }

    [Fact]
    public void The_joint_tab_is_there_without_a_joint_line()
    {
        var tabs = LineChooser.Tabs([Line(4, "Sam", "Motorcycle", "Insurance")], Date);

        Assert.Equal(["joint", "Sam"], tabs.Select(tab => tab.Owner));
        Assert.Equal(0, tabs[0].Count);
        Assert.Equal("Sam", LineChooser.FirstTab([], [], tabs, []));
    }

    [Fact]
    public void In_the_filter_a_whole_line_has_its_stopped_parts_too()
    {
        var stop = new DateOnly(2026, 6, 1);
        IReadOnlyList<BudgetLine> lines =
            [.. Lines, Line(7, "joint", "Home", "Mortgage", "Insurance") with { StoppedFrom = stop }];

        var mortgage = LineChooser.Tabs(lines, DateOnly.MinValue)[0].Groups[0].Lines[0];
        var placing = LineChooser.Tabs(lines, Date)[0].Groups[0].Lines[0];

        Assert.Equal("Mortgage, all 3 parts", mortgage.Name);
        Assert.Equal([1L, 2L, 7L], mortgage.Ids);
        Assert.Null(mortgage.Stopped);
        Assert.Equal([null, null, stop], mortgage.Parts.Select(part => part.Stopped));
        Assert.Equal([1L, 2L], placing.Ids);
    }

    [Fact]
    public void In_the_filter_a_stopped_line_and_a_running_line_with_one_name_are_two_lines()
    {
        var stop = new DateOnly(2026, 6, 1);
        IReadOnlyList<BudgetLine> lines =
        [
            Line(1, "joint", "Home", "Gas") with { StoppedFrom = stop },
            Line(2, "joint", "Home", "Gas"),
        ];

        var shown = LineChooser.Tabs(lines, DateOnly.MinValue)[0].Groups[0].Lines;

        Assert.Equal([1L, 2L], shown.Select(line => Assert.Single(line.Ids)));
        Assert.Equal([stop, null], shown.Select(line => line.Stopped));
    }

    [Theory]
    [InlineData("Sam", null, "Sam")]
    [InlineData(null, 5L, "Kim")]
    [InlineData("Sam", 5L, "Sam")]
    [InlineData(null, 3L, "joint")]
    [InlineData(null, null, "joint")]
    [InlineData("Noor", null, "joint")]
    public void The_tab_of_the_person_of_the_payment_is_open_first(string? payer, long? earlier, string open)
    {
        var tabs = LineChooser.Tabs(Lines, Date);

        Assert.Equal(open, LineChooser.FirstTab(
            payer is null ? [] : [payer], earlier is { } line ? [line] : [], tabs, Lines));
    }

    [Fact]
    public void A_list_of_a_whole_line_shows_the_payments_and_the_sum_of_its_parts()
    {
        var payment = new Payment(1, 1,
            new BankTransaction("NL00TEST0123456789", "T1", Date, -30m, "", "Bank", "Incasso", "Term", null, null),
            [new PlacedPart(-10m, 1, null, null, null, null), new PlacedPart(-15m, 2, null, null, null, null),
                new PlacedPart(-5m, 3, null, null, null, null)]);

        var list = PaymentList.Of([payment], new PaymentFilter(LineIds: [1, 2]));

        Assert.Equal(-25m, list.Total);
    }

    private static BudgetLine Line(long id, string owner, string group, string name, string? part = null) =>
        new(id, owner, group, name, part, LineKind.Bill, [], null);
}
