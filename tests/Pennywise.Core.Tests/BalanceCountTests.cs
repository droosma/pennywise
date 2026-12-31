namespace Pennywise.Core.Tests;

public class BalanceCountTests
{
    private static readonly DateOnly Today = new(2026, 12, 31);
    private static readonly DateOnly NewYear = new(2025, 12, 31);
    private static readonly Account Joint = new(1, "NL00TEST0123456789", "Joint account", AccountKind.Joint, "joint");
    private static readonly Account Savings = new(2, "1000001", "Savings", AccountKind.Pot, "joint");
    private static readonly Account Food = new(3, "1000002", "Food", AccountKind.Pot, "joint");

    [Fact]
    public void One_balance_gives_the_balance_of_1_January_and_the_year()
    {
        var year = Year([Typed(1, Today, 1000)], [Own(1, 2, 2, 300), Own(2, 3, 3, -120)]);

        var joint = year.Accounts[0];
        Assert.Equal((820m, 1000m, 180m), (joint.Start!.Amount, joint.End!.Amount, joint.Difference!.Value));
        Assert.Equal(Today, joint.Start.From.Date);
        Assert.Equal(2, joint.Payments.Count);
    }

    [Fact]
    public void A_payment_after_the_typed_date_counts_and_one_on_that_date_is_already_in_it()
    {
        var history = new AccountHistory([new(new(2026, 3, 1), -40), new(new(2026, 3, 2), -50)], [], []);

        var counted = BalanceCount.On([Typed(1, new(2026, 3, 1), 1000)], history, Today)!;

        Assert.Equal(950m, counted.Amount);
        Assert.Equal(new DateOnly(2026, 3, 1), counted.From.Date);
    }

    [Fact]
    public void A_second_balance_shows_the_difference_and_counts_from_the_typed_one()
    {
        Balance[] typed = [Typed(1, NewYear, 1000), Typed(1, new(2026, 7, 1), 1112.40m)];
        var history = new AccountHistory([new(new(2026, 3, 1), 100), new(new(2026, 8, 1), 10)], [], []);

        var check = BalanceCount.Checks(typed, history)[1];

        Assert.Equal((1100m, 12.40m), (check.Counted, check.Unexplained));
        Assert.Equal(1122.40m, BalanceCount.On(typed, history, Today)!.Amount);
        Assert.Equal(1000m, BalanceCount.On(typed, history, new(2026, 1, 31))!.Amount);
        Assert.Null(BalanceCount.Checks(typed, history)[0].Counted);
    }

    [Fact]
    public void An_account_without_a_statement_is_counted_from_the_transfers_of_another_account()
    {
        var year = Year([Typed(2, Today, 500)],
        [
            Transfer(1, Joint, Savings, new(2026, 2, 1), -100),
            Transfer(2, Joint, Savings, new(2026, 6, 1), 30),
        ]);

        var savings = year.Accounts[1];
        Assert.Equal((430m, 500m), (savings.Start!.Amount, savings.End!.Amount));
        Assert.Equal(StatementCover.None, savings.Coverage.Cover);
        Assert.Equal((0, 2), (savings.Payments.Count, savings.Transfers.Count));
    }

    [Fact]
    public void A_deposit_lowers_the_typed_balance_of_a_personal_account_without_a_statement()
    {
        var personal = new Account(4, "NL00TEST0000000011", "Sam", AccountKind.Personal, "Sam");
        var deposit = Transfer(1, Joint, personal, new(2026, 2, 1), 600) with { Parts = [] };

        var year = Overview.Of([Joint, personal], [deposit], Stated(1), [Typed(4, NewYear, 1000)], null, Today);

        Assert.Equal(400m, year.Accounts[1].End!.Amount);
    }

    [Fact]
    public void A_transfer_that_is_in_two_statements_counts_once_for_each_account()
    {
        var year = Year([Typed(1, Today, 900), Typed(2, Today, 600)],
        [
            Transfer(1, Joint, Savings, new(2026, 2, 1), -100),
            Transfer(2, Savings, Joint, new(2026, 2, 1), 100),
        ], new() { [2] = [new(new(2026, 1, 3), new(2026, 12, 28))] });

        Assert.Equal((1000m, 900m), (year.Accounts[0].Start!.Amount, year.Accounts[0].End!.Amount));
        Assert.Equal((500m, 600m), (year.Accounts[1].Start!.Amount, year.Accounts[1].End!.Amount));
        Assert.Equal(StatementCover.Whole, year.Accounts[1].Coverage.Cover);
    }

    [Fact]
    public void A_gap_in_the_statements_is_named_and_filled_from_the_other_statements()
    {
        var year = Year([Typed(2, Today, 600)],
        [
            Transfer(1, Savings, Joint, new(2026, 1, 5), 100),
            Transfer(2, Joint, Savings, new(2026, 5, 1), -40),
            Transfer(3, Savings, Joint, new(2026, 12, 28), 10),
        ], new() { [2] = [new(new(2026, 1, 2), new(2026, 3, 1)), new(new(2026, 9, 1), new(2026, 12, 28))] });

        var savings = year.Accounts[1];
        Assert.Equal(StatementCover.Part, savings.Coverage.Cover);
        Assert.Equal(new Period(new(2026, 3, 1), new(2026, 9, 1)), Assert.Single(savings.Coverage.Gaps));
        Assert.Equal(450m, savings.Start!.Amount);
    }

    [Fact]
    public void A_statement_that_ends_before_today_does_not_cover_the_whole_period()
    {
        var history = new AccountHistory([], [new(new(2026, 1, 1), new(2026, 11, 1))], []);

        var counted = BalanceCount.On([Typed(1, NewYear, 10)], history, Today)!;

        Assert.Equal(StatementCover.Part, counted.Coverage.Cover);
        Assert.Equal(new Period(new(2026, 1, 1), new(2026, 11, 1)), counted.Coverage.Stated);
    }

    [Fact]
    public void A_1_January_counted_from_an_earlier_year_is_covered_only_with_a_statement_of_that_time()
    {
        var year = Year([Typed(1, new(2025, 3, 1), 1000), Typed(1, new(2026, 7, 1), 900)], [],
            new() { [1] = [new(new(2026, 3, 1), Today)] });

        var joint = year.Accounts[0];
        Assert.Equal(new DateOnly(2025, 3, 1), joint.Start!.From.Date);
        Assert.Equal(StatementCover.Part, joint.Coverage.Cover);
    }

    [Fact]
    public void Of_two_balances_for_one_date_the_last_typed_one_counts()
    {
        Balance[] typed = [Typed(1, Today, 100), Typed(1, Today, 120)];

        Assert.Equal(120m, BalanceCount.On(typed, AccountHistory.Empty, Today)!.Amount);
        Assert.Equal([true, false], BalanceCount.Checks(typed, AccountHistory.Empty).Select(check => check.Replaced));
    }

    [Fact]
    public void The_sum_holds_only_the_accounts_with_a_balance_and_says_how_many_it_does_not()
    {
        var year = Year([Typed(1, Today, 100), Typed(2, Today, 50)], [], Stated(1, 2));

        Assert.Equal((2, 1), (year.Known.Count(), year.Unknown));
        Assert.Equal((150m, 150m, 0m), (year.Start, year.Now, year.Difference));
        Assert.Null(year.Accounts[2].End);
    }

    [Fact]
    public void A_year_can_be_chosen_when_there_is_more_than_one()
    {
        var payments = new[] { Own(1, 3, 1, 10, 2025), Own(2, 3, 1, 5) };

        var files = new Dictionary<long, IReadOnlyList<Period>> { [1] = [new(new(2025, 1, 2), Today)] };

        var last = Overview.Of([Joint], payments, files, [Typed(1, Today, 100)], 2025, Today);

        Assert.Equal([2025, 2026], last.Years);
        Assert.Equal((2025, new DateOnly(2025, 12, 31)), (last.Year, last.End));
        Assert.Equal((85m, 95m), (last.Start, last.Now));
        Assert.Equal([2026], Year([Typed(1, Today, 100)], []).Years);
    }

    [Fact]
    public void An_account_without_a_statement_and_one_balance_of_today_has_no_year()
    {
        var year = Year([Typed(1, Today, 100), Typed(2, Today, 500)], [Transfer(1, Joint, Savings, new(2026, 2, 1), -100)],
            Stated(1));

        Assert.False(year.Accounts[1].HasYear);
        Assert.Equal([Joint], year.Known.Select(account => account.Account));
        Assert.Equal((year.Accounts[0].Start!.Amount, 100m), (year.Start, year.Now));
        Assert.Equal((Savings, 500m), (Assert.Single(year.LeftOut).Account, year.NowLeftOut));
    }

    [Theory]
    [InlineData(2025, 12, 24, true)]
    [InlineData(2026, 1, 1, true)]
    [InlineData(2025, 12, 23, false)]
    [InlineData(2026, 1, 2, false)]
    public void A_balance_on_or_just_before_1_January_and_a_later_one_make_a_year(int year, int month, int day, bool known)
    {
        var overview = Year([Typed(2, new(year, month, day), 300), Typed(2, Today, 500)], []);

        Assert.Equal(known, overview.Accounts[1].HasYear);
    }

    [Fact]
    public void A_balance_typed_on_1_January_is_the_start_and_an_older_one_is_not()
    {
        var overview = Year([Typed(2, new(2025, 3, 1), 900), Typed(2, new(2026, 1, 1), 300), Typed(2, Today, 500)], []);

        Assert.Equal((300m, 200m), (overview.Start, overview.Difference));
    }

    [Fact]
    public void One_balance_of_1_January_without_a_statement_is_not_a_year()
    {
        Assert.False(Year([Typed(2, new(2026, 1, 1), 300)], []).Accounts[1].HasYear);
    }

    [Theory]
    [InlineData(1, 1, 11, 27, 11, 30, true)]
    [InlineData(1, 1, 11, 27, 12, 31, false)]
    [InlineData(3, 1, 12, 31, 12, 31, false)]
    [InlineData(1, 1, 12, 31, 12, 31, true)]
    public void A_statement_makes_a_year_when_it_covers_until_the_newest_balance(
        int fromMonth, int fromDay, int lastMonth, int lastDay, int typedMonth, int typedDay, bool known)
    {
        var overview = Year([Typed(1, new(2026, typedMonth, typedDay), 100)], [],
            new() { [1] = [new(new(2026, fromMonth, fromDay), new(2026, lastMonth, lastDay))] });

        Assert.Equal(known, overview.Accounts[0].HasYear);
    }

    [Fact]
    public void A_year_that_is_over_needs_a_balance_at_both_ends_without_a_statement()
    {
        Balance[] start = [Typed(2, new(2024, 12, 31), 100), Typed(2, Today, 500)];

        var open = Overview.Of([Savings], [], new Dictionary<long, IReadOnlyList<Period>>(), start, 2025, Today);
        var closed = Overview.Of([Savings], [], new Dictionary<long, IReadOnlyList<Period>>(),
            [.. start, Typed(2, new(2026, 1, 1), 180)], 2025, Today);

        Assert.False(open.Accounts[0].HasYear);
        Assert.Equal((100m, 180m), (closed.Start, closed.Now));
    }

    [Fact]
    public void One_balance_of_1_January_and_a_statement_of_last_year_is_not_a_year()
    {
        var year = Year([Typed(1, new(2026, 1, 1), 300)], [],
            new() { [1] = [new(new(2025, 1, 2), new(2026, 1, 1))] });

        Assert.False(year.Accounts[0].HasYear);
    }

    [Fact]
    public void An_older_balance_does_not_take_away_the_year_of_a_statement()
    {
        var year = Year([Typed(1, new(2025, 3, 1), 900), Typed(1, Today, 1000)], [Own(1, 1, 2, 300), Own(2, 3, 3, -120)]);

        var joint = year.Accounts[0];
        Assert.True(joint.HasYear);
        Assert.Equal((820m, Today), (joint.Start!.Amount, joint.Start.From.Date));
        Assert.Equal(StatementCover.Whole, joint.Coverage.Cover);
    }

    [Fact]
    public void A_statement_from_1_January_counts_the_start_back_and_not_from_an_earlier_balance()
    {
        var year = Year([Typed(1, new(2025, 12, 24), 900), Typed(1, Today, 1000)], [Own(1, 1, 2, 300)],
            new() { [1] = [new(new(2026, 1, 2), Today)] });

        var joint = year.Accounts[0];
        Assert.True(joint.HasYear);
        Assert.Equal((700m, Today), (joint.Start!.Amount, joint.Start.From.Date));
    }

    [Fact]
    public void A_balance_of_1_January_is_the_start_also_when_a_statement_covers_an_older_one()
    {
        var year = Year([Typed(1, new(2025, 3, 1), 900), Typed(1, new(2026, 1, 1), 300), Typed(1, Today, 500)], [],
            new() { [1] = [new(new(2025, 1, 2), Today)] });

        Assert.Equal((300m, new DateOnly(2026, 1, 1)), (year.Accounts[0].Start!.Amount, year.Accounts[0].Start!.From.Date));
    }

    [Fact]
    public void An_older_balance_does_not_take_away_a_year_that_is_over()
    {
        var files = new Dictionary<long, IReadOnlyList<Period>> { [1] = [new(new(2025, 1, 2), new(2026, 12, 31))] };
        Balance[] typed = [Typed(1, new(2024, 3, 1), 900), Typed(1, Today, 1000)];

        var joint = Overview.Of([Joint], [], files, typed, 2025, Today).Accounts[0];

        Assert.True(joint.HasYear);
        Assert.Equal((1000m, 1000m), (joint.Start!.Amount, joint.End!.Amount));
    }

    [Fact]
    public void A_balance_of_31_December_goes_before_one_of_1_January_at_both_ends_of_a_year()
    {
        Balance[] typed =
        [
            Typed(2, new(2024, 12, 31), 9000), Typed(2, new(2025, 1, 1), 9100),
            Typed(2, new(2025, 12, 31), 10000), Typed(2, new(2026, 1, 1), 10150), Typed(2, Today, 10500),
        ];
        var files = new Dictionary<long, IReadOnlyList<Period>>();

        var over = Overview.Of([Savings], [], files, typed, 2025, Today);
        var running = Overview.Of([Savings], [], files, typed, 2026, Today);

        Assert.Equal((9000m, 10000m), (over.Start, over.Now));
        Assert.Equal((10000m, 500m), (running.Start, running.Difference));
    }

    [Theory]
    [InlineData("NL00TEST0123456789", false)]
    [InlineData("XX00 KNAB 0123 4567 89", true)]
    [InlineData("DE00123456780123456789", false)]
    [InlineData("BE00123456789012", false)]
    [InlineData("V12345678", true)]
    public void Only_an_IBAN_of_another_bank_cannot_be_read_from_Knab(string number, bool reads)
    {
        Assert.Equal(reads, KnabCsv.Reads(number));
    }

    private static Dictionary<long, IReadOnlyList<Period>> Stated(params long[] accounts) =>
        accounts.ToDictionary(account => account, _ => (IReadOnlyList<Period>)[new(new(2026, 1, 1), Today)]);

    private static Overview Year(
        IReadOnlyList<Balance> typed, IReadOnlyList<Payment> payments, Dictionary<long, IReadOnlyList<Period>>? files = null)
    {
        files ??= [];
        if (payments.Any(payment => payment.AccountId == 1))
            files.TryAdd(1, [new(new(2026, 1, 1), Today)]);

        return Overview.Of([Joint, Savings, Food], payments, files, typed, null, Today);
    }

    private static Balance Typed(long account, DateOnly date, decimal amount) => new(account, date, amount, "Sam");

    private static Payment Own(long id, int month, int day, decimal amount, int year = 2026) =>
        new(id, 1, new BankTransaction(Joint.Number, $"{id}", new(year, month, day), amount, "", "Sample shop", "Card", "", null, null), []);

    private static Payment Transfer(long id, Account from, Account counter, DateOnly date, decimal amount) =>
        new(id, from.Id, new BankTransaction(from.Number, $"{id}", date, amount, counter.Number, counter.Name, "Transfer", "", null, null), []);
}
