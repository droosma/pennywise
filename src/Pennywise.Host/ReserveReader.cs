using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host;

public sealed record DepositOutlook(DepositMonth Now, DepositMonth Next, DateOnly Date, DateOnly NextStart,
    HouseholdMonths? Months = null)
{
    public bool Differs => Now.Total != Next.Total
        || !Now.Shares.Select(share => (share.Owner, share.PerMonth))
            .SequenceEqual(Next.Shares.Select(share => (share.Owner, share.PerMonth)))
        || !Now.Own.Select(costs => (costs.Owner, costs.PerMonth))
            .SequenceEqual(Next.Own.Select(costs => (costs.Owner, costs.PerMonth)));
}

public sealed record SetAside(decimal Held, decimal FullYear, ReserveStart? Known, bool Unlimited = false,
    bool LongRound = false, decimal Extra = 0m, DateOnly? EnoughOn = null);

public sealed class ReserveReader(BalanceStore balances, LinePayments payments, BudgetStore budget, ExtraStore extra)
{
    public ReserveBook Read() =>
        new(payments.Read(), balances.ReserveHistory(), balances.BillsAccount is not null, budget.Calendar(),
            ExtraMoves.PerLine(extra.All()));
}

public sealed class ReserveBook(IReadOnlyList<Payment> payments, ILookup<long, ReserveStart> history, bool unsaidIsFull,
    HouseholdMonths months, ILookup<long, (DateOnly Date, decimal Amount)>? shifted = null)
{
    public HouseholdMonths Months => months;

    private readonly ILookup<long, (DateOnly Date, decimal Amount)> moved =
        shifted ?? Array.Empty<long>().ToLookup(id => id, _ => (default(DateOnly), 0m));

    public ILookup<long, (DateOnly Date, decimal Amount)> Moved => moved;

    public IReadOnlyList<Payment> Payments => payments;

    public IReadOnlyDictionary<long, ReserveStart> Starts => history.ToDictionary(line => line.Key, line => line.Last());

    public bool UnsaidIsFull => unsaidIsFull;

    public SetAside SetAsideOf(BudgetLine line, DateOnly today)
    {
        var known = history[line.Id].LastOrDefault();
        var state = StateOf(line, today);
        var saving = known is not null || (unsaidIsFull && line.PaidFromJoint && line.Kind == LineKind.Reserve);
        var rhythm = (line.On(today) ?? line.Versions[0]).Rhythm;
        var held = known is null
            ? Math.Max(0m, Math.Floor(state.Balance * 100) / 100)
            : Math.Round(state.Balance, 2, MidpointRounding.AwayFromZero);
        return new SetAside(held, Reserves.FullYear(line, today), known,
            line.Kind == LineKind.Keep, BudgetLine.LongerThanAYear(rhythm), saving ? state.Extra : 0m,
            saving ? Reserves.EnoughOn(line, state, today, months) : null);
    }

    public ReserveState StateOf(BudgetLine line, DateOnly today)
    {
        var spent = SpentOn(line, today);
        var shifts = MovedOn(line, today);
        var start = Reserves.StartOf(line, history[line.Id].LastOrDefault(), [.. spent, .. shifts], today, months);
        return Reserves.On(line, start.Date, start.Amount, spent, today, months, shifts);
    }

    public decimal? NeverBelow(BudgetLine line, decimal there, DateOnly today) =>
        Reserves.NeverBelow(line, there, SpentOn(line, today), MovedOn(line, today), today, months);

    public decimal PaidOn(BudgetLine line, DateOnly day) =>
        SpentOn(line, day).Where(payment => payment.Date == day).Sum(payment => payment.Amount);

    public decimal StartFor(BudgetLine line, decimal there, DateOnly today) =>
        Reserves.StartFor(line, there - MovedOn(line, today).Where(move => move.Date == today).Sum(move => move.Amount),
            PaidOn(line, today), today);

    public decimal ThereAfter(BudgetLine line, ReserveStart start) =>
        Reserves.On(line, start.Date, start.Amount, SpentOn(line, start.Date), start.Date, months,
            MovedOn(line, start.Date)).Balance;

    private List<(DateOnly Date, decimal Amount)> MovedOn(BudgetLine line, DateOnly today) =>
        moved[line.Id].Where(move => move.Date <= today).ToList();

    private List<(DateOnly Date, decimal Amount)> SpentOn(BudgetLine line, DateOnly today) => payments
        .Where(payment => payment.Transaction.Date <= today)
        .SelectMany(payment => payment.Parts
            .Where(part => part.LineId == line.Id)
            .Select(part => (payment.Transaction.Date, -part.Amount)))
        .ToList();

    public IReadOnlyDictionary<long, ReserveState> On(IReadOnlyList<BudgetLine> lines, DateOnly date) =>
        Reserves.States(lines, payments, history, unsaidIsFull, date, months, moved);

    public IReadOnlyDictionary<long, ReserveState> ForDeposit(IReadOnlyList<BudgetLine> lines, DateOnly month) =>
        On(lines, Deposits.ReserveDate(month, months));

    public IReadOnlyDictionary<long, decimal> Added(IReadOnlyList<BudgetLine> lines, DateOnly date, DateOnly? month = null) =>
        Deposits.Added(lines, ForDeposit(lines, month ?? months.Of(date)), date);

    public IReadOnlyDictionary<long, decimal> AddedFor(IReadOnlyList<BudgetLine> lines, DateOnly month) =>
        Deposits.Added(lines, ForDeposit(lines, month), month);

    public IReadOnlySet<long> Holding(IReadOnlyList<BudgetLine> lines, DateOnly date, DateOnly? month = null) =>
        Deposits.Holding(lines, ForDeposit(lines, month ?? months.Of(date)), date);

    public DepositOutlook Outlook(IReadOnlyList<BudgetLine> lines, IReadOnlyList<Income> incomes, DateOnly today)
    {
        var current = months.Of(today);
        var calendarMonth = new DateOnly(today.Year, today.Month, 1);
        var date = current == calendarMonth ? today
            : current < calendarMonth ? current.AddMonths(1).AddDays(-1)
            : current;
        var nextMonth = current.AddMonths(1);
        var reserves = ForDeposit(lines, current);
        return new DepositOutlook(
            Deposits.For(date, lines, reserves, incomes),
            Deposits.For(nextMonth, lines, ForDeposit(lines, nextMonth), incomes,
                new DepositBasis(date, reserves, payments, months)),
            date, months.StartOf(nextMonth), months);
    }
}
