namespace Pennywise.Core;

public sealed record Lane(long AccountId, bool Wide);

public sealed record TimelinePayment(long Id, long AccountId, DateOnly Date, decimal Amount, long? OtherAccountId);

public sealed record TimelineItem(long PaymentId, int Lane, DateOnly Date, decimal Amount, long? OtherAccountId)
{
    public IReadOnlyList<long> PaymentIds { get; init; } = [PaymentId];
}

public sealed record TimelineLeg(int Lane, decimal Amount, DateOnly Date, IReadOnlyList<long> PaymentIds);

public abstract record TimelineRow(DateOnly Date)
{
    public abstract IEnumerable<long> PaymentIds { get; }

    public abstract long LastDrawn { get; }
}

public sealed record PaymentsRow(DateOnly Date, IReadOnlyList<TimelineItem> Items) : TimelineRow(Date)
{
    public override IEnumerable<long> PaymentIds => Items.SelectMany(item => item.PaymentIds);

    public override long LastDrawn => Items[^1].PaymentId;
}

public sealed record MovesRow(DateOnly Date, int From, IReadOnlyList<TimelineLeg> Legs) : TimelineRow(Date)
{
    public decimal Total => Legs.Sum(leg => leg.Amount);

    public override IEnumerable<long> PaymentIds => Legs.SelectMany(leg => leg.PaymentIds);

    public override long LastDrawn => Legs[^1].PaymentIds[0];
}

public sealed record Timeline(IReadOnlyList<TimelineRow> Rows, IReadOnlyList<long> LeftOut)
{
    public const int MostDaysApart = 3;

    private sealed record Move(long From, long To, DateOnly Date, decimal Amount, IReadOnlyList<long> Ids);

    public static long? OtherAccount(Payment payment, IReadOnlyList<Account> accounts)
    {
        if (payment.ToDo)
            return null;

        var counter = Account.Normalize(payment.Transaction.CounterAccount);
        var named = accounts.FirstOrDefault(account => account.Id != payment.AccountId
            && counter.Length > 0 && Account.Normalize(account.Number) == counter);
        if (named is not null)
            return named.Id;

        var others = payment.Parts.Select(part => part.OtherAccountId).Distinct().ToList();
        return others is [{ } only] && only != payment.AccountId ? only : null;
    }

    public static int Size(decimal amount) => Math.Abs(amount) switch
    {
        < 100m => 1,
        < 700m => 2,
        _ => 3,
    };

    public static Timeline Of(
        IReadOnlyList<Lane> lanes, IReadOnlyList<TimelinePayment> payments, IReadOnlyList<Linked>? links = null)
    {
        var lane = lanes.Select((found, index) => (found.AccountId, index)).ToDictionary(found => found.AccountId, found => found.index);
        var items = new List<TimelineItem>();
        var moves = new List<(Move Move, int From, int To)>();
        var leftOut = new List<long>();

        foreach (var payment in payments.Where(payment => payment.OtherAccountId is null))
        {
            if (lane.TryGetValue(payment.AccountId, out var at))
                items.Add(new TimelineItem(payment.Id, at, payment.Date, payment.Amount, null));
            else
                leftOut.Add(payment.Id);
        }

        foreach (var move in Paired(payments.Where(payment => payment.OtherAccountId is not null)))
        {
            var from = lane.TryGetValue(move.From, out var source) ? source : (int?)null;
            var to = lane.TryGetValue(move.To, out var target) ? target : (int?)null;
            if (from is { } a && to is { } b)
                moves.Add((move, a, b));
            else if (from is { } only)
                items.Add(Stub(move, move.Ids[0], only, -move.Amount, move.To));
            else if (to is { } reached)
                items.Add(Stub(move, move.Ids[^1], reached, move.Amount, move.From));
            else
                leftOut.AddRange(move.Ids);
        }

        var rows = new List<TimelineRow>();
        var dates = items.Select(item => item.Date).Concat(moves.Select(move => move.Move.Date)).Distinct()
            .OrderByDescending(date => date);
        foreach (var date in dates)
        {
            var today = items.Where(item => item.Date == date).ToList();
            rows.AddRange(Beside(date, today.Where(item => item.Amount > 0)));
            rows.AddRange(Bundles(date, moves.Where(move => move.Move.Date == date).ToList()));
            rows.AddRange(Beside(date, today.Where(item => item.Amount <= 0)));
        }

        Together(rows, links ?? []);
        return new Timeline(rows, leftOut);
    }

    public Timeline Latest(int months, long? holding = null, HouseholdMonths? household = null)
    {
        var calendar = household ?? HouseholdMonths.Calendar;
        var all = Rows.Select(row => calendar.Of(row.Date)).Distinct().ToList();
        var shown = Math.Max(1, months);
        if (holding is { } id && Rows.FirstOrDefault(row => row.PaymentIds.Contains(id)) is { } held)
            shown = Math.Max(shown, all.IndexOf(calendar.Of(held.Date)) + 1);

        var kept = all.Take(shown).ToHashSet();
        return this with { Rows = Rows.Where(row => kept.Contains(calendar.Of(row.Date))).ToList() };
    }

    public static decimal? Balance(IReadOnlyList<Balance> typed, AccountHistory history, DateOnly date)
    {
        var known = history.Payments.Concat(history.Seen).Select(movement => movement.Date).ToList();
        if (known.Count == 0 || (date < known.Min() && typed.All(balance => balance.Date > date)))
            return null;

        return BalanceCount.On(typed, history, date)?.Amount;
    }

    private static TimelineItem Stub(Move move, long shown, int lane, decimal amount, long other) =>
        new(shown, lane, move.Date, amount, other) { PaymentIds = move.Ids };

    private static IEnumerable<Move> Paired(IEnumerable<TimelinePayment> moved)
    {
        var sides = moved.Select(payment => (
            Payment: payment,
            From: payment.Amount < 0 ? payment.AccountId : payment.OtherAccountId!.Value,
            To: payment.Amount < 0 ? payment.OtherAccountId!.Value : payment.AccountId));

        foreach (var same in sides.GroupBy(side => (side.From, side.To, Amount: Math.Abs(side.Payment.Amount))))
        {
            var (from, to, amount) = same.Key;
            var sent = Ordered(same.Where(side => side.Payment.Amount < 0).Select(side => side.Payment));
            var received = Ordered(same.Where(side => side.Payment.Amount >= 0).Select(side => side.Payment));
            var (i, j) = (0, 0);
            while (i < sent.Count || j < received.Count)
            {
                var apart = i < sent.Count && j < received.Count
                    ? received[j].Date.DayNumber - sent[i].Date.DayNumber
                    : (int?)null;
                if (apart is { } days && Math.Abs(days) <= MostDaysApart)
                {
                    var later = days > 0 ? received[j].Date : sent[i].Date;
                    yield return new Move(from, to, later, amount, [sent[i++].Id, received[j++].Id]);
                }
                else if (j >= received.Count || apart > 0)
                {
                    yield return new Move(from, to, sent[i].Date, amount, [sent[i++].Id]);
                }
                else
                {
                    yield return new Move(from, to, received[j].Date, amount, [received[j++].Id]);
                }
            }
        }
    }

    private static List<TimelinePayment> Ordered(IEnumerable<TimelinePayment> payments) =>
        payments.OrderBy(payment => payment.Date).ThenBy(payment => payment.Id).ToList();

    private static IEnumerable<PaymentsRow> Beside(DateOnly date, IEnumerable<TimelineItem> items)
    {
        var stacks = items.GroupBy(item => item.Lane)
            .OrderBy(lane => lane.Key)
            .Select(lane => lane.OrderByDescending(item => item.PaymentId).ToList())
            .ToList();
        var high = stacks.Select(stack => stack.Count).DefaultIfEmpty().Max();
        for (var level = 0; level < high; level++)
            yield return new PaymentsRow(date, stacks.Where(stack => stack.Count > level).Select(stack => stack[level]).ToList());
    }

    private static IEnumerable<MovesRow> Bundles(DateOnly date, IReadOnlyList<(Move Move, int From, int To)> moves)
    {
        foreach (var source in moves.GroupBy(move => move.From).OrderBy(source => source.Key))
        {
            var rounds = source
                .GroupBy(move => move.To)
                .SelectMany(target => target.OrderByDescending(move => move.Move.Ids[0]).Select((move, round) => (move, round)))
                .GroupBy(found => found.round, found => found.move)
                .OrderBy(round => round.Key);
            foreach (var round in rounds)
            {
                yield return new MovesRow(date, source.Key, round
                    .OrderByDescending(move => Math.Abs(move.To - move.From))
                    .ThenBy(move => move.To)
                    .Select(move => new TimelineLeg(move.To, move.Move.Amount, move.Move.Date, move.Move.Ids))
                    .ToList());
            }
        }
    }

    private static void Together(List<TimelineRow> rows, IReadOnlyList<Linked> links)
    {
        foreach (var link in links.DistinctBy(link => link.PaymentId))
        {
            var move = rows.OfType<MovesRow>().FirstOrDefault(row => row.PaymentIds.Contains(link.TransferId));
            var holder = rows.OfType<PaymentsRow>().FirstOrDefault(row => row.PaymentIds.Contains(link.PaymentId));
            if (move is null || holder is null)
                continue;

            var item = holder.Items.First(item => item.PaymentIds.Contains(link.PaymentId));
            var left = holder.Items.Where(other => other != item).ToList();
            var at = rows.IndexOf(holder);
            if (left.Count == 0)
                rows.RemoveAt(at);
            else
                rows[at] = holder with { Items = left };
            rows.Insert(rows.IndexOf(move) + 1, new PaymentsRow(move.Date, [item]));
        }
    }
}

public static class GroupColours
{
    public const int Most = 6;

    public static IReadOnlyDictionary<string, int> Of(IReadOnlyList<BudgetLine> lines, DateOnly today) => lines
        .GroupBy(line => line.Group)
        .Select(group => (Group: group.Key, PerYear: group.Sum(line => line.PerYear(today))))
        .Where(group => group.PerYear > 0)
        .OrderByDescending(group => group.PerYear)
        .ThenBy(group => group.Group, StringComparer.Ordinal)
        .Take(Most)
        .Select((group, index) => (group.Group, Colour: index + 1))
        .ToDictionary(group => group.Group, group => group.Colour);
}
