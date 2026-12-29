using Pennywise.Core;

namespace Pennywise.Core.Tests;

public class PlaceTests
{
    private const string Company = "NL00TEST0000000002";

    private static readonly IReadOnlyList<Account> Own =
    [
        new(1, "NL00TEST0123456789", "Lasten", AccountKind.Bills, "joint"),
        new(2, "1000001", "Sparen", AccountKind.Pot, "joint"),
    ];

    [Fact]
    public void A_transfer_to_an_own_account_belongs_to_no_rule() =>
        Assert.Equal(
            (new Placement.Transfer(2), null),
            Rules.Place(Payment("1000001"), Own, [], []));

    [Fact]
    public void A_rule_places_the_payment_and_is_named() =>
        Assert.Equal(
            (new Placement.Outside("gift"), 7L),
            Rules.Place(Payment(Company), Own, [Rule(new RuleTarget.Outside("gift"))], []));

    [Fact]
    public void A_rule_for_lines_splits_the_payment_over_them()
    {
        var placed = Rules.Place(Payment(Company), Own, [Rule(new RuleTarget.Lines([1, 2]))], [Line(1, 10m), Line(2, 30m)]);

        var (placement, rule) = Assert.NotNull(placed);
        Assert.Equal([(1L, -10m), (2L, -30m)], Assert.IsType<Placement.OnLines>(placement).Parts);
        Assert.Equal(7, rule);
    }

    [Fact]
    public void A_rule_for_a_stopped_line_asks_the_user() =>
        Assert.Null(Rules.Place(Payment(Company), Own, [Rule(new RuleTarget.Lines([1]))],
            [Line(1, 10m) with { StoppedFrom = new DateOnly(2026, 12, 1) }]));

    private static Rule Rule(RuleTarget target) => new(7, Company, null, null, null, null, target);

    private static BudgetLine Line(long id, decimal amount) =>
        new(id, "joint", "Wonen", "Post", null, LineKind.Bill, [new AmountVersion(amount, Rhythm.EveryMonths(1), null)], null);

    private static BankTransaction Payment(string counter) =>
        new("NL00TEST0123456789", "T1", new DateOnly(2026, 12, 1), -40m, counter, "Voorbeeld", "Incasso", "Termijn", null, null);
}
