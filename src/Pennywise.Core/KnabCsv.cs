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

    public static bool Reads(string accountNumber)
    {
        var number = Account.Normalize(accountNumber);
        return !Iban().IsMatch(number) || number[4..8] == "KNAB";
    }

    public static KnabResult Read(TextReader reader)
    {
        var records = Records(reader.ReadToEnd().TrimStart('\uFEFF')).ToList();
        if (records is [{ Fields: ["KNAB EXPORT", ..] }, ..])
            records.RemoveAt(0);
        if (records.Count == 0)
            return Refused(1, "The file is empty.");

        var header = records[0];
        var positions = new Dictionary<string, int>();
        for (var i = 0; i < header.Fields.Count; i++)
            positions.TryAdd(header.Fields[i], i);
        var missing = Columns.Where(column => !positions.ContainsKey(column)).ToList();
        if (missing.Count > 0)
            return Refused(header.Line,
                $"This is not a full export of Knab. {missing.Count} {(missing.Count == 1 ? "column is" : "columns are")} missing.",
                missing);

        var named = header.Fields.Count;
        while (header.Fields[named - 1].Length == 0)
            named--;

        var transactions = new List<BankTransaction>();
        var errors = new List<RowError>();
        foreach (var record in records.Skip(1))
        {
            var problem = record.Problem ?? Shape(record.Fields, named);
            if (problem is null)
            {
                string Field(string column) => record.Fields[positions[column]];
                problem = Transaction(Field, out var transaction);
                if (transaction is not null)
                    transactions.Add(transaction);
            }

            if (problem is not null)
                errors.Add(new RowError(record.Line, $"Line {record.Line}: {problem}"));
        }

        return new KnabResult(transactions, errors, records.Count - 1 >= ExportLimit);
    }

    [GeneratedRegex("^[A-Z]{2}[0-9]{2}[A-Z0-9]{11,30}$")]
    private static partial Regex Iban();

    private static KnabResult Refused(int row, string message, IReadOnlyList<string>? named = null) => new([], [new RowError(row, message, named)], false);

    private static string? Shape(IReadOnlyList<string> fields, int expected) =>
        fields.Count < expected || fields.Skip(expected).Any(field => field.Length > 0)
            ? $"{fields.Count} fields instead of {expected}."
            : null;

    private static string? Transaction(Func<string, string> field, out BankTransaction? transaction)
    {
        transaction = null;
        if (field("Rekeningnummer").Length == 0)
            return "“Rekeningnummer” is empty.";
        if (field("Referentie").Length == 0)
            return "“Referentie” is empty.";
        if (!DateOnly.TryParseExact(field("Transactiedatum"), "dd-MM-yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            return $"“Transactiedatum” is '{field("Transactiedatum")}', not a date as dd-mm-yyyy.";
        if (field("Valutacode") != "EUR")
            return $"“Valutacode” is '{field("Valutacode")}', not EUR.";

        int sign;
        switch (field("CreditDebet"))
        {
            case "Bijschrijvingen": sign = 1; break;
            case "Afschrijvingen": sign = -1; break;
            default: return $"“CreditDebet” is '{field("CreditDebet")}', not “Bijschrijvingen” or “Afschrijvingen”.";
        }

        var text = field("Bedrag");
        if (!DutchAmount().IsMatch(text)
            || !decimal.TryParse(text.Replace(".", "").Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var amount))
            return $"“Bedrag” is '{text}', not an amount as 1.234,56.";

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
        var position = 0;
        var line = 1;
        while (position < text.Length)
        {
            var (fields, problem, end, secondLine) = Next(text, position);
            if (problem is not null && secondLine is not null)
                end = secondLine.Value;
            if (fields.Count > 0)
                yield return new Record(line, fields, problem);
            line += text.AsSpan(position, end - position).Count('\n');
            position = end;
        }
    }

    private static (IReadOnlyList<string> Fields, string? Problem, int End, int? SecondLine) Next(string text, int position)
    {
        var fields = new List<string>();
        var field = new StringBuilder();
        string? problem = null;
        int? secondLine = null;
        var quoted = false;
        var closed = false;
        var i = position;

        for (; i < text.Length; i++)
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
                        secondLine ??= i + 1;
                }
            }
            else if (c == ';')
            {
                EndField();
            }
            else if (c == '\n')
            {
                i++;
                break;
            }
            else if (c == '"' && field.Length == 0 && !closed)
            {
                quoted = true;
            }
            else
            {
                if (closed)
                    problem = "There is text after a closing quotation mark.";
                field.Append(c);
            }
        }

        if (quoted)
            problem = "A quotation mark is not closed.";
        if (fields.Count > 0 || field.Length > 0 || closed || quoted)
            EndField();
        return (fields, problem, i, secondLine);

        void EndField()
        {
            fields.Add(field.ToString().Trim());
            field.Clear();
            closed = false;
        }
    }
}
