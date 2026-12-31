using System.Globalization;
using System.Text.RegularExpressions;

namespace Pennywise.Core;

public static partial class KnabCsv
{
    private const int ExportLimit = 2000;

    private static readonly string[] Columns =
    [
        "Rekeningnummer", "Transactiedatum", "Valutacode", "CreditDebet", "Bedrag", "Tegenrekeningnummer",
        "Tegenrekeninghouder", "Betaalwijze", "Omschrijving", "Machtigingsnummer", "Incassant ID", "Referentie",
    ];

    internal static bool Looks(IReadOnlyList<string> first) =>
        first is ["KNAB EXPORT", ..] || Columns.Count(first.Contains) >= Columns.Length / 2;

    public static bool Reads(string accountNumber)
    {
        var number = Account.Normalize(accountNumber);
        return !Iban().IsMatch(number) || number[4..8] == "KNAB";
    }

    public static BankStatement Read(TextReader reader)
    {
        var records = CsvRecords.Of(reader.ReadToEnd().TrimStart('\uFEFF'), ';').ToList();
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

        return new BankStatement(transactions, errors, records.Count - 1 >= ExportLimit);
    }

    [GeneratedRegex("^[A-Z]{2}[0-9]{2}[A-Z0-9]{11,30}$")]
    private static partial Regex Iban();

    private static BankStatement Refused(int row, string message, IReadOnlyList<string>? named = null) => new([], [new RowError(row, message, named)], false);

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
}
