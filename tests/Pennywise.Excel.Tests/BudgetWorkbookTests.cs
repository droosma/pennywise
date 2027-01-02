using ClosedXML.Excel;
using Pennywise.Core;

namespace Pennywise.Excel.Tests;

public sealed class BudgetWorkbookTests
{
    private static readonly DateOnly Day = new(2027, 3, 15);

    private static readonly IReadOnlyList<BudgetLine> Lines =
    [
        Line(1, "joint", "Wonen", "Hypotheek", "Rente", 612.34m, Rhythm.Monthly),
        Line(2, "joint", "Wonen", "Hypotheek", "Aflossing", 401.11m, Rhythm.Monthly),
        Line(3, "joint", "Wonen", "Opstalverzekering", null, 100m, Rhythm.Yearly),
        Line(4, "joint", "Boodschappen", "Markt", null, 37.45m, Rhythm.EveryWeeks(1)),
        Line(5, "joint", "Boodschappen", "Bakker", null, 10m, Rhythm.EveryWeeks(3)),
        Line(6, "joint", "Belasting", "Teruggave", null, 1000m, Rhythm.Yearly, LineKind.Refund),
        Line(7, "joint", "Wonen", "Water", null, 55.55m, Rhythm.EveryMonths(3)),
        Line(8, "Sam", "Vrije tijd", "Sport", null, 29.99m, Rhythm.Monthly),
        Line(9, "joint", "Wonen", "Oud", null, 80m, Rhythm.Monthly) with { StoppedFrom = new DateOnly(2027, 1, 1) },
    ];

    private static readonly IReadOnlyList<Income> Incomes =
    [
        new("Sam", 2345.67m, null),
        new("Robin", 3210.01m, null),
        new("Kim", 1000m, null),
        new("Robin", 4000m, new DateOnly(2027, 6, 1)),
    ];

    [Fact]
    public void The_formulas_give_the_totals_and_shares_of_the_app()
    {
        using var workbook = Written(new BudgetSnapshot(Day, Lines, Incomes, []));
        var sheet = workbook.Worksheet(BudgetWorkbook.BudgetSheet);
        workbook.RecalculateAllFormulas();

        foreach (var (owner, label) in new[] { ("joint", "Gezamenlijk"), ("Sam", "Sam") })
        {
            var view = BudgetView.Of(Lines, Incomes, owner, Day);
            AssertSums(view.All.Total, Row(sheet, 1, $"Totaal {label}"));
            foreach (var group in view.All.Rows)
                AssertSums(group.Total, Row(sheet, 2, $"Totaal {group.Name}"));
        }

        foreach (var member in BudgetView.Of(Lines, Incomes, "joint", Day).Members)
        {
            var row = Shares(sheet, member.Owner);
            Assert.Equal(member.Share!.PerMonth, Cents(row.Cell(4)));
            Assert.Equal((double)member.Share.Fraction, row.Cell(3).Value.GetNumber(), 9);
        }
    }

    [Theory]
    [InlineData(0.01, 1, 1)]
    [InlineData(0.02, 1, 3)]
    [InlineData(100.00, 1, 1)]
    [InlineData(100.01, 2, 2)]
    public void Cents_that_cannot_be_divided_go_to_the_same_person_as_in_the_app(double amount, int first, int second)
    {
        BudgetLine[] lines = [Line(1, "joint", "Wonen", "Huur", null, (decimal)amount, Rhythm.Monthly)];
        Income[] incomes = [new("Robin", first, null), new("Sam", second, null), new("Toon", first, null)];
        using var workbook = Written(new BudgetSnapshot(Day, lines, incomes, []));
        workbook.RecalculateAllFormulas();
        var sheet = workbook.Worksheet(BudgetWorkbook.BudgetSheet);

        foreach (var share in Core.Shares.Divide((decimal)amount, incomes, Day))
            Assert.Equal(share.PerMonth, Cents(Shares(sheet, share.Owner).Cell(4)));
    }

    [Fact]
    public void A_changed_amount_cell_changes_the_totals()
    {
        using var workbook = Written(new BudgetSnapshot(Day, Lines, Incomes, []));
        var sheet = workbook.Worksheet(BudgetWorkbook.BudgetSheet);
        workbook.RecalculateAllFormulas();
        var total = Row(sheet, 1, "Totaal Gezamenlijk");
        var before = Cents(total.Cell(10));
        var share = Cents(Shares(sheet, "Sam").Cell(4));

        Row(sheet, 3, "Water").Cell(6).Value = 155.55;
        workbook.RecalculateAllFormulas();

        Assert.Equal(before + 400m, Cents(total.Cell(10)));
        Assert.True(Cents(Shares(sheet, "Sam").Cell(4)) > share);
    }

    [Theory]
    [InlineData(1, 0, 2027)]
    [InlineData(3, 0, 2028)]
    [InlineData(0, 4, 2027)]
    public void The_formulas_of_a_calculation_give_the_amount_of_the_app(int months, int weeks, int year)
    {
        const string shared = "Kilometres a year";
        var calculation = new Calculation(
            [
                new("Car", "Road tax", null, CalcKind.PerDay, 0.25317m, null, null, null, null),
                new("Car", "Insurance", "=1+1", CalcKind.PerMonth, 41.17m, null, null, null, null),
                new("Other", "Club", null, CalcKind.PerYear, 75m, null, null, null, null),
                new("Car", "Charged at home", null, CalcKind.Usage, -0.06123m, 1500m, "kWh", null, null),
                new("Car", "Fuel", null, CalcKind.Distance, 1.95m, null, "km", 18m, shared),
                new("Car", "Tyres", null, CalcKind.Wear, 320m, null, "km", 40000m, shared),
                new("Car", "Tax", null, CalcKind.Percent, 9m, null, null, null, null),
                new("Car", "Tyres for winter", null, CalcKind.Wear, null, null, "km", null, shared),
            ],
            new Dictionary<string, decimal> { [shared] = 5000m });
        var rhythm = months > 0 ? Rhythm.EveryMonths(months) : Rhythm.EveryWeeks(weeks);
        var amount = calculation.For(rhythm, year);
        BudgetLine[] lines =
        [
            Line(1, "joint", "Car", "Car", null, amount, rhythm) with
            {
                Versions = [new(amount, rhythm, new DateOnly(year, 1, 1))],
            },
            Line(2, "joint", "Car", "Second car", null, 10m, Rhythm.Monthly),
        ];
        using var workbook = Written(new BudgetSnapshot(new DateOnly(2028, 3, 1), lines, [], [],
            Calculations: new Dictionary<long, Calculation> { [1] = calculation }));
        workbook.RecalculateAllFormulas();

        var row = Row(workbook.Worksheet(BudgetWorkbook.BudgetSheet), 3, "Car");
        Assert.Equal("'Berekening 1'!B", row.Cell(6).FormulaA1[..16]);
        Assert.Equal(amount, Cents(row.Cell(6)));
        var sheet = workbook.Worksheet("Berekening 1");
        Assert.Equal(calculation.PerYear(year), Cents(Row(sheet, 1, "Totaal per jaar").Cell(2)));
        Assert.Equal(BudgetWorkbook.Warning, sheet.Cell(1, 1).GetString());
        Assert.False(Row(sheet, 2, "Insurance").Cell(9).HasFormula);

        Row(sheet, 1, shared).Cell(2).Value = 10000;
        workbook.RecalculateAllFormulas();

        Assert.True(Cents(row.Cell(6)) > amount);
    }

    [Fact]
    public void A_calculation_without_its_shared_number_is_written_and_gives_the_amount_of_the_app()
    {
        const string shared = "Kilometres a year";
        var calculation = new Calculation(
            [
                new("Car", "Insurance", null, CalcKind.PerMonth, 41.50m, null, null, null, null),
                new("Car", "Fuel", null, CalcKind.Distance, null, null, "km", null, shared),
                new("Car", "Tyres", null, CalcKind.Wear, null, null, "km", null, shared),
            ],
            new Dictionary<string, decimal>());
        BudgetLine[] lines = [Line(1, "joint", "Car", "Car", null, 41.50m, Rhythm.Monthly)];

        using var workbook = Written(new BudgetSnapshot(new DateOnly(2027, 3, 1), lines, [], [],
            Calculations: new Dictionary<long, Calculation> { [1] = calculation }));
        workbook.RecalculateAllFormulas();

        Assert.Equal(41.50m, Cents(Row(workbook.Worksheet(BudgetWorkbook.BudgetSheet), 3, "Car").Cell(6)));
        var sheet = workbook.Worksheet("Berekening 1");
        Assert.Equal(498m, Cents(Row(sheet, 1, "Totaal per jaar").Cell(2)));
        Assert.True(Row(sheet, 2, "Fuel").Cell(5).IsEmpty());
    }

    [Theory]
    [InlineData("=1+1")]
    [InlineData("+31")]
    [InlineData("-min")]
    [InlineData("@naam")]
    [InlineData("'quoted'")]
    public void Typed_text_stays_text(string typed)
    {
        BudgetLine[] lines = [Line(1, "joint", typed, typed, typed, 5m, Rhythm.Monthly)];
        SnapshotChange[] history = [new("1 maart 2027", typed, typed, typed, typed)];
        using var workbook = Written(new BudgetSnapshot(Day, lines, [], history));
        var budget = workbook.Worksheet(BudgetWorkbook.BudgetSheet);
        var changes = workbook.Worksheet(BudgetWorkbook.HistorySheet);

        foreach (var cell in new[] { budget.Cell(4, 2), budget.Cell(4, 3), budget.Cell(4, 4), changes.Cell(4, 2), changes.Cell(4, 5) })
        {
            Assert.False(cell.HasFormula);
            Assert.Equal(typed, cell.GetString());
        }
    }

    [Fact]
    public void Each_sheet_says_first_that_the_app_overwrites_the_file()
    {
        using var workbook = Written(new BudgetSnapshot(Day, Lines, Incomes, []));

        Assert.Equal(["Budget", "Inkomen", "Geschiedenis"], workbook.Worksheets.Select(sheet => sheet.Name));
        Assert.All(workbook.Worksheets, sheet => Assert.Equal(BudgetWorkbook.Warning, sheet.Cell(1, 1).GetString()));
    }

    [Fact]
    public void What_changes_later_is_listed_and_does_not_count_yet()
    {
        var line = Line(1, "joint", "Wonen", "Huur", null, 800m, Rhythm.Monthly) with
        {
            Versions = [new(800m, Rhythm.Monthly, null), new(850m, Rhythm.Monthly, new DateOnly(2027, 4, 1))],
            StoppedFrom = new DateOnly(2027, 9, 1),
        };
        using var workbook = Written(new BudgetSnapshot(Day, [line], Incomes, []));
        workbook.RecalculateAllFormulas();
        var sheet = workbook.Worksheet(BudgetWorkbook.BudgetSheet);

        Assert.Equal(800m, Cents(Row(sheet, 1, "Totaal Gezamenlijk").Cell(9)));
        var later = sheet.RowsUsed()
            .Where(row => row.Cell(5).Value.IsDateTime)
            .Select(row => (row.Cell(2).GetString(), row.Cell(5).GetDateTime().Month, row.Cell(6).Value.ToString()))
            .ToList();
        Assert.Equal([("Wonen", 4, "850"), ("Inkomen", 6, "4000"), ("Wonen", 9, "stopt")], later);
    }

    [Fact]
    public void A_later_line_is_listed_with_its_kind_and_the_same_rhythm_words_as_the_rest()
    {
        var line = Line(1, "joint", "Belasting", "Aangifte", null, 1200m, Rhythm.Yearly, LineKind.Refund) with
        {
            Versions = [new(1200m, Rhythm.Yearly, new DateOnly(2027, 4, 1))],
        };
        using var workbook = Written(new BudgetSnapshot(Day, [line], [], []));

        var row = Row(workbook.Worksheet(BudgetWorkbook.BudgetSheet), 3, "Aangifte");
        Assert.Equal(("1", "jaar", "Teruggave"),
            (row.Cell(7).Value.ToString(), row.Cell(8).GetString(), row.Cell(9).GetString()));
    }

    [Fact]
    public void A_budget_without_joint_lines_or_incomes_can_be_written()
    {
        using var workbook = Written(new BudgetSnapshot(Day, [], [], []));
        workbook.RecalculateAllFormulas();

        Assert.Equal(0m, Cents(Row(workbook.Worksheet(BudgetWorkbook.BudgetSheet), 1, "Totaal Gezamenlijk").Cell(10)));
    }

    [Theory]
    [InlineData(0, 10)]
    [InlineData(590, 10)]
    [InlineData(595, 5)]
    [InlineData(600, 0)]
    public void The_formula_of_a_reserve_of_some_years_gives_the_amount_of_the_app(int there, int added)
    {
        BudgetLine[] lines =
        [
            Line(1, "joint", "Wonen", "Wasmachine", null, 600m, Rhythm.EveryMonths(60), LineKind.Reserve),
        ];
        var reserves = new Dictionary<long, ReserveHolding> { [1] = new(there, there) };
        using var workbook = Written(new BudgetSnapshot(Day, lines, Incomes, [], reserves));
        workbook.RecalculateAllFormulas();

        var row = Row(workbook.Worksheet(BudgetWorkbook.BudgetSheet), 3, "Wasmachine");

        Assert.Equal(added, Cents(row.Cell(9)));
        Assert.Equal(Deposits.Added(lines, new Dictionary<long, ReserveState> { [1] = new(there, 600, 0, null, 0) }, Day)[1],
            Cents(row.Cell(9)));
    }

    [Fact]
    public void The_formula_of_a_reserve_that_is_raised_later_this_month_counts_the_goal_of_the_first()
    {
        var month = new DateOnly(Day.Year, Day.Month, 1);
        BudgetLine[] lines =
        [
            new(1, "joint", "Wonen", "Wasmachine", null, LineKind.Reserve,
                [new AmountVersion(600m, Rhythm.EveryMonths(60), null), new AmountVersion(1200m, Rhythm.EveryMonths(60), month.AddDays(14))],
                null),
        ];
        var reserves = new Dictionary<long, ReserveHolding> { [1] = new(600m, 600m, 120m, 600m) };
        using var workbook = Written(new BudgetSnapshot(month.AddDays(19), lines, Incomes, [], reserves));
        workbook.RecalculateAllFormulas();

        var row = Row(workbook.Worksheet(BudgetWorkbook.BudgetSheet), 3, "Wasmachine");

        Assert.Equal(0m, Cents(row.Cell(9)));
    }

    private static BudgetLine Line(long id, string owner, string group, string name, string? part, decimal amount,
        Rhythm rhythm, LineKind kind = LineKind.Bill) =>
        new(id, owner, group, name, part, kind, [new AmountVersion(amount, rhythm, null)], null);

    private static XLWorkbook Written(BudgetSnapshot snapshot)
    {
        var stream = new MemoryStream();
        BudgetWorkbook.Write(stream, snapshot);
        stream.Position = 0;
        return new XLWorkbook(stream);
    }

    private static IXLRow Row(IXLWorksheet sheet, int column, string text) =>
        sheet.RowsUsed().Single(row => row.Cell(column).GetString() == text);

    private static IXLRow Shares(IXLWorksheet sheet, string owner) =>
        sheet.RowsUsed().Single(row => row.Cell(1).GetString() == owner && row.Cell(3).HasFormula);

    private static void AssertSums(Amounts expected, IXLRow row)
    {
        Assert.Equal(Round(expected.PerMonth), Cents(row.Cell(9)));
        Assert.Equal(Round(expected.PerYear), Cents(row.Cell(10)));
    }

    private static decimal Cents(IXLCell cell) => Round((decimal)cell.Value.GetNumber());

    private static decimal Round(decimal amount) => Math.Round(amount, 2, MidpointRounding.AwayFromZero);
}
