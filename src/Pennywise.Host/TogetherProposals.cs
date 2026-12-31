using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host;

public sealed record PersonDeposits(string Person, IReadOnlyList<FoundDeposit> Deposits)
{
    public string Key => $"deposits:{Person}:{string.Join(',', Deposits.Select(deposit => deposit.Payment.Id))}";

    public static string Declined(long paymentId) => $"deposit:{paymentId}";
}

public sealed record Proposed(IReadOnlyList<Together> ToSettle, IReadOnlyList<Together> Bills,
    IReadOnlyList<PersonDeposits> Deposits)
{
    public int Count => ToSettle.Count + Deposits.Count;

    public IEnumerable<long> Payments => ToSettle
        .SelectMany(together => together.Others.Prepend(together.Payment))
        .Concat(Deposits.SelectMany(person => person.Deposits).Select(deposit => deposit.Payment))
        .Select(payment => payment.Id);

    public IReadOnlyList<PaidDeposit> Arrived(IReadOnlyList<PaidDeposit> paid)
    {
        var known = paid.Select(deposit => deposit.Person).ToHashSet();
        return paid.Concat(Deposits
            .SelectMany(person => person.Deposits)
            .Where(deposit => known.Contains(deposit.Person))
            .Select(deposit => new PaidDeposit(deposit.Person, deposit.Month, deposit.Payment))).ToList();
    }
}

public sealed class TogetherProposals(TransactionStore transactions, SettlementStore settlements, BalanceStore balances,
    DepositReader deposits)
{
    public Proposed Read()
    {
        var payments = transactions.Payments();
        var advances = settlements.Open();
        var declined = settlements.Declined();
        var list = Settlements.Propose(
            payments, settlements.Members(), advances, transactions.Accounts(), balances.BillsAccount, declined);

        var paidFor = advances.Select(advance => advance.PaymentId).ToHashSet();
        var repaid = list.ToSettle
            .Where(together => paidFor.Contains(together.Payment.Id))
            .SelectMany(together => together.Others)
            .Select(payment => payment.Id)
            .ToHashSet();
        var found = deposits.Find(payments
            .Where(payment => payment.Parts.Count == 0 && !repaid.Contains(payment.Id)
                && !declined.Contains(PersonDeposits.Declined(payment.Id)))
            .Select(payment => payment.Id));
        var deposited = found.Select(deposit => deposit.Payment.Id).ToHashSet();

        return new Proposed(
            list.ToSettle.Where(Free).ToList(),
            list.Bills.Where(Free).ToList(),
            found.GroupBy(deposit => deposit.Person)
                .OrderBy(person => person.Key, StringComparer.Ordinal)
                .Select(person => new PersonDeposits(person.Key, person
                    .OrderBy(deposit => deposit.Month).ThenBy(deposit => deposit.Payment.Id).ToList()))
                .ToList());

        bool Free(Together together) =>
            !together.Others.Prepend(together.Payment).Any(payment => deposited.Contains(payment.Id));
    }
}

public sealed record SavedTogether(
    IReadOnlyList<long> Groups, IReadOnlyList<string> Declined, IReadOnlyList<string> Lines,
    IReadOnlyList<Payment> Deposits);

public sealed class SavedSettlements : Kept<SavedTogether>;
