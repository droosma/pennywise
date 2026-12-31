namespace Pennywise.Core.Tests;

public sealed class DepositFindTests
{
    private const string Joint = "NL00TEST0123456789";
    private const string Savings = "NL00TEST0000000099";
    private const string Kim = "NL00TEST0000000002";

    private static readonly IReadOnlyList<Account> Own =
    [
        new(1, Joint, "Joint", AccountKind.Joint, "joint"),
        new(2, Savings, "Savings", AccountKind.Pot, "joint"),
    ];

    [Theory]
    [InlineData("K Voorbeeld", Kim, false, null)]
    [InlineData("K Voorbeeld", Kim, true, "Kim")]
    [InlineData("Kim Voorbeeld", Kim, false, "Kim")]
    [InlineData("Kimono shop", Kim, false, null)]
    [InlineData("Kim and Sam Voorbeeld", Kim, false, null)]
    [InlineData("Kim Voorbeeld", Savings, false, null)]
    public void A_deposit_is_of_a_known_account_or_of_the_one_person_in_the_name(
        string holder, string number, bool known, string? person)
    {
        var payment = Payment(1, new DateOnly(2026, 12, 20), 1200, holder, number);

        var found = DepositFind.Among([payment], [1], Own, known ? [new PersonAccount(Kim, "Kim")] : [],
            ["Kim", "Sam"], _ => [new Share("Kim", 1, 1200)], _ => []);

        Assert.Equal(person, found.SingleOrDefault()?.Person);
    }

    [Theory]
    [InlineData(1200, true)]
    [InlineData(300, false)]
    public void It_is_said_whether_it_is_near_the_share_or_the_same_every_month(decimal share, bool near)
    {
        var payments = new[] { 10, 11, 12 }
            .Select(month => Payment(month, new DateOnly(2026, month, 2), 1200, "Kim", Kim))
            .ToList();

        var found = DepositFind.Among(payments, [12], Own, [], ["Kim"], _ => [new Share("Kim", 1, share)], _ => []);

        Assert.Equal((near, new DateOnly(2026, 12, 1)), (Assert.Single(found).NearShare, found[0].Month));
    }

    [Fact]
    public void A_second_payment_for_an_own_cost_in_a_joint_bill_is_a_deposit()
    {
        StoredTransaction[] payments =
        [
            Payment(1, new DateOnly(2026, 12, 2), 1200, "Kim", Kim),
            Payment(2, new DateOnly(2026, 12, 3), 30, "Kim", Kim),
        ];
        OwnCosts costs = new("Kim", 30, [new OwnCostLine(1, "Glasses", 30)]);

        var found = DepositFind.Among(payments, [2], Own, [], ["Kim"], _ => [new Share("Kim", 1, 1200)], _ => [costs]);

        Assert.Equal((false, true), (Assert.Single(found).NearShare, found[0].OwnCost));
    }

    private static StoredTransaction Payment(long id, DateOnly date, decimal amount, string holder, string number) =>
        new(id, 1, new BankTransaction(Joint, $"ref-{id}", date, amount, number, holder, "Transfer", "", null, null));
}
