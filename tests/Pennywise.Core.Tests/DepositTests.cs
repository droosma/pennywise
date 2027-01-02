namespace Pennywise.Core.Tests;

public class DepositTests
{
    private static readonly BudgetLine Rent = Line(1, "Rent", LineKind.Bill, 900, Rhythm.Monthly);
    private static readonly BudgetLine Pests = Line(2, "Pest control", LineKind.Reserve, 200, Rhythm.Yearly);
    private static readonly IReadOnlyList<Income> Incomes = [new("Robin", 3000, null), new("Sam", 2000, null)];

    [Fact]
    public void A_reserve_that_becomes_full_lowers_the_next_month_and_says_why()
    {
        var (june, july) = Months(6, [Rent, Pests], Incomes, []);

        Assert.Equal((916.67m, 900m), (june.Total, july.Total));
        Assert.Equal(["Pest control|Full|-16.67"], Told(july));
    }

    [Fact]
    public void A_full_reserve_that_is_used_counts_again_the_month_after_and_says_why()
    {
        var (october, november) = Months(10, [Rent, Pests], Incomes, [Paid(new(2027, 10, 10), 50)]);

        Assert.Equal((900m, 916.67m), (october.Total, november.Total));
        Assert.Equal(["Pest control|WasUsed|16.67"], Told(november));
    }

    [Fact]
    public void A_small_payment_from_a_full_reserve_is_called_use_and_not_once()
    {
        var (_, november) = Months(10, [Rent, Pests], Incomes, [Paid(new(2027, 10, 10), 10)]);

        Assert.Equal(["Pest control|WasUsed|10.00"], Told(november));
    }

    [Fact]
    public void A_higher_amount_of_a_full_reserve_is_not_called_use()
    {
        var higher = Pests with
        {
            Versions = [.. Pests.Versions, new(400, Rhythm.Yearly, new DateOnly(2027, 11, 1))],
        };

        var (_, november) = Months(10, [higher], Incomes, []);

        Assert.Equal(["Pest control|Amount|33.33"], Told(november));
    }

    [Fact]
    public void A_new_income_changes_the_shares_and_not_the_total_and_says_why()
    {
        IReadOnlyList<Income> incomes = [.. Incomes, new("Sam", 3000, new DateOnly(2027, 7, 1))];

        var (june, july) = Months(6, [Rent], incomes, []);

        Assert.Equal(june.Total, july.Total);
        Assert.Equal([540m, 360m], june.Shares.Select(share => share.PerMonth));
        Assert.Equal([450m, 450m], july.Shares.Select(share => share.PerMonth));
        Assert.Equal(["|Sam|Income|"], Told(july));
    }

    [Fact]
    public void Lines_that_start_stop_and_change_are_named()
    {
        var first = new DateOnly(2027, 7, 1);
        var rent = Rent with { Versions = [.. Rent.Versions, new(950, Rhythm.Monthly, first)] };
        var old = Line(3, "Old", LineKind.Bill, 10, Rhythm.Monthly) with { StoppedFrom = first };
        var added = Line(4, "New", LineKind.Bill, 20, Rhythm.Monthly) with { Versions = [new(20, Rhythm.Monthly, first)] };

        var (_, july) = Months(6, [rent, old, added], Incomes, []);

        Assert.Equal(["Rent|Amount|50.00", "New|New|20.00", "Old|Stops|-10.00"],
            Told(july));
    }

    [Theory]
    [InlineData(0.01)]
    [InlineData(100.00)]
    [InlineData(916.67)]
    public void The_shares_add_up_to_the_total(double amount)
    {
        var deposit = Deposits.For(new(2027, 6, 1), [Line(1, "Rent", LineKind.Bill, (decimal)amount, Rhythm.Monthly)],
            new Dictionary<long, ReserveState>(), [new("Kim", 1, null), new("Robin", 1, null), new("Sam", 1, null)]);

        Assert.Equal(deposit.Total, deposit.Shares.Sum(share => share.PerMonth));
    }

    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 16.67)]
    public void A_reserve_that_nobody_said_anything_about_counts_as_the_pot_shows_it(bool unsaidIsFull, double total)
    {
        var reserves = Reserves.States([Pests], [], Starts(), unsaidIsFull, new(2027, 5, 31));

        Assert.Equal((decimal)total, Deposits.For(new(2027, 6, 1), [Pests], reserves, Incomes).Total);
    }

    [Theory]
    [InlineData(false, null, 200, 916.67, 900)]
    [InlineData(true, null, 100, 900, 916.67)]
    [InlineData(true, 100.0, 200, 916.67, 900)]
    [InlineData(true, 200.0, 100, 900, 916.67)]
    public void A_typed_amount_leaves_this_month_alone_and_counts_from_the_next(bool unsaidIsFull, double? earlier,
        double typed, double june, double july)
    {
        var starts = new List<ReserveStart>();
        if (earlier is { } amount)
        {
            starts.Add(new(new(2027, 5, 15), (decimal)amount));
        }

        var before = Month(6, unsaidIsFull, [.. starts]);
        starts.Add(new(new(2027, 6, 15), (decimal)typed));

        Assert.Equal(before.Total, Month(6, unsaidIsFull, [.. starts]).Total);
        Assert.Equal(((decimal)june, (decimal)july), (before.Total, Month(7, unsaidIsFull, [.. starts]).Total));
    }

    [Fact]
    public void A_lower_typed_amount_of_a_full_reserve_is_not_called_use()
    {
        var starts = Starts(new ReserveStart(new(2027, 6, 15), 100));
        var before = Reserves.States([Pests], [], starts, true, Deposits.ReserveDate(new(2027, 6, 20)));
        var after = Reserves.States([Pests], [], starts, true, Deposits.ReserveDate(new(2027, 7, 1)));

        var july = Deposits.For(new(2027, 7, 1), [Pests], after, Incomes, new DepositBasis(new(2027, 6, 20), before, []));

        Assert.Equal(["Pest control|Amount|16.67"], Told(july));
    }

    [Fact]
    public void A_reserve_that_was_almost_full_and_is_used_is_called_use()
    {
        var starts = Starts(new ReserveStart(new(2027, 5, 31), 195));
        IReadOnlyList<Payment> payments = [Paid(new(2027, 6, 10), 50)];
        var june = Reserves.States([Pests], payments, starts, true, new(2027, 5, 31));

        var july = Deposits.For(new(2027, 7, 1), [Pests], Reserves.States([Pests], payments, starts, true, new(2027, 6, 30)),
            Incomes, new DepositBasis(new(2027, 6, 20), june, payments));

        Assert.Equal(["Pest control|WasUsed|11.67"], Told(july));
    }

    [Fact]
    public void A_reserve_that_needs_only_its_last_part_is_called_almost_full()
    {
        var starts = Starts(new ReserveStart(new(2027, 5, 31), 178.33m));
        var june = Reserves.States([Pests], [], starts, true, new(2027, 5, 31));

        var july = Deposits.For(new(2027, 7, 1), [Pests], Reserves.States([Pests], [], starts, true, new(2027, 6, 30)),
            Incomes, new DepositBasis(new(2027, 6, 20), june, []));

        Assert.Equal(["Pest control|Amount|-11.67"], Told(july));
    }

    [Theory]
    [InlineData(100, 8.33)]
    [InlineData(200, 16.67)]
    public void A_reserve_that_starts_at_nothing_is_full_after_twelve_deposits(int perYear, double perMonth)
    {
        var line = Line(2, "Pest control", LineKind.Reserve, perYear, Rhythm.Yearly);
        var starts = Starts(new ReserveStart(new(2026, 12, 31), 0));

        var totals = Enumerable.Range(0, 13).Select(month => new DateOnly(2027, 1, 1).AddMonths(month))
            .Select(date => Deposits.For(date, [line],
                Reserves.States([line], [], starts, true, Deposits.ReserveDate(date)), Incomes).Total);

        Assert.Equal([.. Enumerable.Repeat((decimal)perMonth, 12), 0m], totals);
    }

    [Fact]
    public void A_new_reserve_with_a_start_date_is_full_from_that_date()
    {
        var line = Pests with { Versions = [new(200, Rhythm.Yearly, new DateOnly(2027, 1, 1))] };

        ReserveState On(DateOnly date) => Reserves.States([line], [], Starts(), true, date)[line.Id];

        Assert.Equal((0m, 200m, 200m), (On(new(2026, 12, 30)).Balance, On(new(2027, 1, 1)).Balance, On(new(2027, 2, 1)).Balance));
        Assert.Equal(0m, Deposits.For(new(2027, 1, 1), [line],
            Reserves.States([line], [], Starts(), true, new(2026, 12, 31)), Incomes).Total);
    }

    [Fact]
    public void A_small_raise_of_a_full_reserve_is_added_once()
    {
        var line = Raised(2, "Pest control", 360, 384);

        var (january, february) = (Unsaid(1, line), Unsaid(2, line));

        Assert.Equal((24m, 0m), (january.Total, february.Total));
        Assert.Equal(["Pest control|Amount|24.00|once"], Told(january));
        Assert.Equal(["Pest control|Full|-24.00"], Told(february));
    }

    [Fact]
    public void A_raise_in_the_month_after_the_last_part_of_a_reserve_is_not_called_once()
    {
        var line = Raised(2, "Pest control", 360, 384);
        var starts = Starts(new ReserveStart(new(2026, 11, 30), 330));
        var december = Reserves.States([line], [], starts, true, new(2026, 11, 30));

        var january = Deposits.For(new(2027, 1, 1), [line], Reserves.States([line], [], starts, true, new(2026, 12, 31)),
            Incomes, new DepositBasis(new(2026, 12, 1), december, []));

        Assert.Equal(24m, january.Total);
        Assert.Equal(["Pest control|Amount|-6.00"], Told(january));
    }

    [Fact]
    public void A_large_raise_of_a_full_reserve_fills_it_month_by_month()
    {
        var line = Raised(2, "Pest control", 200, 400);

        Assert.Equal([.. Enumerable.Repeat(33.33m, 6), 0m], Enumerable.Range(1, 7).Select(month => Unsaid(month, line).Total));
        Assert.Equal(["Pest control|Amount|33.33"], Told(Unsaid(1, line)));
    }

    [Fact]
    public void Two_reserves_that_go_up_in_one_month_are_both_named()
    {
        var january = Unsaid(1, Raised(2, "Pest control", 360, 384), Raised(3, "Roof", 200, 400));

        Assert.Equal(57.33m, january.Total);
        Assert.Equal(["Roof|Amount|33.33", "Pest control|Amount|24.00|once"],
            Told(january));
    }

    [Fact]
    public void A_lower_amount_adds_nothing_and_the_rest_is_extra()
    {
        var line = Raised(2, "Pest control", 384, 360);
        var january = new DateOnly(2027, 1, 1);

        var pot = Pots.Contents(new PotInput(new Account(1, "NL00TEST0123456789", "Bills account", AccountKind.Bills, "joint"),
            CountedBalance.Typed(new Balance(1, january, 384, "Sam")), 0, [line], [], new Dictionary<long, int>(), new Dictionary<long, ReserveStart>(), 0),
            january);

        Assert.Equal(0m, Unsaid(1, line).Total);
        Assert.Equal((360m, 24m, 0m), (pot.ReservesHeld, pot.Extra, pot.NoPurpose));
    }

    [Fact]
    public void The_same_change_for_two_persons_is_one_reason_and_the_reasons_add_up_to_the_difference()
    {
        var first = new DateOnly(2027, 1, 1);
        BudgetLine[] lines =
        [
            Own(2, "Kim", "Health insurance", 130, 148, first),
            Own(3, "Sam", "Health insurance", 130, 148, first),
            Own(4, "Kim", "Medicines", null, 12.50m, first),
            Raised(5, "Health excess", 480, 520),
        ];

        var (december, january) = (Deposits.For(new(2026, 12, 1), lines,
            Reserves.States(lines, [], Starts(), true, new(2026, 11, 30)), Incomes), Unsaid(1, lines));

        Assert.Equal(["Health excess|Amount|40.00|once", "Health insurance|Kim,Sam|Amount|36.00",
            "Medicines|Kim|New|12.50"], Told(january));
        Assert.Equal([2L, 3L], january.Reasons[1].LineIds);
        Assert.Equal(january.ToDeposit - december.ToDeposit, january.Reasons.Sum(reason => reason.PerMonth));
    }

    [Fact]
    public void Lines_of_two_persons_that_change_in_opposite_directions_stay_apart()
    {
        var first = new DateOnly(2027, 1, 1);

        var january = Unsaid(1, Own(2, "Kim", "Phone", 20, 30, first), Own(3, "Sam", "Phone", 30, 20, first));

        Assert.Equal(["Phone|Kim|Amount|10.00", "Phone|Sam|Amount|-10.00"], Told(january));
    }

    [Fact]
    public void Each_line_of_a_reason_belongs_to_the_person_at_the_same_place()
    {
        var first = new DateOnly(2027, 1, 1);

        var january = Unsaid(1, Own(2, "Sam", "Phone", 20, 30, first), Own(3, "Kim", "Phone", 20, 30, first),
            Own(4, "Sam", "Phone", 20, 30, first));

        Assert.Equal(["Phone|Kim,Sam|Amount|20.00", "Phone|Sam|Amount|10.00"], Told(january));
        Assert.Equal([3L, 2L], january.Reasons[0].LineIds);
        Assert.Equal([4L], january.Reasons[1].LineIds);
    }

    [Fact]
    public void Two_parts_with_the_same_raise_are_one_reason_with_the_sum()
    {
        var january = Unsaid(1, Part(2, "Sam", 130, 148), Part(3, "Kim", 130, 148));

        var reason = Assert.Single(january.Reasons);
        Assert.Equal(("Health insurance", 36m), (reason.Name, reason.PerMonth));
        Assert.Equal(["Kim", "Sam"], reason.Parts!.Names);
        Assert.Equal([new DepositBudget("joint", 3)], reason.Parts.Budgets);
        Assert.Equal([3L, 2L], reason.LineIds);
        Assert.Empty(reason.Persons);
    }

    [Fact]
    public void Two_parts_with_a_different_raise_are_two_reasons()
    {
        var january = Unsaid(1, Part(2, "Kim", 130, 148), Part(3, "Sam", 130, 150));

        Assert.Equal(["Health insurance (Sam)|Amount|20.00", "Health insurance (Kim)|Amount|18.00"], Told(january));
    }

    [Fact]
    public void Lines_of_one_name_of_two_persons_with_a_different_raise_are_two_reasons()
    {
        var first = new DateOnly(2027, 1, 1);

        var january = Unsaid(1, Own(2, "Kim", "Phone", 20, 30, first), Own(3, "Sam", "Phone", 20, 32, first));

        Assert.Equal(["Phone|Sam|Amount|12.00", "Phone|Kim|Amount|10.00"], Told(january));
    }

    [Fact]
    public void Two_persons_with_one_part_each_are_one_reason_without_the_names_of_the_parts()
    {
        var first = new DateOnly(2027, 1, 1);

        var january = Unsaid(1, Own(2, "Kim", "Phone", 20, 30, first) with { Part = "Home" },
            Own(3, "Sam", "Phone", 20, 30, first) with { Part = "Work" });

        var reason = Assert.Single(january.Reasons);
        Assert.Equal(("Phone", 20m), (reason.Name, reason.PerMonth));
        Assert.Equal(["Kim", "Sam"], reason.Persons);
        Assert.Equal([2L, 3L], reason.LineIds);
        Assert.Null(reason.Parts);
    }

    [Fact]
    public void A_part_that_goes_up_and_a_part_that_starts_are_two_reasons()
    {
        var january = Unsaid(1, Part(2, "Kim", 130, 148), Part(3, "Sam", null, 18));

        Assert.Equal(["Health insurance (Kim)|Amount|18.00", "Health insurance (Sam)|New|18.00"], Told(january));
    }

    [Fact]
    public void Seven_parts_with_the_same_change_are_one_reason_and_add_up_to_the_difference()
    {
        BudgetLine[] lines = [.. Enumerable.Range(1, 7).Select(part => Part(part, $"Part {part}", 10, 12))];
        var december = Deposits.For(new(2026, 12, 1), lines,
            Reserves.States(lines, [], Starts(), true, new(2026, 11, 30)), Incomes);

        var january = Unsaid(1, lines);

        var reason = Assert.Single(january.Reasons);
        Assert.Equal(7, reason.Parts!.Names.Count);
        Assert.Equal(january.ToDeposit - december.ToDeposit, reason.PerMonth);
    }

    [Fact]
    public void Lines_of_one_name_in_two_groups_stay_apart()
    {
        var january = Unsaid(1, Part(2, "Kim", 130, 148), Part(3, "Sam", 130, 148) with { Group = "Home" });

        Assert.Equal(2, january.Reasons.Count);
    }

    [Fact]
    public void Two_persons_with_two_parts_each_are_one_reason_with_a_budget_for_each_person()
    {
        var first = new DateOnly(2027, 1, 1);
        BudgetLine Phone(long id, string owner, string part) => Own(id, owner, "Phone", 20, 30, first) with { Part = part };

        var january = Unsaid(1, Phone(2, "Sam", "Home"), Phone(3, "Kim", "Work"), Phone(4, "Kim", "Home"),
            Phone(5, "Sam", "Work"));

        var reason = Assert.Single(january.Reasons);
        Assert.Equal(["Kim", "Sam"], reason.Persons);
        Assert.Equal([new DepositBudget("Kim", 4), new DepositBudget("Sam", 2)], reason.Parts!.Budgets);
        Assert.Equal(40m, reason.PerMonth);
    }

    [Theory]
    [InlineData(0, 10)]
    [InlineData(590, 10)]
    [InlineData(595, 5)]
    [InlineData(600, 0)]
    public void A_reserve_of_some_years_adds_a_share_each_month_until_it_is_full(int there, int added)
    {
        var line = Line(2, "Washing machine", LineKind.Reserve, 600, Rhythm.EveryMonths(60));
        var reserves = new Dictionary<long, ReserveState> { [2] = new(there, 600, 0, null, 0) };

        var month = Deposits.For(new DateOnly(2027, 1, 1), [line], reserves, Incomes);

        Assert.Equal(added, month.Total);
    }

    private static BudgetLine Part(long id, string part, decimal? from, decimal to) =>
        Own(id, "joint", "Health insurance", from, to, new DateOnly(2027, 1, 1)) with { Part = part };

    private static BudgetLine Own(long id, string owner, string name, decimal? from, decimal to, DateOnly on) =>
        new(id, owner, "Care", name, null, LineKind.Bill,
            from is { } before
                ? [new(before, Rhythm.Monthly, null), new(to, Rhythm.Monthly, on)]
                : [new(to, Rhythm.Monthly, on)],
            null, true);

    private static string[] Told(DepositMonth month) => month.Reasons
        .Select(reason => string.Join("|", new[]
        {
            reason.Name, string.Join(",", reason.Persons), reason.Change.ToString(),
        }.Where((part, index) => index != 1 || part.Length > 0))
            + "|" + reason.PerMonth?.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)
            + (reason.OnlyThisMonth ? "|once" : ""))
        .ToArray();

    private static DepositMonth Unsaid(int month, params BudgetLine[] lines)
    {
        var date = new DateOnly(2027, month, 1);
        var before = date.AddMonths(-1);
        var reserves = Reserves.States(lines, [], Starts(), true, Deposits.ReserveDate(before));
        return Deposits.For(date, lines, Reserves.States(lines, [], Starts(), true, Deposits.ReserveDate(date)), Incomes,
            new DepositBasis(before, reserves, []));
    }

    private static BudgetLine Raised(long id, string name, int from, int to)
    {
        var line = Line(id, name, LineKind.Reserve, from, Rhythm.Yearly);
        return line with { Versions = [.. line.Versions, new(to, Rhythm.Yearly, new DateOnly(2027, 1, 1))] };
    }

    private static DepositMonth Month(int month, bool unsaidIsFull, ReserveStart[] starts)
    {
        var date = new DateOnly(2027, month, 1);
        var reserves = Reserves.States([Pests], [], Starts(starts), unsaidIsFull, Deposits.ReserveDate(date));
        return Deposits.For(date, [Rent, Pests], reserves, Incomes);
    }

    private static ILookup<long, ReserveStart> Starts(params ReserveStart[] starts) => starts.ToLookup(_ => 2L);

    private static (DepositMonth Now, DepositMonth Next) Months(int month, IReadOnlyList<BudgetLine> lines,
        IReadOnlyList<Income> incomes, IReadOnlyList<Payment> payments)
    {
        var starts = Starts(new ReserveStart(new(2027, 5, 15), 183.33m));
        var now = new DateOnly(2027, month, 20);
        var next = new DateOnly(2027, month + 1, 1);
        var before = Reserves.States(lines, payments, starts, false, Deposits.ReserveDate(now));
        var after = Reserves.States(lines, payments, starts, false, Deposits.ReserveDate(next));

        return (Deposits.For(now, lines, before, incomes),
            Deposits.For(next, lines, after, incomes, new DepositBasis(now, before, payments)));
    }

    private static BudgetLine Line(long id, string name, LineKind kind, decimal amount, Rhythm rhythm) =>
        new(id, "joint", "Home", name, null, kind, [new AmountVersion(amount, rhythm, null)], null);

    private static Payment Paid(DateOnly date, decimal amount) => new(1, 1,
        new BankTransaction("NL00TEST0123456789", "ref", date, -amount, "NL00TEST0000000001", "Sample shop", "Transfer",
            "Sample", null, null),
        [new PlacedPart(-amount, 2, null, null, null, null)]);
}
