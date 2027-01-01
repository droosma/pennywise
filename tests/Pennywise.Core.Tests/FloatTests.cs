using System.Globalization;
using Pennywise.Core;

namespace Pennywise.Core.Tests;

public class FloatTests
{
    private static readonly DateOnly Today = new(2026, 12, 29);

    public static TheoryData<int, int, string?, int, FloatBasis> TestPlan => new()
    {
        { 600, 12, "2026-03-15", 500, FloatBasis.SinceLastPayment },
        { 600, 12, "2026-12-29", 0, FloatBasis.SinceLastPayment },
        { 120, 3, "2026-11-10", 80, FloatBasis.SinceLastPayment },
        { 600, 12, "2025-11-01", 600, FloatBasis.Overdue },
        { 600, 12, null, 600, FloatBasis.NothingKnown },
    };

    [Theory]
    [MemberData(nameof(TestPlan))]
    public void The_test_plan_table_gives_what_must_stay(int amount, int months, string? paid, int mustStay, FloatBasis basis)
    {
        DateOnly? lastPaid = paid is null ? null : DateOnly.Parse(paid, System.Globalization.CultureInfo.InvariantCulture);

        var result = Float.For(Bill(amount, Rhythm.EveryMonths(months)), lastPaid, null, Today);

        Assert.Equal(new FloatLine(7, "Insurance", amount, mustStay, lastPaid, lastPaid?.AddMonths(months), basis), result);
    }

    [Theory]
    [InlineData(15)]
    [InlineData(20)]
    [InlineData(26)]
    [InlineData(28)]
    [InlineData(31)]
    public void With_a_household_month_a_bill_is_full_the_day_before_it_is_due_and_grows_only_at_a_start(int day)
    {
        var household = new HouseholdMonths(day);
        foreach (var months in new[] { 2, 3, 6, 12 })
        {
            var bill = Bill(120, Rhythm.EveryMonths(months));
            for (var paid = new DateOnly(2026, 1, 1); paid < new DateOnly(2027, 1, 1); paid = paid.AddDays(1))
            {
                var due = paid.AddMonths(months);
                var before = Float.For(bill, paid, null, paid, household).MustStay;
                Assert.True(before <= 120m / months, $"{day}, {months}, paid {paid:O}: {before} on the day of the payment");
                for (var today = paid.AddDays(1); today < due; today = today.AddDays(1))
                {
                    var now = Float.For(bill, paid, null, today, household).MustStay;
                    var atStart = household.StartOf(household.Of(today)) == today;
                    Assert.True(now == before || (atStart && now > before && now - before <= 120m / months + 0.01m),
                        $"{day}, {months}, paid {paid:O}: {before} to {now} on {today:O}");
                    before = now;
                }

                Assert.True(before == 120m, $"{day}, {months}, paid {paid:O}: {before} the day before {due:O}");
            }
        }
    }

    [Fact]
    public void On_the_expected_date_the_bill_is_not_yet_overdue()
    {
        var result = Float.For(Bill(600, Rhythm.Yearly), Today.AddYears(-1), null, Today);

        Assert.Equal((600m, FloatBasis.SinceLastPayment), (result.MustStay, result.Basis));
    }

    [Fact]
    public void Paid_on_31_January_each_month_end_adds_one_month()
    {
        var line = Bill(1200, Rhythm.Yearly);
        var paid = new DateOnly(2026, 1, 31);

        var monthEnds = Enumerable.Range(0, 13)
            .Select(month => Float.For(line, paid, null, paid.AddMonths(month)).MustStay);

        Assert.Equal(Enumerable.Range(0, 13).Select(month => month * 100m), monthEnds);
    }

    [Fact]
    public void An_amount_that_goes_up_before_the_next_payment_counts_with_the_new_amount()
    {
        var line = Bill(600, Rhythm.Yearly, new AmountVersion(720, Rhythm.Yearly, new DateOnly(2027, 3, 1)));

        Assert.Equal(600m, Float.For(line, new DateOnly(2026, 3, 15), null, Today).MustStay);
    }

    [Fact]
    public void An_amount_that_goes_up_after_the_next_payment_does_not_count_yet()
    {
        var line = Bill(600, Rhythm.Yearly, new AmountVersion(720, Rhythm.Yearly, new DateOnly(2027, 4, 1)));

        Assert.Equal(500m, Float.For(line, new DateOnly(2026, 3, 15), null, Today).MustStay);
    }

    [Fact]
    public void A_bill_every_six_weeks_always_keeps_one_full_amount()
    {
        var line = Bill(80, Rhythm.EveryWeeks(6));
        var paid = new DateOnly(2026, 1, 5);

        Assert.All(Enumerable.Range(0, 366), day =>
            Assert.Equal(80m, Float.For(line, paid, null, paid.AddDays(day)).MustStay));
        Assert.Equal(80m, Float.For(line, null, 3, Today).MustStay);
    }

    [Theory]
    [InlineData(1, "2026-11-24", 200)]
    [InlineData(4, "2026-11-03", 80)]
    [InlineData(4, "2026-11-10", 40)]
    [InlineData(1, "2026-11-01", 200)]
    public void A_bill_in_weeks_keeps_each_payment_still_due_this_month(int weeks, string paid, int mustStay)
    {
        var date = DateOnly.Parse(paid, System.Globalization.CultureInfo.InvariantCulture);

        var result = Float.For(Bill(40, Rhythm.EveryWeeks(weeks)), date, null, new DateOnly(2026, 12, 1));

        Assert.Equal(mustStay, result.MustStay);
    }

    [Theory]
    [InlineData("2026-12-29", 12, 3, "2027-03-01", 500)]
    [InlineData("2027-03-01", 12, 3, "2027-03-01", 600)]
    [InlineData("2027-03-31", 12, 3, "2027-03-01", 600)]
    [InlineData("2027-04-01", 12, 3, "2028-03-01", 50)]
    [InlineData("2026-12-29", 3, 11, "2027-02-01", 400)]
    public void Without_a_payment_the_due_month_counts_from_its_first_day(
        string today, int months, int dueMonth, string next, int mustStay)
    {
        var culture = System.Globalization.CultureInfo.InvariantCulture;

        var result = Float.For(Bill(600, Rhythm.EveryMonths(months)), null, dueMonth, DateOnly.Parse(today, culture));

        Assert.Equal(new FloatLine(7, "Insurance", 600, mustStay, null, DateOnly.Parse(next, culture), FloatBasis.DueMonth), result);
    }

    [Fact]
    public void A_due_month_that_does_not_exist_is_refused() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => Float.For(Bill(600, Rhythm.Yearly), null, 13, Today));

    [Fact]
    public void A_monthly_bill_keeps_nothing() =>
        Assert.Equal(0m, Float.For(Bill(50, Rhythm.Monthly), null, null, Today).MustStay);

    [Theory]
    [InlineData(LineKind.Reserve)]
    [InlineData(LineKind.Saving)]
    [InlineData(LineKind.Refund)]
    public void A_line_that_is_not_a_bill_keeps_nothing(LineKind kind) =>
        Assert.Equal(0m, Float.For(Bill(600, Rhythm.Yearly) with { Kind = kind }, null, null, Today).MustStay);

    [Fact]
    public void A_stopped_bill_keeps_nothing() =>
        Assert.Equal(0m, Float.For(Bill(600, Rhythm.Yearly) with { StoppedFrom = Today }, null, null, Today).MustStay);

    [Fact]
    public void A_bill_that_stops_before_the_next_payment_keeps_nothing()
    {
        var line = Bill(600, Rhythm.Yearly) with { StoppedFrom = new DateOnly(2027, 2, 1) };

        Assert.Equal(0m, Float.For(line, new DateOnly(2026, 3, 15), null, Today).MustStay);
    }

    [Fact]
    public void A_bill_that_starts_later_builds_up_toward_its_due_month()
    {
        var line = Bill(600, Rhythm.Yearly) with { Versions = [new AmountVersion(600, Rhythm.Yearly, new DateOnly(2027, 1, 1))] };

        Assert.Equal(500m, Float.For(line, null, 3, Today).MustStay);
    }

    [Theory]
    [InlineData("2026-12-29")]
    [InlineData("2027-01-02")]
    public void A_change_to_a_shorter_rhythm_keeps_the_date_of_the_paid_period(string today)
    {
        var line = Bill(600, Rhythm.Yearly, new AmountVersion(150, Rhythm.EveryMonths(3), new DateOnly(2027, 1, 1)));
        var paid = new DateOnly(2026, 3, 15);
        var date = DateOnly.Parse(today, System.Globalization.CultureInfo.InvariantCulture);

        var result = Float.For(line, paid, null, date);

        Assert.Equal((new DateOnly(2027, 3, 15), FloatBasis.SinceLastPayment), (result.Next!.Value, result.Basis));
        Assert.Equal(125m, result.MustStay);
    }

    [Theory]
    [InlineData("2026-12-29", 400)]
    [InlineData("2027-01-02", 600)]
    public void A_change_to_a_longer_rhythm_keeps_the_date_of_the_paid_period(string today, int mustStay)
    {
        var line = Bill(150, Rhythm.EveryMonths(3), new AmountVersion(600, Rhythm.Yearly, new DateOnly(2027, 1, 1)));
        var paid = new DateOnly(2026, 11, 1);

        var result = Float.For(line, paid, null, DateOnly.Parse(today, System.Globalization.CultureInfo.InvariantCulture));

        Assert.Equal(new FloatLine(7, "Insurance", 600, mustStay, paid, new DateOnly(2027, 2, 1), FloatBasis.SinceLastPayment), result);
    }

    [Fact]
    public void A_monthly_bill_that_becomes_yearly_keeps_the_yearly_amount()
    {
        var line = Bill(50, Rhythm.Monthly, new AmountVersion(600, Rhythm.Yearly, new DateOnly(2027, 1, 1)));

        Assert.Equal(600m, Float.For(line, new DateOnly(2026, 12, 1), null, Today).MustStay);
    }

    [Theory]
    [InlineData("2026-12-29", 500)]
    [InlineData("2027-03-01", 600)]
    [InlineData("2027-03-20", 600)]
    public void A_bill_that_starts_in_the_middle_of_its_due_month_counts(string today, int mustStay)
    {
        var line = Bill(600, Rhythm.Yearly) with { Versions = [new AmountVersion(600, Rhythm.Yearly, new DateOnly(2027, 3, 15))] };

        var result = Float.For(line, null, 3, DateOnly.Parse(today, System.Globalization.CultureInfo.InvariantCulture));

        Assert.Equal(mustStay, result.MustStay);
    }

    [Theory]
    [InlineData("2027-03-01", 720)]
    [InlineData("2027-03-20", 720)]
    public void An_increase_in_the_middle_of_the_due_month_counts(string today, int mustStay)
    {
        var line = Bill(600, Rhythm.Yearly, new AmountVersion(720, Rhythm.Yearly, new DateOnly(2027, 3, 10)));

        var result = Float.For(line, null, 3, DateOnly.Parse(today, System.Globalization.CultureInfo.InvariantCulture));

        Assert.Equal(mustStay, result.MustStay);
    }

    [Theory]
    [InlineData(29)]
    [InlineData(30)]
    [InlineData(31)]
    public void Deposits_on_day_29_to_31_can_be_one_deposit_short_in_a_short_month(int depositDay)
    {
        var today = new DateOnly(2026, 2, 28);

        var result = Float.For(Bill(600, Rhythm.Yearly), new DateOnly(2026, 1, 28), null, today);

        Assert.Equal(550m, result.MustStay + DepositsUpTo(today, result.Next!.Value, depositDay) * 50);
    }

    [Theory]
    [InlineData(2, "2026-01-15")]
    [InlineData(3, "2026-01-31")]
    [InlineData(6, "2026-02-28")]
    [InlineData(12, "2026-01-01")]
    [InlineData(12, "2026-01-31")]
    [InlineData(24, "2026-08-31")]
    public void With_monthly_deposits_no_bill_in_a_simulated_year_is_short(int months, string firstPaid)
    {
        const int Amount = 600;
        var line = Bill(Amount, Rhythm.EveryMonths(months));
        var paid = DateOnly.Parse(firstPaid, System.Globalization.CultureInfo.InvariantCulture);
        var start = paid;

        for (var today = start; today < start.AddYears(1).AddMonths(months); today = today.AddDays(1))
        {
            if (today == paid.AddMonths(months))
            {
                Assert.Equal(Amount, Float.For(line, paid, null, today).MustStay);
                paid = today;
            }

            var result = Float.For(line, paid, null, today);
            for (var depositDay = 1; depositDay <= 28; depositDay++)
            {
                var stillToCome = DepositsUpTo(today, result.Next!.Value, depositDay) * (Amount / months);
                Assert.True(result.MustStay + stillToCome >= Amount, $"Short on {today:O} with deposits on day {depositDay}.");
            }
        }
    }

    private static int DepositsUpTo(DateOnly from, DateOnly bill, int depositDay) =>
        Enumerable.Range(0, (bill.Year - from.Year) * 12 + bill.Month - from.Month + 1)
            .Select(month => new DateOnly(from.Year, from.Month, 1).AddMonths(month))
            .Select(first => first.AddDays(Math.Min(depositDay, DateTime.DaysInMonth(first.Year, first.Month)) - 1))
            .Count(deposit => deposit > from && deposit <= bill);

    private static BudgetLine Bill(decimal amount, Rhythm rhythm, params AmountVersion[] later) =>
        new(7, "joint", "Home", "Insurance", null, LineKind.Bill, [new AmountVersion(amount, rhythm, null), .. later], null);

    [Theory]
    [InlineData(LineKind.Bill, 12, null, true)]
    [InlineData(LineKind.Bill, 3, null, true)]
    [InlineData(LineKind.Bill, 1, null, false)]
    [InlineData(LineKind.Bill, 12, "2026-12-01", false)]
    [InlineData(LineKind.Reserve, 12, null, false)]
    public void Only_a_running_bill_every_few_months_needs_a_due_month(LineKind kind, int months, string? stopped, bool needed)
    {
        var line = new BudgetLine(1, "joint", "Wonen", "Water", null, kind, [new AmountVersion(10m, Rhythm.EveryMonths(months), null)],
            stopped is null ? null : DateOnly.Parse(stopped, CultureInfo.InvariantCulture));

        Assert.Equal(needed, Float.NeedsDueMonth(line, new DateOnly(2026, 12, 29)));
    }

    [Fact]
    public void A_bill_that_starts_later_already_needs_a_due_month()
    {
        var line = Bill(600, Rhythm.Yearly) with { Versions = [new AmountVersion(600, Rhythm.Yearly, new DateOnly(2027, 1, 1))] };

        Assert.True(Float.NeedsDueMonth(line, Today));
    }

    [Theory]
    [InlineData(12, 5, "2026-03-15", "2026-12-29", "2027-05-01", 400)]
    [InlineData(12, 3, "2025-03-15", "2026-12-29", "2026-03-01", 600)]
    [InlineData(12, 5, "2026-08-02", "2026-12-29", "2027-05-01", 400)]
    [InlineData(12, 9, "2026-03-15", "2026-12-29", "2026-09-01", 600)]
    [InlineData(3, 2, "2026-03-15", "2026-04-10", "2026-05-01", 600)]
    public void A_typed_month_goes_before_the_month_of_the_last_payment(
        int months, int dueMonth, string paid, string today, string next, int mustStay)
    {
        var result = Float.For(Bill(600, Rhythm.EveryMonths(months)), DateOnly.Parse(paid, CultureInfo.InvariantCulture), dueMonth,
            DateOnly.Parse(today, CultureInfo.InvariantCulture));

        Assert.Equal((DateOnly.Parse(next, CultureInfo.InvariantCulture), (decimal)mustStay), (result.Next!.Value, result.MustStay));
    }

    [Theory]
    [InlineData(24, 12, "2027-01-04", "2027-01-10", "2028-12-01", 50)]
    [InlineData(24, 1, "2026-12-15", "2026-12-29", "2029-01-01", 0)]
    [InlineData(24, 12, "2025-12-20", "2026-12-29", "2027-12-01", 325)]
    [InlineData(24, 12, "2026-06-10", "2026-12-29", "2027-12-01", 325)]
    public void A_typed_month_of_a_bill_every_two_years_is_the_nearest_one_also_across_a_year(
        int months, int dueMonth, string paid, string today, string next, int mustStay)
    {
        var result = Float.For(Bill(600, Rhythm.EveryMonths(months)), DateOnly.Parse(paid, CultureInfo.InvariantCulture), dueMonth,
            DateOnly.Parse(today, CultureInfo.InvariantCulture));

        Assert.Equal((DateOnly.Parse(next, CultureInfo.InvariantCulture), (decimal)mustStay), (result.Next!.Value, result.MustStay));
    }

    [Theory]
    [InlineData(5, 12, "2026-06-10", "2026-11-10")]
    [InlineData(18, 12, "2028-06-10", "2029-12-10")]
    public void A_bill_that_changes_month_counts_from_the_last_payment_and_not_from_the_typed_month(
        int months, int dueMonth, string paid, string next)
    {
        var last = DateOnly.Parse(paid, CultureInfo.InvariantCulture);

        var result = Float.For(Bill(600, Rhythm.EveryMonths(months)), last, dueMonth, last.AddDays(1));

        Assert.Equal((DateOnly.Parse(next, CultureInfo.InvariantCulture), FloatBasis.SinceLastPayment), (result.Next!.Value, result.Basis));
    }

    [Theory]
    [InlineData("2027-05-31", FloatBasis.DueMonth)]
    [InlineData("2027-06-01", FloatBasis.Overdue)]
    public void A_bill_with_a_typed_month_is_late_when_that_month_has_passed(string today, FloatBasis basis)
    {
        var result = Float.For(Bill(600, Rhythm.Yearly), new DateOnly(2026, 3, 15), 5,
            DateOnly.Parse(today, CultureInfo.InvariantCulture));

        Assert.Equal(basis, result.Basis);
    }

    [Fact]
    public void A_late_bill_with_a_typed_month_keeps_the_highest_amount_of_that_month()
    {
        var line = Bill(600, Rhythm.Yearly);
        line = line with { Versions = [.. line.Versions, new AmountVersion(660, Rhythm.Yearly, new DateOnly(2027, 5, 15))] };

        var result = Float.For(line, new DateOnly(2026, 3, 15), 5, new DateOnly(2027, 6, 1));

        Assert.Equal((FloatBasis.Overdue, 660m), (result.Basis, result.MustStay));
    }

    [Theory]
    [InlineData(12, 5, "2025-03-01,2026-03-04", 3)]
    [InlineData(12, 5, "2026-03-04", null)]
    [InlineData(12, 5, "2024-03-01,2026-03-04", null)]
    [InlineData(12, 5, "2025-03-01,2026-04-04", null)]
    [InlineData(12, 3, "2025-03-01,2026-03-04", null)]
    [InlineData(3, 2, "2025-11-01,2026-02-01", null)]
    [InlineData(3, 1, "2025-11-01,2026-02-01", null)]
    [InlineData(18, 1, "2025-01-10,2026-07-10", null)]
    [InlineData(1, 1, "2025-03-01,2026-03-04", null)]
    public void Another_month_is_offered_after_two_years_in_a_row(int months, int typed, string paid, int? offered)
    {
        var dates = paid.Split(',').Select(date => DateOnly.Parse(date, CultureInfo.InvariantCulture));

        Assert.Equal(offered, Float.OtherMonth(typed, months, dates));
    }
}
