using System.Globalization;
using ClosedXML.Excel;
using Pennywise.Core;

namespace Pennywise.Excel;

public sealed record SnapshotChange(string When, string Who, string? Line, string What, string? Note);

public sealed record ReserveHolding(decimal Held, decimal? HeldForDeposit, decimal? PerYearForDeposit = null,
    decimal? GoalForDeposit = null);

public sealed record BudgetSnapshot(DateOnly Date, IReadOnlyList<BudgetLine> Lines, IReadOnlyList<Income> Incomes,
    IReadOnlyList<SnapshotChange> History, IReadOnlyDictionary<long, ReserveHolding>? Reserves = null,
    IReadOnlyDictionary<long, Calculation>? Calculations = null);

public static class BudgetWorkbook
{
    public const string BudgetSheet = StartSheet.BudgetSheet;
    public const string IncomeSheet = StartSheet.IncomeSheet;
    public const string HistorySheet = "Geschiedenis";
    public const string CalculationSheet = "Berekening";
    public const string Warning =
        "Let op: Pennywise overschrijft dit bestand na elke wijziging. Wat je hier zelf verandert, gaat verloren.";

    private const string Money = "#,##0.00";
    private const string JointWord = "Gezamenlijk";

    public static void Write(Stream target, BudgetSnapshot snapshot)
    {
        using var workbook = new XLWorkbook();
        var budget = Sheet(workbook, BudgetSheet);
        var income = Sheet(workbook, IncomeSheet);
        var history = Sheet(workbook, HistorySheet);

        var incomes = Incomes(income, snapshot);
        Budget(budget, snapshot, incomes);
        History(history, snapshot.History);

        workbook.SaveAs(target, new SaveOptions { EvaluateFormulasBeforeSaving = true });
    }

    private static IXLWorksheet Sheet(XLWorkbook workbook, string name)
    {
        var sheet = workbook.AddWorksheet(name);
        Text(sheet.Cell(1, 1), Warning);
        sheet.Cell(1, 1).Style.Font.Bold = true;
        return sheet;
    }

    private static List<(string Owner, int Row)> Incomes(IXLWorksheet sheet, BudgetSnapshot snapshot)
    {
        Header(sheet, 3, "Van", "Bedrag per maand", "Vanaf");
        var rows = new List<(string, int)>();
        var row = 4;
        foreach (var income in Shares.Current(snapshot.Incomes, snapshot.Date))
        {
            Text(sheet.Cell(row, 1), Label(income.Owner));
            Amount(sheet.Cell(row, 2), income.Amount);
            if (income.From is { } from)
                Day(sheet.Cell(row, 3), from);
            rows.Add((income.Owner, row++));
        }

        Widths(sheet, 24, 20, 14);
        return rows;
    }

    private static void Budget(IXLWorksheet sheet, BudgetSnapshot snapshot, List<(string Owner, int Row)> incomes)
    {
        Text(sheet.Cell(2, 1), "Stand op");
        Day(sheet.Cell(2, 2), snapshot.Date);
        Header(sheet, 3, "Van", "Groep", "Regel", "Onderdeel", "Soort", "Bedrag", "Elke", "Eenheid", "Per maand", "Per jaar", "Gereserveerd");
        sheet.SheetView.FreezeRows(3);

        var lines = snapshot.Lines.ToDictionary(line => line.Id);
        var row = 4;
        var joint = 0;
        foreach (var owner in BudgetView.Owners(snapshot.Lines, snapshot.Incomes))
        {
            var groups = BudgetView.Of(snapshot.Lines, snapshot.Incomes, owner, snapshot.Date).All.Rows;
            if (groups.Count == 0 && owner != BudgetView.Joint)
                continue;

            var totals = new List<int>();
            foreach (var group in groups)
            {
                var first = row;
                foreach (var leaf in Leaves(group))
                {
                    var id = leaf.LineId!.Value;
                    Line(sheet, row, lines[id], leaf.Version!, snapshot.Reserves?.GetValueOrDefault(id));
                    if (snapshot.Calculations?.GetValueOrDefault(id) is { } calculation)
                        Calculated(sheet.Cell(row, 6), lines[id], leaf.Version!, calculation, snapshot.Date);
                    row++;
                }

                Text(sheet.Cell(row, 1), Label(owner));
                Text(sheet.Cell(row, 2), $"Totaal {group.Name}");
                Sums(sheet, row, $"SUM(J{first}:J{row - 1})");
                sheet.Row(row).Style.Font.Bold = true;
                totals.Add(row);
                row += 2;
            }

            Text(sheet.Cell(row, 1), $"Totaal {Label(owner)}");
            Sums(sheet, row, totals.Count == 0 ? "0" : string.Join('+', totals.Select(total => $"J{total}")));
            sheet.Row(row).Style.Font.Bold = true;
            sheet.Range(row, 1, row, 11).Style.Border.TopBorder = XLBorderStyleValues.Thin;
            if (owner == BudgetView.Joint)
                joint = row;
            row += 2;
        }

        row = SharesOf(sheet, row, joint, incomes);
        Later(sheet, row, snapshot);
        Widths(sheet, 24, 22, 24, 18, 14, 14, 14, 10, 14, 14, 14);
    }

    private static IEnumerable<BudgetRow> Leaves(BudgetRow row) =>
        row.LineId is null ? row.Rows.SelectMany(Leaves) : [row];

    private static void Line(IXLWorksheet sheet, int row, BudgetLine line, AmountVersion version, ReserveHolding? reserve)
    {
        var (every, unit) = Every(version.Rhythm);
        Text(sheet.Cell(row, 1), Label(line.Owner));
        Text(sheet.Cell(row, 2), line.Group);
        Text(sheet.Cell(row, 3), line.Name);
        Text(sheet.Cell(row, 4), line.Part);
        Text(sheet.Cell(row, 5), StartSheet.Word(line.Kind));
        Amount(sheet.Cell(row, 6), version.Amount);
        sheet.Cell(row, 7).Value = every;
        Text(sheet.Cell(row, 8), unit);
        Formula(sheet.Cell(row, 9), $"J{row}/12");
        var perYear =
            $"IF(H{row}=\"week\",F{row}*365.25/(7*G{row}),F{row}*12/(G{row}*IF(H{row}=\"jaar\",12,1)))" +
            $"*IF(E{row}=\"{StartSheet.Word(LineKind.Refund)}\",-1,1)";
        var unchanged = $"AND(F{row}={Number(version.Amount)},G{row}={every},H{row}=\"{unit}\")";
        var target = reserve?.PerYearForDeposit is { } written
            ? $"IF({unchanged},{Number(written)},{perYear})"
            : perYear;
        var goal = BudgetLine.LongerThanAYear(version.Rhythm) ? $"F{row}" : target;
        if (reserve?.GoalForDeposit is { } first)
            goal = $"IF({unchanged},{Number(first)},{goal})";
        Formula(sheet.Cell(row, 10), reserve?.HeldForDeposit is { } held
            ? $"MIN({target},12*MAX(0,ROUNDDOWN({goal},2)-{Number(held)}))"
            : perYear);
        if (reserve is not null)
            Amount(sheet.Cell(row, 11), reserve.Held);
    }

    private static void Calculated(IXLCell amount, BudgetLine line, AmountVersion version, Calculation calculation,
        DateOnly date)
    {
        var workbook = amount.Worksheet.Workbook;
        var number = workbook.Worksheets.Count(sheet => sheet.Name.StartsWith(CalculationSheet, StringComparison.Ordinal)) + 1;
        var sheet = Sheet(workbook, $"{CalculationSheet} {number}");
        Text(sheet.Cell(2, 1), "Regel");
        Text(sheet.Cell(2, 2), string.Join(" / ",
            new[] { Label(line.Owner), line.Group, line.Name, line.Part }.Where(text => text is not null)));
        Text(sheet.Cell(3, 1), "Jaar");
        sheet.Cell(3, 2).Value = (version.From ?? date).Year;

        var row = 5;
        var shared = new Dictionary<string, string>();
        if (calculation.Shared.Count > 0)
        {
            Header(sheet, row++, "Gedeeld", "Aantal");
            foreach (var (name, quantity) in calculation.Shared)
            {
                Text(sheet.Cell(row, 1), name);
                sheet.Cell(row, 2).Value = quantity;
                shared[name] = $"$B${row++}";
            }

            row++;
        }

        Header(sheet, row++, "Blok", "Naam", "Soort", "Prijs", "Aantal", "Eenheid", "Per eenheid", "Per jaar", "Notitie");
        var first = row;
        var blocks = new Dictionary<string, List<string>>();
        foreach (var part in calculation.Rows)
        {
            Text(sheet.Cell(row, 1), part.Block);
            Text(sheet.Cell(row, 2), part.Name);
            Text(sheet.Cell(row, 3), Word(part.Kind));
            sheet.Cell(row, 4).Value = part.Price;
            sheet.Cell(row, 4).Style.NumberFormat.Format = "#,##0.00###";
            if (part.SharedName is { } name && shared.TryGetValue(name, out var cell))
                sheet.Cell(row, 5).FormulaA1 = cell;
            else if (part.Quantity is { } quantity)
                sheet.Cell(row, 5).Value = quantity;
            Text(sheet.Cell(row, 6), part.Unit);
            if (part.PerUnit is { } perUnit)
                sheet.Cell(row, 7).Value = perUnit;
            Text(sheet.Cell(row, 9), part.Note);

            if (!blocks.TryGetValue(part.Block, out var above))
                blocks[part.Block] = above = [];
            sheet.Cell(row, 8).FormulaA1 = part.Kind switch
            {
                CalcKind.PerDay => $"D{row}*(DATE($B$3,12,31)-DATE($B$3,1,1)+1)",
                CalcKind.PerMonth => $"D{row}*12",
                CalcKind.PerYear => $"D{row}",
                CalcKind.Usage => $"E{row}*D{row}",
                CalcKind.Distance or CalcKind.Wear => $"IF(G{row}>0,E{row}*D{row}/G{row},0)",
                CalcKind.Percent => $"({(above.Count == 0 ? "0" : string.Join('+', above))})*D{row}/100",
                _ => throw new ArgumentOutOfRangeException(nameof(calculation), part.Kind, "Unknown kind of row."),
            };
            sheet.Cell(row, 8).Style.NumberFormat.Format = Money;
            above.Add($"H{row++}");
        }

        var sum = calculation.Rows.Count == 0 ? "0" : $"SUM(H{first}:H{row - 1})";
        var rhythm = version.Rhythm;
        Text(sheet.Cell(++row, 1), "Totaal per jaar");
        Rounded(sheet.Cell(row, 2), sum);
        var (every, unit) = Every(rhythm);
        Text(sheet.Cell(++row, 1), $"Bedrag elke {every} {unit}");
        Rounded(sheet.Cell(row, 2), rhythm.Months > 0
            ? $"{sum}*{rhythm.Months}/12"
            : $"{sum}*7*{rhythm.Weeks}/365.25");
        Widths(sheet, 24, 30, 14, 14, 14, 10, 14, 14, 40);

        amount.FormulaA1 = $"'{sheet.Name}'!B{row}";
    }

    private static void Rounded(IXLCell cell, string amount)
    {
        cell.FormulaA1 = $"ROUND(ROUND({amount},9),2)";
        cell.Style.NumberFormat.Format = Money;
    }

    private static string Word(CalcKind kind) => kind switch
    {
        CalcKind.PerDay => "per dag",
        CalcKind.PerMonth => "per maand",
        CalcKind.PerYear => "per jaar",
        CalcKind.Usage => "verbruik",
        CalcKind.Distance => "afstand",
        CalcKind.Wear => "slijtage",
        CalcKind.Percent => "percentage",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown kind of row."),
    };

    private static string Number(decimal value) => value.ToString(CultureInfo.InvariantCulture);

    private static (int Every, string Unit) Every(Rhythm rhythm) => rhythm switch
    {
        { Weeks: > 0 } => (rhythm.Weeks, "week"),
        { Months: var months } when months % 12 == 0 => (months / 12, "jaar"),
        _ => (rhythm.Months, "maand"),
    };

    private static void Sums(IXLWorksheet sheet, int row, string perYear)
    {
        Formula(sheet.Cell(row, 9), $"J{row}/12");
        Formula(sheet.Cell(row, 10), perYear);
    }

    private static int SharesOf(IXLWorksheet sheet, int row, int joint, List<(string Owner, int Row)> incomes)
    {
        if (incomes.Count == 0)
            return row;

        Text(sheet.Cell(row, 1), "Aandeel in de gezamenlijke kosten");
        sheet.Cell(row, 1).Style.Font.Bold = true;
        Header(sheet, row + 1, "Van", "Inkomen", "Aandeel", "Per maand", "Hulp: centen", "Hulp: heel", "Hulp: rest");
        var first = row + 2;
        var last = first + incomes.Count - 1;
        var total = $"SUM($B${first}:$B${last})";
        var cents = $"ROUND(ROUND($I${joint}*100,6),0)";

        for (var index = 0; index < incomes.Count; index++)
        {
            var at = first + index;
            Text(sheet.Cell(at, 1), Label(incomes[index].Owner));
            Formula(sheet.Cell(at, 2), $"'{IncomeSheet}'!B{incomes[index].Row}");
            sheet.Cell(at, 2).Style.NumberFormat.Format = Money;
            Formula(sheet.Cell(at, 3), $"IF({total}=0,0,B{at}/{total})");
            sheet.Cell(at, 3).Style.NumberFormat.Format = "0.0%";
            Formula(sheet.Cell(at, 5), $"IF({total}=0,0,{cents}*B{at}/{total})");
            Formula(sheet.Cell(at, 6), $"INT(E{at})");
            Formula(sheet.Cell(at, 7), $"ROUND(E{at}-F{at},6)");

            var later = at < last ? $"+COUNTIF(G{at + 1}:G{last},G{at})" : "";
            Formula(sheet.Cell(at, 4),
                $"IF({total}=0,0,(F{at}+IF(COUNTIF($G${first}:$G${last},\">\"&G{at}){later}" +
                $"<{cents}-SUM($F${first}:$F${last}),1,0))/100)");
            sheet.Cell(at, 4).Style.NumberFormat.Format = Money;
        }

        return last + 2;
    }

    private static void Later(IXLWorksheet sheet, int row, BudgetSnapshot snapshot)
    {
        var later = new List<(DateOnly From, string Owner, BudgetLine? Line, decimal? Amount, Rhythm? Rhythm)>();
        foreach (var line in snapshot.Lines)
        {
            later.AddRange(line.Versions
                .Where(version => version.From > snapshot.Date && !(version.From >= line.StoppedFrom))
                .GroupBy(version => version.From!.Value)
                .Select(same => (same.Key, line.Owner, (BudgetLine?)line, (decimal?)same.Last().Amount,
                    (Rhythm?)same.Last().Rhythm)));
            if (line.StoppedFrom is { } stop && stop > snapshot.Date)
                later.Add((stop, line.Owner, line, null, null));
        }

        later.AddRange(snapshot.Incomes
            .Where(income => income.From > snapshot.Date)
            .GroupBy(income => (income.Owner, From: income.From!.Value))
            .Select(same => (same.Key.From, same.Key.Owner, (BudgetLine?)null, (decimal?)same.Last().Amount,
                (Rhythm?)Rhythm.Monthly)));
        if (later.Count == 0)
            return;

        Text(sheet.Cell(row, 1), "Wat later verandert (telt hierboven nog niet mee)");
        sheet.Cell(row, 1).Style.Font.Bold = true;
        Header(sheet, ++row, "Van", "Groep", "Regel", "Onderdeel", "Vanaf", "Bedrag", "Elke", "Eenheid", "Soort");
        foreach (var change in later.OrderBy(change => change.From))
        {
            row++;
            Text(sheet.Cell(row, 1), Label(change.Owner));
            Text(sheet.Cell(row, 2), change.Line?.Group ?? "Inkomen");
            Text(sheet.Cell(row, 3), change.Line?.Name);
            Text(sheet.Cell(row, 4), change.Line?.Part);
            Day(sheet.Cell(row, 5), change.From);
            if (change.Line is { } line)
                Text(sheet.Cell(row, 9), StartSheet.Word(line.Kind));
            if (change is { Amount: { } amount, Rhythm: { } rhythm })
            {
                Amount(sheet.Cell(row, 6), amount);
                var (every, unit) = Every(rhythm);
                sheet.Cell(row, 7).Value = every;
                Text(sheet.Cell(row, 8), unit);
            }
            else
            {
                Text(sheet.Cell(row, 6), "stopt");
            }
        }
    }

    private static void History(IXLWorksheet sheet, IReadOnlyList<SnapshotChange> history)
    {
        Header(sheet, 3, "Wanneer", "Wie", "Regel", "Wat", "Notitie");
        sheet.SheetView.FreezeRows(3);
        var row = 4;
        foreach (var change in history)
        {
            Text(sheet.Cell(row, 1), change.When);
            Text(sheet.Cell(row, 2), change.Who);
            Text(sheet.Cell(row, 3), change.Line);
            Text(sheet.Cell(row, 4), change.What);
            Text(sheet.Cell(row, 5), change.Note);
            row++;
        }

        Widths(sheet, 20, 20, 40, 60, 40);
    }

    private static string Label(string owner) => owner == BudgetView.Joint ? JointWord : owner;

    private static void Header(IXLWorksheet sheet, int row, params string[] titles)
    {
        for (var column = 0; column < titles.Length; column++)
        {
            Text(sheet.Cell(row, column + 1), titles[column]);
            sheet.Cell(row, column + 1).Style.Font.Bold = true;
        }
    }

    private static void Widths(IXLWorksheet sheet, params double[] widths)
    {
        for (var column = 0; column < widths.Length; column++)
            sheet.Column(column + 1).Width = widths[column];
    }

    private static void Text(IXLCell cell, string? text)
    {
        if (string.IsNullOrEmpty(text))
            return;

        cell.Value = text[0] == '\'' ? $"'{text}" : text;
        if (text[0] is '=' or '+' or '-' or '@' or '\'')
            cell.Style.IncludeQuotePrefix = true;
    }

    private static void Amount(IXLCell cell, decimal amount)
    {
        cell.Value = amount;
        cell.Style.NumberFormat.Format = Money;
    }

    private static void Day(IXLCell cell, DateOnly date)
    {
        cell.Value = date.ToDateTime(TimeOnly.MinValue);
        cell.Style.DateFormat.Format = "dd-mm-yyyy";
    }

    private static void Formula(IXLCell cell, string formula)
    {
        cell.FormulaA1 = formula;
        if (cell.Address.ColumnNumber >= 9)
            cell.Style.NumberFormat.Format = Money;
    }
}
