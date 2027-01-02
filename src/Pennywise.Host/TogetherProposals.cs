using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host;

public sealed record PersonDeposits(string Person, IReadOnlyList<FoundDeposit> Deposits)
{
    public string Key => $"deposits:{Person}:{string.Join(',', Deposits.Select(deposit => deposit.Payment.Id))}";

    public static string Declined(long paymentId) => $"deposit:{paymentId}";
}

public sealed record Proposed(IReadOnlyList<Together> ToSettle, IReadOnlyList<Together> Bills,
    IReadOnlyList<PersonDeposits> Deposits, IReadOnlyList<Moved> Moved, IReadOnlyList<Moved> Earlier)
{
    public IReadOnlyList<EventGuess> Events { get; init; } = [];

    public int Count => ToSettle.Count + Deposits.Count + Moved.Count + Earlier.Count + Events.Count;

    public IEnumerable<long> Payments => ToSettle
        .SelectMany(together => together.Others.Prepend(together.Payment))
        .Concat(Deposits.SelectMany(person => person.Deposits).Select(deposit => deposit.Payment))
        .Concat(Moved.SelectMany(moved => moved.Transfers.Select(transfer => transfer.Payment).Prepend(moved.Payment)))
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
    DepositReader deposits, Users users, ExtraStore extra)
{
    public Proposed Read()
    {
        var all = transactions.Payments();
        var accounts = transactions.Accounts();
        var held = AccountPurposes.Held(all, accounts, transactions.Purposes(), balances.BillsAccount);
        var expected = ExtraMoves.Claimed(extra.All(), all, accounts);
        var payments = all.Where(payment => !held.Contains(payment.Id) && !expected.Contains(payment.Id)).ToList();
        var advances = settlements.Open();
        var declined = settlements.Declined();
        var linked = transactions.Linked();
        var list = Settlements.Propose(
            payments, settlements.Members(), advances, accounts, balances.BillsAccount, declined, linked);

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
                .ToList(),
            list.Moved.Where(moved => !deposited.Contains(moved.Payment.Id)).ToList(),
            Settlements.Earlier(settlements.Answered(), all, accounts, linked))
        {
            Events = Core.Events.Propose(Input(all, accounts, declined)),
        };

        bool Free(Together together) =>
            !together.Others.Prepend(together.Payment).Any(payment => deposited.Contains(payment.Id));
    }

    public EventInput Input() => Input(transactions.Payments(), transactions.Accounts(), settlements.Declined());

    private EventInput Input(IReadOnlyList<Payment> all, IReadOnlyList<Account> accounts, IReadOnlySet<string> declined)
    {
        var found = deposits.Find(all.Where(payment => payment.Parts.Count == 0).Select(payment => payment.Id));
        return new EventInput(all, accounts, transactions.Events(), transactions.PersonAccounts(), settlements.Members(),
            found.Select(deposit => deposit.Payment.Id).ToHashSet(), declined)
        {
            Persons = users.Persons(),
        };
    }
}
