using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host;

public sealed record ExpectedTransfer(ExtraTransfer Transfer, string From, string To)
{
    public string What => $"{Dutch.Euro(Transfer.Amount)} from {From} to {To}";
}

public sealed record FillUp(string Owner, long From, string FromName, long To, decimal Amount);

public sealed class ExtraReader(ExtraStore store, TransactionStore transactions)
{
    public IReadOnlyList<ExpectedTransfer> Transfers()
    {
        var moves = store.All();
        if (moves.Count == 0)
            return [];

        var accounts = transactions.Accounts();
        var names = accounts.ToDictionary(account => account.Id, account => account.Name);
        return ExtraMoves.Transfers(moves, transactions.Payments(), accounts)
            .Select(transfer => new ExpectedTransfer(transfer, names[transfer.FromAccountId], names[transfer.ToAccountId]))
            .ToList();
    }

    public static FillUp? FillUpOf(string owner, SavedLine line, IReadOnlyList<SavedLine> lines)
    {
        if (line.State is null || line.There >= 0)
            return null;

        var donor = lines
            .Where(other => other.Id != line.Id && other.ThroughJoint == line.ThroughJoint && other.Extra > 0)
            .OrderByDescending(other => other.Extra)
            .ThenBy(other => other.Name, StringComparer.Ordinal)
            .FirstOrDefault();
        return donor is null
            ? null
            : new FillUp(owner, donor.Id, donor.Name, line.Id, Math.Min(donor.Extra, -line.There));
    }
}

public sealed record MovedRow(DateOnly Date, string Who, string What, string Note, string? Undone,
    IReadOnlyList<long> Ids, int Others);

public sealed record LineExtra(long Id, string Owner, SavedLine? Saved, FillUp? Fill, decimal? NeverBelow, long Seen,
    IReadOnlyList<MovedRow> Moved);
