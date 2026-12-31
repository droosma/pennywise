using Pennywise.Core;

namespace Pennywise.Core.Tests;

public class BillsTests
{
    private const string Company = "NL00TEST0000000002";

    private static readonly BillParts Package = Parts(1, new DateOnly(2026, 1, 1), 41.20m, 14.35m, 61.45m);

    [Fact]
    public void A_bill_of_the_sum_of_its_parts_is_divided_with_nothing_unknown()
    {
        var divided = Bills.Divide(117.00m, Package);

        Assert.Equal([(1L, 41.20m), (2L, 14.35m), (3L, 61.45m)], divided.Parts);
        Assert.Equal(0m, divided.Unknown);
    }

    [Theory]
    [InlineData(119.10, 2.10)]
    [InlineData(115.00, -2.00)]
    [InlineData(117.03, 0.03)]
    public void Another_amount_leaves_the_parts_as_they_are_and_the_difference_unknown(double paid, double unknown)
    {
        var divided = Bills.Divide((decimal)paid, Package);

        Assert.Equal([(1L, 41.20m), (2L, 14.35m), (3L, 61.45m)], divided.Parts);
        Assert.Equal((decimal)unknown, divided.Unknown);
    }

    [Theory]
    [InlineData(117.02, 61.47)]
    [InlineData(116.98, 61.43)]
    public void A_difference_of_at_most_two_cents_goes_to_the_largest_part(double paid, double largest)
    {
        var divided = Bills.Divide((decimal)paid, Package);

        Assert.Equal([(1L, 41.20m), (2L, 14.35m), (3L, (decimal)largest)], divided.Parts);
        Assert.Equal(0m, divided.Unknown);
    }

    [Fact]
    public void The_division_adds_up_to_the_payment_to_the_cent()
    {
        var random = new Random(146);
        for (var i = 0; i < 1000; i++)
        {
            var parts = Parts(1, null, Enumerable.Range(0, random.Next(1, 8))
                .Select(_ => random.Next(1, 50_000) / 100m).ToArray());
            var sum = parts.Parts.Sum(part => part.Amount);
            var paid = i % 2 == 0 ? sum + random.Next(-3, 4) / 100m : random.Next(1, 200_000) / 100m;

            var divided = Bills.Divide(paid, parts);

            Assert.Equal(paid, divided.Parts.Sum(part => part.Amount) + divided.Unknown);
            Assert.All(divided.Parts, part => Assert.Equal(decimal.Round(part.Amount, 2), part.Amount));
        }
    }

    [Theory]
    [InlineData("2026-02-01", 1L)]
    [InlineData("2026-03-01", 2L)]
    [InlineData("2026-04-01", 2L)]
    [InlineData("2025-12-01", null)]
    public void A_bill_takes_the_parts_of_its_own_date(string date, long? expected)
    {
        BillParts[] known =
        [
            Package,
            Parts(2, new DateOnly(2026, 3, 1), 43m),
            Parts(3, null, 10m),
            Parts(4, new DateOnly(2026, 1, 1), 5m) with { PartyKey = "NL00TEST0000000003" },
        ];

        Assert.Equal(expected, Bills.For(Company, DateOnly.Parse(date), known)?.Id);
    }

    [Theory]
    [InlineData("NL00ZZZ000000000001", "NL00 TEST 0000 0000 02", "NL00ZZZ000000000001")]
    [InlineData(null, "NL00 TEST 0000 0000 02", "NL00TEST0000000002")]
    [InlineData(null, "", null)]
    public void The_company_is_the_creditor_id_or_else_the_account(string? creditor, string account, string? key) =>
        Assert.Equal(key, Bills.PartyKey(Payment(-10m) with { CreditorId = creditor, CounterAccount = account }));

    [Fact]
    public void A_rule_places_the_known_parts_and_keeps_the_difference_as_unknown()
    {
        var placed = Rules.Place(Payment(-119.10m), [], [Rule()], [Line(1), Line(2), Line(3)], [Package]);

        var (placement, rule) = Assert.NotNull(placed);
        var onLines = Assert.IsType<Placement.OnLines>(placement);
        Assert.Equal([(1L, -41.20m), (2L, -14.35m), (3L, -61.45m)], onLines.Parts);
        Assert.Equal((-2.10m, (long?)7), (onLines.Unknown, rule));
    }

    [Fact]
    public void A_rule_without_parts_for_the_date_or_with_a_stopped_line_asks_the_user()
    {
        BudgetLine[] lines = [Line(1), Line(2), Line(3)];

        Assert.Null(Rules.Place(Payment(-117m), [], [Rule()], lines, []));
        Assert.Null(Rules.Place(Payment(-117m), [], [Rule()],
            [lines[0], lines[1], lines[2] with { StoppedFrom = new DateOnly(2026, 6, 1) }], [Package]));
        Assert.Null(Rules.Place(Payment(117m), [], [Rule() with { MoneyIn = null }], lines, [Package]));
    }

    [Fact]
    public void Open_unknown_amounts_are_one_question_for_each_company()
    {
        PlacedPart[] unknown = [new(-2.10m, null, null, null, "aad:test:sam", null, Unknown: true)];

        var differences = Bills.Differences(
        [
            new Payment(1, 1, Payment(-119.10m), unknown),
            new Payment(2, 1, Payment(-119.10m), unknown),
            new Payment(3, 1, Payment(-50m) with { CounterAccount = "NL00TEST0000000003" }, unknown),
            new Payment(4, 1, Payment(-117m), []),
        ]);

        Assert.Equal([1L, 3L], differences.Select(difference => difference.Payment.Id));
        Assert.Equal(2.10m, differences[0].Amount);
    }

    [Fact]
    public void The_bill_counts_from_the_first_payment_with_this_amount()
    {
        Payment[] paid = [Paid(1, 1, -117m), Paid(2, 2, -119.10m), Paid(3, 3, -119.10m), Paid(4, 4, -119.10m)];

        Assert.Equal(new DateOnly(2026, 2, 1), Bills.Since(paid[3], paid));
        Assert.Equal(new DateOnly(2026, 1, 1), Bills.Since(paid[0], paid));
    }

    [Theory]
    [InlineData(1, 1, true)]
    [InlineData(12, 1, false)]
    [InlineData(3, 3, true)]
    public void A_budget_amount_is_compared_only_when_the_line_comes_as_often_as_the_bill(int every, int apart, bool same)
    {
        DateOnly[] paid = [new(2026, 1, 1), new DateOnly(2026, 1, 1).AddMonths(apart), new DateOnly(2026, 1, 1).AddMonths(2 * apart)];

        Assert.Equal(same, Bills.SameRhythm(Rhythm.EveryMonths(every), paid, Rhythm.Monthly));
    }

    [Theory]
    [InlineData(0, 4, 28, true)]
    [InlineData(0, 4, 30, false)]
    [InlineData(0, 4, 31, false)]
    [InlineData(1, 0, 28, false)]
    [InlineData(1, 0, 30, true)]
    [InlineData(1, 0, 31, true)]
    public void A_line_of_every_four_weeks_is_not_a_monthly_line(int months, int weeks, int apart, bool same)
    {
        DateOnly[] paid = [new(2026, 1, 1), new DateOnly(2026, 1, 1).AddDays(apart), new DateOnly(2026, 1, 1).AddDays(2 * apart)];
        var line = weeks > 0 ? Rhythm.EveryWeeks(weeks) : Rhythm.EveryMonths(months);

        Assert.Equal(same, Bills.SameRhythm(line, paid, Rhythm.Monthly));
    }

    [Theory]
    [InlineData("2026-02-01 2026-03-01", true)]
    [InlineData("2026-06-01 2026-07-01 2026-08-03", true)]
    [InlineData("2026-01-03 2026-02-02 2026-03-02", true)]
    [InlineData("2026-01-01 2026-01-29", false)]
    [InlineData("2026-01-01 2026-01-29 2026-02-26 2026-04-23 2026-05-21", false)]
    public void A_monthly_line_is_compared_with_a_bill_of_every_calendar_month(string dates, bool same) =>
        Assert.Equal(same, Bills.SameRhythm(Rhythm.Monthly, dates.Split(' ').Select(DateOnly.Parse).ToList(), Rhythm.Monthly));

    private static Payment Paid(long id, int month, decimal amount) =>
        new(id, 1, Payment(amount) with { Date = new DateOnly(2026, month, 1) }, []);

    private static BillParts Parts(long id, DateOnly? from, params decimal[] amounts) =>
        new(id, Company, amounts.Select((amount, index) => new BillPart(index + 1, amount)).ToList(), from);

    private static Rule Rule() => new(7, Company, null, null, null, false, new RuleTarget.Bill(Company));

    private static BudgetLine Line(long id) =>
        new(id, "joint", "Wonen", "Post", null, LineKind.Bill, [new AmountVersion(10m, Rhythm.EveryMonths(1), null)], null);

    private static BankTransaction Payment(decimal amount) =>
        new("NL00TEST0123456789", "T1", new DateOnly(2026, 6, 1), amount, Company, "Voorbeeld", "Incasso", "Termijn", null, null);
}
