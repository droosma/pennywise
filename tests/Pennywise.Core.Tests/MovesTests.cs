namespace Pennywise.Core.Tests;

public class MovesTests
{
    private static readonly DateOnly Today = new(2026, 12, 31);
    private static readonly Account Joint = new(1, "NL00TEST0100000001", "Joint account", AccountKind.Joint, "joint");
    private static readonly Account Savings = new(2, "1000001", "Bills savings", AccountKind.Bills, "joint");

    private long _next = 100;

    [Fact]
    public void What_is_not_needed_until_the_next_deposit_can_go_in_whole_tens()
    {
        var answer = Answer(Input(1500, [Line(1, "Power", 610)]));

        Assert.Equal((640m, 0m, 0m, 640m), (answer.CanGo, answer.MayComeBack, answer.Missing, answer.Net));
        Assert.Equal(new MoveBill(1, "Power", Today, 610), Assert.Single(answer.ToCome));
        Assert.Equal(new DateOnly(2027, 1, 1), answer.NextDeposit);
    }

    [Fact]
    public void The_rest_below_a_whole_ten_stays()
    {
        var answer = Answer(Input(1507.50m, [Line(1, "Power", 610)]));

        Assert.Equal((640m, 7.50m), (answer.CanGo, answer.RoundedOff));
    }

    [Fact]
    public void A_large_bill_without_a_transfer_may_come_back_and_only_the_difference_moves()
    {
        var answer = Answer(Input(1500, [Line(1, "Power", 610), Yearly(2, "Home insurance", 480)],
            Paid(new(2026, 12, 24), 2, 480)));

        Assert.Equal((640m, 480m, 160m), (answer.CanGo, answer.MayComeBack, answer.Net));
        Assert.Equal(new MoveBill(2, "Home insurance", new(2026, 12, 24), 480), Assert.Single(answer.ComeBack));
    }

    [Fact]
    public void A_transfer_from_the_savings_takes_the_bill_out_of_the_list()
    {
        var answer = Answer(Input(1500, [Line(1, "Power", 610), Yearly(2, "Home insurance", 480)],
            Paid(new(2026, 12, 24), 2, 480), Moved(new(2026, 12, 26), 480)));

        Assert.Empty(answer.ComeBack);
        Assert.Equal(640m, answer.Net);
    }

    [Fact]
    public void One_transfer_covers_the_oldest_bills_first_and_leaves_the_rest()
    {
        var answer = Answer(Input(1500, [Yearly(1, "Tax", 300), Yearly(2, "Home insurance", 480)],
            Paid(new(2026, 12, 1), 1, 300), Paid(new(2026, 12, 24), 2, 480), Moved(new(2026, 12, 26), 400)));

        var left = Assert.Single(answer.ComeBack);
        Assert.Equal((2L, 380m), (left.LineId, left.Amount));
    }

    [Fact]
    public void The_one_move_that_the_page_showed_settles_the_bill()
    {
        var input = Input(1340, [Line(1, "Power", 610), Yearly(2, "Home insurance", 480)],
            Paid(new(2026, 12, 24), 2, 480), Moved(new(2026, 12, 26), -160));

        var answer = Answer(input);

        Assert.Empty(answer.ComeBack);
        Assert.Equal((0m, 0m, 0m), (answer.CanGo, answer.Missing, answer.Net));
    }

    [Fact]
    public void Money_that_was_moved_back_as_the_page_showed_is_not_asked_to_go_again()
    {
        var answer = Answer(Input(1340, [Line(1, "Power", 610), Yearly(2, "Home insurance", 480)],
            Paid(new(2026, 12, 24), 2, 480), Moved(new(2026, 12, 26), 480)));

        Assert.Empty(answer.ComeBack);
        Assert.Equal(0m, answer.Net);
    }

    [Fact]
    public void The_answer_that_the_bill_was_paid_with_that_transfer_does_not_ask_to_move_it_back()
    {
        var bill = Paid(new(2026, 12, 24), 2, 480);
        var transfer = Moved(new(2026, 12, 26), 480);
        var input = Input(1340, [Line(1, "Power", 610), Yearly(2, "Home insurance", 480)], bill, transfer) with
        {
            Linked = [new Linked(bill.Id, transfer.Id, Savings.Id)],
        };

        var answer = Answer(input);

        Assert.Empty(answer.ComeBack);
        Assert.Equal(0m, answer.Net);
    }

    [Fact]
    public void A_move_that_was_limited_by_the_savings_is_not_asked_to_go_again()
    {
        var input = Input(960, [Line(1, "Power", 610), Yearly(2, "Home insurance", 480)],
            Paid(new(2026, 12, 24), 2, 480), Moved(new(2026, 12, 26), 100)) with
        {
            Savings = new AccountState(Savings, [new Balance(Savings.Id, Today, 0, "user")],
                new AccountHistory([], [], [new Movement(new(2026, 12, 26), -100)])),
        };

        var answer = Answer(input);

        Assert.Equal((100m, 380m), (answer.Kept.Sum(bill => bill.Amount), answer.ComeBack.Sum(bill => bill.Amount)));
        Assert.Equal(0m, answer.Net);
    }

    [Theory]
    [InlineData(25)]
    [InlineData(26)]
    public void A_payment_that_was_not_known_at_the_move_does_not_hide_it(int day)
    {
        var input = Input(1020, [Line(1, "Power", 610), Yearly(2, "Home insurance", 480)], typed: new(2026, 12, 24),
            others:
            [
                Paid(new(2026, 12, 20), 2, 480), Paid(new DateOnly(2026, 12, day), 9, 45),
                Moved(new(2026, 12, 26), 320),
            ]);

        var history = new AccountHistory(
            [new Movement(new(2026, 12, day), -45), new Movement(new(2026, 12, 26), 320)],
            [new Period(new(2026, 12, 25), new(2026, 12, 26))], []);
        input = input with { Joint = [input.Joint[0] with { History = history }] };

        var answer = Assert.IsType<Move.Answer>(Moves.For(input, new(2026, 12, 26)));

        Assert.Empty(answer.ComeBack);
        Assert.Equal(0m, answer.CanGo);
    }

    [Fact]
    public void A_deposit_day_after_the_known_balance_asks_for_the_balance()
    {
        var input = Input(900, [Line(1, "Power", 610)], typed: Today, others:
            [Deposited(new(2026, 11, 1)), Deposited(new(2026, 12, 1))]);

        var ask = Assert.IsType<Move.NeedsBalance>(Moves.For(input, new(2027, 1, 3)));

        Assert.Equal((Joint, Today), (ask.Account, ask.KnownTo));
    }

    [Fact]
    public void A_balance_of_after_the_deposit_day_counts_to_the_deposit_after_it()
    {
        var input = Input(1900, [Line(1, "Power", 610)], typed: new(2027, 1, 2), others:
            [Deposited(new(2026, 11, 1)), Deposited(new(2026, 12, 1))]);

        var answer = Assert.IsType<Move.Answer>(Moves.For(input, new(2027, 1, 3)));

        Assert.Equal(new DateOnly(2027, 2, 1), answer.NextDeposit);
    }

    [Fact]
    public void What_was_kept_back_can_go_again_after_the_next_deposit()
    {
        var answer = Answer(Input(1340, [Line(1, "Power", 610), Yearly(2, "Home insurance", 480)],
            Paid(new(2026, 11, 24), 2, 480), Moved(new(2026, 11, 26), -160)));

        Assert.Empty(answer.Kept);
        Assert.Equal(480m, answer.CanGo);
    }

    [Fact]
    public void An_older_bill_that_is_not_listed_does_not_hide_the_move_that_the_page_showed()
    {
        var answer = Answer(Input(1340, [Line(1, "Power", 610), Yearly(2, "Home insurance", 480), Yearly(3, "Tax", 300)],
            Paid(new(2026, 9, 20), 3, 300), Paid(new(2026, 12, 24), 2, 480), Moved(new(2026, 12, 26), -160)));

        Assert.Empty(answer.ComeBack);
    }

    [Theory]
    [InlineData(26)]
    [InlineData(28)]
    public void A_change_of_what_stays_does_not_bring_a_settled_bill_back(int day)
    {
        var input = Input(1340, [Line(1, "Power", 610), Yearly(2, "Home insurance", 480)],
            Paid(new(2026, 12, 24), 2, 480), Moved(new(2026, 12, 26), -160)) with
        {
            Stays = [new StaysSet(new(2026, 12, day), 400)],
        };

        var answer = Answer(input);

        Assert.Empty(answer.ComeBack);
        Assert.Equal((400m, 0m), (answer.Stays, answer.Net));
    }

    [Fact]
    public void A_bill_at_the_end_of_the_month_counts_before_a_deposit_on_the_first()
    {
        var today = new DateOnly(2027, 1, 28);
        var input = Input(1500, [Line(1, "Power", 610)], typed: today, others:
            [Paid(new(2026, 10, 31), 1, 610), Paid(new(2026, 11, 30), 1, 610), Paid(new(2026, 12, 31), 1, 610)]);

        var answer = Assert.IsType<Move.Answer>(Moves.For(input, today));

        Assert.Equal(new DateOnly(2027, 1, 31), Assert.Single(answer.ToCome).Date);
    }

    [Fact]
    public void A_new_bill_that_starts_before_the_next_deposit_counts()
    {
        var line = new BudgetLine(6, "joint", "Home", "Rent", null, LineKind.Bill,
            [new AmountVersion(900, Rhythm.Monthly, new DateOnly(2027, 1, 1))], null);

        var answer = Answer(Input(1500, [line], Deposited(new(2026, 12, 25))));

        Assert.Equal(new MoveBill(6, "Rent", new(2027, 1, 1), 900), Assert.Single(answer.ToCome));
    }

    [Fact]
    public void A_newer_payment_on_another_account_does_not_make_the_balance_old()
    {
        var interest = Paid(Today.AddDays(-1), 9, -2) with { AccountId = Savings.Id };

        var move = Moves.For(Input(1500, [], typed: Today.AddDays(-3), others: [interest]), Today);

        Assert.IsType<Move.Answer>(move);
    }

    [Fact]
    public void An_old_balance_of_the_savings_is_asked_again_when_something_may_come_back()
    {
        var input = Input(1500, [Yearly(2, "Home insurance", 480)], Paid(new(2026, 12, 24), 2, 480)) with
        {
            Savings = SavingsOn(Today.AddDays(-100), 100),
        };

        var ask = Assert.IsType<Move.NeedsBalance>(Moves.For(input, Today));

        Assert.Equal((Savings, Today.AddDays(-100)), (ask.Account, ask.KnownTo));
    }

    [Fact]
    public void Another_transfer_to_the_savings_does_not_settle_the_bill()
    {
        var answer = Answer(Input(1500, [Line(1, "Power", 610), Yearly(2, "Home insurance", 480)],
            Paid(new(2026, 12, 24), 2, 480), Moved(new(2026, 12, 26), -50)));

        Assert.Single(answer.ComeBack);
    }

    [Fact]
    public void A_bill_that_was_paid_with_saved_money_is_not_in_the_list()
    {
        var bill = Paid(new(2026, 12, 24), 2, 480);
        var input = Input(1500, [Yearly(2, "Home insurance", 480)], bill) with { Linked = [new Linked(bill.Id, 999, 3)] };

        Assert.Empty(Answer(input).ComeBack);
    }

    [Fact]
    public void Money_that_came_back_on_the_bill_is_taken_off()
    {
        var answer = Answer(Input(1500, [Yearly(2, "Home insurance", 480)],
            Paid(new(2026, 12, 20), 2, 480), Paid(new(2026, 12, 27), 2, -80)));

        Assert.Equal(400m, answer.MayComeBack);
    }

    [Fact]
    public void A_used_reserve_may_come_back()
    {
        var reserve = new BudgetLine(3, "joint", "Home", "Vet", null, LineKind.Reserve,
            [new AmountVersion(400, Rhythm.Yearly, null)], null);

        var answer = Answer(Input(1500, [reserve], Paid(new(2026, 12, 10), 3, 120)));

        Assert.Equal(120m, answer.MayComeBack);
    }

    [Fact]
    public void A_bill_of_more_than_60_days_ago_is_not_listed()
    {
        var answer = Answer(Input(1500, [Yearly(2, "Home insurance", 480)], Paid(new(2026, 10, 1), 2, 480)));

        Assert.Empty(answer.ComeBack);
    }

    [Fact]
    public void Not_more_comes_back_than_the_savings_hold()
    {
        var input = Input(1500, [Yearly(2, "Home insurance", 480)], Paid(new(2026, 12, 24), 2, 480)) with
        {
            Savings = SavingsOn(Today, 100),
        };

        var answer = Answer(input);

        Assert.Equal((100m, 380m), (answer.MayComeBack, answer.BackNotThere));
    }

    [Fact]
    public void Without_a_balance_of_the_savings_the_page_asks_for_it_before_it_says_what_may_come_back()
    {
        var input = Input(1500, [Yearly(2, "Home insurance", 480)], Paid(new(2026, 12, 24), 2, 480)) with
        {
            Savings = new AccountState(Savings, [], AccountHistory.Empty),
        };

        var ask = Assert.IsType<Move.NeedsBalance>(Moves.For(input, Today));

        Assert.Equal(Savings, ask.Account);
    }

    [Fact]
    public void Too_little_money_says_how_much_is_missing()
    {
        var answer = Answer(Input(770, [Line(1, "Power", 610)]));

        Assert.Equal((0m, 90m), (answer.CanGo, answer.Missing));
    }

    [Fact]
    public void A_bill_that_is_due_after_the_next_deposit_does_not_count()
    {
        var answer = Answer(Input(1500, [Yearly(2, "Home insurance", 480)], Paid(new(2026, 2, 1), 2, 480)));

        Assert.Empty(answer.ToCome);
    }

    [Fact]
    public void A_bill_that_does_not_come_every_month_and_is_due_before_the_deposit_counts()
    {
        var answer = Answer(Input(1500, [Yearly(2, "Home insurance", 480)],
            Paid(new(2025, 12, 31), 2, 480)));

        Assert.Equal(480m, Assert.Single(answer.ToCome).Amount);
    }

    [Fact]
    public void A_monthly_bill_that_came_does_not_count_again()
    {
        var answer = Answer(Input(1500, [Line(1, "Power", 610)],
            Paid(new(2026, 10, 28), 1, 610), Paid(new(2026, 11, 28), 1, 610), Paid(new(2026, 12, 28), 1, 610)));

        Assert.Empty(answer.ToCome);
    }

    [Fact]
    public void A_monthly_bill_that_did_not_come_counts_on_its_usual_day()
    {
        var input = Input(1500, [Line(1, "Power", 610)], typed: new(2026, 12, 26), others:
            [Deposited(new(2026, 11, 25)), Paid(new(2026, 11, 28), 1, 610), Deposited(new(2026, 12, 25))]);

        var answer = Assert.IsType<Move.Answer>(Moves.For(input, new(2026, 12, 26)));

        Assert.Equal(new DateOnly(2027, 1, 25), answer.NextDeposit);
        Assert.Equal(new[] { new DateOnly(2026, 12, 28) }, answer.ToCome.Select(bill => bill.Date));
    }

    [Fact]
    public void A_bill_every_week_counts_each_time_before_the_deposit()
    {
        var line = new BudgetLine(4, "joint", "Home", "Pet food", null, LineKind.Bill,
            [new AmountVersion(45, Rhythm.EveryWeeks(1), null)], null);

        var answer = Answer(Input(1500, [line], Deposited(new(2026, 12, 15)), Paid(new(2026, 12, 29), 4, 45)));

        Assert.Equal(
            new[] { new DateOnly(2027, 1, 5), new DateOnly(2027, 1, 12) }, answer.ToCome.Select(bill => bill.Date));
    }

    [Fact]
    public void A_bill_that_is_paid_in_pieces_counts_with_what_is_left()
    {
        var input = Input(1500, [Line(5, "Groceries", 650)],
            Deposited(new(2026, 12, 1)),
            Paid(new(2026, 11, 3), 5, 100), Paid(new(2026, 11, 10), 5, 100),
            Paid(new(2026, 12, 3), 5, 100), Paid(new(2026, 12, 10), 5, 100));

        Assert.Equal(450m, Assert.Single(Answer(input).ToCome).Amount);
    }

    [Theory]
    [InlineData(7, false)]
    [InlineData(8, true)]
    public void A_balance_of_more_than_7_days_old_is_asked_again(int age, bool asked)
    {
        var move = Moves.For(Input(1500, [], typed: Today.AddDays(-age)), Today);

        Assert.Equal(asked, move is Move.NeedsBalance);
    }

    [Fact]
    public void A_balance_older_than_the_newest_payment_is_asked_again()
    {
        var move = Moves.For(Input(1500, [], typed: Today.AddDays(-3), others: [Paid(Today.AddDays(-1), 9, 10)]), Today);

        Assert.Equal(Today.AddDays(-3), Assert.IsType<Move.NeedsBalance>(move).KnownTo);
    }

    [Fact]
    public void A_statement_that_counts_on_from_an_old_balance_makes_it_up_to_date()
    {
        var typed = Today.AddDays(-40);
        var input = Input(1500, [], typed: typed);
        var history = new AccountHistory([new Movement(Today.AddDays(-2), 100)],
            [new Period(typed.AddDays(1), Today.AddDays(-2))], []);
        input = input with { Joint = [input.Joint[0] with { History = history }] };

        var answer = Answer(input);

        Assert.Equal((1600m, Today.AddDays(-2)), (answer.Balance, answer.BalanceDate));
    }

    [Fact]
    public void Nothing_is_said_when_the_money_waits_on_the_joint_account() =>
        Assert.Null(Moves.For(Input(1500, []) with { Savings = new AccountState(Joint, [], AccountHistory.Empty) }, Today));

    private static Move.Answer Answer(MoveInput input) => Assert.IsType<Move.Answer>(Moves.For(input, Today));

    private MoveInput Input(decimal balance, BudgetLine[] lines, params Payment[] payments) =>
        Input(balance, lines, Today, payments);

    private MoveInput Input(decimal balance, BudgetLine[] lines, DateOnly typed, Payment[]? others = null)
    {
        var payments = others ?? [];
        var joint = new AccountState(Joint, [new Balance(Joint.Id, typed, balance, "user")], AccountHistory.Empty);
        return new MoveInput([joint], SavingsOn(Today, 5000), [], lines, payments, [], new Dictionary<long, int>());
    }

    private static AccountState SavingsOn(DateOnly typed, decimal balance) =>
        new(Savings, [new Balance(Savings.Id, typed, balance, "user")], AccountHistory.Empty);

    private static BudgetLine Line(long id, string name, decimal amount) =>
        new(id, "joint", "Home", name, null, LineKind.Bill, [new AmountVersion(amount, Rhythm.Monthly, null)], null);

    private static BudgetLine Yearly(long id, string name, decimal amount) =>
        new(id, "joint", "Home", name, null, LineKind.Bill, [new AmountVersion(amount, Rhythm.Yearly, null)], null);

    private Payment Paid(DateOnly date, long line, decimal amount) =>
        Payment(date, -amount, new PlacedPart(-amount, line, null, null, null, null));

    private Payment Moved(DateOnly date, decimal amount) =>
        Payment(date, amount, new PlacedPart(amount, null, Savings.Id, null, null, null));

    private Payment Deposited(DateOnly date) =>
        Payment(date, 1000, new PlacedPart(1000, null, null, null, null, null, DepositPerson: "Kim", DepositMonth: date));

    private Payment Payment(DateOnly date, decimal amount, PlacedPart part) => new(_next++, Joint.Id,
        new BankTransaction(Joint.Number, $"T{_next}", date, amount, "", "Somebody", "Overboeking", "", null, null),
        [part]);
}
