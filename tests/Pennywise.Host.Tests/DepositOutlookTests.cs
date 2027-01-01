using Pennywise.Core;

namespace Pennywise.Host.Tests;

public sealed class DepositOutlookTests
{
    private static readonly BudgetLine Rent = new(1, "joint", "Home", "Rent", null, LineKind.Bill,
        [new AmountVersion(100, Rhythm.Monthly, null), new AmountVersion(150, Rhythm.Monthly, new(2027, 1, 20))], null);

    [Theory]
    [InlineData(15, "2027-01-19", "2027-01-01", 100, 150, "2027-02-15")]
    [InlineData(15, "2027-01-25", "2027-01-01", 150, 150, "2027-02-15")]
    [InlineData(15, "2027-02-05", "2027-01-01", 150, 150, "2027-02-15")]
    [InlineData(20, "2027-01-05", "2027-01-01", 100, 150, "2027-01-20")]
    [InlineData(20, "2027-01-19", "2027-01-01", 100, 150, "2027-01-20")]
    [InlineData(20, "2027-01-20", "2027-02-01", 150, 150, "2027-02-19")]
    public void This_month_and_the_next_follow_the_month_of_the_household(
        int day, string today, string month, int now, int next, string nextStart)
    {
        var book = new ReserveBook([], Array.Empty<ReserveStart>().ToLookup(_ => 0L), false, new HouseholdMonths(day));

        var outlook = book.Outlook([Rent], [], DateOnly.Parse(today));

        Assert.Equal((DateOnly.Parse(month), (decimal)now), (outlook.Now.Month, outlook.Now.Total));
        Assert.Equal((DateOnly.Parse(month).AddMonths(1), (decimal)next), (outlook.Next.Month, outlook.Next.Total));
        Assert.Equal(DateOnly.Parse(nextStart), outlook.NextStart);
    }
}
