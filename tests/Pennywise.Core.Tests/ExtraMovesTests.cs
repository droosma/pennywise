using Pennywise.Core;

namespace Pennywise.Core.Tests;

public sealed class ExtraMovesTests
{
    private static readonly DateOnly Start = new(2027, 1, 2);

    private static readonly Account Own = new(1, "NL00TEST0000000001", "Sam's account", AccountKind.Personal, "Sam");
    private static readonly Account Savings = new(2, "NL00TEST0000000002", "Savings", AccountKind.Pot, "Sam");

    private static BudgetLine Line(long id, LineKind kind, decimal amount, int months = 1, string owner = "Sam") =>
        new(id, owner, "Looks", $"Line {id}", null, kind, [new AmountVersion(amount, Rhythm.EveryMonths(months), null)], null);

    private static ExtraMove Move(long id, DateOnly date, long line, long? to, decimal amount, DateOnly? undone = null) =>
        new(id, id, date, line, to, to is null ? Own.Id : null, to is null ? Savings.Id : null, amount, "sam", "", date,
            UndoneOn: undone);

    private static Payment Paid(long id, Account account, DateOnly date, decimal amount, string counter) => new(id, account.Id,
        new BankTransaction(account.Number, $"{id}", date, amount, counter, "", "", "", null, null), []);

    [Theory]
    [InlineData(1, -105.50, true)]
    [InlineData(14, -105.50, true)]
    [InlineData(20, -105.50, false)]
    [InlineData(1, -100, false)]
    [InlineData(-1, -105.50, false)]
    public void A_transfer_belongs_to_the_step_with_the_same_accounts_and_amount_within_14_days(
        int days, double amount, bool seen)
    {
        var payment = Paid(1, Own, Start.AddDays(days), (decimal)amount, Savings.Number);

        var transfer = Assert.Single(ExtraMoves.Transfers([Move(1, Start, 1, null, 105.50m)], [payment], [Own, Savings]));

        Assert.Equal(seen, transfer.SeenOn is not null);
        Assert.Equal(seen ? [1L] : [], transfer.PaymentIds);
    }

    [Fact]
    public void Both_statements_of_one_transfer_belong_to_one_step_and_the_next_step_needs_its_own()
    {
        Payment[] payments =
            [Paid(1, Own, Start, -10m, Savings.Number), Paid(2, Savings, Start, 10m, Own.Number)];

        var transfers = ExtraMoves.Transfers([Move(1, Start, 1, null, 10m), Move(2, Start, 2, null, 10m)], payments,
            [Own, Savings]);

        Assert.Equal([2, 0], transfers.Select(transfer => transfer.PaymentIds.Count));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(0, 2)]
    [InlineData(1, 3)]
    public void A_transfer_after_move_undo_and_move_again_belongs_to_the_second_move(int undoAfter, int paidAfter)
    {
        var undone = Start.AddDays(undoAfter);
        var payment = Paid(1, Own, Start.AddDays(paidAfter), -48m, Savings.Number);

        var transfers = ExtraMoves.Transfers(
            [Move(1, Start, 1, null, 48m, undone), Move(2, undone, 1, null, 48m)], [payment], [Own, Savings]);

        Assert.Equal([0, 1], transfers.Select(transfer => transfer.PaymentIds.Count));
    }

    [Theory]
    [InlineData(2, true)]
    [InlineData(3, false)]
    public void An_undone_move_takes_only_a_transfer_from_before_the_undo(int paidAfter, bool taken)
    {
        var payment = Paid(1, Own, Start.AddDays(paidAfter), -48m, Savings.Number);

        var claimed = ExtraMoves.Claimed([Move(1, Start, 1, null, 48m, Start.AddDays(2))], [payment], [Own, Savings]);

        Assert.Equal(taken, claimed.Contains(payment.Id));
    }

    [Fact]
    public void A_transfer_that_does_not_come_is_asked_about_after_14_days()
    {
        var transfer = Assert.Single(ExtraMoves.Transfers([Move(1, Start, 1, null, 10m)], [], [Own, Savings]));

        Assert.False(transfer.Late(Start.AddDays(14)));
        Assert.True(transfer.Late(Start.AddDays(15)));
    }

    [Theory]
    [InlineData(40, 7.60)]
    [InlineData(20, -12.40)]
    public void A_line_below_zero_takes_more_or_less_than_it_needs_from_another_line(double moved, double there)
    {
        var line = Line(2, LineKind.Keep, 20m);

        var state = Reserves.On(line, Start, 0m, [(Start, 32.40m)], Start,
            moved: ExtraMoves.PerLine([Move(1, Start, 1, 2, (decimal)moved)])[2]);

        Assert.Equal((decimal)there, state.Balance);
    }

    [Fact]
    public void Money_moved_into_a_line_that_stops_saving_is_extra_above_its_goal()
    {
        var line = Line(2, LineKind.Reserve, 120m, 12);

        var state = Reserves.On(line, Start, 100m, [], Start, moved: ExtraMoves.PerLine([Move(1, Start, 1, 2, 50m)])[2]);

        Assert.Equal((150m, 30m), (state.Balance, state.Extra));
    }

    [Fact]
    public void Lines_and_account_add_up_after_any_order_of_months_purchases_moves_and_undos()
    {
        var random = new Random(308);
        for (var round = 0; round < 200; round++)
        {
            var lines = new[] { Line(1, LineKind.Keep, 10m), Line(2, LineKind.Keep, 25m), Line(3, LineKind.Keep, 40m) };
            var spent = lines.ToDictionary(line => line.Id, _ => new List<(DateOnly, decimal)>());
            var moves = new List<ExtraMove>();
            var day = Start;
            var account = 300m;
            for (var step = 0; step < 30; step++)
            {
                var next = day.AddDays(random.Next(0, 40));
                for (var date = day.AddDays(1); date <= next; date = date.AddDays(1))
                {
                    account += date.Day == 1 ? 75m : 0m;
                }

                day = next;
                var line = random.Next(1, 4);
                var amount = random.Next(1, 5000) / 100m;
                switch (random.Next(3))
                {
                    case 0:
                        spent[line].Add((day, amount));
                        account -= amount;
                        break;
                    case 1:
                        var to = random.Next(2) == 0 ? (long?)null : line % 3 + 1;
                        moves.Add(Move(moves.Count + 1, day, line, to, amount));
                        account -= to is null ? amount : 0m;
                        break;
                    default:
                        var open = moves.Where(move => move.UndoneOn is null).ToList();
                        if (open.Count > 0)
                        {
                            var undone = open[random.Next(open.Count)];
                            moves[moves.IndexOf(undone)] = undone with { UndoneOn = day };
                            account += undone.ToLineId is null ? undone.Amount : 0m;
                        }

                        break;
                }

                var moved = ExtraMoves.PerLine(moves);
                var there = lines.Sum(line => Reserves.On(line, Start, 100m, spent[line.Id], day, moved: moved[line.Id]).Balance);
                Assert.Equal(account, there);
            }
        }
    }

    [Theory]
    [InlineData(13, true)]
    [InlineData(11, false)]
    public void What_was_never_needed_is_said_only_with_12_months_of_payments(int months, bool said)
    {
        var line = Line(1, LineKind.Keep, 10m);
        var today = new DateOnly(2028, 6, 15);

        var never = Reserves.NeverBelow(line, 200m, [(today.AddMonths(-months), 40m)], [], today);

        Assert.Equal(said, never is not null);
    }

    [Fact]
    public void What_was_never_needed_is_the_lowest_of_the_last_12_months()
    {
        var line = Line(1, LineKind.Keep, 10m);
        var today = new DateOnly(2028, 6, 15);
        var spent = new (DateOnly, decimal)[] { (today.AddMonths(-13), 5m), (today.AddDays(-2), 100m) };

        Assert.Equal(44m, Reserves.NeverBelow(line, 64m, spent, [], today));
        Assert.Null(Reserves.NeverBelow(line, 0m, spent, [], today));
    }

    [Theory]
    [InlineData(100, 0)]
    [InlineData(0, 100)]
    public void The_pot_keeps_what_is_still_to_move_out_of_no_purpose(double balanceLeft, double leaving)
    {
        var account = new Account(3, "NL00TEST0000000003", "Savings for bills", AccountKind.Bills, "joint");
        var line = Line(1, LineKind.Keep, 10m, owner: "joint");
        var balance = CountedBalance.Typed(new Balance(3, Start, 900m + (decimal)leaving, "sam"));

        var pot = Pots.Contents(new PotInput(account, balance, 250m, [line], [], new Dictionary<long, int>(),
            new Dictionary<long, ReserveStart> { [1] = new(Start, 120m + (decimal)balanceLeft) }, 0,
            Moved: ExtraMoves.PerLine([Move(1, Start, 1, null, 100m)]),
            Leaving: leaving > 0 ? [new Leaving("Savings", 100m)] : null), Start);

        Assert.Equal((decimal)leaving, pot.ToMove);
        Assert.Equal(pot.Balance - 250m - pot.ReservesHeld - pot.Extra - pot.ToMove, pot.NoPurpose);
        Assert.Equal(900m + (decimal)leaving - 250m - 20m - (decimal)balanceLeft - (decimal)leaving, pot.NoPurpose);
    }

    [Theory]
    [InlineData(30, 0)]
    [InlineData(50, 10)]
    public void The_deposit_changes_only_when_more_than_the_extra_leaves_a_reserve(double moved, double added)
    {
        var line = Line(1, LineKind.Reserve, 120m, 12, "joint");
        var states = Reserves.States([line], [], new[] { (Id: 1L, Start: new ReserveStart(Start, 150m)) }
            .ToLookup(start => start.Id, start => start.Start), false, Start,
            moved: ExtraMoves.PerLine([Move(1, Start, 1, null, (decimal)moved)]));

        Assert.Equal((decimal)added, Deposits.Added([line], states, Start.AddMonths(1))[1]);
    }
}
