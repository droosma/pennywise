using ClosedXML.Excel;
using Pennywise.Core;

namespace Pennywise.Excel.Tests;

public sealed class StartSheetTests
{
    private static readonly object?[] Water = ["Gezamenlijk", "Wonen", "Water", null, "Rekening", 20, null, "maand"];

    [Fact]
    public void The_sample_gives_its_lines_and_totals()
    {
        using var file = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "samples", "start.xlsx"));

        var result = StartSheet.Read(file);

        Assert.Empty(result.Errors);
        Assert.Equal(11, result.Rows.Count);
        Assert.Equal(
            new StartRow(2, "joint", "Wonen", "Hypotheek", "Rente", LineKind.Bill, 600m, Rhythm.Monthly),
            result.Rows[0]);
        Assert.Equal(21m, result.Rows.Single(row => row.Name == "Water").Amount);
        Assert.Equal([new StartIncome(2, "Robin", 3000m), new StartIncome(3, "Kim", 2000m)], result.Incomes);

        var lines = result.Rows
            .Select(row => new BudgetLine(row.Row, row.Owner, row.Group, row.Name, row.Part, row.Kind,
                [new AmountVersion(row.Amount, row.Rhythm, null)], null))
            .ToList();
        decimal PerYear(string owner) => lines.Where(line => line.Owner == owner).Sum(line => line.PerYear(new DateOnly(2026, 1, 1)));
        Assert.Equal(20014.86m, Math.Round(PerYear("joint"), 2));
        Assert.Equal(365.25m, PerYear("Robin"));
        Assert.Equal(210m, PerYear("Kim"));
    }

    [Fact]
    public void The_empty_sheet_has_the_columns_and_asks_for_a_line()
    {
        var result = StartSheet.Read(new MemoryStream(StartSheet.Template()));

        Assert.Equal(new StartError("Budget", null, "The sheet has no lines."), Assert.Single(result.Errors));
    }

    [Theory]
    [InlineData(4, "Gokje", "Unknown “Soort” value “Gokje”. Choose from: “Rekening”, “Reservering”, “Sparen”, “Teruggave”, “Doorsparen”.")]
    [InlineData(5, null, "“Bedrag” is empty.")]
    [InlineData(5, "twaalf", "“Bedrag” is not a number: “twaalf”.")]
    [InlineData(5, -1, "“Bedrag” must be 0 or more")]
    [InlineData(5, 1.005, "more than two decimals")]
    [InlineData(6, 1.5, "“Elke” must be a whole number")]
    [InlineData(6, 0, "“Elke” must be a whole number")]
    [InlineData(7, "dag", "Unknown “Eenheid” value “dag”.")]
    [InlineData(7, null, "“Eenheid” is empty.")]
    [InlineData(0, null, "“Van” is empty.")]
    [InlineData(1, null, "“Groep” is empty.")]
    [InlineData(2, null, "“Regel” is empty.")]
    public void A_wrong_cell_is_reported_with_its_row_number(int column, object? value, string message)
    {
        var wrong = (object?[])Water.Clone();
        wrong[2] = "Gas";
        wrong[column] = value;

        var result = Read([Water, wrong]);

        var error = Assert.Single(result.Errors);
        Assert.Equal(("Budget", 3), (error.Sheet, error.Row));
        Assert.Contains(message, error.Message);
        Assert.Equal(2, Assert.Single(result.Rows).Row);
    }

    [Fact]
    public void A_double_line_is_reported_also_when_only_the_capitals_differ()
    {
        var result = Read([Water, ["gezamenlijk", "wonen", "WATER", null, "Rekening", 25, null, "maand"]]);

        var error = Assert.Single(result.Errors);
        Assert.Equal(3, error.Row);
        Assert.Contains("on row 2", error.Message);
    }

    [Fact]
    public void One_group_or_person_has_one_spelling()
    {
        var result = Read(
            [["Robin", "Wonen", "Water", null, "rekening", 20, 2, "Week"], ["robin", "wonen", "Gas", null, "Rekening", 30, 2, "jaar"]],
            [["ROBIN", 100]]);

        Assert.Empty(result.Errors);
        Assert.Equal(["Robin", "Robin"], result.Rows.Select(row => row.Owner));
        Assert.Equal(["Wonen", "Wonen"], result.Rows.Select(row => row.Group));
        Assert.Equal([Rhythm.EveryWeeks(2), Rhythm.EveryMonths(24)], result.Rows.Select(row => row.Rhythm));
        Assert.Equal("Robin", Assert.Single(result.Incomes).Owner);
    }

    [Fact]
    public void A_formula_counts_with_its_value_and_a_formula_error_is_reported()
    {
        var result = Read([
            ["Gezamenlijk", "Wonen", "Water", null, "Rekening", new Formula("12*1.75"), null, "maand"],
            ["Gezamenlijk", "Wonen", "Gas", null, "Rekening", new Formula("1/0"), null, "maand"],
        ]);

        Assert.Equal(21m, Assert.Single(result.Rows).Amount);
        var error = Assert.Single(result.Errors);
        Assert.Equal(3, error.Row);
        Assert.Contains("“Bedrag” has a formula with an error", error.Message);
    }

    [Theory]
    [InlineData("Gezamenlijk", 100, "not to “Gezamenlijk”")]
    [InlineData("Kim", null, "“Bedrag” is empty.")]
    [InlineData("robin", 100, "Duplicate income")]
    public void A_wrong_income_is_reported_with_its_row_number(string owner, int? amount, string message)
    {
        var result = Read([Water], [["Robin", 3000], [owner, amount]]);

        var error = Assert.Single(result.Errors);
        Assert.Equal(("Inkomen", 3), (error.Sheet, error.Row));
        Assert.Contains(message, error.Message);
    }

    [Fact]
    public void Text_beside_the_columns_is_not_ignored()
    {
        var result = Read([[.. Water, "let op"]]);

        Assert.Contains("to the right of the columns", Assert.Single(result.Errors).Message);
    }

    [Fact]
    public void A_missing_sheet_or_another_header_is_reported()
    {
        using var workbook = new XLWorkbook();
        workbook.AddWorksheet("Budget").Cell(1, 1).Value = "Wie";
        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        stream.Position = 0;

        var result = StartSheet.Read(stream);

        Assert.Equal([("Budget", 1), ("Inkomen", null)], result.Errors.Select(error => (error.Sheet!, error.Row)));
    }

    [Fact]
    public void A_file_that_is_not_Excel_gives_a_message()
    {
        var result = StartSheet.Read(new MemoryStream("Van;Groep"u8.ToArray()));

        Assert.Contains("cannot be read as an Excel file", Assert.Single(result.Errors).Message);
    }

    private sealed record Formula(string Text);

    private static StartResult Read(object?[][] rows, object?[][]? incomes = null)
    {
        using var workbook = new XLWorkbook(new MemoryStream(StartSheet.Template()));
        Fill(workbook.Worksheet("Budget"), rows);
        Fill(workbook.Worksheet("Inkomen"), incomes ?? []);
        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        stream.Position = 0;
        return StartSheet.Read(stream);
    }

    private static void Fill(IXLWorksheet sheet, object?[][] rows)
    {
        for (var row = 0; row < rows.Length; row++)
        {
            for (var column = 0; column < rows[row].Length; column++)
            {
                var cell = sheet.Cell(row + 2, column + 1);
                if (rows[row][column] is Formula formula)
                    cell.FormulaA1 = formula.Text;
                else
                    cell.Value = XLCellValue.FromObject(rows[row][column]);
            }
        }
    }
}
