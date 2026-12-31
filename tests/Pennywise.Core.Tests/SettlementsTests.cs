using System.Diagnostics;

namespace Pennywise.Core.Tests;

public sealed class SettlementsTests
{
    private const string Joint = "NL00TEST0123456789";
    private const string Bills = "NL00TEST0000000001";
    private const string Savings = "1000001";
    private const string Company = "NL00TEST0000000002";
    private const string Friend = "NL00TEST0000000003";
    private const string BankNumber = "NL00TEST0000000004";

    private static readonly DateOnly Day = new(2026, 3, 1);

    private static readonly Account[] Own =
    [
        new(1, Joint, "Joint", AccountKind.Joint, "joint"),
        new(2, Bills, "Bills", AccountKind.Bills, "joint"),
        new(3, Savings, "Holiday", AccountKind.Pot, "joint"),
        new(4, "NL00TEST0000000005", "Kim", AccountKind.Personal, "Kim"),
        new(5, "NL00TEST0000000006", "Sam", AccountKind.Personal, "Sam"),
    ];

    private long _next;

    [Fact]
    public void What_has_nothing_left_to_place_or_was_refused_is_not_proposed()
    {
        var transfer = new[] { new PlacedPart(0m, null, 3, null, null, null) };
        var sent = Row(-500m, Savings, "Household");
        var returned = Row(500m, Savings, "Household");
        var paid = Row(-120m, Company, "Voorbeeld Winkel");
        var back = Row(120m, Friend, "Noor Voorbeeld");
        Payment[] payments =
        [
            new(sent.Id, 1, sent.Transaction, transfer), new(returned.Id, 1, returned.Transaction, transfer),
            new(paid.Id, 1, paid.Transaction, []), new(back.Id, 1, back.Transaction, []),
        ];

        var found = Assert.Single(
            Settlements.Propose(payments, new HashSet<long>(), [], Own, 2, new HashSet<string>()).ToSettle);
        var refused = Settlements.Propose(
            payments, new HashSet<long>(), [], Own, 2, new HashSet<string> { Settlements.Key(found) });

        Assert.Equal(paid.Id, found.Payment.Id);
        Assert.Empty(refused.ToSettle);
    }

    [Fact]
    public void A_payment_and_a_slightly_lower_repayment_on_one_day_are_paid_back()
    {
        var paid = Row(-120m, Company, "Voorbeeld Winkel");
        var back = Row(119.50m, Friend, "Noor Voorbeeld");

        var found = Assert.Single(Suggest(paid, back));

        Assert.Equal((paid, PaidWith.PaidBack, (long?)null, 0.50m, "Noor Voorbeeld"),
            (found.Payment, found.With, found.AccountId, found.Difference, found.Person));
        Assert.Equal([back], found.Others);
    }

    [Fact]
    public void Money_from_the_bills_account_leaves_the_bill_as_the_payment()
    {
        var bill = Row(-800m, Company, "Voorbeeld Verzekering");
        var transfer = Row(800m, Bills, "Household");

        var found = Assert.Single(Suggest(transfer, bill));

        Assert.Equal((bill, PaidWith.FromBills, (long?)2, 0m, (string?)null),
            (found.Payment, found.With, found.AccountId, found.Difference, found.Person));
        Assert.Equal([transfer], found.Others);
    }

    [Fact]
    public void Money_from_the_bills_account_is_never_mixed_with_money_from_a_person()
    {
        Assert.Empty(Suggest(
            Row(-800m, Company, "Voorbeeld Verzekering"),
            Row(500m, Bills, "Household"),
            Row(300m, Friend, "Noor Voorbeeld")));
    }

    [Fact]
    public void Two_amounts_from_a_savings_account_are_one_group_of_three()
    {
        var paid = Row(-1000m, Company, "Voorbeeld Reizen");
        var first = Row(700m, Savings, "Household", days: 2);
        var second = Row(300m, Savings, "Household", days: 2);

        var found = Assert.Single(Suggest(paid, first, second));

        Assert.Equal((paid, PaidWith.FromPot, (long?)3, 0m),
            (found.Payment, found.With, found.AccountId, found.Difference));
        Assert.Equal([first, second], found.Others);
    }

    [Fact]
    public void Money_from_a_personal_account_of_the_household_is_from_that_account()
    {
        var found = Assert.Single(Suggest(
            Row(-45m, Company, "Voorbeeld Parkeren"), Row(45m, "NL00TEST0000000005", "Kim Voorbeeld")));

        Assert.Equal((PaidWith.FromPot, (long?)4, (string?)null), (found.With, found.AccountId, found.Person));
    }

    [Fact]
    public void Money_from_outside_that_goes_on_to_savings_is_passed_on()
    {
        var received = Row(500m, Friend, "Noor Voorbeeld");
        var saved = Row(-500m, Savings, "Household", days: 1);

        var found = Assert.Single(Suggest(received, saved));

        Assert.Equal((saved, PaidWith.PassedOn, (long?)3, "Noor Voorbeeld"),
            (found.Payment, found.With, found.AccountId, found.Person));
        Assert.Equal([received], found.Others);
    }

    [Fact]
    public void Money_from_outside_that_goes_on_to_a_person_of_the_household_is_passed_on()
    {
        var found = Assert.Single(Suggest(
            Row(500m, Company, "Voorbeeld BV"), Row(-500m, Friend, "Kim Voorbeeld", days: 1)));

        Assert.Equal((PaidWith.PassedOn, (long?)null), (found.With, found.AccountId));
    }

    [Fact]
    public void Fifty_a_month_in_and_out_twelve_times_is_nothing()
    {
        var rows = Enumerable.Range(0, 12).SelectMany(month => new[]
        {
            Row(50m, Friend, "Noor Voorbeeld", days: month * 30),
            Row(-50m, Company, "Voorbeeld Club", days: (month * 30) + 1),
        }).ToArray();

        Assert.Empty(Suggest(rows));
    }

    [Fact]
    public void One_repayment_between_two_equal_payments_is_nothing()
    {
        Assert.Empty(Suggest(
            Row(-20m, Company, "Voorbeeld Winkel"),
            Row(20m, Friend, "Noor Voorbeeld", days: 2),
            Row(-20m, Company, "Voorbeeld Winkel", days: 4)));
    }

    [Fact]
    public void Two_equal_payments_that_are_each_repaid_in_an_unclear_order_are_nothing()
    {
        Assert.Empty(Suggest(
            Row(-12.50m, Company, "Voorbeeld Winkel"),
            Row(12.50m, Friend, "Noor Voorbeeld", days: 1),
            Row(-12.50m, Company, "Voorbeeld Winkel", days: 2),
            Row(12.50m, Friend, "Noor Voorbeeld", days: 3)));
    }

    [Fact]
    public void One_transfer_from_the_bills_account_that_covers_two_bills_is_one_group()
    {
        var transfer = Row(800m, Bills, "Household");
        var insurance = Row(-500m, Company, "Voorbeeld Verzekering");
        var energy = Row(-300m, Company, "Voorbeeld Energie");

        var found = Assert.Single(Suggest(insurance, energy, transfer));

        Assert.Equal((transfer, PaidWith.FromBills, (long?)2, 0m, (string?)null),
            (found.Payment, found.With, found.AccountId, found.Difference, found.Person));
        Assert.Equal([insurance, energy], found.Others);
    }

    [Fact]
    public void One_repayment_that_covers_two_payments_is_paid_back()
    {
        var back = Row(80m, Friend, "Noor Voorbeeld", days: 1);
        var dinner = Row(-50m, Company, "Voorbeeld Restaurant");
        var cinema = Row(-30m, Company, "Voorbeeld Bioscoop");

        var found = Assert.Single(Suggest(dinner, cinema, back));

        Assert.Equal((back, PaidWith.PaidBack, (long?)null, 0m, "Noor Voorbeeld"),
            (found.Payment, found.With, found.AccountId, found.Difference, found.Person));
        Assert.Equal([dinner, cinema], found.Others);
    }

    [Fact]
    public void A_payment_to_somebody_with_the_same_initial_is_not_passed_on()
    {
        var found = Assert.Single(Suggest(
            Row(500m, Company, "Voorbeeld BV"), Row(-500m, Friend, "S. Anders", days: 1)));

        Assert.Equal((PaidWith.PaidBack, "Voorbeeld BV"), (found.With, found.Person));
    }

    [Fact]
    public void A_payment_request_is_paid_back_by_the_person_in_the_description()
    {
        var found = Assert.Single(Suggest(
            Row(-45m, Company, "Voorbeeld Parkeren"),
            Row(45m, BankNumber, "TESTBANK", description: "van Mw K Voorbeeld")));

        Assert.Equal((PaidWith.PaidBack, "Kim"), (found.With, found.Person));
    }

    [Theory]
    [InlineData("TESTBANK", "Betaalverzoek", null)]
    [InlineData("TESTBANK", "van Mw N Anders voor parkeren", "Mw N Anders")]
    [InlineData("TESTBANK", "van Mw N Anders voor parkeren met Sam", "Mw N Anders")]
    [InlineData("TESTBANK", "Parkeren met Sam", "Sam")]
    [InlineData("ING", "Betaalverzoek", null)]
    [InlineData("Ing Bank", "Betaalverzoek", null)]
    [InlineData("Ing. P. Voorbeeld", "Etentje", "Ing. P. Voorbeeld")]
    [InlineData("Noor Voorbeeld", "Deel van de boodschappen", "Noor Voorbeeld")]
    [InlineData("Noor Voorbeeld", "Deel van Voorbeeld Winkel", "Noor Voorbeeld")]
    [InlineData("Noor Voorbeeld", "Etentje met Sam", "Noor Voorbeeld")]
    [InlineData("S. Anders", "Etentje", "S. Anders")]
    public void The_person_is_never_a_bank(string sender, string description, string? person)
    {
        var found = Assert.Single(Suggest(
            Row(-45m, Company, "Voorbeeld Parkeren"), Row(45m, BankNumber, sender, description: description)));

        Assert.Equal((PaidWith.PaidBack, person), (found.With, found.Person));
    }

    [Theory]
    [InlineData(30, 100, true)]
    [InlineData(31, 100, false)]
    [InlineData(1, 99, true)]
    [InlineData(1, 98.99, false)]
    public void Payments_more_than_30_days_or_too_much_apart_are_nothing(int days, decimal back, bool found)
    {
        var suggestions = Suggest(
            Row(-100m, Company, "Voorbeeld Winkel"), Row(back, Friend, "Noor Voorbeeld", days: days));

        Assert.Equal(found ? 1 : 0, suggestions.Count);
    }

    [Theory]
    [InlineData(100, 101, true)]
    [InlineData(100, 101.01, false)]
    [InlineData(1000, 1002, true)]
    [InlineData(1000, 1002.01, false)]
    [InlineData(10000, 10005, true)]
    [InlineData(10000, 10005.01, false)]
    public void Near_is_one_euro_or_a_fifth_of_a_percent_and_never_more_than_five(
        decimal one, decimal other, bool near)
    {
        Assert.Equal(near, Settlements.Near(one, other));
        Assert.Equal(near, Settlements.Near(other, one));
    }

    [Fact]
    public void Small_payments_direct_debits_and_another_account_are_left_out()
    {
        var debit = Row(-80m, Company, "Voorbeeld Energie");
        debit = debit with { Transaction = debit.Transaction with { Method = "Incasso" } };

        Assert.Empty(Suggest(
            Row(-9.99m, Company, "Voorbeeld Winkel"),
            Row(9.99m, Friend, "Noor Voorbeeld"),
            debit,
            Row(80m, Friend, "Noor Voorbeeld"),
            Row(-60m, Company, "Voorbeeld Winkel"),
            Row(60m, Friend, "Noor Voorbeeld") with { AccountId = 4 }));
    }

    [Fact]
    public void The_nearest_in_time_wins_and_each_payment_is_in_one_group()
    {
        var early = Row(-60m, Company, "Voorbeeld Winkel");
        var late = Row(-60m, Company, "Voorbeeld Winkel", days: 9);
        var back = Row(60m, Friend, "Noor Voorbeeld", days: 10);

        var found = Assert.Single(Suggest(early, late, back));

        Assert.Equal(late, found.Payment);
    }

    [Fact]
    public void One_other_wins_over_the_sum_of_two()
    {
        var back = Row(100m, Friend, "Noor Voorbeeld", days: 5);

        var found = Assert.Single(Suggest(
            Row(-100m, Company, "Voorbeeld Winkel"),
            Row(70m, Friend, "Noor Voorbeeld"),
            Row(30m, Friend, "Noor Voorbeeld"),
            back));

        Assert.Equal([back], found.Others);
    }

    [Fact]
    public void Two_thousand_payments_take_less_than_a_second()
    {
        var random = new Random(1);
        var rows = Enumerable.Range(0, 2000)
            .Select(index => Row(
                (index % 2 == 0 ? -1 : 1) * random.Next(1000, 100000) / 100m,
                "", $"Voorbeeld {index}", days: random.Next(0, 365)))
            .ToArray();

        var fastest = Enumerable.Range(0, 3).Min(_ =>
        {
            var watch = Stopwatch.StartNew();
            Assert.NotEmpty(Suggest(rows));
            return watch.Elapsed;
        });

        Assert.True(fastest < TimeSpan.FromSeconds(1), $"took {fastest}");
    }

    private static IReadOnlyList<Together> Suggest(params StoredTransaction[] rows) =>
        Settlements.Suggest(rows, Own, billsAccount: 2);

    private StoredTransaction Row(
        decimal amount, string counter, string name, int days = 0, string description = "")
    {
        var id = ++_next;
        return new StoredTransaction(id, 1, new BankTransaction(
            Joint, $"T{id}", Day.AddDays(days), amount, counter, name, "Overboeking", description, null, null));
    }
}
