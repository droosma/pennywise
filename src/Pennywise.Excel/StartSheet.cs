using System.Globalization;
using ClosedXML.Excel;
using Pennywise.Core;

namespace Pennywise.Excel;

public sealed record StartRow(int Row, string Owner, string Group, string Name, string? Part, LineKind Kind, decimal Amount, Rhythm Rhythm);

public sealed record StartIncome(int Row, string Owner, decimal Amount);

public sealed record StartError(string? Sheet, int? Row, string Message);

public sealed record StartResult(IReadOnlyList<StartRow> Rows, IReadOnlyList<StartIncome> Incomes, IReadOnlyList<StartError> Errors);

public static class StartSheet
{
    public const string BudgetSheet = "Budget";
    public const string IncomeSheet = "Inkomen";

    public const string JointWord = "Gezamenlijk";
    private const int MaxRows = 2000;
    private const int MaxText = 100;
    private const int MaxCount = 999;
    private const double MaxAmount = 1_000_000_000;

    private static readonly string[] BudgetColumns = ["Van", "Groep", "Regel", "Onderdeel", "Soort", "Bedrag", "Elke", "Eenheid"];
    private static readonly string[] IncomeColumns = ["Van", "Bedrag"];

    private static readonly (string Word, LineKind Kind)[] Kinds =
    [
        ("Rekening", LineKind.Bill),
        ("Reservering", LineKind.Reserve),
        ("Sparen", LineKind.Saving),
        ("Teruggave", LineKind.Refund),
        ("Doorsparen", LineKind.Keep),
    ];

    private static readonly string[] Units = ["maand", "jaar", "week"];

    public static string Word(LineKind kind) => Kinds.Single(known => known.Kind == kind).Word;

    public static byte[] Template()
    {
        using var workbook = new XLWorkbook();
        var budget = Sheet(workbook, BudgetSheet, BudgetColumns);
        budget.Range(2, 5, MaxRows + 1, 5).CreateDataValidation().List($"\"{string.Join(',', Kinds.Select(kind => kind.Word))}\"");
        budget.Range(2, 8, MaxRows + 1, 8).CreateDataValidation().List($"\"{string.Join(',', Units)}\"");
        budget.Column(6).Style.NumberFormat.Format = "#,##0.00";
        Sheet(workbook, IncomeSheet, IncomeColumns).Column(2).Style.NumberFormat.Format = "#,##0.00";

        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    public static StartResult Read(Stream xlsx)
    {
        try
        {
            using var workbook = new XLWorkbook(xlsx);
            return Read(workbook);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return new StartResult([], [], [new StartError(null, null,
                "This file cannot be read as an Excel file (.xlsx). Save it in Excel as .xlsx and try again.")]);
        }
    }

    private static string Quoted(IEnumerable<string> words) => string.Join(", ", words.Select(word => $"“{word}”"));

    private static IXLWorksheet Sheet(XLWorkbook workbook, string name, string[] columns)
    {
        var sheet = workbook.AddWorksheet(name);
        for (var column = 0; column < columns.Length; column++)
            sheet.Cell(1, column + 1).Value = columns[column];

        sheet.Row(1).Style.Font.Bold = true;
        sheet.SheetView.FreezeRows(1);
        sheet.Columns(1, columns.Length).Width = 16;
        return sheet;
    }

    private static StartResult Read(XLWorkbook workbook)
    {
        var errors = new List<StartError>();
        var owners = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [JointWord] = BudgetView.Joint,
            [BudgetView.Joint] = BudgetView.Joint,
        };
        var rows = ReadRows(workbook, owners, errors);
        var incomes = ReadIncomes(workbook, owners, errors);

        if (rows.Count == 0 && errors.Count == 0)
            errors.Add(new StartError(BudgetSheet, null, "The sheet has no lines."));

        return new StartResult(rows, incomes, errors);
    }

    private static List<StartRow> ReadRows(XLWorkbook workbook, Dictionary<string, string> owners, List<StartError> errors)
    {
        var rows = new List<StartRow>();
        var placed = new List<BudgetLine>();

        foreach (var row in Filled(workbook, BudgetSheet, BudgetColumns, errors))
        {
            var before = row.Errors.Count;
            var owner = row.Required(1);
            var group = row.Required(2);
            var name = row.Required(3);
            var part = row.Text(4);
            var kind = row.Required(5);
            var amount = row.Amount(6);
            var count = row.Count(7);
            var unit = row.Required(8);

            var known = Kinds.Where(one => one.Word.Equals(kind, StringComparison.OrdinalIgnoreCase)).ToList();
            if (kind is not null && known.Count == 0)
                row.Fail($"Unknown “Soort” value “{kind}”. Choose from: {Quoted(Kinds.Select(one => one.Word))}.");

            var unitIndex = Array.FindIndex(Units, one => one.Equals(unit, StringComparison.OrdinalIgnoreCase));
            if (unit is not null && unitIndex < 0)
                row.Fail($"Unknown “Eenheid” value “{unit}”. Choose from: {Quoted(Units)}.");

            if (owner is not null && group is not null && name is not null)
            {
                owner = First(owners, owner);
                var line = new BudgetLine(row.Number, owner, group, name, part, LineKind.Bill,
                    [new AmountVersion(0, Rhythm.Monthly, null)], null);
                var place = LineNames.Place(placed, [line], DateOnly.MinValue);
                (group, name) = (place.Group, place.Name);
                if (place.Taken is { } taken)
                    row.Fail($"Duplicate line: the same “Van”, “Groep”, “Regel” and “Onderdeel” are also on row {taken.Id}.");
                else
                    placed.Add(line with { Group = group, Name = name });
            }

            if (row.Errors.Count > before)
                continue;

            var rhythm = unitIndex switch
            {
                0 => Rhythm.EveryMonths(count),
                1 => Rhythm.EveryMonths(count * 12),
                _ => Rhythm.EveryWeeks(count),
            };
            rows.Add(new StartRow(row.Number, owner!, group!, name!, part, known[0].Kind, amount, rhythm));
        }

        return rows;
    }

    private static List<StartIncome> ReadIncomes(XLWorkbook workbook, Dictionary<string, string> owners, List<StartError> errors)
    {
        var incomes = new List<StartIncome>();
        var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var row in Filled(workbook, IncomeSheet, IncomeColumns, errors))
        {
            var before = row.Errors.Count;
            var owner = row.Required(1);
            var amount = row.Amount(2);

            if (owner is not null && owners.GetValueOrDefault(owner) == BudgetView.Joint)
                row.Fail($"An income belongs to a person, not to “{JointWord}”.");
            else if (owner is not null && !seen.TryAdd(owner, row.Number))
                row.Fail($"Duplicate income: {owner} is also on row {seen[owner]}.");

            if (row.Errors.Count == before)
                incomes.Add(new StartIncome(row.Number, First(owners, owner!), amount));
        }

        return incomes;
    }

    private static string First(Dictionary<string, string> spelled, string text)
    {
        spelled.TryAdd(text, text);
        return spelled[text];
    }

    private static IEnumerable<Cells> Filled(XLWorkbook workbook, string name, string[] columns, List<StartError> errors)
    {
        if (!workbook.TryGetWorksheet(name, out var sheet))
        {
            errors.Add(new StartError(name, null, $"The sheet “{name}” is missing."));
            yield break;
        }

        var header = Enumerable.Range(1, columns.Length).Select(column => sheet.Cell(1, column).GetString().Trim());
        if (!header.SequenceEqual(columns, StringComparer.OrdinalIgnoreCase))
        {
            errors.Add(new StartError(name, 1, $"The first row must have these columns: {Quoted(columns)}."));
            yield break;
        }

        var used = sheet.RowsUsed().Where(row => row.RowNumber() > 1).ToList();
        if (used.Count > MaxRows)
        {
            errors.Add(new StartError(name, null, $"The sheet has more than {MaxRows} rows."));
            yield break;
        }

        foreach (var row in used)
        {
            var cells = new Cells(name, row, columns, errors);
            if (!cells.Empty)
                yield return cells;
        }
    }

    private sealed class Cells(string sheet, IXLRow row, string[] columns, List<StartError> errors)
    {
        public int Number => row.RowNumber();

        public List<StartError> Errors => errors;

        public bool Empty => row.CellsUsed().All(cell => Show(cell.Value).Length == 0);

        public void Fail(string message) => errors.Add(new StartError(sheet, Number, message));

        public string? Text(int column)
        {
            if (Value(column) is not { } value)
                return null;

            var text = Show(value);
            if (text.Length <= MaxText)
                return text.Length == 0 ? null : text;

            Fail($"“{columns[column - 1]}” is longer than {MaxText} characters.");
            return null;
        }

        public string? Required(int column)
        {
            var before = errors.Count;
            var text = Text(column);
            if (text is null && errors.Count == before)
                Fail($"“{columns[column - 1]}” is empty.");

            if (column == 1)
                CheckBesideColumns();

            return text;
        }

        public decimal Amount(int column)
        {
            if (Value(column) is not { } value)
                return 0m;

            var name = columns[column - 1];
            if (Show(value).Length == 0)
                Fail($"“{name}” is empty.");
            else if (!value.IsNumber)
                Fail($"“{name}” is not a number: “{Show(value)}”.");
            else if (value.GetNumber() is < 0 or >= MaxAmount)
                Fail($"“{name}” must be 0 or more, and less than a billion.");
            else if ((decimal)value.GetNumber() is var amount && amount * 100 != decimal.Truncate(amount * 100))
                Fail($"“{name}” has more than two decimals. Round it, for example with “=AFRONDEN(…;2)”.");
            else
                return amount;

            return 0m;
        }

        public int Count(int column)
        {
            if (Value(column) is not { } value || Show(value).Length == 0)
                return 1;

            if (value.IsNumber && value.GetNumber() is >= 1 and <= MaxCount && double.IsInteger(value.GetNumber()))
                return (int)value.GetNumber();

            Fail($"“{columns[column - 1]}” must be a whole number from 1 to {MaxCount}, or empty.");
            return 1;
        }

        private void CheckBesideColumns()
        {
            if (row.CellsUsed().Any(cell => cell.Address.ColumnNumber > columns.Length && Show(cell.Value).Length > 0))
                Fail("There is something to the right of the columns. Pennywise does not read it: remove it.");
        }

        private XLCellValue? Value(int column)
        {
            var value = row.Cell(column).Value;
            if (!value.IsError)
                return value;

            Fail($"“{columns[column - 1]}” has a formula with an error ({Show(value)}).");
            return null;
        }

        private static string Show(XLCellValue value) => value.ToString(CultureInfo.InvariantCulture).Trim();
    }
}
