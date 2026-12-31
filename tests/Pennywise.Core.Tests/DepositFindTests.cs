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
            ["Kim", "Sam"], [], _ => [new Share("Kim", 1, 1200)], _ => []);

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

        var found = DepositFind.Among(payments, [12], Own, [], ["Kim"], [], _ => [new Share("Kim", 1, share)], _ => []);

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

        var found = DepositFind.Among(payments, [2], Own, [], ["Kim"], [], _ => [new Share("Kim", 1, 1200)], _ => [costs]);

        Assert.Equal((false, true), (Assert.Single(found).NearShare, found[0].OwnCost));
    }

    [Theory]
    [InlineData("Hr H Voorbeeld", "Sam", "Hanna")]
    [InlineData("H. Voorbeeld", "Sam", "Hanna")]
    [InlineData("Mw. H.A. Voorbeeld - Ander", "Sam", "Hanna")]
    [InlineData("Hr H Voorbeeld", "Henk", null)]
    [InlineData("Hr H Anders", "Sam", null)]
    [InlineData("Voorbeeld Schilders", "Sam", null)]
    public void Initials_and_a_surname_of_the_household_name_the_one_person_that_fits(
        string holder, string other, string? person)
    {
        var payment = Payment(1, new DateOnly(2026, 12, 20), 1200, holder, Kim);

        var found = DepositFind.Among([payment], [1], Own, [], ["Hanna", other], ["Hanna Voorbeeld", $"{other} Voorbeeld"],
            _ => [new Share("Hanna", 1, 1200)], _ => []);

        Assert.Equal(person, found.SingleOrDefault()?.Person);
    }

    [Theory]
    [InlineData("Hanna Voorbeeld-Ander", "Mw. H.A. Voorbeeld - Ander")]
    [InlineData("Hanna Voorbeeld-Ander", "H.A. Voorbeeld")]
    [InlineData("Hanna Voorbeeld", "H.A. Voorbeeld-Ander")]
    [InlineData("Hanna Voorbeeld - Ander", "H. Ander")]
    [InlineData("Hanna Maria Voorbeeld", "H.M. Voorbeeld")]
    public void A_double_surname_and_a_second_first_name_still_fit(string signIn, string holder)
    {
        var payers = DepositFind.Payers(Payment(1, new DateOnly(2026, 12, 2), 600, holder, Kim).Transaction, [],
            ["Hanna", "Sam"], DepositFind.Surnames([signIn], [], Own));

        Assert.Equal(["Hanna"], payers);
    }

    [Theory]
    [InlineData("H. Voorbeeld en S. Voorbeeld", "Hanna,Sam")]
    [InlineData("Hr H Voorbeeld & Mw S Anders", "Hanna")]
    [InlineData("H. en S. Voorbeeld", "Hanna,Sam")]
    [InlineData("H. Voorbeeld en/of S. Voorbeeld", "Hanna,Sam")]
    [InlineData("H.A. e/o S. Voorbeeld", "Hanna,Sam")]
    [InlineData("H. Voorbeeld en Zonen", "")]
    [InlineData("Hr H A en S Voorbeeld", "Hanna,Sam")]
    [InlineData("Hanna Voorbeeld en S. Voorbeeld", "Hanna,Sam")]
    [InlineData("H. Voorbeeld en Sam Voorbeeld", "Hanna,Sam")]
    [InlineData("S. en Hanna Voorbeeld", "Hanna,Sam")]
    public void A_name_of_a_couple_gives_each_person_that_fits(string holder, string persons)
    {
        var payers = DepositFind.Payers(Payment(1, new DateOnly(2026, 12, 2), 600, holder, Kim).Transaction, [],
            ["Hanna", "Sam"], new HashSet<string> { "Voorbeeld" });

        Assert.Equal(persons, string.Join(',', payers));
    }

    [Theory]
    [InlineData("S. Voorbeeld")]
    [InlineData("H. Jansen en S. Voorbeeld")]
    [InlineData("Sam Voorbeeld")]
    public void The_surname_of_an_own_account_holder_counts_too(string holder)
    {
        var surnames = DepositFind.Surnames([], [Payment(1, new DateOnly(2026, 12, 1), 50, holder, Savings).Transaction], Own);

        Assert.Equal(["Hanna"], DepositFind.Payers(
            Payment(2, new DateOnly(2026, 12, 2), 600, "Hr H Voorbeeld", Kim).Transaction, [], ["Hanna", "Sam"], surnames));
    }

    [Theory]
    [InlineData("Hr H Voorbeeld", "Hanna,Henk")]
    [InlineData("Hanna and Henk Voorbeeld", "Hanna,Henk")]
    [InlineData("Hr H Anders", "")]
    public void Somebody_of_the_household_stays_so_when_it_is_not_clear_who(string holder, string persons)
    {
        var payers = DepositFind.Payers(Payment(1, new DateOnly(2026, 12, 2), 600, holder, Kim).Transaction, [],
            ["Hanna", "Henk"], new HashSet<string> { "Voorbeeld" });

        Assert.Equal(persons, string.Join(',', payers));
    }

    [Fact]
    public void Twelve_payments_from_600_to_625_and_then_590_are_twelve_deposits()
    {
        decimal[] amounts = [600, 600, 605, 610, 610, 615, 620, 625, 625, 610, 600, 590];
        var payments = amounts
            .Select((amount, index) => Payment(index + 1, new DateOnly(2026, index + 1, 2), amount, "Hr H Voorbeeld", Kim))
            .ToList();

        var found = DepositFind.Among(payments, payments.Select(payment => payment.Id), Own, [], ["Hanna", "Sam"],
            ["Hanna Voorbeeld"], _ => [new Share("Hanna", 1, 1500)], _ => []);

        Assert.Equal(12, found.Count);
        Assert.All(found, deposit => Assert.Equal("Hanna", deposit.Person));
    }

    private static StoredTransaction Payment(long id, DateOnly date, decimal amount, string holder, string number) =>
        new(id, 1, new BankTransaction(Joint, $"ref-{id}", date, amount, number, holder, "Transfer", "", null, null));
}
