namespace Pennywise.Core;

public sealed record ExtraMove(long Id, long Step, DateOnly Date, long LineId, long? ToLineId, long? FromAccountId,
    long? ToAccountId, decimal Amount, string UserId, string Note, DateOnly WaitsFrom, bool Done = false,
    DateOnly? UndoneOn = null, string? UndoneBy = null);

public sealed record ExtraTransfer(long Step, long FromAccountId, long ToAccountId, decimal Amount, DateOnly Date,
    DateOnly WaitsFrom, IReadOnlyList<long> MoveIds, IReadOnlyList<long> PaymentIds, DateOnly? SeenOn, bool Done, bool Undone)
{
    public bool Pending => SeenOn is null && !Done && !Undone;

    public bool Late(DateOnly today) => Pending && today.DayNumber - WaitsFrom.DayNumber > ExtraMoves.WaitDays;
}

public static class ExtraMoves
{
    public const int WaitDays = 14;

    public static ILookup<long, (DateOnly Date, decimal Amount)> PerLine(IReadOnlyList<ExtraMove> moves) => moves
        .SelectMany(Changes)
        .ToLookup(change => change.LineId, change => (change.Date, change.Amount));

    public static IReadOnlyList<ExtraTransfer> Transfers(IReadOnlyList<ExtraMove> moves, IReadOnlyList<Payment> payments,
        IReadOnlyList<Account> accounts)
    {
        var numbers = accounts.ToDictionary(account => account.Id, account => Account.Normalize(account.Number));
        var claimed = new HashSet<long>();
        var transfers = new List<ExtraTransfer>();
        foreach (var same in moves
            .Where(move => move is { FromAccountId: not null, ToAccountId: not null })
            .GroupBy(move => (move.Step, From: move.FromAccountId!.Value, To: move.ToAccountId!.Value))
            .OrderBy(group => group.All(move => move.UndoneOn is not null))
            .ThenBy(group => group.First().Date)
            .ThenBy(group => group.Key.Step))
        {
            var (step, from, to) = same.Key;
            var amount = same.Sum(move => move.Amount);
            var date = same.Min(move => move.Date);
            var waits = same.Max(move => move.WaitsFrom);
            var undone = same.All(move => move.UndoneOn is not null);
            var last = waits.AddDays(WaitDays);
            if (undone && same.Max(move => move.UndoneOn!.Value) is var undoneOn && undoneOn < last)
            {
                last = undoneOn;
            }

            var found = new List<Payment>();
            foreach (var (account, other, signed) in new[] { (from, to, -amount), (to, from, amount) })
            {
                var payment = payments
                    .Where(payment => payment.AccountId == account
                        && payment.Transaction.Amount == signed
                        && payment.Transaction.Date >= date
                        && payment.Transaction.Date <= last
                        && !claimed.Contains(payment.Id)
                        && Between(payment, other, numbers.GetValueOrDefault(other)))
                    .OrderBy(payment => payment.Transaction.Date)
                    .ThenBy(payment => payment.Id)
                    .FirstOrDefault();
                if (payment is not null)
                {
                    claimed.Add(payment.Id);
                    found.Add(payment);
                }
            }

            transfers.Add(new ExtraTransfer(step, from, to, amount, date, waits,
                same.Select(move => move.Id).ToList(), found.Select(payment => payment.Id).ToList(),
                found.Count == 0 ? null : found.Min(payment => payment.Transaction.Date),
                same.All(move => move.Done), undone));
        }

        return transfers.OrderBy(transfer => transfer.Date).ThenBy(transfer => transfer.Step).ToList();
    }

    public static IReadOnlySet<long> Claimed(IReadOnlyList<ExtraMove> moves, IReadOnlyList<Payment> payments,
        IReadOnlyList<Account> accounts) =>
        Transfers(moves, payments, accounts).SelectMany(transfer => transfer.PaymentIds).ToHashSet();

    private static IEnumerable<(long LineId, DateOnly Date, decimal Amount)> Changes(ExtraMove move)
    {
        yield return (move.LineId, move.Date, -move.Amount);
        if (move.ToLineId is { } to)
        {
            yield return (to, move.Date, move.Amount);
        }

        if (move.UndoneOn is not { } undone)
        {
            yield break;
        }

        yield return (move.LineId, undone, move.Amount);
        if (move.ToLineId is { } back)
        {
            yield return (back, undone, -move.Amount);
        }
    }

    private static bool Between(Payment payment, long other, string? number) =>
        payment.Parts.Any(part => part.OtherAccountId == other && part.LineId is null)
        || Account.Normalize(payment.Transaction.CounterAccount) == number;
}
