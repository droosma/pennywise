namespace Pennywise.Core.Tests;

public class HouseholdMonthsTests
{
    private static readonly HouseholdMonths Twentieth = new(20);
    private static readonly Account Joint = new(1, "NL00TEST0100000001", "Joint account", AccountKind.Joint, "joint");
    private static readonly Account Savings = new(2, "1000001", "Bills savings", AccountKind.Bills, "joint");

    private static readonly HashSet<DateOnly> Holidays =
    [
        new(2025, 12, 25), new(2025, 12, 26),
        new(2026, 1, 1), new(2026, 4, 6), new(2026, 4, 27), new(2026, 5, 14), new(2026, 5, 25), new(2026, 12, 25), new(2026, 12, 26),
        new(2027, 1, 1), new(2027, 3, 29), new(2027, 4, 27), new(2027, 5, 6), new(2027, 5, 17), new(2027, 12, 25), new(2027, 12, 26),
        new(2028, 1, 1), new(2028, 4, 17), new(2028, 4, 27), new(2028, 5, 25), new(2028, 6, 5), new(2028, 12, 25), new(2028, 12, 26),
    ];

    private long _next = 100;

    public static TheoryData<int> Days => [1, 15, 20, 26, 28, HouseholdMonths.LastDay];

    private static IEnumerable<DateOnly> MonthsOfThreeYears =>
        Enumerable.Range(0, 36).Select(index => new DateOnly(2026, 1, 1).AddMonths(index));

    private static bool Workday(DateOnly date) =>
        date.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday) && !Holidays.Contains(date);

    [Theory]
    [MemberData(nameof(Days))]
    public void A_month_starts_on_the_day_or_on_the_last_workday_before_it(int day)
    {
        var months = new HouseholdMonths(day);

        foreach (var month in MonthsOfThreeYears)
        {
            var holding = day >= 16 ? month.AddMonths(-1) : month;
            var nominal = new DateOnly(holding.Year, holding.Month, Math.Min(day, DateTime.DaysInMonth(holding.Year, holding.Month)));
            var start = months.StartOf(month);

            if (day == 1)
            {
                Assert.Equal(month, start);
                continue;
            }

            Assert.True(start <= nominal);
            if (start.Year >= 2026)
            {
                Assert.True(Workday(start), $"{start} is not a workday");
            }

            for (var date = start.AddDays(1); date <= nominal; date = date.AddDays(1))
            {
                Assert.False(Workday(date), $"{date} is a later workday than {start}");
            }
        }
    }

    [Theory]
    [InlineData(20, "2027-01-01", "2026-12-18")]
    [InlineData(26, "2027-01-01", "2026-12-24")]
    [InlineData(1, "2027-01-01", "2027-01-01")]
    [InlineData(2, "2027-01-01", "2026-12-31")]
    [InlineData(6, "2026-04-01", "2026-04-03")]
    [InlineData(27, "2026-05-01", "2026-04-24")]
    [InlineData(27, "2025-05-01", "2025-04-25")]
    [InlineData(26, "2025-05-01", "2025-04-25")]
    [InlineData(14, "2026-05-01", "2026-05-13")]
    [InlineData(25, "2026-06-01", "2026-05-22")]
    [InlineData(25, "2027-01-01", "2026-12-24")]
    [InlineData(17, "2027-06-01", "2027-05-14")]
    [InlineData(17, "2028-05-01", "2028-04-14")]
    [InlineData(HouseholdMonths.LastDay, "2026-03-01", "2026-02-27")]
    [InlineData(HouseholdMonths.LastDay, "2027-01-01", "2026-12-31")]
    public void Weekends_and_Dutch_holidays_move_the_start_back(int day, string month, string start)
    {
        Assert.Equal(DateOnly.Parse(start), new HouseholdMonths(day).StartOf(DateOnly.Parse(month)));
    }

    [Theory]
    [MemberData(nameof(Days))]
    public void Each_date_is_in_exactly_one_month_without_a_gap(int day)
    {
        var months = new HouseholdMonths(day);

        for (var date = new DateOnly(2026, 1, 1); date.Year <= 2028; date = date.AddDays(1))
        {
            var month = months.Of(date);
            Assert.InRange(date, months.StartOf(month), months.EndOf(month));
            Assert.Equal(months.StartOf(month.AddMonths(1)), months.EndOf(month).AddDays(1));
            Assert.True(months.StartOf(month) <= months.EndOf(month));
        }
    }

    [Fact]
    public void A_month_that_starts_on_day_16_or_later_has_the_name_of_the_next_one()
    {
        Assert.Equal(new DateOnly(2027, 1, 1), Twentieth.Of(new(2026, 12, 18)));
        Assert.Equal(new DateOnly(2026, 12, 1), Twentieth.Of(new(2026, 12, 17)));
        Assert.Equal(new DateOnly(2027, 1, 1), Twentieth.Of(new(2027, 1, 19)));
        Assert.Equal(new DateOnly(2027, 2, 1), Twentieth.Of(new(2027, 1, 20)));
        Assert.Equal(new DateOnly(2027, 1, 1), new HouseholdMonths(15).Of(new(2027, 2, 11)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(29)]
    [InlineData(30)]
    [InlineData(32)]
    public void A_day_that_no_month_can_start_on_is_refused(int day)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new HouseholdMonths(day));
    }

    [Theory]
    [InlineData("2026-12-15", "Monthly deposit", "2027-01-01")]
    [InlineData("2026-12-18", "Monthly deposit", "2027-01-01")]
    [InlineData("2026-12-23", "Monthly deposit", "2027-01-01")]
    [InlineData("2026-12-07", "Monthly deposit", "2026-12-01")]
    [InlineData("2026-12-08", "Monthly deposit", "2027-01-01")]
    [InlineData("2026-12-23", "Deposit december", "2026-12-01")]
    public void A_deposit_at_most_ten_days_before_the_start_is_of_the_month_that_starts_then(
        string date, string description, string month)
    {
        Assert.Equal(DateOnly.Parse(month), DepositMatch.MonthOf(DateOnly.Parse(date), description, Twentieth));
    }

    [Theory]
    [InlineData("2026-12-15")]
    [InlineData("2026-12-18")]
    [InlineData("2026-12-23")]
    public void The_next_deposit_is_the_next_start_after_the_month_that_has_its_deposit(string paid)
    {
        var date = DateOnly.Parse(paid);
        var month = DepositMatch.MonthOf(date, "", Twentieth);

        Assert.Equal(new DateOnly(2027, 1, 20), Moves.NextDeposit([Deposited(date, month)], date.AddDays(1), Twentieth));
    }

    [Fact]
    public void Without_a_deposit_the_next_one_is_the_next_start_and_two_deposits_skip_no_further()
    {
        Assert.Equal(new DateOnly(2026, 12, 18), Moves.NextDeposit([], new(2026, 12, 17), Twentieth));
        Assert.Equal(new DateOnly(2027, 1, 20), Moves.NextDeposit([], new(2026, 12, 18), Twentieth));
        Assert.Equal(new DateOnly(2027, 1, 20), Moves.NextDeposit(
            [Deposited(new(2026, 12, 14), new(2027, 1, 1)), Deposited(new(2026, 12, 17), new(2027, 1, 1))],
            new(2026, 12, 17), Twentieth));
        Assert.Equal(new DateOnly(2026, 12, 18), Moves.NextDeposit(
            [Deposited(new(2026, 11, 19), new(2026, 12, 1))], new(2026, 12, 17), Twentieth));
    }

    [Fact]
    public void What_is_set_aside_for_a_bill_goes_up_once_at_the_start()
    {
        var line = Yearly(1, "Insurance", 1200);
        var lastPaid = new DateOnly(2026, 3, 10);

        decimal MustStay(DateOnly today) => Float.For(line, lastPaid, null, today, Twentieth).MustStay;

        Assert.Equal(0m, MustStay(new(2026, 3, 11)));
        Assert.Equal(0m, MustStay(new(2026, 3, 19)));
        Assert.Equal(100m, MustStay(new(2026, 3, 20)));
        Assert.Equal(100m, MustStay(new(2026, 4, 11)));
        Assert.Equal(900m, MustStay(new(2026, 12, 17)));
        Assert.Equal(1000m, MustStay(new(2026, 12, 18)));
        Assert.Equal(1000m, MustStay(new(2027, 1, 2)));
        Assert.Equal(1200m, MustStay(new(2027, 3, 9)));
    }

    [Fact]
    public void A_bill_with_a_known_month_counts_the_deposits_since_the_one_before()
    {
        var line = Yearly(1, "Tax", 1200);

        decimal MustStay(DateOnly today) => Float.For(line, null, 4, today, Twentieth).MustStay;

        Assert.Equal(900m, MustStay(new(2026, 12, 17)));
        Assert.Equal(1000m, MustStay(new(2026, 12, 18)));
        Assert.Equal(1000m, MustStay(new(2027, 1, 1)));
    }

    [Fact]
    public void A_reserve_gets_its_part_once_on_the_day_the_month_starts()
    {
        var line = new BudgetLine(1, "joint", "Home", "Repairs", null, LineKind.Reserve,
            [new AmountVersion(1200, Rhythm.Yearly, new(2027, 1, 1))], null);

        decimal Held(DateOnly date) => Reserves.On(line, new(2026, 12, 17), 0, [], date, Twentieth).Balance;

        Assert.Equal(0m, Held(new(2026, 12, 17)));
        Assert.Equal(100m, Held(new(2026, 12, 18)));
        Assert.Equal(100m, Held(new(2027, 1, 1)));
        Assert.Equal(100m, Held(new(2027, 1, 19)));
        Assert.Equal(200m, Held(new(2027, 1, 20)));
        Assert.Equal(new DateOnly(2026, 12, 17), Reserves.StartOf(line, null, [], new(2027, 1, 2), Twentieth).Date);
        Assert.Equal(new DateOnly(2026, 12, 17), Deposits.ReserveDate(new(2027, 1, 1), Twentieth));
    }

    [Fact]
    public void A_monthly_bill_between_the_start_and_the_first_counts_before_the_next_deposit_once()
    {
        var today = new DateOnly(2026, 12, 21);
        var input = new MoveInput(
            [new AccountState(Joint, [new Balance(Joint.Id, today, 2000, "user")], new AccountHistory([], [], []))],
            new AccountState(Savings, [], new AccountHistory([], [], [])), [],
            [new BudgetLine(1, "joint", "Home", "Rent", null, LineKind.Bill, [new AmountVersion(900, Rhythm.Monthly, null)], null)],
            [Paid(new(2026, 10, 28), 1, 900), Paid(new(2026, 11, 27), 1, 900)], [], new Dictionary<long, int>(), Twentieth);

        var answer = Assert.IsType<Move.Answer>(Moves.For(input, today));

        Assert.Equal(new DateOnly(2027, 1, 20), answer.NextDeposit);
        Assert.Equal(new DateOnly(2026, 12, 28), Assert.Single(answer.ToCome).Date);
    }

    [Fact]
    public void The_sums_of_the_month_headings_are_the_sum_of_the_payments_of_those_periods()
    {
        var payments = Enumerable.Range(0, 400).Select(offset => Paid(new DateOnly(2026, 1, 1).AddDays(offset), 1, offset + 1)).ToList();

        var totals = PaymentList.Of(payments, new PaymentFilter()).Months(true, Twentieth);

        Assert.Equal(-payments.Sum(payment => -payment.Transaction.Amount), totals.Sum(total => total.Out));
        foreach (var total in totals)
        {
            Assert.Equal(
                payments.Where(payment => payment.Transaction.Date >= Twentieth.StartOf(total.Month)
                    && payment.Transaction.Date <= Twentieth.EndOf(total.Month)).Sum(payment => payment.Transaction.Amount),
                total.Out + total.In);
        }
    }

    [Fact]
    public void A_deposit_is_not_received_yet_after_the_day_its_month_starts()
    {
        var paid = new PaidDeposit("Sam", new(2026, 12, 1), new StoredTransaction(1, Joint.Id, Row(new(2026, 11, 19), 500)));

        DepositCell January(DateOnly today) => DepositLedger
            .Year(2027, [paid], _ => [new Share("Sam", 1, 500)], today, Twentieth)
            .SingleOrDefault()!;

        Assert.Null(January(new(2026, 12, 17)));
        Assert.False(January(new(2026, 12, 18)).Late);
        Assert.True(January(new(2026, 12, 19)).Late);
    }

    [Fact]
    public void The_forecast_counts_in_the_months_of_the_household()
    {
        var today = new DateOnly(2026, 12, 21);
        var input = new PotInput(Savings, CountedBalance.Typed(new Balance(Savings.Id, today, 5000, "user")), 0,
            [
                Yearly(1, "Insurance", 600), Yearly(2, "Road tax", 500),
                new BudgetLine(3, "joint", "Home", "Water", null, LineKind.Bill,
                    [new AmountVersion(100, Rhythm.EveryMonths(3), null)], null),
                new BudgetLine(4, "joint", "Home", "Cleaning", null, LineKind.Bill,
                    [new AmountVersion(40, Rhythm.EveryWeeks(4), null)], null),
            ],
            [Paid(new(2025, 12, 24), 1, 600), Paid(new(2026, 11, 25), 3, 100), Paid(new(2026, 12, 7), 4, 40)],
            new Dictionary<long, int> { [2] = 4 }, new Dictionary<long, ReserveStart>(), 0, Months: Twentieth);

        var forecast = Forecasts.Next12(Pots.Contents(input, today), input.Lines,
            new DepositInput(new Dictionary<long, ReserveState>()), today);

        IEnumerable<DateOnly> MonthsOf(string name) =>
            forecast.Where(month => month.Bills.Any(bill => bill.Name == name)).Select(month => month.Month);

        Assert.Equal(new DateOnly(2027, 1, 1), forecast[0].Month);
        Assert.Equal([("Insurance", 600m), ("Cleaning", 40m)], forecast[0].Bills.Select(bill => (bill.Name, bill.Amount)));
        Assert.Equal([new DateOnly(2027, 1, 1)], MonthsOf("Insurance"));
        Assert.Equal([new DateOnly(2027, 4, 1)], MonthsOf("Road tax"));
        Assert.Equal([new DateOnly(2027, 3, 1), new(2027, 6, 1), new(2027, 9, 1), new(2027, 12, 1)], MonthsOf("Water"));
        Assert.Equal(43.49m, forecast[1].Bills.Single(bill => bill.Name == "Cleaning").Amount);
    }

    [Fact]
    public void Coming_up_takes_the_largest_bills_of_the_first_household_month()
    {
        var today = new DateOnly(2026, 12, 21);
        var input = new PotInput(Savings, null, 0,
            [Yearly(1, "Small", 10), Yearly(2, "Insurance", 500), Yearly(3, "Road tax", 400), Yearly(4, "Local tax", 300)],
            [
                Paid(new(2025, 12, 28), 1, 10), Paid(new(2026, 1, 5), 2, 500), Paid(new(2026, 1, 10), 3, 400),
                Paid(new(2026, 1, 15), 4, 300),
            ],
            new Dictionary<long, int>(), new Dictionary<long, ReserveStart>(), 0, Months: Twentieth);

        Assert.Equal(["Insurance", "Road tax", "Local tax"],
            Pots.Contents(input, today).ComingUp.Select(bill => bill.Name));
    }

    [Fact]
    public void The_standing_order_changes_from_the_household_month_after_the_current_one()
    {
        PaidDeposit Came(int year, int month) => new("Kim", new(year, month, 1),
            new StoredTransaction(month, Joint.Id, Row(new(year, month, 1), 800)));

        var orders = DepositLedger.StandingOrders([Came(2026, 12), Came(2027, 1)],
            month => [new Share("Kim", 1, month >= new DateOnly(2027, 2, 1) ? 900 : 800)], new(2026, 12, 21), Twentieth);

        Assert.Equal(new StandingOrder("Kim", new(2027, 2, 1), 900, 800), Assert.Single(orders));
    }

    private static BudgetLine Yearly(long id, string name, decimal amount) =>
        new(id, "joint", "Home", name, null, LineKind.Bill, [new AmountVersion(amount, Rhythm.Yearly, null)], null);

    private static BankTransaction Row(DateOnly date, decimal amount) =>
        new(Joint.Number, "", date, amount, "NL00TEST0100000009", "Somebody", "", "", null, null);

    private Payment Paid(DateOnly date, long line, decimal amount) => new(++_next, Joint.Id, Row(date, -amount),
        [new PlacedPart(-amount, line, null, null, "user", null)]);

    private Payment Deposited(DateOnly date, DateOnly month) => new(++_next, Joint.Id, Row(date, 500),
        [new PlacedPart(500, null, null, null, "user", null, DepositPerson: "Sam", DepositMonth: month)]);
}
