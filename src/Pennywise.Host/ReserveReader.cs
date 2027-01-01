using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host;

public sealed record DepositOutlook(DepositMonth Now, DepositMonth Next, DateOnly Date, DateOnly NextStart)
{
    public bool Differs => Now.Total != Next.Total
        || !Now.Shares.Select(share => (share.Owner, share.PerMonth))
            .SequenceEqual(Next.Shares.Select(share => (share.Owner, share.PerMonth)))
        || !Now.Own.Select(costs => (costs.Owner, costs.PerMonth))
            .SequenceEqual(Next.Own.Select(costs => (costs.Owner, costs.PerMonth)));
}

public sealed record SetAside(decimal Held, decimal FullYear, ReserveStart? Known);

public sealed class ReserveReader(BalanceStore balances, LinePayments payments, BudgetStore budget)
{
    public ReserveBook Read() =>
        new(payments.Read(), balances.ReserveHistory(), balances.BillsAccount is not null, budget.Calendar());
}

public sealed class ReserveBook(IReadOnlyList<Payment> payments, ILookup<long, ReserveStart> history, bool unsaidIsFull,
    HouseholdMonths months)
{
    public HouseholdMonths Months => months;

    public IReadOnlyList<Payment> Payments => payments;

    public IReadOnlyDictionary<long, ReserveStart> Starts => history.ToDictionary(line => line.Key, line => line.Last());

    public bool UnsaidIsFull => unsaidIsFull;

    public SetAside SetAsideOf(BudgetLine line, DateOnly today)
    {
        var known = history[line.Id].LastOrDefault();
        var spent = payments
            .Where(payment => payment.Transaction.Date <= today)
            .SelectMany(payment => payment.Parts
                .Where(part => part.LineId == line.Id)
                .Select(part => (payment.Transaction.Date, -part.Amount)))
            .ToList();
        var start = Reserves.StartOf(line, known, spent, today, months);
        var balance = Reserves.On(line, start.Date, start.Amount, spent, today, months).Balance;
        return new SetAside(known?.Amount ?? Math.Floor(balance * 100) / 100, Reserves.FullYear(line, today), known);
    }

    public IReadOnlyDictionary<long, ReserveState> On(IReadOnlyList<BudgetLine> lines, DateOnly date) =>
        Reserves.States(lines, payments, history, unsaidIsFull, date, months);

    public IReadOnlyDictionary<long, ReserveState> ForDeposit(IReadOnlyList<BudgetLine> lines, DateOnly month) =>
        On(lines, Deposits.ReserveDate(month, months));

    public IReadOnlyDictionary<long, decimal> Added(IReadOnlyList<BudgetLine> lines, DateOnly date) =>
        Deposits.Added(lines, ForDeposit(lines, months.Of(date)), date);

    public IReadOnlyDictionary<long, decimal> AddedFor(IReadOnlyList<BudgetLine> lines, DateOnly month) =>
        Deposits.Added(lines, ForDeposit(lines, month), month);

    public IReadOnlySet<long> Holding(IReadOnlyList<BudgetLine> lines, DateOnly date) =>
        Deposits.Holding(lines, ForDeposit(lines, months.Of(date)), date);

    public DepositOutlook Outlook(IReadOnlyList<BudgetLine> lines, IReadOnlyList<Income> incomes, DateOnly today)
    {
        var current = months.Of(today);
        var date = current == new DateOnly(today.Year, today.Month, 1) ? today : current;
        var nextMonth = current.AddMonths(1);
        var reserves = ForDeposit(lines, current);
        return new DepositOutlook(
            Deposits.For(date, lines, reserves, incomes),
            Deposits.For(nextMonth, lines, ForDeposit(lines, nextMonth), incomes,
                new DepositBasis(date, reserves, payments, months)),
            date, months.StartOf(nextMonth));
    }
}
