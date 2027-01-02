namespace Pennywise.Core.Tests;

public class LoansTests
{
    private const long Joint = 1;
    private const long Bills = 2;
    private const long Food = 3;
    private const long Sam = 4;
    private const long Card = 5;
    private const long PetFood = 10;

    private static readonly DateOnly Today = new(2026, 12, 31);

    private static readonly IReadOnlyList<Account> Accounts =
    [
        new(Joint, "NL00TEST0000000001", "Joint account", AccountKind.Joint, "joint"),
        new(Bills, "NL00TEST0000000002", "Savings for bills", AccountKind.Bills, "joint"),
        new(Food, "NL00TEST0000000003", "Cat account", AccountKind.Pot, "joint"),
        new(Sam, "NL00TEST0000000004", "Sam savings", AccountKind.Personal, "Sam"),
        new(Card, "NL00TEST0000000005", "Card", AccountKind.CreditCard, "joint"),
    ];

    private readonly List<Payment> _payments = [];
    private readonly List<Loan> _loans = [];
    private readonly List<LoanLink> _links = [];
    private readonly HashSet<string> _declined = [];

    private LoanBook Book => new(_loans, _links, _declined);

    private IReadOnlyList<Lent> Lent(DateOnly? today = null) => Loans.Of(_payments, Accounts, Book, today ?? Today);

    private static DateOnly Day(int month, int day) => new(2026, month, day);

    private Payment Add(long account, DateOnly date, decimal amount, string counter, string text, params PlacedPart[] parts)
    {
        var id = _payments.Count + 1;
        var row = new BankTransaction(Accounts.Single(a => a.Id == account).Number, $"R{id}", date, amount, counter,
            counter.Length == 0 ? "Shop" : "Own", "", text, null, null);
        var payment = new Payment(id, account, row, parts);
        _payments.Add(payment);
        return payment;
    }

    private Payment Bought(long account, DateOnly date, decimal amount, string text = "Cat food", long? line = PetFood) =>
        Add(account, date, -amount, "", text,
            new PlacedPart(-amount, line, null, line is null ? "One-time purchase" : null, "u", null));

    private Payment Incoming(long to, long from, DateOnly date, decimal amount, string text = "Back") =>
        Add(to, date, amount, Number(from), text, new PlacedPart(amount, null, from, null, null, null));

    private Payment Outgoing(long from, long to, DateOnly date, decimal amount, string text = "Back") =>
        Add(from, date, -amount, Number(to), text, new PlacedPart(-amount, null, to, null, null, null));

    private static string Number(long account) => Accounts.Single(a => a.Id == account).Number;

    private Loan Borrow(Payment cost, long? from = Food)
    {
        var loan = new Loan(_loans.Count + 1, cost.AccountId, from);
        _loans.Add(loan);
        _links.Add(new LoanLink(loan.Id, cost.Id, LoanRole.Cost, -cost.Transaction.Amount));
        return loan;
    }

    private void PutBack(Loan loan, Payment transfer, decimal amount) =>
        _links.Add(new LoanLink(loan.Id, transfer.Id, LoanRole.PutBack, amount));

    [Theory]
    [InlineData(new[] { 80.0 }, 0.0)]
    [InlineData(new[] { 20.0, 30.0, 30.0 }, 0.0)]
    [InlineData(new[] { 45.0 }, 35.0)]
    public void A_loan_comes_back_at_once_in_parts_or_in_part(double[] parts, double open)
    {
        var loan = Borrow(Bought(Bills, Day(5, 1), 80m));
        var month = 6;
        foreach (var part in parts)
        {
            var transfer = Incoming(Bills, Food, Day(month++, 1), (decimal)part);
            var guess = Assert.Single(Loans.Suggest(_payments, Accounts, Lent(), Book, Today));
            Assert.Equal(transfer.Id, guess.Transfer.Row.Id);
            PutBack(loan, transfer, (decimal)part);
        }

        Assert.Equal((decimal)open, Assert.Single(Lent()).Open);
        Assert.Empty(Loans.Suggest(_payments, Accounts, Lent(), Book, Today));
    }

    [Fact]
    public void More_than_is_open_a_transfer_before_the_loan_and_a_monthly_transfer_are_not_proposed()
    {
        Incoming(Bills, Food, Day(4, 1), 80m);
        Borrow(Bought(Bills, Day(5, 1), 80m));
        Incoming(Bills, Food, Day(6, 1), 90m);
        for (var month = 6; month <= 9; month++)
            Incoming(Bills, Joint, Day(month, 25), 50m, "Monthly");

        Assert.Empty(Loans.Suggest(_payments, Accounts, Lent(), Book, Today));
    }

    [Fact]
    public void Two_loans_are_paid_back_oldest_first_and_the_user_can_choose_the_other()
    {
        Borrow(Bought(Bills, Day(5, 1), 50m, "Cat food"));
        Borrow(Bought(Bills, Day(5, 8), 40m, "Litter"));
        Incoming(Bills, Food, Day(6, 1), 60m);

        var guess = Assert.Single(Loans.Suggest(_payments, Accounts, Lent(), Book, Today));

        Assert.Equal([(1L, 50m), (2L, 10m)], Loans.Share(60m, guess.Loans));
        Assert.Equal([(2L, 40m), (1L, 20m)], Loans.Share(60m, guess.Loans, first: 2));
    }

    [Fact]
    public void The_account_that_was_named_and_the_same_word_come_first()
    {
        Borrow(Bought(Bills, Day(5, 1), 50m, "Litter box"), Joint);
        Borrow(Bought(Bills, Day(5, 8), 50m, "Aquarium"), Food);
        Incoming(Bills, Food, Day(6, 1), 50m);

        Assert.Equal(2, Assert.Single(Loans.Suggest(_payments, Accounts, Lent(), Book, Today)).Loans[0].Id);

        Incoming(Bills, Sam, Day(6, 2), 50m, "For the litter");
        Assert.Equal(1, Loans.Suggest(_payments, Accounts, Lent(), Book, Today)[1].Loans[0].Id);
    }

    [Fact]
    public void A_transfer_seen_by_both_statements_counts_once_and_one_seen_by_the_other_side_alone_counts()
    {
        var loan = Borrow(Bought(Bills, Day(5, 1), 80m));
        var out1 = Outgoing(Food, Bills, Day(6, 1), 45m);
        Assert.Equal(out1.Id, Assert.Single(Loans.Suggest(_payments, Accounts, Lent(), Book, Today)).Transfer.Row.Id);
        PutBack(loan, out1, 45m);
        Incoming(Bills, Food, Day(6, 2), 45m);

        Assert.Equal(35m, Assert.Single(Lent()).Open);
        Assert.Empty(Loans.Suggest(_payments, Accounts, Lent(), Book, Today));
    }

    [Fact]
    public void The_money_is_lent_from_the_day_of_the_cost_and_each_part_lowers_it()
    {
        var loan = Borrow(Bought(Bills, Day(5, 2), 80m));
        PutBack(loan, Incoming(Bills, Food, Day(6, 1), 45m), 45m);

        Assert.Empty(Lent(Day(5, 1)));
        Assert.Equal(80m, Assert.Single(Lent(Day(5, 2))).Open);
        Assert.Equal(35m, Assert.Single(Lent(Day(6, 1))).Open);
    }

    [Fact]
    public void A_payment_in_an_event_stays_borrowed()
    {
        var cost = Add(Bills, Day(5, 1), -80m, "", "Tickets",
            new PlacedPart(-80m, null, null, null, null, null, Event: new InEvent(1, "Trip")));
        Borrow(cost);

        Assert.Equal(80m, Assert.Single(Lent()).Open);
    }

    [Fact]
    public void The_question_comes_after_two_months_and_again_three_months_after_yes_later()
    {
        Borrow(Bought(Bills, Day(5, 1), 80m));

        Assert.False(Assert.Single(Lent()).Asks(Day(6, 30)));
        Assert.True(Assert.Single(Lent()).Asks(Day(7, 1)));

        _loans[0] = _loans[0] with { AskedOn = Day(7, 1) };
        Assert.False(Assert.Single(Lent()).Asks(Day(9, 30)));
        Assert.True(Assert.Single(Lent()).Asks(Day(10, 1)));

        _loans[0] = _loans[0] with { StaysCostOn = Day(10, 1) };
        Assert.Equal(0m, Assert.Single(Lent()).Open);
    }

    [Fact]
    public void Costs_on_the_card_and_one_transfer_from_the_savings_are_proposed_as_one_and_part_comes_back()
    {
        Bought(Card, Day(5, 3), 480m, "Desk top", line: null);
        Bought(Card, Day(5, 4), 130m, "Desk legs", line: null);
        var transfer = Outgoing(Bills, Joint, Day(5, 10), 610m, "Desk");

        var guess = Assert.Single(Loans.FromTransfers(_payments, Accounts, [], Book, Today));
        Assert.Equal(transfer.Id, guess.Transfer.Row.Id);
        Assert.Equal([1L, 2L], guess.Costs.Select(cost => cost.Id));
        Assert.Equal("2 costs of the 14 days before are the amount together", guess.Why);

        _loans.Add(new Loan(1, Bills, Joint));
        _links.Add(new LoanLink(1, transfer.Id, LoanRole.Borrowed, 610m));
        _links.Add(new LoanLink(1, 1, LoanRole.Cost, 480m));
        _links.Add(new LoanLink(1, 2, LoanRole.Cost, 130m));
        var back = Incoming(Bills, Joint, Day(7, 20), 200m, "Desk");
        PutBack(_loans[0], back, 200m);

        var lent = Assert.Single(Lent());
        Assert.Equal((610m, 410m, Day(5, 10)), (lent.Amount, lent.Open, lent.Since));
        Assert.Empty(Loans.FromTransfers(_payments, Accounts, [], Book, Today));
    }

    [Fact]
    public void A_cost_older_than_14_days_or_without_a_sign_of_borrowing_is_not_proposed()
    {
        Bought(Card, Day(4, 1), 610m, "Desk", line: null);
        Bought(Joint, Day(5, 1), 99m, "Something", line: null);
        Outgoing(Bills, Joint, Day(5, 10), 610m, "Desk");
        Outgoing(Bills, Joint, Day(5, 11), 99m, "Transfer");

        Assert.Empty(Loans.FromTransfers(_payments, Accounts, [], Book, Today));
        Assert.Equal(2, Loans.Lendable(_payments, Accounts, Book, Today).Count);
    }

    [Fact]
    public void An_older_pair_is_found_once_and_a_personal_account_lends_only_by_hand()
    {
        var cost = Bought(Food, Day(5, 1), 30m, "Voorschot for the bike", line: null);
        Incoming(Food, Joint, Day(6, 1), 30m, "Thanks");
        Bought(Sam, Day(5, 1), 40m, "Voorschot for the boat", line: null);
        Incoming(Sam, Joint, Day(6, 1), 40m, "Thanks");

        var pair = Assert.Single(Loans.Earlier(_payments, Accounts, [], Book, [], Today));
        Assert.Equal(cost.Id, pair.Payment.Id);
        Assert.True(Loans.CanBorrowFrom(Accounts.Single(account => account.Id == Sam)));

        _declined.Add(pair.Key);
        Assert.Empty(Loans.Earlier(_payments, Accounts, [], Book, [], Today));
    }

    private static Payment Shopped(Payment payment, string shop) =>
        payment with { Transaction = payment.Transaction with { CounterName = shop } };

    private Payment Waiting(long account, DateOnly date, decimal amount, string shop, string text = "Card payment")
    {
        var payment = Shopped(Add(account, date, -amount, "", text), shop);
        _payments[^1] = payment;
        return payment;
    }

    [Fact]
    public void A_desk_still_to_do_is_found_among_many_later_costs_of_one_shop_before_other_sets()
    {
        var top = Waiting(Card, Day(11, 17), 480m, "Deskshop GmbH");
        var legs = Waiting(Card, Day(11, 21), 130m, "Deskshop GmbH");
        for (var index = 0; index < 45; index++)
            Waiting(Joint, Day(11, 22), 5m + index, $"Shop {(char)('A' + index % 26)}{(char)('A' + index / 26)}");
        Waiting(Card, Day(11, 23), 600m, "Garage");
        Waiting(Card, Day(11, 23), 10m, "Kiosk");
        Outgoing(Food, Joint, Day(11, 24), 610m, "desk");

        var guess = Assert.Single(Loans.FromTransfers(_payments, Accounts, [], Book, Today));

        Assert.Equal([top.Id, legs.Id], guess.Costs.Select(cost => cost.Id));

        Borrow(top);
        _loans[0] = _loans[0] with { AccountId = Food };
        Assert.Equal(480m, Assert.Single(Lent()).Costs.Sum(cost => -cost.Transaction.Amount));
    }

    [Theory]
    [InlineData("on a line")]
    [InlineData("shop went to a line before")]
    [InlineData("words name a line")]
    [InlineData("personal lender")]
    [InlineData("small")]
    public void A_bill_paid_from_where_its_money_waits_or_a_small_sum_is_no_loan(string why)
    {
        var lines = new[] { Line(PetFood, LineKind.Bill) };
        var amount = why == "small" ? 9.50m : 95m;
        var lender = why == "personal lender" ? Sam : Food;
        if (why == "shop went to a line before")
        {
            var earlier = Bought(Card, Day(4, 1), amount, "Subscription");
            _payments[^1] = Shopped(earlier, "Music");
        }
        var cost = Waiting(Card, Day(5, 1), amount, "Music", "Subscription");
        if (why == "on a line")
            _payments[^1] = cost with { Parts = [new PlacedPart(-amount, PetFood, null, null, "u", null)] };
        Outgoing(lender, Joint, Day(5, 1), amount, why == "words name a line" ? "For the pet food" : "Subscription");
        Incoming(lender, Joint, Day(6, 1), amount, why == "words name a line" ? "Pet food" : "Subscription");

        Assert.Empty(Loans.FromTransfers(_payments, Accounts, lines, Book, Today));
        Assert.Empty(Loans.Earlier(_payments, Accounts, lines, Book, [], Today));
    }

    [Fact]
    public void A_small_sum_with_a_word_for_an_advance_is_proposed()
    {
        Waiting(Card, Day(5, 1), 9.50m, "Music");
        Outgoing(Food, Joint, Day(5, 2), 9.50m, "Advance");

        Assert.Single(Loans.FromTransfers(_payments, Accounts, [], Book, Today));
    }

    [Fact]
    public void A_transfer_from_savings_to_the_daily_account_is_not_money_put_back()
    {
        Waiting(Joint, Day(5, 1), 80m, "Shop", "Advance");
        Outgoing(Food, Joint, Day(5, 2), 80m);

        Assert.Empty(Loans.Earlier(_payments, Accounts, [], Book, [], Today));
    }

    [Theory]
    [InlineData("Voorschot voor de kat", true)]
    [InlineData("I advanced this", true)]
    [InlineData("Borrowed for the desk", true)]
    [InlineData("Lening", true)]
    [InlineData("Kleenex", false)]
    [InlineData("Cat food", false)]
    public void A_word_for_an_advance_is_recognised(string text, bool expected) =>
        Assert.Equal(expected, Loans.HasAdvanceWord(new BankTransaction("a", "r", Today, -1m, "", "", "", text, null, null)));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void On_a_line_with_its_own_account_money_that_goes_back_lowers_what_was_spent(bool hasStatement)
    {
        var lines = new[] { Line(PetFood, LineKind.Bill) };
        var purposes = new[] { new AccountPurpose(Food, [PetFood]) };
        Outgoing(Joint, Food, Day(1, 2), 100m, "Monthly");
        var loan = Borrow(Bought(Bills, Day(5, 1), 80m));
        var back = Incoming(Bills, Food, Day(6, 1), 45m);
        PutBack(loan, back, 45m);
        if (hasStatement)
            Bought(Food, Day(1, 1), 100m);

        var counted = AccountPurposes.Counted(_payments, Accounts, purposes, lines, Bills, [], Loans.Returned(Lent()));

        var cost = -counted.SelectMany(payment => payment.Parts).Where(part => part.LineId == PetFood)
            .Sum(part => part.Amount);
        Assert.Equal(hasStatement ? 180m : 135m, cost);
        var list = PaymentList.Of(counted, new PaymentFilter(PetFood));
        var costs = LineCosts.Of(list, lines[0], null, null, Today)!;
        Assert.Equal(hasStatement ? 0m : 45m, costs.WentBack);
        Assert.Equal(cost, costs.OwnCosts);
    }

    [Fact]
    public void A_repayment_into_an_account_with_a_purpose_is_not_spent()
    {
        var lines = new[] { Line(PetFood, LineKind.Bill) };
        var purposes = new[] { new AccountPurpose(Food, [PetFood]) };
        var loan = Borrow(Bought(Food, Day(5, 1), 80m), Joint);
        var back = Outgoing(Joint, Food, Day(6, 1), 80m);
        PutBack(loan, back, 80m);
        _payments.RemoveAll(payment => payment.AccountId == Food);

        var counted = AccountPurposes.Counted(_payments, Accounts, purposes, lines, Bills, [],
            [new ReturnedMoney(new MovedMoney(back, Joint, Food, null), 80m)]);

        Assert.DoesNotContain(counted.SelectMany(payment => payment.Parts), part => part.LineId == PetFood);
    }

    [Fact]
    public void The_pot_keeps_the_parts_equal_to_the_balance_while_money_is_lent()
    {
        var account = Accounts[1];
        var input = new PotInput(account, Balance(920m), 100m, [], [], new Dictionary<long, int>(),
            new Dictionary<long, ReserveStart>(), 0, Lent: [new PotLoan(1, "Cat food", "Cat account", 80m)]);

        var pot = Pots.Contents(input, Today);

        Assert.Equal(80m, pot.Lent);
        Assert.Equal(900m, pot.NoPurpose);
        Assert.Equal(pot.Balance, pot.Bills + pot.ReservesHeld + pot.Extra + pot.Buffer + pot.NoPurpose - pot.Lent);
    }

    [Fact]
    public void In_any_order_of_importing_answering_and_undoing_each_amount_counts_once()
    {
        var random = new Random(306);
        var lines = new[] { Line(PetFood, LineKind.Bill) };
        var purposes = new[] { new AccountPurpose(Food, [PetFood]) };
        for (var round = 0; round < 200; round++)
        {
            _payments.Clear();
            _loans.Clear();
            _links.Clear();
            var bought = 0m;
            for (var step = 0; step < 30; step++)
            {
                var amount = random.Next(1, 20) * 5m;
                var date = Day(1, 1).AddDays(step * 7);
                switch (random.Next(5))
                {
                    case 0:
                        Bought(Bills, date, amount);
                        bought += amount;
                        break;
                    case 1:
                        Incoming(Bills, random.Next(2) == 0 ? Food : Joint, date, amount);
                        break;
                    case 2:
                        var free = _payments.FirstOrDefault(payment => payment.AccountId == Bills
                            && payment.Transaction.Amount < 0 && Book.LoanOf(payment.Id) is null);
                        if (free is not null)
                            Borrow(free);
                        break;
                    case 3:
                        var guess = Loans.Suggest(_payments, Accounts, Lent(), Book, Today).FirstOrDefault();
                        if (guess is not null)
                        {
                            foreach (var (loan, share) in Loans.Share(guess.Transfer.Amount, guess.Loans))
                                _links.Add(new LoanLink(loan, guess.Transfer.Row.Id, LoanRole.PutBack, share));
                        }

                        break;
                    default:
                        if (_loans.Count > 0)
                        {
                            var gone = _loans[random.Next(_loans.Count)];
                            _loans.Remove(gone);
                            _links.RemoveAll(link => link.LoanId == gone.Id);
                            _loans.Add(new Loan(100 + step, Bills));
                        }

                        break;
                }

                var lent = Lent();
                Assert.All(lent, one => Assert.True(one.Returned <= one.Amount));
                var counted = AccountPurposes.Counted(
                    _payments, Accounts, purposes, lines, Bills, [], Loans.Returned(lent));
                var parts = counted.SelectMany(payment => payment.Parts).ToList();
                var wentBack = parts.Where(part => part.WentBack).Sum(part => part.Amount);
                Assert.Equal(bought - wentBack,
                    -parts.Where(part => part.LineId == PetFood).Sum(part => part.Amount));
                Assert.All(counted, payment =>
                    Assert.Equal(payment.Transaction.Amount, payment.Parts.Sum(part => part.Amount)));
            }
        }
    }

    private static BudgetLine Line(long id, LineKind kind) =>
        new(id, "joint", "Household", "Pet food", null, kind, [new AmountVersion(50m, Rhythm.Monthly, null)], null);

    private static CountedBalance Balance(decimal amount) =>
        CountedBalance.Typed(new Balance(Bills, Today, amount, "u"));
}
