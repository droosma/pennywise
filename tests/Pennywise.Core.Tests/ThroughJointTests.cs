namespace Pennywise.Core.Tests;

public sealed class ThroughJointTests
{
    private const string Joint = "NL00TEST0123456789";
    private const string Sam = "NL00TEST0000000001";
    private const string Kim = "NL00TEST0000000002";

    private static readonly DateOnly Month = new(2027, 1, 1);
    private static readonly DateOnly Today = new(2026, 12, 31);

    private static readonly IReadOnlyList<Account> Own = [new(1, Joint, "Joint", AccountKind.Joint, "joint")];

    private static readonly IReadOnlyList<PersonAccount> Persons = [new(Sam, "Sam"), new(Kim, "Kim")];

    private static readonly IReadOnlyList<Income> Incomes = [new("Kim", 3000m, null), new("Sam", 3000m, null)];

    private static readonly IReadOnlyList<BudgetLine> Package =
    [
        Line(1, "joint", "Home insurance", 50m),
        Line(2, "joint", "Liability insurance", 25m),
        Line(3, "Sam", "Bicycle insurance", 25m, through: true),
    ];

    private static readonly Dictionary<long, ReserveState> NoReserves = [];

    [Fact]
    public void A_package_is_split_over_the_joint_lines_and_the_personal_line()
    {
        Assert.Equal([(1L, -50m), (2L, -25m), (3L, -25m)], Split.ByBudget(-100m, Package, Month));
        Assert.Equal(0m, Split.AboveLines(-100m, Package, Month));
    }

    [Fact]
    public void A_package_that_costs_two_percent_more_follows_the_budget_and_is_above_its_lines()
    {
        Assert.Equal([(1L, -51m), (2L, -25.50m), (3L, -25.50m)], Split.ByBudget(-102m, Package, Month));
        Assert.Equal(2m, Split.AboveLines(-102m, Package, Month));
    }

    [Fact]
    public void Lines_with_different_rhythms_and_money_in_have_no_difference_to_say()
    {
        var yearly = Line(4, "Sam", "Travel insurance", 60m, through: true, rhythm: Rhythm.Yearly);

        Assert.Null(Split.AboveLines(-100m, [Package[0], yearly], Month));
        Assert.Null(Split.AboveLines(100m, Package, Month));
    }

    [Fact]
    public void A_bill_over_reserves_has_no_difference_to_say()
    {
        var joint = Line(4, "joint", "Repairs", 600m, rhythm: Rhythm.Yearly) with { Kind = LineKind.Reserve };
        var own = Line(5, "Sam", "Glasses", 120m, through: true, rhythm: Rhythm.Yearly) with { Kind = LineKind.Reserve };

        Assert.Null(Split.AboveLines(-200m, [joint, own], Month));
    }

    [Theory]
    [InlineData(120, 0)]
    [InlineData(115, 5)]
    [InlineData(0, 10)]
    public void A_marked_reserve_adds_only_what_it_still_needs_to_the_deposit(decimal setAside, decimal added)
    {
        var reserve = Line(4, "Sam", "Glasses", 120m, through: true, rhythm: Rhythm.Yearly) with { Kind = LineKind.Reserve };
        var reserves = new Dictionary<long, ReserveState> { [4] = new(setAside, 120m, 10m, null, 0m) };
        IReadOnlyList<BudgetLine> lines = [.. Package, reserve];

        var own = Assert.Single(Deposits.Own(Month, lines, reserves));

        Assert.Equal(25m + added, own.PerMonth);
        Assert.Equal(added == 0m ? [3L] : [3L, 4L], own.Lines.Select(line => line.LineId).Order());
        var month = Deposits.For(Month, lines, reserves, Incomes);
        Assert.Equal(month.Shares.Single(share => share.Owner == "Sam").PerMonth + 25m + added, month.Should("Sam"));
    }

    [Theory]
    [InlineData(25, "Bicycle insurance")]
    [InlineData(26, "Glasses")]
    [InlineData(51, "Glasses, Bicycle insurance")]
    public void Of_two_lines_of_almost_the_same_amount_the_closest_is_missing(decimal missing, string named)
    {
        var costs = new OwnCosts("Sam", 51m, [new(4, "Glasses", 26m), new(3, "Bicycle insurance", 25m)]);

        Assert.Equal(named, string.Join(", ", costs.Missing(1500m, 1500m + missing).Select(line => line.Name)));
    }

    [Fact]
    public void The_total_is_missing_when_it_fits_better_than_one_line()
    {
        var costs = new OwnCosts("Sam", 11m, [new(3, "Bicycle insurance", 10m), new(4, "Glasses", 1m)]);

        Assert.Equal(costs.Lines, costs.Missing(1500m, 1511m));
    }

    [Fact]
    public void A_payment_that_names_a_line_without_its_part_is_a_deposit()
    {
        IReadOnlyList<BudgetLine> lines = [Package[2] with { Part = "Sam" }];
        var extra = Payment(1, "2027-01-02", 80m, Sam, "Bicycle insurance");

        Assert.Equal(("Sam", Month), DepositMatch.For(extra, [extra], Own, Persons,
            _ => [new Share("Sam", 1m, 1500m)], month => Deposits.Own(month, lines, NoReserves)));
    }

    [Fact]
    public void The_mark_adds_to_the_deposit_of_its_person_and_changes_no_total_and_no_share()
    {
        IReadOnlyList<BudgetLine> without = [.. Package.Take(2), Package[2] with { ThroughJoint = false }];

        var before = Deposits.For(Month, without, NoReserves, Incomes);
        var after = Deposits.For(Month, Package, NoReserves, Incomes);

        Assert.Equal(before.Total, after.Total);
        Assert.Equal(before.Shares, after.Shares);
        Assert.Equal(before.Should("Sam") + 25m, after.Should("Sam"));
        Assert.Equal(before.Should("Kim"), after.Should("Kim"));
        var own = Assert.Single(after.Own);
        Assert.Equal(("Sam", 25m), (own.Owner, own.PerMonth));
        Assert.Equal("Bicycle insurance", Assert.Single(own.Lines).Name);
    }

    [Fact]
    public void A_new_amount_of_an_own_line_is_a_reason_that_names_the_person()
    {
        var line = Package[2] with
        {
            Versions = [new AmountVersion(25m, Rhythm.Monthly, null), new AmountVersion(27m, Rhythm.Monthly, Month)],
        };

        var month = Deposits.For(Month, [Package[0], line], NoReserves, Incomes, new DepositBasis(Today, NoReserves, []));

        var reason = Assert.Single(month.Reasons);
        Assert.Equal(("Bicycle insurance", DepositChange.Amount, 2.00m), (reason.Name, reason.Change, reason.PerMonth));
        Assert.Equal(["Sam"], reason.Persons);
    }

    [Theory]
    [InlineData(1525, "", true)]
    [InlineData(25, "", true)]
    [InlineData(27.50, "", true)]
    [InlineData(27.51, "", false)]
    [InlineData(80, "bicycle INSURANCE january", true)]
    [InlineData(80, "bicycle", false)]
    public void A_payment_beside_the_share_is_a_deposit_when_it_fits_the_own_line(decimal amount, string text, bool deposit)
    {
        var share = Payment(1, "2027-01-01", 1500m, Sam);
        var other = Payment(2, "2027-01-02", amount, Sam, text);
        IReadOnlyList<StoredTransaction> party = amount > 1500m ? [other] : [share, other];

        Assert.Equal(deposit ? ("Sam", Month) : null, Match(other, party));
    }

    [Fact]
    public void Two_payments_for_the_share_and_the_line_are_both_deposits()
    {
        var share = Payment(1, "2027-01-01", 1500m, Sam);
        var line = Payment(2, "2027-01-01", 25m, Sam);

        Assert.All([share, line], payment => Assert.Equal(("Sam", Month), Match(payment, [share, line])));
    }

    [Fact]
    public void A_small_amount_without_a_share_or_a_name_is_not_a_deposit()
    {
        var alone = Payment(1, "2027-01-01", 25m, Sam);

        Assert.Null(Match(alone, [alone]));
    }

    [Fact]
    public void Kim_gets_no_part_of_the_line_of_Sam()
    {
        var share = Payment(1, "2027-01-01", 1500m, Kim);
        var extra = Payment(2, "2027-01-02", 25m, Kim, "Bicycle insurance");

        Assert.Null(Match(extra, [share, extra]));
    }

    [Theory]
    [InlineData(1500, true)]
    [InlineData(1525, false)]
    [InlineData(1524.50, false)]
    [InlineData(1400, false)]
    [InlineData(0, false)]
    public void Only_the_share_names_the_line_that_is_missing(decimal cameIn, bool named)
    {
        var costs = new OwnCosts("Sam", 25m, [new OwnCostLine(3, "Bicycle insurance", 25m)]);

        Assert.Equal(named ? costs.Lines : [], costs.Missing(cameIn, 1525m));
    }

    [Fact]
    public void A_yearly_line_with_the_mark_is_in_the_pot_and_without_it_is_not()
    {
        var yearly = Line(4, "Sam", "Travel insurance", 120m, through: true, rhythm: Rhythm.Yearly);

        Assert.Equal("Travel insurance", Assert.Single(Pot(yearly).BillLines).Name);
        Assert.Empty(Pot(yearly with { ThroughJoint = false }).BillLines);
        Assert.Empty(Pot(Package[2]).BillLines);
    }

    [Fact]
    public void A_reserve_with_the_mark_is_in_the_pot()
    {
        var reserve = Line(4, "Sam", "Glasses", 120m, through: true, rhythm: Rhythm.Yearly) with { Kind = LineKind.Reserve };

        Assert.Equal("Glasses", Assert.Single(Pot(reserve).ReserveLines).Name);
        Assert.Empty(Pot(reserve with { ThroughJoint = false }).ReserveLines);
    }

    [Fact]
    public void A_choice_says_that_it_is_paid_through_the_joint_account()
    {
        var choices = Fits.Choices(Package, Month);

        Assert.Equal([false, false, true], choices.Select(choice => choice.ThroughJoint));
    }

    private static PotContents Pot(BudgetLine line) => Pots.Contents(
        new PotInput(new Account(2, Joint, "Bills", AccountKind.Bills, "joint"), null, 0m, [line], [],
            new Dictionary<long, int>(), new Dictionary<long, ReserveStart>(), 0),
        Today);

    private static (string Person, DateOnly Month)? Match(StoredTransaction payment, IReadOnlyList<StoredTransaction> party) =>
        DepositMatch.For(payment, party, Own, Persons,
            month => [new Share("Kim", 0.5m, 1500m), new Share("Sam", 0.5m, 1500m)],
            month => Deposits.Own(month, Package, NoReserves));

    private static BudgetLine Line(long id, string owner, string name, decimal amount, bool through = false,
        Rhythm? rhythm = null) => new(id, owner, "Insurance", name, null, LineKind.Bill,
        [new AmountVersion(amount, rhythm ?? Rhythm.Monthly, null)], null, through);

    private static StoredTransaction Payment(long id, string date, decimal amount, string from, string description = "") =>
        new(id, 1, new BankTransaction(Joint, $"T{id}", DateOnly.ParseExact(date, "yyyy-MM-dd"), amount, from,
            "K. Example", "", description, null, null));
}
