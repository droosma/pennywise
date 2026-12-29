using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Pennywise.Core;

public sealed record KnabResult(IReadOnlyList<BankTransaction> Transactions, IReadOnlyList<RowError> Errors, bool MayBeCutOff);

public static partial class KnabCsv
{
    private const int ExportLimit = 2000;

    private static readonly string[] Columns =
    [
        "Rekeningnummer", "Transactiedatum", "Valutacode", "CreditDebet", "Bedrag", "Tegenrekeningnummer",
        "Tegenrekeninghouder", "Betaalwijze", "Omschrijving", "Machtigingsnummer", "Incassant ID", "Referentie",
    ];

    public static KnabResult Read(TextReader reader)
    {
        var records = Records(reader.ReadToEnd().TrimStart('\uFEFF')).ToList();
        if (records is [{ Fields: ["KNAB EXPORT", ..] }, ..])
            records.RemoveAt(0);
        if (records.Count == 0)
            return Refused(1, "Het bestand is leeg.");

        var header = records[0];
        var positions = new Dictionary<string, int>();
        for (var i = 0; i < header.Fields.Count; i++)
            positions.TryAdd(header.Fields[i], i);
        var missing = Columns.Where(column => !positions.ContainsKey(column)).ToList();
        if (missing.Count > 0)
            return Refused(header.Line, $"Dit is geen volledige export van Knab. Ontbrekende kolommen: {string.Join(", ", missing)}.");

        var transactions = new List<BankTransaction>();
        var errors = new List<RowError>();
        foreach (var record in records.Skip(1))
        {
            var problem = record.Problem ?? Shape(record.Fields, header.Fields.Count);
            if (problem is null)
            {
                string Field(string column) => record.Fields[positions[column]];
                problem = Transaction(Field, out var transaction);
                if (transaction is not null)
                    transactions.Add(transaction);
            }

            if (problem is not null)
                errors.Add(new RowError(record.Line, $"Regel {record.Line}: {problem}"));
        }

        return new KnabResult(transactions, errors, records.Count - 1 >= ExportLimit);
    }

    private static KnabResult Refused(int row, string message) => new([], [new RowError(row, message)], false);

    private static string? Shape(IReadOnlyList<string> fields, int expected) =>
        fields.Count < expected || fields.Skip(expected).Any(field => field.Length > 0)
            ? $"{fields.Count} velden in plaats van {expected}."
            : null;

    private static string? Transaction(Func<string, string> field, out BankTransaction? transaction)
    {
        transaction = null;
        if (field("Rekeningnummer").Length == 0)
            return "Rekeningnummer is leeg.";
        if (field("Referentie").Length == 0)
            return "Referentie is leeg.";
        if (!DateOnly.TryParseExact(field("Transactiedatum"), "dd-MM-yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            return $"Transactiedatum '{field("Transactiedatum")}' is geen datum als dd-mm-jjjj.";
        if (field("Valutacode") != "EUR")
            return $"Valutacode '{field("Valutacode")}' is niet EUR.";

        int sign;
        switch (field("CreditDebet"))
        {
            case "Bijschrijvingen": sign = 1; break;
            case "Afschrijvingen": sign = -1; break;
            default: return $"CreditDebet '{field("CreditDebet")}' is niet Bijschrijvingen of Afschrijvingen.";
        }

        var text = field("Bedrag");
        if (!DutchAmount().IsMatch(text)
            || !decimal.TryParse(text.Replace(".", "").Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var amount))
            return $"Bedrag '{text}' is geen bedrag als 1.234,56.";

        transaction = new BankTransaction(
            field("Rekeningnummer"), field("Referentie"), date, sign * amount,
            field("Tegenrekeningnummer"), field("Tegenrekeninghouder"), field("Betaalwijze"), field("Omschrijving"),
            Optional(field("Machtigingsnummer")), Optional(field("Incassant ID")));
        return null;
    }

    private static string? Optional(string value) => value.Length == 0 ? null : value;

    [GeneratedRegex(@"^([0-9]{1,3}(\.[0-9]{3})+|[0-9]+)(,[0-9]{1,2})?\z")]
    private static partial Regex DutchAmount();

    private sealed record Record(int Line, IReadOnlyList<string> Fields, string? Problem);

    private static IEnumerable<Record> Records(string text)
    {
        var fields = new List<string>();
        var field = new StringBuilder();
        string? problem = null;
        var quoted = false;
        var closed = false;
        var line = 1;
        var start = 1;

        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
                continue;

            if (quoted)
            {
                if (c == '"' && i + 1 < text.Length && text[i + 1] == '"')
                {
                    field.Append('"');
                    i++;
                }
                else if (c == '"')
                {
                    quoted = false;
                    closed = true;
                }
                else
                {
                    field.Append(c);
                    if (c == '\n')
                        line++;
                }
            }
            else if (c == ';')
            {
                EndField();
            }
            else if (c == '\n')
            {
                if (fields.Count > 0 || field.Length > 0 || closed)
                {
                    EndField();
                    yield return new Record(start, fields, problem);
                    fields = [];
                    problem = null;
                }

                start = ++line;
            }
            else if (c == '"' && field.Length == 0 && !closed)
            {
                quoted = true;
            }
            else
            {
                if (closed)
                    problem = "Tekst na een afsluitend aanhalingsteken.";
                field.Append(c);
            }
        }

        if (quoted)
            problem = "Een aanhalingsteken wordt niet afgesloten.";
        if (fields.Count > 0 || field.Length > 0 || closed || quoted)
        {
            EndField();
            yield return new Record(start, fields, problem);
        }

        void EndField()
        {
            fields.Add(field.ToString().Trim());
            field.Clear();
            closed = false;
        }
    }
}
