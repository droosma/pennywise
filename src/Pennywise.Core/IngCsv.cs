using System.Globalization;
using System.Text.RegularExpressions;

namespace Pennywise.Core;

public static partial class IngCsv
{
    private const int Required = 9;
    private const string CardPayment = "BA";
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    private static readonly string[] English =
    [
        "Date", "Name / Description", "Account", "Counterparty", "Code", "Debit/credit", "Amount (EUR)",
        "Transaction type", "Notifications", "Resulting balance", "Tag",
    ];

    private static readonly string[] Dutch =
    [
        "Datum", "Naam / Omschrijving", "Rekening", "Tegenrekening", "Code", "Af Bij", "Bedrag (EUR)",
        "Mutatiesoort", "Mededelingen", "Saldo na mutatie", "Tag",
    ];

    private static readonly string[] FirstWordsOfPlaces = ["DEN", "DE", "'S", "SINT", "ST", "ST.", "OUD", "NIEUW"];

    private static readonly string[] MiddleWordsOfPlaces = ["AAN", "BIJ", "OP", "VAN"];

    public static bool Reads(string accountNumber)
    {
        var number = Account.Normalize(accountNumber);
        return number.Length == 18 && number[4..8] == "INGB";
    }

    internal static bool IsSavingsNumber(string accountNumber) => SavingsNumber().IsMatch(Account.Normalize(accountNumber));

    internal static bool Looks(IReadOnlyList<string> header) =>
        new[] { English, Dutch }.Any(names => Has(header, names[1]) || Has(header, names[5]));

    private static bool Has(IReadOnlyList<string> header, string name) => header.Contains(name, Names);

    public static BankStatement Read(TextReader reader)
    {
        var text = reader.ReadToEnd().TrimStart('\uFEFF');
        var separator = Looks(CsvRecords.Of(text, ';').FirstOrDefault()?.Fields ?? []) ? ';' : ',';
        var records = CsvRecords.Of(text, separator).ToList();
        if (records.Count == 0)
            return Refused([new RowError(1, "The file is empty.")]);

        var header = records[0];
        var names = Has(header.Fields, Dutch[0]) || Has(header.Fields, Dutch[5]) ? Dutch : English;
        var missing = names.Take(Required).Where(column => !Has(header.Fields, column)).ToList();
        if (missing.Count > 0)
            return Refused([new RowError(header.Line,
                $"This is not a full export of ING. {missing.Count} {(missing.Count == 1 ? "column is" : "columns are")} missing.",
                missing)]);

        var positions = names.Select(name => header.Fields.ToList().FindIndex(field => Names.Equals(field, name))).ToList();
        var hasBalance = positions[9] >= 0;
        var rows = new List<(int Line, BankTransaction Payment, string Content, decimal? Balance)>();
        var errors = new List<RowError>();
        foreach (var record in records.Skip(1))
        {
            var problem = record.Problem ?? (record.Fields.Count == header.Fields.Count
                ? null
                : $"{record.Fields.Count} fields instead of {header.Fields.Count}.");
            if (problem is null)
            {
                string Field(int column) => record.Fields[positions[column]];
                problem = Payment(Field, names, hasBalance, out var payment, out var content, out var balance);
                if (payment is not null)
                    rows.Add((record.Line, payment, content, balance));
            }

            if (problem is not null)
                errors.Add(Error(record.Line, problem));
        }

        if (errors.Count == 0 && hasBalance)
            errors.AddRange(rows.GroupBy(row => row.Payment.Account).SelectMany(account => account
                .Zip(account.Skip(1))
                .Where(pair => pair.First.Balance != pair.Second.Balance + pair.First.Payment.Amount)
                .Select(pair => Error(pair.First.Line, $"“{names[9]}” does not follow from the row before it in time."))));
        if (errors.Count > 0)
            return Refused(errors.OrderBy(error => error.Row).ToList());

        rows.Reverse();
        return new BankStatement(Keyed(rows), [], false)
        {
            Balances = !hasBalance ? [] : rows
                .GroupBy(row => (row.Payment.Account, row.Payment.Date))
                .Select(day => day.Last())
                .Select(last => new StatementBalance(last.Payment.Account, last.Payment.Date, last.Balance!.Value))
                .ToList(),
        };
    }

    private static List<BankTransaction> Keyed(IReadOnlyList<(int Line, BankTransaction Payment, string Content, decimal? Balance)> oldestFirst)
    {
        var alike = new Dictionary<string, int>();
        var withBalance = new Dictionary<(string, decimal?), int>();
        return oldestFirst.Select(row =>
        {
            var nth = alike[row.Content] = alike.GetValueOrDefault(row.Content) + 1;
            var same = (row.Content, row.Balance);
            var nthWithBalance = withBalance[same] = withBalance.GetValueOrDefault(same) + 1;
            return row.Payment with { Reference = new IngKey(row.Content, nth, nthWithBalance, row.Balance).Reference };
        }).ToList();
    }

    private static BankStatement Refused(IReadOnlyList<RowError> errors) => new([], errors, false);

    private static RowError Error(int line, string problem) => new(line, $"Line {line}: {problem}");

    private static string? Payment(Func<int, string> field, string[] names, bool hasBalance,
        out BankTransaction? payment, out string content, out decimal? balance)
    {
        (payment, content, balance) = (null, "", null);
        var account = Account.Normalize(field(2));
        if (account.Length == 0)
            return $"“{names[2]}” is empty.";
        if (!DateOnly.TryParseExact(field(0), "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            return $"“{names[0]}” is '{field(0)}', not a date as yyyymmdd.";

        int sign;
        switch (field(5))
        {
            case "Debit" or "Af": sign = -1; break;
            case "Credit" or "Bij": sign = 1; break;
            default: return $"“{names[5]}” is '{field(5)}', not “Debit”, “Credit”, “Af” or “Bij”.";
        }

        if (Amount(field(6)) is not { } amount || amount < 0)
            return $"“{names[6]}” is '{field(6)}', not an amount as 1234,56.";
        if (hasBalance && (balance = Amount(field(9))) is null)
            return $"“{names[9]}” is '{field(9)}', not an amount as 1234,56.";

        var said = Said.In(field(8));
        var counter = Account.Normalize(field(3).Length > 0 ? field(3) : said.Value("IBAN") ?? "");
        var name = field(1);
        var description = said.Description;
        var toSavings = false;
        if (counter.Length == 0)
        {
            if (Savings().Match(name) is { Success: true } inName)
            {
                counter = inName.Groups["number"].Value.ToUpperInvariant();
                var rest = name.Remove(inName.Index, inName.Length).Trim();
                name = inName.Groups["account"].Value;
                description = Without(description);
                description = description.Length > 0 ? description : rest;
                toSavings = true;
            }
            else if (Savings().Match(description) is { Success: true } inText)
            {
                counter = inText.Groups["number"].Value.ToUpperInvariant();
                name = inText.Groups["account"].Value;
                description = Without(description);
                toSavings = true;
            }
        }

        content = IngKey.Hash(account, field(0), (sign * amount).ToString("0.00", CultureInfo.InvariantCulture),
            toSavings ? "" : name, counter,
            description, said.Value("Mandate") ?? "", said.Value("Creditor") ?? "", said.Value("Reference") ?? "",
            Digits().Replace(said.Value("Time") ?? "", ""), said.Value("Term") ?? "", said.Value("Transaction") ?? "");
        payment = new BankTransaction(account, "", date, sign * amount, counter,
            field(4) == CardPayment ? WithoutPlace(name) : name,
            field(4) == CardPayment && Events.ForeignCountryOf(name) is { } country ? $"{field(7)} {country}" : field(7), description,
            said.Value("Mandate"), said.Value("Creditor"));
        return null;
    }

    private static string Without(string description) => Savings().Replace(description, "").Trim();

    private static decimal? Amount(string text) =>
        DutchAmount().IsMatch(text)
        && decimal.TryParse(text.Replace(".", "").Replace(',', '.'),
            NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var amount)
            ? amount
            : null;

    internal static string WithoutPlace(string name)
    {
        var apart = Columns().Split(name);
        if (apart.Length > 1)
            return apart[0];

        var words = name.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (words is [.., "NLD" or "NL"] && words.Count > 2)
            words.RemoveRange(words.Count - 2, 2);
        else if (words.Count > 1 && name.Any(char.IsLower)
            && words[^1].Count(char.IsLetter) > 2 && !words[^1].Any(char.IsLower))
            words.RemoveAt(words.Count - 1);
        else
            return string.Join(' ', words);

        RemoveStartOfPlace(words);
        return string.Join(' ', words);
    }

    private static void RemoveStartOfPlace(List<string> words)
    {
        while (words.Count > 1)
        {
            if (FirstWordsOfPlaces.Contains(words[^1]))
                words.RemoveAt(words.Count - 1);
            else if (words.Count > 2 && MiddleWordsOfPlaces.Contains(words[^1]))
                words.RemoveRange(words.Count - 2, 2);
            else
                return;
        }
    }

    private sealed record Said(string Description, IReadOnlyDictionary<string, string> Values)
    {
        public string? Value(string label) => Values.GetValueOrDefault(label) is { Length: > 0 } value ? value : null;

        public static Said In(string text)
        {
            var labels = Label().Matches(text)
                .Select(match => (Match: match, Kind: match.Groups.Keys.Skip(1).First(key => match.Groups[key].Success)))
                .Where(found => Fits(found.Kind, text[(found.Match.Index + found.Match.Length)..]))
                .ToList();
            var description = labels.FindIndex(found => found.Kind == "Description");
            if (description >= 0)
            {
                var after = description + 1;
                labels.RemoveRange(after, EndOfDescription(labels.Select(found => found.Kind).ToList(), after) - after);
            }

            var values = new Dictionary<string, string>();
            for (var i = 0; i < labels.Count; i++)
            {
                var start = labels[i].Match.Index + labels[i].Match.Length;
                var end = i + 1 < labels.Count ? labels[i + 1].Match.Index : text.Length;
                var value = text[start..end].Trim();
                values.TryAdd(labels[i].Kind,
                    labels[i].Kind is "IBAN" or "Creditor" or "Mandate" ? value.Split((char[]?)null, 2)[0] : value);
            }

            var free = labels.Count == 0 ? text : text[..labels[0].Match.Index];
            return new Said((values.GetValueOrDefault("Description") ?? free).Trim(), values);
        }

        private static int EndOfDescription(List<string> kinds, int from)
        {
            foreach (var kind in new[] { "IBAN", "Reference" })
            {
                if (kinds.LastIndexOf(kind) is var found && found >= from)
                    return found;
            }

            return new[] { "Mandate", "Creditor", "Time", "ValueDate" }
                .Select(kind => kinds.LastIndexOf(kind))
                .Where(found => found >= from)
                .DefaultIfEmpty(kinds.Count)
                .Min();
        }

        private static bool Fits(string label, string next) => label switch
        {
            "IBAN" => IbanValue().IsMatch(next),
            "Creditor" => IbanValue().IsMatch(next),
            "Time" or "ValueDate" => DateValue().IsMatch(next),
            "Card" => next.Length > 0 && char.IsAsciiDigit(next[0]),
            "Mandate" or "Term" or "Reference" or "Transaction" => CodeValue().IsMatch(next),
            "Name" or "OtherParty" => next.Length > 0 && !char.IsLower(next[0]),
            _ => true,
        };
    }

    [GeneratedRegex(@"(?<!\S)(?:(?<Name>Name|Naam)|(?<Description>Description|Omschrijving)|(?<IBAN>IBAN)|" +
        @"(?<Reference>Reference|Kenmerk)|(?<Mandate>Mandate ID|Machtiging ID)|(?<Creditor>Creditor ID|Incassant ID)|" +
        @"(?<Time>Date/time|Datum/Tijd)|(?<ValueDate>Value date|Valutadatum)|(?<Card>Card sequence no\.?|Card no|Pasvolgnr)|(?<Term>Term)|" +
        @"(?<Transaction>Transaction|Transactie)|" +
        @"(?<OtherParty>Other party)):\s*")]
    private static partial Regex Label();

    [GeneratedRegex(@"^[A-Z]{2}[0-9]{2}[A-Z0-9]{3,}(?!\S)")]
    private static partial Regex IbanValue();

    [GeneratedRegex(@"^(?:[0-9]{2}[-/][0-9]{2}[-/][0-9]{4}|[0-9]{8})")]
    private static partial Regex DateValue();

    [GeneratedRegex(@"^(?:\S*[0-9]|NOTPROVIDED)")]
    private static partial Regex CodeValue();

    [GeneratedRegex(@"\b(?:To|From|Naar|Van)\s+(?<account>(?:\p{L}+\s+){0,2}\p{L}*(?:spaarrekening|renterekening|savings account))\s+(?<number>[A-Z][0-9]{8})\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Savings();

    [GeneratedRegex(@"^[A-Z][0-9]{8}\z")]
    private static partial Regex SavingsNumber();

    [GeneratedRegex(@"^-?([0-9]{1,3}(\.[0-9]{3})+|[0-9]+)(,[0-9]{1,2})?\z")]
    private static partial Regex DutchAmount();

    [GeneratedRegex("[^0-9]")]
    private static partial Regex Digits();

    [GeneratedRegex(@"\s{2,}")]
    private static partial Regex Columns();
}
