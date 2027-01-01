namespace Pennywise.Core;

public sealed record StatementBalance(string Account, DateOnly Date, decimal Amount);

public sealed record BankStatement(IReadOnlyList<BankTransaction> Transactions, IReadOnlyList<RowError> Errors, bool MayBeCutOff)
{
    public IReadOnlyList<StatementBalance> Balances { get; init; } = [];

    public string Bank { get; init; } = "Knab";

    public IReadOnlyList<string>? CardNumbers { get; init; }
}

public static class BankFile
{
    public static bool Reads(string accountNumber) =>
        IngCsv.Reads(accountNumber) || (KnabCsv.Reads(accountNumber) && !IngCsv.IsSavingsNumber(accountNumber));

    public static BankStatement Read(TextReader reader)
    {
        var text = reader.ReadToEnd().TrimStart('\uFEFF');
        if (IngCardCsv.Looks(First(text, ';')) || IngCardCsv.Looks(First(text, ',')))
            return IngCardCsv.Read(new StringReader(text)) with { Bank = "ING" };
        if (IngCsv.Looks(First(text, ';')) || IngCsv.Looks(First(text, ',')))
            return IngCsv.Read(new StringReader(text)) with { Bank = "ING" };

        var first = First(text, ';');
        return first.Count == 0 || KnabCsv.Looks(first)
            ? KnabCsv.Read(new StringReader(text))
            : new BankStatement([], [new RowError(1, "Pennywise does not know this file. It reads the export of Knab and of ING.")], false);
    }

    private static IReadOnlyList<string> First(string text, char separator) =>
        CsvRecords.Of(text, separator).FirstOrDefault()?.Fields ?? [];
}
