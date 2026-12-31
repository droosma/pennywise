namespace Pennywise.Core.Tests;

public sealed class DepositMatchTests
{
    private const string Joint = "NL00TEST0123456789";
    private const string Kim = "NL00TEST0000000001";

    private static readonly IReadOnlyList<Account> Own =
        [new(1, Joint, "Joint", AccountKind.Joint, "joint")];

    private static readonly IReadOnlyList<PersonAccount> Persons = [new(Kim, "Kim")];

    private static readonly Func<DateOnly, IReadOnlyList<OwnCosts>> NoOwnCosts = _ => [];

    [Theory]
    [InlineData("2026-12-20", "", "2027-01-01")]
    [InlineData("2027-01-03", "", "2027-01-01")]
    [InlineData("2026-12-20", "Inleg december", "2026-12-01")]
    [InlineData("2026-12-15", "", "2026-12-01")]
    [InlineData("2026-12-16", "", "2027-01-01")]
    [InlineData("2027-01-03", "DECEMBER", "2026-12-01")]
    [InlineData("2026-12-20", "inleg januari", "2027-01-01")]
    [InlineData("2026-12-20", "januaricursus", "2027-01-01")]
    [InlineData("2026-05-02", "maart", "2026-03-01")]
    public void A_payment_of_the_share_is_a_deposit_for_its_month(string date, string description, string month)
    {
        var payment = Payment(1, Day(date), 1200m, description);

        Assert.Equal(("Kim", Day(month)), DepositMatch.For(payment, [payment], Own, Persons, Share(1200m), NoOwnCosts));
    }

    [Theory]
    [InlineData(1080, true)]
    [InlineData(1320, true)]
    [InlineData(1079.99, false)]
    [InlineData(1320.01, false)]
    public void Near_the_share_is_at_most_ten_percent_away(decimal amount, bool deposit)
    {
        var payment = Payment(1, Day("2026-12-20"), amount);

        Assert.Equal(deposit, DepositMatch.For(payment, [payment], Own, Persons, Share(1200m), NoOwnCosts) is not null);
    }

    [Fact]
    public void A_repayment_beside_twelve_deposits_is_not_a_deposit()
    {
        var deposits = Enumerable.Range(1, 12).Select(month => Payment(month, new DateOnly(2026, month, 1), 1200m)).ToList();
        var repayment = Payment(13, Day("2026-06-02"), 80m);
        IReadOnlyList<StoredTransaction> party = [.. deposits, repayment];

        Assert.All(deposits, deposit => Assert.NotNull(DepositMatch.For(deposit, party, Own, Persons, Share(1200m), NoOwnCosts)));
        Assert.Null(DepositMatch.For(repayment, party, Own, Persons, Share(1200m), NoOwnCosts));
    }

    [Fact]
    public void Both_amounts_are_deposits_when_the_share_changes_in_july()
    {
        var party = Enumerable.Range(1, 12)
            .Select(month => Payment(month, new DateOnly(2026, month, 1), month < 7 ? 1200m : 1350m))
            .ToList();
        Func<DateOnly, IReadOnlyList<Share>> shares = month => Share(month.Month < 7 ? 1200m : 1350m)(month);

        Assert.All(party, payment => Assert.NotNull(DepositMatch.For(payment, party, Own, Persons, shares, NoOwnCosts)));
    }

    [Fact]
    public void Money_of_somebody_who_is_not_in_the_household_is_not_a_deposit()
    {
        var payment = Payment(1, Day("2026-12-20"), 1200m);
        var stranger = payment with { Transaction = payment.Transaction with { CounterAccount = "NL00TEST0000000009" } };

        Assert.Null(DepositMatch.For(stranger, [stranger], Own, Persons, Share(1200m), NoOwnCosts));
    }

    [Fact]
    public void Money_that_goes_out_is_not_a_deposit()
    {
        var payment = Payment(1, Day("2026-12-20"), -1200m);

        Assert.Null(DepositMatch.For(payment, [payment], Own, Persons, Share(1200m), NoOwnCosts));
    }

    [Fact]
    public void Two_halves_in_one_month_are_both_deposits()
    {
        var first = Payment(1, Day("2026-12-01"), 600m);
        var second = Payment(2, Day("2026-12-10"), 600m);

        Assert.All([first, second], payment =>
            Assert.Equal(("Kim", Day("2026-12-01")), DepositMatch.For(payment, [first, second], Own, Persons, Share(1200m), NoOwnCosts)));
    }

    [Fact]
    public void Two_unequal_parts_in_one_month_give_both_the_same_answer()
    {
        var smaller = Payment(1, Day("2026-12-01"), 500m);
        var larger = Payment(2, Day("2026-12-10"), 650m);

        Assert.All([smaller, larger], payment => Assert.Equal(("Kim", Day("2026-12-01")),
            DepositMatch.For(payment, [smaller, larger], Own, Persons, Share(1200m), NoOwnCosts)));
    }

    [Theory]
    [InlineData(AccountKind.Bills)]
    [InlineData(AccountKind.Pot)]
    [InlineData(AccountKind.Personal)]
    public void Money_on_another_account_than_the_joint_one_is_not_a_deposit(AccountKind kind)
    {
        var payment = Payment(1, Day("2026-12-20"), 1200m);

        Assert.Null(DepositMatch.For(payment, [payment], [Own[0] with { Kind = kind }], Persons, Share(1200m), NoOwnCosts));
    }

    [Theory]
    [InlineData(3, 500, true)]
    [InlineData(3, 550, true)]
    [InlineData(3, 560, false)]
    [InlineData(3, 445, false)]
    [InlineData(4, 500, false)]
    public void Amounts_within_ten_percent_in_three_months_in_a_row_are_a_deposit(int lastMonth, decimal lastAmount, bool deposit)
    {
        var first = Payment(1, Day("2026-01-01"), 500m);
        IReadOnlyList<StoredTransaction> party =
            [first, Payment(2, Day("2026-02-01"), 500m), Payment(3, new DateOnly(2026, lastMonth, 1), lastAmount)];

        Assert.Equal(deposit, DepositMatch.For(first, party, Own, Persons, _ => [], NoOwnCosts) is not null);
    }

    [Fact]
    public void A_deposit_is_in_no_total_of_the_budget_lines()
    {
        var line = new BudgetLine(1, "joint", "House", "Water", null, LineKind.Bill,
            [new AmountVersion(100m, Rhythm.EveryMonths(1), null)], null);
        var paid = Listed(1, -100m, new PlacedPart(-100m, 1, null, null, "sam", null));
        var deposit = Listed(2, 1200m,
            new PlacedPart(1200m, null, null, null, "sam", null, DepositPerson: "Kim", DepositMonth: Day("2027-01-01")));
        var list = PaymentList.Of([paid, deposit], new PaymentFilter(LineId: 1));

        var costs = LineCosts.Of(list, line, null, null, Day("2026-12-31"))!;

        Assert.Equal((100m, 0m), (costs.Paid, costs.CameBack));
        Assert.Equal(-100m, list.Total);
        Assert.Empty(Questions.Examples([deposit], Naming.None));
    }

    private static Payment Listed(long id, decimal amount, PlacedPart part) =>
        new(id, 1, Payment(id, Day("2026-12-01"), amount).Transaction, [part]);

    private static Func<DateOnly, IReadOnlyList<Share>> Share(decimal perMonth) => _ => [new Share("Kim", 0.5m, perMonth)];

    private static DateOnly Day(string text) => DateOnly.ParseExact(text, "yyyy-MM-dd");

    private static StoredTransaction Payment(long id, DateOnly date, decimal amount, string description = "") => new(id, 1,
        new BankTransaction(Joint, $"T{id}", date, amount, Kim, "K. Example", "", description, null, null));
}
