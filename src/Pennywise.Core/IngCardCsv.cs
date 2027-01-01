using System.Globalization;
using System.Text.RegularExpressions;

namespace Pennywise.Core;

public enum CardRow { Purchase, Refund, Repayment }

public static partial class IngCardCsv
{
    private const string Prefix = "CARD";
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    private static readonly string[] English =
        ["Date", "Name / Description", "Transaction type", "Debit/credit", "Amount (EUR)", "Notifications", "Card number"];

    private static readonly string[] Dutch =
        ["Datum", "Naam / Omschrijving", "Mutatiesoort", "Af Bij", "Bedrag (EUR)", "Mededelingen", "Kaartnummer"];

    public static CardRow? Kind(BankTransaction payment) =>
        payment.Reference.Split(':') is [Prefix, var kind, _, _] && Enum.TryParse<CardRow>(kind, out var row) ? row : null;

    public static bool IsRepayment(BankTransaction payment) => Kind(payment) == CardRow.Repayment;

    public static string Shown(string cardNumber) =>
        string.Join(' ', cardNumber.Chunk(4).Select(four => new string(four)));

    public static string? NumberInName(string fileName) =>
        TwelveDigits().Match(fileName) is { Success: true } found ? found.Value : null;

    internal static bool Looks(IReadOnlyList<string> header) =>
        header.Contains(English[6], Names) || header.Contains(Dutch[6], Names);

    public static BankStatement Read(TextReader reader)
    {
        var text = reader.ReadToEnd().TrimStart('\uFEFF');
        var separator = Looks(CsvRecords.Of(text, ';').FirstOrDefault()?.Fields ?? []) ? ';' : ',';
        var records = CsvRecords.Of(text, separator).ToList();
        if (records.Count == 0)
            return Refused([new RowError(1, "The file is empty.")]);

        var header = records[0];
        var names = header.Fields.Contains(Dutch[6], Names) ? Dutch : English;
        var missing = names.Where(column => !header.Fields.Contains(column, Names)).ToList();
        if (missing.Count > 0)
            return Refused([new RowError(header.Line,
                $"This is not a full export of an ING credit card. {missing.Count} " +
                $"{(missing.Count == 1 ? "column is" : "columns are")} missing.",
                missing)]);

        var positions = names.Select(name => header.Fields.ToList().FindIndex(field => Names.Equals(field, name))).ToList();
        var rows = new List<BankTransaction>();
        var numbers = new SortedSet<string>(StringComparer.Ordinal);
        var alike = new Dictionary<string, int>();
        var errors = new List<RowError>();
        foreach (var record in records.Skip(1))
        {
            var problem = record.Problem ?? (record.Fields.Count == header.Fields.Count
                ? null
                : $"{record.Fields.Count} fields instead of {header.Fields.Count}.");
            if (problem is null)
            {
                string Field(int column) => record.Fields[positions[column]];
                problem = Payment(Field, names, out var payment, out var number, out var kind);
                if (payment is not null)
                {
                    if (number.Length > 0)
                        numbers.Add(number);
                    var content = IngKey.Hash(Field(0), payment.Amount.ToString("0.00", CultureInfo.InvariantCulture),
                        Field(1), Field(5), number);
                    var nth = alike[content] = alike.GetValueOrDefault(content) + 1;
                    rows.Add(payment with { Reference = string.Create(CultureInfo.InvariantCulture,
                        $"{Prefix}:{kind}:{content}:{nth}") });
                }
            }

            if (problem is not null)
                errors.Add(new RowError(record.Line, $"Line {record.Line}: {problem}"));
        }

        if (errors.Count > 0)
            return Refused(errors);

        rows.Reverse();
        return new BankStatement(rows, [], false) { CardNumbers = numbers.ToList() };
    }

    private static BankStatement Refused(IReadOnlyList<RowError> errors) => new([], errors, false) { CardNumbers = [] };

    private static string? Payment(Func<int, string> field, string[] names,
        out BankTransaction? payment, out string number, out CardRow kind)
    {
        (payment, number, kind) = (null, "", CardRow.Purchase);
        if (!DateOnly.TryParseExact(field(0), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            return $"“{names[0]}” is '{field(0)}', not a date as yyyy-mm-dd.";

        int sign;
        switch (field(3))
        {
            case "Debit" or "Af": sign = -1; break;
            case "Credit" or "Bij": sign = 1; break;
            default: return $"“{names[3]}” is '{field(3)}', not “Debit”, “Credit”, “Af” or “Bij”.";
        }

        if (!PointAmount().IsMatch(field(4))
            || !decimal.TryParse(field(4).Replace(",", ""), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture,
                out var amount))
            return $"“{names[4]}” is '{field(4)}', not an amount as 1,234.56.";

        number = Account.Normalize(field(6));
        if (number.Length > 0 && !Masked().IsMatch(number))
            return $"“{names[6]}” is not a card number as 1234 **** **** 5678.";

        kind = sign < 0 ? CardRow.Purchase : number.Length > 0 ? CardRow.Refund : CardRow.Repayment;
        var name = kind == CardRow.Repayment ? field(1) : IngCsv.WithoutPlace(field(1));
        payment = new BankTransaction("", "", date, sign * amount, "", name, field(2), field(5), null, null);
        return null;
    }

    [GeneratedRegex(@"^([0-9]{1,3}(,[0-9]{3})+|[0-9]+)(\.[0-9]{1,2})?\z")]
    private static partial Regex PointAmount();

    [GeneratedRegex(@"^[0-9]{4}\*{8}[0-9]{4}\z")]
    private static partial Regex Masked();

    [GeneratedRegex("(?<![0-9])[0-9]{12}(?![0-9])")]
    private static partial Regex TwelveDigits();
}
