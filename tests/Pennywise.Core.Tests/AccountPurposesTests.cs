namespace Pennywise.Core.Tests;

public sealed class AccountPurposesTests
{
    private static readonly Account Joint = new(1, "NL00TEST0123456789", "Joint", AccountKind.Joint, "joint");
    private static readonly Account Food = new(2, "1000001", "Food account", AccountKind.Pot, "joint");
    private static readonly Account Bills = new(3, "1000002", "Bills", AccountKind.Bills, "joint");

    [Theory]
    [InlineData(2, false)]
    [InlineData(3, true)]
    public void The_question_is_asked_when_money_comes_every_month(int months, bool asked)
    {
        var payments = Enumerable.Range(1, months).Select(month => Transfer(month, month, -500m)).ToList();

        var found = AccountPurposes.ToAsk(payments, [Joint, Food], [], null);

        Assert.Equal(asked, found.Count == 1);
    }

    [Fact]
    public void An_answered_account_and_the_bills_account_are_not_asked_about()
    {
        var payments = Enumerable.Range(1, 3).Select(month => Transfer(month, month, -500m)).ToList();

        Assert.Empty(AccountPurposes.ToAsk(payments, [Joint, Food], [new AccountPurpose(Food.Id, [])], null));
        Assert.Empty(AccountPurposes.ToAsk(payments, [Joint, Food], [], Food.Id));
        Assert.False(AccountPurposes.CanHaveOne(Bills, null));
        Assert.False(AccountPurposes.CanHaveOne(Joint, null));
    }

    [Fact]
    public void With_more_lines_a_transfer_is_divided_like_a_bill()
    {
        var counted = AccountPurposes.Counted(
            [Transfer(1, 1, -100m)], [Joint, Food], [new AccountPurpose(Food.Id, [1, 2])],
            [Line(1, 300m), Line(2, 100m)], null, []);

        Assert.Equal([(1L, -75m), (2L, -25m)], counted[0].Parts.Select(part => (part.LineId!.Value, part.Amount)));
    }

    [Fact]
    public void Transfers_stop_counting_on_the_first_date_of_the_statement_of_the_account()
    {
        var own = new Payment(9, Food.Id, Row(Food, 9, new DateOnly(2026, 7, 1), -10m), []);
        List<Payment> payments = [Transfer(1, 6, -500m), Transfer(2, 7, -500m), own];

        var counting = AccountPurposes.Counting(payments, [Joint, Food], Food.Id);

        Assert.Equal([1L], counting.Select(payment => payment.Id));
    }

    private static Payment Transfer(long id, int month, decimal amount) => new(
        id, Joint.Id, Row(Joint, id, new DateOnly(2026, month, 1), amount),
        [new PlacedPart(amount, null, Food.Id, null, null, null)]);

    private static BankTransaction Row(Account account, long id, DateOnly date, decimal amount) =>
        new(account.Number, $"R{id}", date, amount, "", "Made Up", "Overboeking", "made up", null, null);

    private static BudgetLine Line(long id, decimal amount) => new(
        id, "joint", "Household", $"Line {id}", null, LineKind.Bill, [new AmountVersion(amount, Rhythm.Monthly, null)], null);
}
