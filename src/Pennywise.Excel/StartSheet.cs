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

    private const string JointWord = "Gezamenlijk";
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
                "Dit bestand is niet te lezen als Excelbestand (.xlsx). Sla het in Excel op als .xlsx en probeer het opnieuw.")]);
        }
    }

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
            errors.Add(new StartError(BudgetSheet, null, "Er staat geen enkele regel in het blad."));

        return new StartResult(rows, incomes, errors);
    }

    private static List<StartRow> ReadRows(XLWorkbook workbook, Dictionary<string, string> owners, List<StartError> errors)
    {
        var rows = new List<StartRow>();
        var spelled = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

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
                row.Fail($"Onbekende soort “{kind}”. Kies uit: {string.Join(", ", Kinds.Select(one => one.Word))}.");

            var unitIndex = Array.FindIndex(Units, one => one.Equals(unit, StringComparison.OrdinalIgnoreCase));
            if (unit is not null && unitIndex < 0)
                row.Fail($"Onbekende eenheid “{unit}”. Kies uit: {string.Join(", ", Units)}.");

            if (owner is not null && group is not null && name is not null)
            {
                var key = string.Join('\u001f', owners.GetValueOrDefault(owner, owner), group, name, part);
                if (!seen.TryAdd(key, row.Number))
                    row.Fail($"Dubbele regel: dezelfde Van, Groep, Regel en Onderdeel staan ook op rij {seen[key]}.");
            }

            if (row.Errors.Count > before)
                continue;

            owner = First(owners, owner!);
            group = First(spelled, group!);
            name = First(spelled, name!);
            var rhythm = unitIndex switch
            {
                0 => Rhythm.EveryMonths(count),
                1 => Rhythm.EveryMonths(count * 12),
                _ => Rhythm.EveryWeeks(count),
            };
            rows.Add(new StartRow(row.Number, owner, group, name, part, known[0].Kind, amount, rhythm));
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
                row.Fail("Een inkomen is van een persoon, niet van Gezamenlijk.");
            else if (owner is not null && !seen.TryAdd(owner, row.Number))
                row.Fail($"Dubbel inkomen: {owner} staat ook op rij {seen[owner]}.");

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
            errors.Add(new StartError(name, null, $"Het blad “{name}” ontbreekt."));
            yield break;
        }

        var header = Enumerable.Range(1, columns.Length).Select(column => sheet.Cell(1, column).GetString().Trim());
        if (!header.SequenceEqual(columns, StringComparer.OrdinalIgnoreCase))
        {
            errors.Add(new StartError(name, 1, $"De eerste rij moet deze kolommen hebben: {string.Join(", ", columns)}."));
            yield break;
        }

        var used = sheet.RowsUsed().Where(row => row.RowNumber() > 1).ToList();
        if (used.Count > MaxRows)
        {
            errors.Add(new StartError(name, null, $"Het blad heeft meer dan {MaxRows} rijen."));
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

            Fail($"{columns[column - 1]} is langer dan {MaxText} tekens.");
            return null;
        }

        public string? Required(int column)
        {
            var before = errors.Count;
            var text = Text(column);
            if (text is null && errors.Count == before)
                Fail($"{columns[column - 1]} is leeg.");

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
                Fail($"{name} is leeg.");
            else if (!value.IsNumber)
                Fail($"{name} is geen getal: “{Show(value)}”.");
            else if (value.GetNumber() is < 0 or >= MaxAmount)
                Fail($"{name} moet 0 of meer zijn, en minder dan een miljard.");
            else if ((decimal)value.GetNumber() is var amount && amount * 100 != decimal.Truncate(amount * 100))
                Fail($"{name} heeft meer dan twee cijfers achter de komma. Rond het af, bijvoorbeeld met =AFRONDEN(…;2).");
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

            Fail($"{columns[column - 1]} moet een heel getal van 1 tot en met {MaxCount} zijn, of leeg.");
            return 1;
        }

        private void CheckBesideColumns()
        {
            if (row.CellsUsed().Any(cell => cell.Address.ColumnNumber > columns.Length && Show(cell.Value).Length > 0))
                Fail("Er staat iets rechts van de kolommen. Pennywise leest dat niet: haal het weg.");
        }

        private XLCellValue? Value(int column)
        {
            var value = row.Cell(column).Value;
            if (!value.IsError)
                return value;

            Fail($"{columns[column - 1]} heeft een formule met een fout ({Show(value)}).");
            return null;
        }

        private static string Show(XLCellValue value) => value.ToString(CultureInfo.InvariantCulture).Trim();
    }
}
