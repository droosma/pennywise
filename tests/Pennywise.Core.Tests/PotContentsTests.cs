namespace Pennywise.Core.Tests;

public class PotContentsTests
{
    private static readonly DateOnly Today = new(2026, 12, 30);
    private static readonly Account Bills = new(1, "NL00TEST0123456789", "Bills account", AccountKind.Bills, "joint");

    [Fact]
    public void The_four_parts_add_up_to_the_balance()
    {
        var pot = Pots.Contents(Sample(balance: 5000), Today);

        Assert.Equal((1240m, 400m, 250m, 3110m), (pot.Bills, pot.ReservesHeld, pot.Buffer, pot.NoPurpose!.Value));
        Assert.Equal(5000m, pot.Bills + pot.ReservesHeld + pot.Buffer + pot.NoPurpose);
    }

    [Fact]
    public void Too_little_money_gives_a_negative_rest()
    {
        var pot = Pots.Contents(Sample(balance: 1000), Today);

        Assert.Equal(-890m, pot.NoPurpose);
    }

    [Fact]
    public void Parts_with_fractions_of_a_cent_still_add_up_as_shown()
    {
        var input = Sample(balance: 1000) with
        {
            Lines = [Line(1, "Insurance", LineKind.Bill, 100), Line(2, "Tax", LineKind.Bill, 100)],
            Payments = [Paid(1, new(2026, 10, 30), 100), Paid(2, new(2026, 10, 30), 100)],
        };

        var pot = Pots.Contents(input, Today);

        Assert.All(pot.BillLines, bill => Assert.Equal(16.67m, bill.MustStay));
        Assert.Equal(33.34m, pot.Bills);
        Assert.Equal(1000m - 33.34m - 250m, pot.NoPurpose);
    }

    [Fact]
    public void Without_a_balance_there_is_no_rest_but_the_parts_that_must_stay()
    {
        var pot = Pots.Contents(Sample(balance: null), Today);

        Assert.Null(pot.NoPurpose);
        Assert.Equal(1890m, pot.MustStay);
    }

    [Theory]
    [InlineData(14, false)]
    [InlineData(15, true)]
    public void A_balance_older_than_14_days_is_a_doubt(int age, bool doubt)
    {
        var input = Sample(balance: 5000) with { Balance = CountedBalance.Typed(new Balance(1, Today.AddDays(-age), 5000, "user")) };

        var pot = Pots.Contents(input, Today);

        Assert.Equal(doubt, pot.Doubts.Contains(new Doubt.OldBalance(age)));
    }

    [Fact]
    public void A_payment_of_the_last_14_days_makes_an_old_typed_balance_no_doubt()
    {
        var input = Sample(balance: 5000) with
        {
            Balance = CountedBalance.Typed(new Balance(1, Today.AddDays(-30), 5000, "user")),
            Payments = [Paid(null, Today.AddDays(-14), 10)],
        };

        var pot = Pots.Contents(input, Today);

        Assert.Empty(pot.Doubts.OfType<Doubt.OldBalance>());
    }

    [Theory]
    [InlineData(StatementCover.Part)]
    [InlineData(StatementCover.None)]
    public void A_balance_without_a_statement_for_the_whole_period_is_a_doubt(StatementCover cover)
    {
        var coverage = new Coverage(cover, null, []);
        var typed = CountedBalance.Typed(new Balance(1, Today, 5000, "user"));

        var pot = Pots.Contents(Sample(balance: 5000) with { Balance = typed with { Coverage = coverage } }, Today);

        Assert.Equal(coverage, Assert.Single(pot.Doubts.OfType<Doubt.Uncovered>()).Coverage);
    }

    [Fact]
    public void Open_questions_late_and_unknown_bills_are_doubts()
    {
        var input = Sample(balance: 5000) with
        {
            Balance = CountedBalance.Typed(new Balance(1, Today.AddDays(-2), 5000, "user")),
            Lines = [Line(1, "Insurance", LineKind.Bill, 600), Line(2, "Tax", LineKind.Bill, 300)],
            Payments = [Paid(1, new(2025, 11, 1), 600), Paid(null, Today.AddDays(-1), 10)],
            ReserveStarts = new Dictionary<long, ReserveStart>(),
            OpenQuestions = 3,
        };

        var doubts = Pots.Contents(input, Today).Doubts;

        Assert.Contains(new Doubt.OpenQuestions(3), doubts);
        Assert.Equal("Insurance", Assert.Single(doubts.OfType<Doubt.Late>()).Bill.Name);
        Assert.Equal("Tax", Assert.Single(Assert.Single(doubts.OfType<Doubt.NothingKnown>()).Bills).Name);
    }

    [Fact]
    public void A_monthly_bill_a_stopped_line_and_another_budget_are_not_in_the_pot()
    {
        var input = Sample(balance: 5000) with
        {
            Lines =
            [
                Line(1, "Rent", LineKind.Bill, 900, Rhythm.Monthly),
                Line(2, "Old insurance", LineKind.Bill, 600) with { StoppedFrom = Today },
                Line(3, "Own tax", LineKind.Bill, 600) with { Owner = "Sam" },
            ],
        };

        Assert.Empty(Pots.Contents(input, Today).BillLines);
    }

    [Fact]
    public void A_used_reserve_shows_the_payment_and_builds_up_again()
    {
        var input = Sample(balance: 5000) with
        {
            Lines = [Line(4, "Health excess", LineKind.Reserve, 385)],
            ReserveStarts = new Dictionary<long, ReserveStart> { [4] = new(new(2026, 5, 1), 385) },
            Payments = [Paid(4, new(2026, 5, 10), 90)],
        };

        var reserve = Assert.Single(Pots.Contents(input, new DateOnly(2026, 5, 20)).ReserveLines);

        Assert.Equal((295m, 385m, false, new ReserveUse(new(2026, 5, 10), 90)),
            (reserve.Held, reserve.Target, reserve.Full, reserve.LastUse!));
    }

    [Fact]
    public void A_reserve_without_a_start_counts_as_full_until_it_is_used()
    {
        var input = Sample(balance: 5000) with
        {
            Lines = [Line(4, "Health excess", LineKind.Reserve, 385)],
            ReserveStarts = new Dictionary<long, ReserveStart>(),
            Payments = [],
        };

        var pot = Pots.Contents(input, Today);

        Assert.True(Assert.Single(pot.ReserveLines).Full);
        Assert.Contains(pot.Doubts, doubt => doubt is Doubt.StartUnknown);
    }

    [Fact]
    public void A_used_reserve_without_a_start_was_full_on_the_day_of_the_first_payment()
    {
        var input = Sample(balance: 5000) with
        {
            Lines = [Line(4, "Health excess", LineKind.Reserve, 385)],
            ReserveStarts = new Dictionary<long, ReserveStart>(),
            Payments = [Paid(4, new(2026, 5, 10), 90)],
        };

        var reserve = Assert.Single(Pots.Contents(input, new DateOnly(2026, 5, 20)).ReserveLines);

        Assert.Equal((295m, false, new ReserveUse(new(2026, 5, 10), 90)), (reserve.Held, reserve.Full, reserve.LastUse!));
    }

    [Fact]
    public void A_reserve_without_a_start_was_full_at_the_amount_of_the_first_payment()
    {
        var input = Sample(balance: 5000) with
        {
            Lines =
            [
                Line(4, "Repairs", LineKind.Reserve, 600) with
                {
                    Versions =
                    [
                        new AmountVersion(600, Rhythm.Yearly, null),
                        new AmountVersion(300, Rhythm.Yearly, new(2026, 6, 1)),
                    ],
                },
            ],
            ReserveStarts = new Dictionary<long, ReserveStart>(),
            Payments = [Paid(4, new(2026, 3, 10), 200)],
        };

        var reserve = Assert.Single(Pots.Contents(input, new DateOnly(2026, 5, 20)).ReserveLines);

        Assert.Equal(500m, reserve.Held);
    }

    [Fact]
    public void Coming_up_holds_the_next_three_bills_and_prefers_the_largest_of_a_month()
    {
        var input = Sample(balance: 5000) with
        {
            Lines =
            [
                Line(1, "Insurance", LineKind.Bill, 600), Line(2, "Road tax", LineKind.Bill, 70),
                Line(3, "Local tax", LineKind.Bill, 1500), Line(4, "Newspaper", LineKind.Bill, 80),
            ],
            Payments =
            [
                Paid(1, new(2026, 1, 5), 600), Paid(2, new(2026, 2, 1), 70), Paid(3, new(2026, 2, 24), 1500),
                Paid(4, new(2026, 1, 12), 80),
            ],
        };

        Assert.Equal(["Insurance", "Newspaper", "Local tax"], Pots.Contents(input, Today).ComingUp.Select(bill => bill.Name));
    }

    [Fact]
    public void Money_that_comes_back_on_a_yearly_bill_is_not_its_last_payment_and_changes_nothing_in_the_pot()
    {
        var input = Sample(balance: 5000) with
        {
            Lines = [Line(1, "Insurance", LineKind.Bill, 600)],
            Payments = [Paid(1, new(2026, 3, 15), 600)],
        };

        var before = Pots.Contents(input, Today);
        var after = Pots.Contents(input with { Payments = [.. input.Payments, Paid(1, new(2026, 5, 10), -100)] }, Today);

        Assert.Equal(new DateOnly(2026, 3, 15), Assert.Single(after.BillLines).LastPaid);
        Assert.Equal(before.BillLines, after.BillLines);
        Assert.Equal((before.Bills, before.NoPurpose), (after.Bills, after.NoPurpose));
    }

    private static PotInput Sample(decimal? balance) => new(
        Bills,
        balance is { } amount ? CountedBalance.Typed(new Balance(1, Today, amount, "user")) : null,
        250,
        [
            Line(1, "Insurance", LineKind.Bill, 600),
            Line(2, "Local taxes", LineKind.Bill, 720),
            Line(3, "Water", LineKind.Bill, 120, Rhythm.EveryMonths(3)),
            Line(4, "Health excess", LineKind.Reserve, 385),
            Line(5, "Pest control", LineKind.Reserve, 200),
            Line(6, "Repairs", LineKind.Reserve, 600),
        ],
        [Paid(1, new(2026, 3, 15), 600), Paid(2, new(2026, 2, 24), 720), Paid(3, new(2026, 11, 10), 120)],
        new Dictionary<long, int>(),
        new Dictionary<long, ReserveStart> { [4] = new(Today, 150), [5] = new(Today, 200), [6] = new(Today, 50) },
        0);

    private static BudgetLine Line(long id, string name, LineKind kind, decimal amount, Rhythm? rhythm = null) =>
        new(id, "joint", "Home", name, null, kind, [new AmountVersion(amount, rhythm ?? Rhythm.Yearly, null)], null);

    private static Payment Paid(long? line, DateOnly date, decimal amount) => new(
        date.DayNumber, 1,
        new BankTransaction(Bills.Number, $"{line}-{date:yyyyMMdd}", date, -amount, "NL00TEST0000000001", "Sample shop",
            "Transfer", "Sample", null, null),
        line is null ? [] : [new PlacedPart(-amount, line, null, null, "user", null)]);
}
