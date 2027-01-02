namespace Pennywise.Core.Tests;

public sealed class EventsTests
{
    private const long Joint = 1;
    private const long Food = 2;
    private const long Line = 7;
    private const long FoodLine = 8;
    private const string Friend = "NL00TEST0000000050";

    private static readonly IReadOnlyList<Account> Accounts =
    [
        new(Joint, "NL00TEST0000000001", "Joint", AccountKind.Joint, "joint"),
        new(Food, "1000001", "Groceries account", AccountKind.Pot, "joint"),
        new(3, "NL00TEST0000000003", "Kim's account", AccountKind.Personal, "Kim"),
        new(4, "NL00TEST0000000004", "Sam's account", AccountKind.Personal, "Sam"),
    ];

    private long _ids;

    [Theory]
    [InlineData("150", false, "-16.57", "0")]
    [InlineData("158.285", false, "0", "0")]
    [InlineData("200", false, "83.43", "0")]
    [InlineData("200", true, "0", "83.43")]
    public void Only_the_rest_counts_on_the_date_of_the_last_cost(string each, bool keep, string onLine, string leftOver)
    {
        var put = decimal.Parse(each, System.Globalization.CultureInfo.InvariantCulture);
        Payment[] payments =
        [
            Pay(1, 150m, "Kim Voorbeeld"),
            OnLine(3, -103.80m, FoodLine, account: Food),
            Pay(4, -154.57m, "Theme park"),
            OnLine(5, -58.20m, FoodLine),
            Pay(12, 2 * put - 150m, "Sam Voorbeeld"),
        ];

        var counted = Events.Counted(payments, [Event(keep, payments)]);

        var parts = counted.SelectMany(payment => payment.Parts.Select(part => (payment.Transaction.Date, part))).ToList();
        var lines = parts.Where(one => one.part.LineId is not null).ToList();
        Assert.Equal(decimal.Parse(onLine, System.Globalization.CultureInfo.InvariantCulture), lines.Sum(one => one.part.Amount));
        Assert.All(lines, one => Assert.Equal((new DateOnly(2026, 10, 5), Line), (one.Date, one.part.LineId!.Value)));
        Assert.All(parts, one => Assert.Equal("Weekend by the sea", one.part.Event!.Name));
        Assert.All(counted, payment => Assert.Equal(payment.Transaction.Amount, payment.Parts.Sum(part => part.Amount)));
        Assert.All(counted, payment => Assert.False(payment.ToDo));
        var sums = EventSums.Of(counted);
        Assert.Equal(decimal.Parse(leftOver, System.Globalization.CultureInfo.InvariantCulture), keep ? -sums.Rest : 0m);
    }

    [Fact]
    public void A_line_and_a_month_differ_by_exactly_what_the_event_took_out()
    {
        Payment[] payments =
        [
            OnLine(2, -40m, FoodLine), OnLine(3, -62.30m, FoodLine), OnLine(4, -36.57m, FoodLine), Pay(4, 60m, "Kim Voorbeeld"),
        ];

        var counted = Events.Counted(payments, [Event(false, payments[1..])]);

        decimal OnFood(IReadOnlyList<Payment> list) =>
            -list.SelectMany(payment => payment.Parts).Where(part => part.LineId == FoodLine).Sum(part => part.Amount);
        decimal Month(IReadOnlyList<Payment> list) =>
            PaymentList.Of(list, new PaymentFilter()).Months(false).Sum(month => month.Out + month.In);
        Assert.Equal(62.30m + 36.57m, OnFood(payments) - OnFood(counted));
        Assert.Equal(-(40m + 62.30m + 36.57m) + 60m, Month(payments));
        Assert.Equal(-40m - (62.30m + 36.57m - 60m), Month(counted));
        Assert.Equal(62.30m + 36.57m - 60m,
            LineCosts.Of(PaymentList.Of(counted, new PaymentFilter(Line)), Budget(Line), null, null, new DateOnly(2026, 10, 31))!.Paid);
    }

    [Fact]
    public void A_deposit_a_repayment_a_settled_payment_and_money_to_an_own_account_are_refused()
    {
        var none = new HashSet<long>();
        var deposit = Pay(1, 800m, "Kim") with { Parts = [new PlacedPart(800m, null, null, null, "user", null, DepositPerson: "Kim", DepositMonth: new DateOnly(2026, 10, 1))] };
        var repayment = Pay(1, -50m, "Card") with
        {
            Transaction = Pay(1, -50m, "Card").Transaction with { Reference = "CARD:Repayment:a:1" },
        };
        var settled = Pay(1, -50m, "Tickets");
        var moved = Pay(1, -50m, "Savings", counter: "1000001");

        Assert.Equal("is a monthly deposit", Events.Refusal(deposit, Accounts, none));
        Assert.Equal("is a repayment of a card", Events.Refusal(repayment, Accounts, none));
        Assert.Equal("is settled with another payment", Events.Refusal(settled, Accounts, new HashSet<long> { settled.Id }));
        Assert.Equal("is money moved to your own account, not a cost", Events.Refusal(moved, Accounts, none));
        Assert.Null(Events.Refusal(Pay(1, 50m, "Pot", counter: "1000001"), Accounts, none));
        Assert.Null(Events.Refusal(OnLine(1, -50m, FoodLine), Accounts, none));
    }

    [Fact]
    public void Four_card_payments_abroad_with_a_day_at_home_are_one_trip_and_a_deposit_stays_one()
    {
        var deposit = Pay(2, 800m, "Kim Voorbeeld");
        Payment[] payments =
        [
            Pay(1, 150m, "Sam Voorbeeld"), deposit, Abroad(3, "Beach cafe"), Abroad(3, "Sea market"), Abroad(6, "Theme park"),
            Abroad(7, "Fuel station"), Pay(8, -12m, "Baker at home"),
        ];

        var guess = Assert.Single(Events.Propose(Input(payments, deposits: [deposit.Id])));

        Assert.Equal("4 card payments abroad on following days.", guess.Why);
        Assert.Equal([payments[0].Id, payments[2].Id, payments[3].Id, payments[4].Id, payments[5].Id], guess.Payments.Select(one => one.Id));
    }

    [Fact]
    public void A_trip_in_a_statement_of_Knab_has_its_terminals_that_are_called_online_and_no_web_shop()
    {
        Payment[] payments =
        [
            Knab(1, "Web shop", "bestel. DK", "Online betaling"), Knab(1, "Market at home", "ZALTSTAD", "Betaalautomaat"),
            Knab(2, "Park cafe", "Seedorf DE", "Online betaling"), Knab(2, "Burger bar", "Seedorf DE", "Betaalautomaat"),
            Knab(3, "Supermarket", "BERGSTADT DE", "Betaalautomaat"), Knab(5, "Park restaurant", "Seedorf DE", "Betaalautomaat"),
            Knab(6, "Park cafe", "Seedorf DE", "Online betaling"), Knab(7, "Friterie", "Ville-sur-Lac BE", "Betaalautomaat"),
            Knab(8, "Museum", "MAASSTAD NL", "Betaalautomaat"), Pay(8, 150m, "Sam Voorbeeld"),
        ];

        var guess = Assert.Single(Events.Propose(Input(payments)));

        Assert.Equal("6 card payments abroad on following days.", guess.Why);
        Assert.Equal(
            ["Park cafe", "Burger bar", "Supermarket", "Park restaurant", "Park cafe", "Friterie", "Sam Voorbeeld"],
            guess.Payments.Select(one => one.Transaction.CounterName));
    }

    [Fact]
    public void Money_counts_from_a_person_without_an_account_here_and_only_on_an_account_that_paid()
    {
        var mine = Pay(2, 80m, "Alex Voorbeeld");
        var elsewhere = Pay(2, 62m, "Sam Voorbeeld", account: Food);
        Payment[] payments =
            [Abroad(3, "Beach cafe"), Abroad(3, "Sea market"), Abroad(4, "Theme park"), Abroad(5, "Fuel station"), mine, elsewhere];

        var guess = Assert.Single(Events.Propose(Input(payments) with { Persons = ["Alex"] }));

        Assert.Equal([mine.Id], guess.Payments.Where(one => one.Transaction.Amount > 0).Select(one => one.Id));
    }

    [Fact]
    public void A_declined_trip_stays_declined_when_a_later_import_brings_an_earlier_online_payment_into_it()
    {
        var online = Knab(2, "Web shop", "bestel. BE", "Online betaling");
        Payment[] trip =
        [
            Knab(3, "Burger bar", "Seedorf DE", "Betaalautomaat"), Knab(4, "Supermarket", "Seedorf DE", "Betaalautomaat"),
            Knab(5, "Museum", "Seedorf DE", "Betaalautomaat"), Knab(6, "Fuel station", "Seedorf DE", "Betaalautomaat"),
        ];
        var declined = Assert.Single(Events.Propose(Input([online, .. trip]))).Key;

        var later = Knab(7, "Friterie", "Ville-sur-Lac BE", "Betaalautomaat");

        Assert.Equal(Events.TripKey(trip[0].Id), declined);
        Assert.Empty(Events.Propose(Input([online, .. trip, later], declined: [declined])));
    }

    [Fact]
    public void Two_capitals_behind_a_place_at_home_are_not_a_country()
    {
        var payments = Enumerable.Range(1, 5)
            .Select(day => Knab(day, $"Shop {(char)('A' + day)}", day % 2 == 0 ? "ZALTSTAD ZH" : "BERGSTAD NL", "Betaalautomaat"));

        Assert.Empty(Events.Propose(Input([.. payments])));
    }

    [Fact]
    public void An_online_payment_of_an_account_that_did_not_pay_for_the_trip_stays_out()
    {
        Payment[] trip =
        [
            Knab(3, "Burger bar", "Seedorf DE", "Betaalautomaat"), Knab(4, "Supermarket", "Seedorf DE", "Betaalautomaat"),
            Knab(5, "Museum", "Seedorf DE", "Betaalautomaat"), Knab(6, "Fuel station", "Seedorf DE", "Betaalautomaat"),
        ];
        var other = Knab(5, "Web shop", "bestel. DE", "Online betaling") with { AccountId = Food };

        Assert.Equal(trip.Select(one => one.Id), Assert.Single(Events.Propose(Input([.. trip, other]))).Payments.Select(one => one.Id));
    }

    [Fact]
    public void A_shop_over_the_border_that_is_called_online_every_week_is_not_part_of_a_trip()
    {
        Payment[] trip =
        [
            Knab(15, "Burger bar", "Seedorf DE", "Betaalautomaat"), Knab(16, "Supermarket", "Seedorf DE", "Betaalautomaat"),
            Knab(17, "Museum", "Seedorf DE", "Betaalautomaat"), Knab(18, "Fuel station", "Seedorf DE", "Betaalautomaat"),
        ];
        var weekly = new[] { 1, 8, 16, 24 }.Select(day => Knab(day, "Border market", "Grenzdorf DE", "Online betaling"));

        Assert.Equal(trip.Select(one => one.Id), Assert.Single(Events.Propose(Input([.. trip, .. weekly]))).Payments.Select(one => one.Id));
    }

    [Theory]
    [InlineData("Kim Anne Voorbeeld", "Kim Anne")]
    [InlineData("Kim Voorbeeld", "Kim")]
    [InlineData("Kim en Alex Voorbeeld", null)]
    public void The_longest_name_that_holds_the_others_is_the_person(string holder, string? person)
    {
        var input = Input([]) with { Persons = ["Kim", "Kim Anne", "Alex"] };

        Assert.Equal(person, Events.From(Pay(2, 80m, holder), ["Kim", "Kim Anne", "Alex"], input));
    }

    [Fact]
    public void A_trip_on_the_credit_card_has_the_money_of_the_accounts_of_its_owner_and_the_joint_account()
    {
        const long card = 77;
        var accounts = Accounts.Append(new Account(card, "1234********5678", "Card", AccountKind.CreditCard, "Sam")).ToList();
        var costs = new[] { 3, 3, 4, 5 }.Select((day, index) => Abroad(day, $"Place {index}") with { AccountId = card }).ToList();
        var money = Pay(2, 100m, "Kim Voorbeeld");

        var guess = Assert.Single(Events.Propose(Input([.. costs, money]) with { Accounts = accounts }));

        Assert.Contains(money.Id, guess.Payments.Select(one => one.Id));
    }

    [Fact]
    public void Web_shops_abroad_alone_are_not_a_trip()
    {
        var payments = Enumerable.Range(1, 6).Select(day => Knab(day, $"Web shop {(char)('A' + day)}", "bestel. IE", "Online betaling"));

        Assert.Empty(Events.Propose(Input([.. payments])));
    }

    [Fact]
    public void A_later_terminal_that_is_called_online_is_proposed_for_the_event_in_the_same_country()
    {
        Payment[] trip = [Knab(3, "Burger bar", "Seedorf DE", "Betaalautomaat"), Knab(4, "Supermarket", "Seedorf DE", "Betaalautomaat")];
        var later = Knab(5, "Park cafe", "Seedorf DE", "Online betaling");
        var shop = Knab(5, "Web shop", "bestel. IE", "Online betaling");
        var held = Event(false, trip);
        var payments = Events.Counted([.. trip, later, shop], [held]);

        var guess = Assert.Single(Events.Propose(Input(payments, events: [held])));
        var near = Events.Near(Input(payments, events: [held]), trip, held.Id);

        Assert.Equal(later.Id, Assert.Single(guess.Payments).Id);
        Assert.Equal([(later.Id, true), (shop.Id, false)], near.Select(one => (one.Payment.Id, one.Likely)));
    }

    [Fact]
    public void A_supermarket_just_over_the_border_every_week_is_not_a_trip()
    {
        var payments = Enumerable.Range(0, 5).SelectMany(week => new[]
        {
            Abroad(1 + week * 7, "Border market 12"), Abroad(1 + week * 7, "Border market 12"),
            Abroad(2 + week * 7, "Border market 14"), Abroad(3 + week * 7, "Border market 12"),
        }).ToArray();

        Assert.Empty(Events.Propose(Input(payments)));
    }

    [Fact]
    public void A_word_for_a_trip_needs_money_from_a_person_of_the_household()
    {
        var camping = Pay(5, -210m, "Camping De Duinen");
        var money = Pay(3, 100m, "Kim Voorbeeld");

        var guess = Assert.Single(Events.Propose(Input([money, camping])));

        Assert.Equal("The word “camping” in a description, with money from Kim near it.", guess.Why);
        Assert.Equal([money.Id, camping.Id], guess.Payments.Select(one => one.Id));
        Assert.Empty(Events.Propose(Input([camping, Pay(3, 100m, "A friend")])));
        Assert.Empty(Events.Propose(Input([money, camping], declined: [guess.Key])));
    }

    [Fact]
    public void A_later_payment_of_the_same_trip_is_proposed_for_the_event()
    {
        Payment[] trip = [Abroad(3, "Beach cafe"), Abroad(4, "Theme park")];
        var later = Abroad(6, "Ferry");
        var home = Pay(6, -9m, "Baker at home");
        var held = Event(false, trip);
        var payments = Events.Counted([.. trip, later, home], [held]);

        var guess = Assert.Single(Events.Propose(Input(payments, events: [held])));

        Assert.Equal((held.Id, later.Id), (guess.EventId!.Value, Assert.Single(guess.Payments).Id));
        Assert.Empty(Events.Propose(Input(payments, events: [held], declined: [Events.MoreKey(held.Id, later.Id)])));
    }

    [Fact]
    public void A_declined_trip_does_not_come_back_by_a_word_in_one_of_its_payments()
    {
        Payment[] payments =
        [
            Abroad(1, "Fuel station"), Abroad(1, "Beach cafe"), Abroad(2, "Museum"), Abroad(3, "Hotel Zeezicht"),
            Pay(2, 100m, "Kim Voorbeeld"),
        ];
        var key = Assert.Single(Events.Propose(Input(payments))).Key;

        Assert.Empty(Events.Propose(Input(payments, declined: [key])));
        Assert.Empty(Events.Propose(Input(payments, declined: [.. payments.Select(one => Events.MoreKey(9, one.Id))])));
    }

    [Fact]
    public void A_weekly_shop_over_the_border_is_not_a_later_payment_of_an_event()
    {
        Payment[] trip = [Abroad(3, "Beach cafe"), Abroad(4, "Theme park")];
        Payment[] shopping = [Abroad(5, "Border market 12"), Abroad(12, "Border market 12"), Abroad(19, "Border market 14")];
        var held = Event(false, trip);
        var payments = Events.Counted([.. trip, .. shopping], [held]);

        Assert.Empty(Events.Propose(Input(payments, events: [held])));
    }

    [Fact]
    public void Near_an_event_the_likely_payments_come_first()
    {
        Payment[] trip = [Abroad(10, "Beach cafe"), Abroad(11, "Theme park")];
        var money = Pay(3, 50m, "Kim Voorbeeld");
        var baker = Pay(9, -9m, "Baker at home");
        Payment[] outside = [Pay(2, -9m, "Too early"), Pay(26, -9m, "Too late"), Pay(10, -9m, "Other account", account: Food)];

        var near = Events.Near(Input([.. trip, money, baker, .. outside]), trip, null);

        Assert.Equal([(money.Id, true), (baker.Id, false)], near.Select(one => (one.Payment.Id, one.Likely)));
        Assert.Equal("money from Kim", near[0].Why);
    }

    private static EventInput Input(IReadOnlyList<Payment> payments, IReadOnlyList<long>? deposits = null,
        IReadOnlyList<HouseholdEvent>? events = null, IReadOnlyList<string>? declined = null) =>
        new(payments, Accounts, events ?? [], [], new HashSet<long>(), (deposits ?? []).ToHashSet(), (declined ?? []).ToHashSet());

    private static HouseholdEvent Event(bool keep, IEnumerable<Payment> payments) =>
        new(1, "Weekend by the sea", Line, keep, payments.Select(payment => payment.Id).ToList());

    private static BudgetLine Budget(long id) =>
        new(id, "joint", "Saving", "Holiday", null, LineKind.Saving, [new AmountVersion(100m, Rhythm.Monthly, null)], null);

    private Payment Knab(int day, string name, string place, string method) =>
        Pay(day, -25m, name) with
        {
            Transaction = Pay(day, -25m, name).Transaction with
            {
                Method = method, Description = $"{place} {day:00}-10-2026 12:30 Pas: 1234",
            },
        };

    private Payment Abroad(int day, string name) =>
        Pay(day, -25m, name) with
        {
            Transaction = Pay(day, -25m, name).Transaction with { Method = "Betaalautomaat", Description = "Oostende BEL" },
        };

    private Payment OnLine(int day, decimal amount, long line, long account = Joint) =>
        Pay(day, amount, "Shop", account) with { Parts = [new PlacedPart(amount, line, null, null, null, 1)] };

    private Payment Pay(int day, decimal amount, string name, long account = Joint, string counter = Friend)
    {
        var id = ++_ids;
        return new Payment(id, account, new BankTransaction(
            Accounts.Single(one => one.Id == account).Number, $"R{id}", new DateOnly(2026, 10, day), amount,
            name.EndsWith("Voorbeeld", StringComparison.Ordinal) ? $"NL00TEST00000009{name.Length:00}" : counter,
            name, "Overboeking", "Payment", null, null), []);
    }
}
