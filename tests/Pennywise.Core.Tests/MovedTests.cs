namespace Pennywise.Core.Tests;

public sealed class MovedTests
{
    private const string Joint = "NL00TEST0123456789";
    private const string Savings = "1000001";
    private const string Company = "NL00TEST0000000002";

    private static readonly DateOnly Day = new(2026, 3, 1);

    private static readonly Account[] Own =
    [
        new(1, Joint, "Joint", AccountKind.Joint, "joint"),
        new(3, Savings, "Pets savings", AccountKind.Pot, "joint"),
    ];

    private long _next;

    [Fact]
    public void Two_costs_paid_with_one_transfer_keep_their_place_until_both_are_answered()
    {
        var first = Pay(-60m, Company);
        var second = Pay(-40m, Company);
        var transfer = Pay(100m, Savings, new PlacedPart(100m, null, 3, null, null, null));
        var answered = first with { Parts = [new PlacedPart(-60m, 7, null, null, "sam", null)] };

        var before = Propose([first, second, transfer], []);
        var after = Propose([answered, second, transfer], [new Linked(first.Id, transfer.Id, 3)]);
        var done = Propose(
            [answered, second, transfer],
            [new Linked(first.Id, transfer.Id, 3), new Linked(second.Id, transfer.Id, 3)]);

        Assert.Equal([first.Id, second.Id], before.Moved.Select(moved => moved.Payment.Id));
        Assert.Empty(before.ToSettle);
        Assert.Equal(second.Id, Assert.Single(after.Moved).Payment.Id);
        Assert.Empty(done.Moved);
    }

    [Fact]
    public void One_payment_paid_with_two_transfers_is_answered_as_one()
    {
        var cost = Pay(-100m, Company);
        var first = Pay(60m, Savings, new PlacedPart(60m, null, 3, null, null, null));
        var second = Pay(40m, Savings, new PlacedPart(40m, null, 3, null, null, null));
        var answered = cost with { Parts = [new PlacedPart(-100m, 7, null, null, "sam", null)] };
        var later = Pay(-60m, Company);
        later = later with { Transaction = later.Transaction with { Date = first.Transaction.Date } };
        cost = cost with { Transaction = cost.Transaction with { Date = first.Transaction.Date.AddDays(-5) } };
        answered = answered with { Transaction = cost.Transaction };
        Linked[] linked = [new(cost.Id, first.Id, 3), new(cost.Id, second.Id, 3)];

        var before = Propose([cost, first, second], []);
        var after = Propose([answered, first, second, later], linked);

        var asked = Assert.Single(before.Moved);
        Assert.Equal(cost.Id, asked.Payment.Id);
        Assert.Equal([first.Id, second.Id], asked.Transfers.Select(transfer => transfer.Payment.Id));
        Assert.Empty(after.Moved);
        Assert.Empty(after.ToSettle);
    }

    [Theory]
    [InlineData(-88, "Pets", "Vet", "Home", "Water", LineKind.Bill)]
    [InlineData(-88, "Fun", "Holiday", "Home", "Water", LineKind.Saving)]
    public void The_name_of_the_savings_account_and_saved_lines_fit_best(
        int amount, string group, string name, string otherGroup, string otherName, LineKind kind)
    {
        BudgetLine[] lines =
        [
            Line(1, otherGroup, otherName, LineKind.Bill),
            Line(2, group, name, kind),
        ];
        var payment = Pay(amount, Company);
        var question = Questions.Group([new OpenPayment(payment.Id, 1, payment.Transaction)])[0];

        var found = Fits.Moved(question, "Pets savings", lines, [], Naming.None);

        Assert.Equal([2L], found[0].LineIds);
    }

    [Fact]
    public void A_short_name_of_the_party_goes_before_the_name_of_the_savings_account()
    {
        BudgetLine[] lines = [Line(1, "Pets", "Food", LineKind.Saving), Line(2, "Pets", "Vet", LineKind.Bill)];
        var payment = Pay(-88m, Company);
        var question = Questions.Group(
            [new OpenPayment(payment.Id, 1, payment.Transaction with { CounterName = "Vet clinic" })])[0];

        var found = Fits.Moved(question, "Pets savings", lines, [], Naming.None);

        Assert.Equal([2L, 1L], found.Select(fit => Assert.Single(fit.LineIds)));
    }

    private static TogetherList Propose(IReadOnlyList<Payment> payments, IReadOnlyList<Linked> linked) =>
        Settlements.Propose(payments, new HashSet<long>(), [], Own, null, new HashSet<string>(), linked);

    private static BudgetLine Line(long id, string group, string name, LineKind kind) =>
        new(id, "joint", group, name, null, kind, [new AmountVersion(900m, Rhythm.Yearly, null)], null);

    private Payment Pay(decimal amount, string counter, params PlacedPart[] parts)
    {
        var id = ++_next;
        return new Payment(id, 1,
            new BankTransaction(Joint, $"R{id}", Day, amount, counter, "Voorbeeld", "Online bankieren", "", null, null),
            parts);
    }
}
