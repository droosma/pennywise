using Pennywise.Core;

namespace Pennywise.Core.Tests;

public sealed class TimelineTests
{
    private static readonly IReadOnlyList<Lane> Lanes =
        Enumerable.Range(1, 8).Select(id => new Lane(id, id <= 3)).ToList();

    private static DateOnly Day(int day) => new(2026, 12, day);

    [Fact]
    public void Payments_of_two_accounts_on_one_day_are_beside_each_other()
    {
        var timeline = Timeline.Of(Lanes, [Paid(1, 1, 5, -10m), Paid(2, 2, 5, -20m), Paid(3, 1, 5, -30m)]);

        var rows = timeline.Rows.Cast<PaymentsRow>().ToList();
        Assert.Equal(2, rows.Count);
        Assert.Equal([0, 1], rows[0].Items.Select(item => item.Lane));
        Assert.Equal([0], rows[1].Items.Select(item => item.Lane));
        Assert.Equal([3L, 1L], rows.SelectMany(row => row.Items).Where(item => item.Lane == 0).Select(item => item.PaymentId));
    }

    [Fact]
    public void The_newest_day_is_at_the_top()
    {
        var timeline = Timeline.Of(Lanes, [Paid(1, 1, 3, -10m), Paid(2, 1, 9, -20m)]);

        Assert.Equal([Day(9), Day(3)], timeline.Rows.Select(row => row.Date));
    }

    [Fact]
    public void Moves_from_one_account_to_seven_on_one_day_are_one_bundle_with_the_farthest_first()
    {
        var moves = Enumerable.Range(2, 7).Select(to => Sent(to, 1, to, 5, 100m * to)).ToList();

        var row = Assert.IsType<MovesRow>(Assert.Single(Timeline.Of(Lanes, moves).Rows));

        Assert.Equal(0, row.From);
        Assert.Equal([7, 6, 5, 4, 3, 2, 1], row.Legs.Select(leg => leg.Lane));
        Assert.Equal(3500m, row.Total);
    }

    [Fact]
    public void Two_bundles_on_one_day_have_their_own_height_each()
    {
        var timeline = Timeline.Of(Lanes,
            [Sent(1, 1, 2, 5, 10m), Sent(2, 1, 3, 5, 10m), Sent(3, 4, 5, 5, 10m), Sent(4, 4, 6, 5, 10m)]);

        Assert.Equal([0, 3], timeline.Rows.Cast<MovesRow>().Select(row => row.From));
        Assert.All(timeline.Rows.Cast<MovesRow>(), row => Assert.Equal(2, row.Legs.Count));
    }

    [Fact]
    public void A_move_and_the_move_back_are_two_lines()
    {
        var timeline = Timeline.Of(Lanes, [Sent(1, 1, 2, 5, 50m), Sent(2, 2, 1, 5, 50m)]);

        Assert.Equal([0, 1], timeline.Rows.Cast<MovesRow>().Select(row => row.From));
    }

    [Fact]
    public void A_move_in_one_statement_only_is_one_line_from_the_account_it_leaves()
    {
        var timeline = Timeline.Of(Lanes, [Received(1, 2, 1, 5, 50m)]);

        var row = Assert.IsType<MovesRow>(Assert.Single(timeline.Rows));
        Assert.Equal(0, row.From);
        Assert.Equal((1, 50m), (row.Legs.Single().Lane, row.Legs.Single().Amount));
    }

    [Theory]
    [InlineData(5, 7, 1, 7)]
    [InlineData(5, 8, 1, 8)]
    [InlineData(8, 5, 1, 8)]
    [InlineData(5, 9, 2, 9)]
    public void Two_rows_at_most_three_days_apart_are_one_line_at_the_later_date(
        int sent, int received, int lines, int newest)
    {
        var timeline = Timeline.Of(Lanes, [Sent(1, 1, 2, sent, 50m), Received(2, 2, 1, received, 50m)]);

        Assert.Equal(lines, timeline.Rows.Count);
        Assert.Equal(Day(newest), timeline.Rows[0].Date);
        Assert.Equal([1L, 2L], timeline.Rows.SelectMany(row => row.PaymentIds).Order());
    }

    [Fact]
    public void Two_equal_moves_on_one_day_are_two_lines_that_each_use_a_row_once()
    {
        var timeline = Timeline.Of(Lanes,
            [Sent(1, 1, 2, 5, 50m), Sent(2, 1, 2, 5, 50m), Received(3, 2, 1, 5, 50m), Received(4, 2, 1, 5, 50m)]);

        var rows = timeline.Rows.Cast<MovesRow>().ToList();
        Assert.Equal(2, rows.Count);
        Assert.All(rows, row => Assert.Equal(2, Assert.Single(row.Legs).PaymentIds.Count));
        Assert.Equal([1L, 2L, 3L, 4L], rows.SelectMany(row => row.PaymentIds).Order());
    }

    [Fact]
    public void As_many_rows_as_possible_are_paired()
    {
        var timeline = Timeline.Of(Lanes,
            [Sent(1, 1, 2, 1, 50m), Sent(2, 1, 2, 4, 50m), Received(3, 2, 1, 3, 50m), Received(4, 2, 1, 6, 50m)]);

        Assert.Equal(2, timeline.Rows.Count);
    }

    [Fact]
    public void A_move_and_the_payment_it_was_for_stand_below_each_other()
    {
        var timeline = Timeline.Of(Lanes,
            [Paid(1, 1, 3, -500m), Paid(2, 2, 4, -5m), Received(3, 1, 2, 5, 500m), Paid(4, 1, 5, -7m)],
            [new Linked(1, 3, 2)]);

        var move = timeline.Rows.Select((row, index) => (row, index)).Single(found => found.row is MovesRow).index;
        var below = Assert.IsType<PaymentsRow>(timeline.Rows[move + 1]);
        Assert.Equal(1, Assert.Single(below.Items).PaymentId);
        Assert.Equal(Day(3), below.Items[0].Date);
        Assert.Equal(timeline.Rows.Select(row => row.Date).OrderByDescending(date => date), timeline.Rows.Select(row => row.Date));
    }

    [Fact]
    public void A_move_with_a_left_out_account_stays_on_the_account_that_is_shown()
    {
        var timeline = Timeline.Of([new Lane(1, true)],
            [Sent(1, 1, 2, 5, 50m), Received(2, 2, 1, 5, 50m), Paid(3, 2, 5, -10m)]);

        var item = Assert.Single(Assert.IsType<PaymentsRow>(Assert.Single(timeline.Rows)).Items);
        Assert.Equal((-50m, (long?)2), (item.Amount, item.OtherAccountId));
        Assert.Equal([3L], timeline.LeftOut);
    }

    [Fact]
    public void A_move_from_a_left_out_account_has_the_row_of_the_account_that_is_shown()
    {
        var timeline = Timeline.Of([new Lane(2, true)], [Sent(1, 1, 2, 5, 50m), Received(2, 2, 1, 5, 50m)]);

        var row = Assert.IsType<PaymentsRow>(Assert.Single(timeline.Rows));
        var item = Assert.Single(row.Items);
        Assert.Equal((2L, 50m, (long?)1), (item.PaymentId, item.Amount, item.OtherAccountId));
        Assert.Equal([1L, 2L], row.PaymentIds);
        Assert.Equal(2, row.LastDrawn);
    }

    [Theory]
    [InlineData(false, false, null)]
    [InlineData(true, true, null)]
    [InlineData(true, false, 2L)]
    public void A_payment_that_is_still_to_do_is_not_a_move_yet(bool placed, bool unknown, long? other)
    {
        IReadOnlyList<Account> accounts =
        [
            new Account(1, "NL00TEST0123456789", "Joint", AccountKind.Joint, "joint"),
            new Account(2, "1000009", "Holiday", AccountKind.Pot, "joint"),
        ];
        var payment = new Payment(1, 1,
            new BankTransaction("NL00TEST0123456789", "T1", Day(5), -50m, "1000009", "Holiday", "Overboeking", "", null, null),
            placed ? [new PlacedPart(-50m, null, 2, null, null, null, Unknown: unknown)] : []);

        Assert.Equal(other, Timeline.OtherAccount(payment, accounts));
    }

    [Fact]
    public void A_budget_with_one_account_has_only_payments()
    {
        var timeline = Timeline.Of([new Lane(1, true)], [Paid(1, 1, 5, -10m)]);

        Assert.IsType<PaymentsRow>(Assert.Single(timeline.Rows));
        Assert.Empty(timeline.LeftOut);
    }

    [Fact]
    public void Only_the_latest_months_are_shown_and_a_wanted_payment_brings_its_month()
    {
        var timeline = Timeline.Of(Lanes,
        [
            Paid(1, 1, 5, -1m),
            new TimelinePayment(2, 1, new DateOnly(2026, 11, 5), -1m, null),
            new TimelinePayment(3, 1, new DateOnly(2026, 9, 5), -1m, null),
        ]);

        Assert.Equal([1L, 2L], timeline.Latest(2).Rows.SelectMany(row => row.PaymentIds));
        Assert.Equal(3, timeline.Latest(2, holding: 3).Rows.Count);
    }

    [Theory]
    [InlineData(99.99, 1)]
    [InlineData(-100, 2)]
    [InlineData(699.99, 2)]
    [InlineData(700, 3)]
    public void The_dot_has_three_sizes(double amount, int size) => Assert.Equal(size, Timeline.Size((decimal)amount));

    [Fact]
    public void The_six_largest_groups_have_a_colour_and_the_others_none()
    {
        var lines = Enumerable.Range(1, 8)
            .Select(number => new BudgetLine(number, "joint", $"Group {number}", "Line", null, LineKind.Bill,
                [new AmountVersion(number * 10m, Rhythm.Monthly, null)], null))
            .ToList();

        var colours = GroupColours.Of(lines, Day(1));

        Assert.Equal(6, colours.Count);
        Assert.Equal(1, colours["Group 8"]);
        Assert.Equal(6, colours["Group 3"]);
        Assert.False(colours.ContainsKey("Group 2"));
    }

    [Fact]
    public void An_account_without_known_payments_has_no_balance()
    {
        var typed = new[] { new Balance(1, Day(20), 100m, "user") };

        Assert.Null(Timeline.Balance(typed, AccountHistory.Empty, Day(30)));
        var history = new AccountHistory([new Movement(Day(10), 5m)], [new Period(Day(10), Day(20))], []);
        Assert.Equal(100m, Timeline.Balance(typed, history, Day(30)));
        Assert.Null(Timeline.Balance(typed, history, Day(1)));
        Assert.Null(Timeline.Balance([], history, Day(30)));
    }

    private static TimelinePayment Paid(long id, long account, int day, decimal amount) =>
        new(id, account, Day(day), amount, null);

    private static TimelinePayment Sent(long id, long from, long to, int day, decimal amount) =>
        new(id, from, Day(day), -amount, to);

    private static TimelinePayment Received(long id, long to, long from, int day, decimal amount) =>
        new(id, to, Day(day), amount, from);
}
