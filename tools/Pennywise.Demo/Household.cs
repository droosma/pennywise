using Pennywise.Core;
using Pennywise.Data;
using Pennywise.Model;

namespace Pennywise.Demo;

public static class Household
{
    public const string UserId = "aad:00000000-0000-0000-0000-000000000000:00000000-0000-0000-0000-000000000001";
    public const string ModelName = "demo-model";

    private const string Sam = "Sam";
    private const string Noor = "Noor";
    private const string Joint = "joint";
    private const string JointAccount = "NL00TEST0100000001";
    private const string SamAccount = "NL00TEST0100000002";
    private const string NoorAccount = "NL00TEST0100000003";
    private const string BillsAccount = "1000001";
    private const string PotAccount = "1000002";
    private const string FoodAccount = "1000003";
    private const int PaymentCount = 472;
    private const string Card = "Pinbetaling";
    private const string Debit = "Incasso";
    private const string Transfer = "Overboeking";

    public static void Fill(string folder, DateOnly today, string? environment)
    {
        if (environment != "Development")
            throw new InvalidOperationException(
                "The demo household is only made in Development. Set DOTNET_ENVIRONMENT=Development. Nothing is made.");
        if (string.IsNullOrWhiteSpace(folder))
            throw new InvalidOperationException("Name the folder to fill. Nothing is made.");

        var path = DataFolder.Resolve(folder, development: true);
        if (Directory.Exists(path) && Directory.EnumerateFileSystemEntries(path).Any())
            throw new InvalidOperationException(
                $"The folder {path} is not empty. The demo household only fills an empty folder. Nothing is made.");

        DataFolder.Ensure(path);
        var database = new Database(path);
        var time = new Clock(today.AddYears(-1));
        Migrator.Run(database, development: true, time);
        new Filling(database, today, time).Fill();
    }

    private sealed class Clock(DateOnly date) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(date.Year, date.Month, date.Day, 12, 0, 0, TimeSpan.Zero);
    }

    private sealed class Filling(Database database, DateOnly today, TimeProvider time)
    {
        private readonly BudgetStore _budget = new(database, time);
        private readonly TransactionStore _transactions = new(database);
        private readonly RuleStore _rules = new(database);
        private readonly BalanceStore _balances = new(database);
        private readonly List<BankTransaction> _rows = [];
        private readonly List<(BankTransaction Example, RuleTarget Target, AmountRange? Range)> _known = [];
        private readonly Dictionary<string, long> _lines = [];
        private readonly DateOnly _first = new DateOnly(today.Year, today.Month, 1).AddMonths(-12);

        public void Fill()
        {
            var users = new Users(database);
            users.Add(UserId, "Sam Voorbeeld", time.GetUtcNow());
            AddBudget();
            users.SetPerson(UserId, Sam);
            AddAccounts();
            AddPayments();
            Import();
            AddMoneyInThePots();
            _transactions.SetPurpose(
                _transactions.Accounts().Single(account => account.Number == FoodAccount).Id,
                new AccountPurpose(
                    _transactions.Accounts().Single(account => account.Number == FoodAccount).Id, [Id("Groceries")]),
                UserId);
            AddCalculations();
            AddSavedFor();
            AddMeters();
            AddChanges();
            AddScenario();
            AddProposals();
            AddWeekendAway();
            AddLoans();
        }

        private void AddBudget()
        {
            Line(Joint, "Home", "Mortgage", 720m, part: "Interest");
            Line(Joint, "Home", "Mortgage", 480m, part: "Repayment");
            Line(Joint, "Home", "Home insurance", 214.80m, Rhythm.Yearly);
            Line(Joint, "Home", "Maintenance", 1200m, Rhythm.Yearly, LineKind.Reserve);
            Line(Joint, "Home", "Owners' association", 95m);
            Line(Joint, "Energy and water", "Power and gas", 195m);
            Line(Joint, "Energy and water", "Water", 28m);
            Line(Joint, "Energy and water", "Solar lease", 42m);
            Line(Joint, "Energy and water", "Chimney sweep", 85m, Rhythm.Yearly);
            Line(Joint, "Insurance", "Insurance package", 18.40m, part: "Contents");
            Line(Joint, "Insurance", "Insurance package", 6.10m, part: "Liability");
            Line(Joint, "Insurance", "Insurance package", 21.75m, part: "Legal aid");
            Line(Joint, "Insurance", "Life insurance", 34m);
            Line(Joint, "Insurance", "Funeral insurance", 12.50m, Rhythm.EveryWeeks(4));
            Line(Joint, "Insurance", "Travel insurance", 96m, Rhythm.Yearly);
            Line(Joint, "Taxes", "Property tax", 642m, Rhythm.Yearly);
            Line(Joint, "Taxes", "Sewage charge", 228m, Rhythm.Yearly);
            Line(Joint, "Taxes", "Waste charge", 312m, Rhythm.Yearly);
            Line(Joint, "Taxes", "Water board levy", 389m, Rhythm.Yearly);
            Line(Joint, "Household", "Groceries", 650m);
            Line(Joint, "Household", "Household goods", 90m);
            Line(Joint, "Household", "Pet food", 45m, Rhythm.EveryWeeks(4));
            Line(Joint, "Household", "Vet", 400m, Rhythm.Yearly, LineKind.Reserve);
            Line(Joint, "Household", "Appliances", 600m, Rhythm.Yearly, LineKind.Reserve);
            Line(Joint, "Transport", "Car insurance", 62m);
            Line(Joint, "Transport", "Road tax", 174m, Rhythm.EveryMonths(3));
            Line(Joint, "Transport", "Car repairs", 700m, Rhythm.Yearly, LineKind.Reserve);
            Line(Joint, "Transport", "Car costs", 160m);
            Line(Joint, "Transport", "Discount train card", 49m, Rhythm.Yearly);
            Line(Joint, "Subscriptions", "Internet and TV", 62.50m);
            Line(Joint, "Subscriptions", "Streaming video", 13.99m);
            Line(Joint, "Subscriptions", "Streaming music", 11.99m);
            Line(Joint, "Subscriptions", "Newspaper", 69m, Rhythm.EveryMonths(3));
            Line(Joint, "Subscriptions", "Cloud storage", 99m, Rhythm.Yearly);
            Line(Joint, "Saving and refunds", "Holiday", 250m, kind: LineKind.Saving);
            Line(Joint, "Saving and refunds", "New car", 150m, kind: LineKind.Saving);
            Line(Joint, "Saving and refunds", "Gifts", 40m, kind: LineKind.Saving);
            Line(Joint, "Saving and refunds", "Energy tax refund", 265m, Rhythm.Yearly, LineKind.Refund);

            Line(Sam, "Phone", "Mobile subscription", 22m);
            Line(Sam, "Phone", "Phone instalment", 31m);
            Line(Sam, "Health", "Health insurance", 158.40m);
            Line(Sam, "Health", "Own risk", 385m, Rhythm.Yearly, LineKind.Reserve);
            Line(Sam, "Health", "Dental insurance", 19.50m);
            Line(Sam, "Free time", "Gym", 29.95m);
            Line(Sam, "Free time", "Sports club", 240m, Rhythm.Yearly);
            Line(Sam, "Free time", "Magazine", 27m, Rhythm.EveryMonths(3));
            Line(Sam, "Free time", "Clothes", 75m, kind: LineKind.Saving);

            Line(Sam, "Looks", "Bicycle", 900m, Rhythm.EveryMonths(72), LineKind.Reserve);
            Line(Sam, "Looks", "Winter coat", 360m, Rhythm.EveryMonths(48), LineKind.Reserve);
            Line(Sam, "Looks", "Shoes", 120m, Rhythm.Yearly, LineKind.Reserve);
            Line(Sam, "Looks", "Shirts", 15m, Rhythm.EveryMonths(3), LineKind.Keep);
            Line(Sam, "Looks", "Running shoes", 96m, Rhythm.Yearly, LineKind.Reserve);

            Line(Noor, "Phone and apps", "Mobile subscription", 18m);
            Line(Noor, "Phone and apps", "App subscriptions", 4.99m);
            Line(Noor, "Care", "Health insurance", 158.40m, through: true);
            Line(Noor, "Care", "Own risk", 385m, Rhythm.Yearly, LineKind.Reserve);
            Line(Noor, "Care", "Physiotherapy insurance", 14m);
            Line(Noor, "Leisure", "Yoga", 45m);
            Line(Noor, "Leisure", "Museum card", 75m, Rhythm.Yearly);
            Line(Noor, "Leisure", "Course", 100m, kind: LineKind.Saving);

            _budget.AddIncome(new Income(Sam, 3250m, null), UserId);
            _budget.AddIncome(new Income(Noor, 2680m, null), UserId);
        }

        private void AddSavedFor()
        {
            var there = new[] { ("Bicycle", 520m), ("Winter coat", 210m), ("Shoes", 120m), ("Shirts", 82.50m), ("Running shoes", 40m) };
            _balances.Save(new PotSettings(null,
                there.ToDictionary(line => Id(line.Item1, Sam), line => new ReserveStart(today, line.Item2)),
                new Dictionary<long, int?>()), _balances.Revision);
            Ask(Id("Yoga", Noor), Id("Museum card", Noor), Id("Course", Noor), Id("App subscriptions", Noor));
            _balances.SetSavedIn(Sam, _transactions.Accounts().Single(account => account.Number == SamAccount).Id);
        }

        private void Ask(params long[] lines)
        {
            using var connection = database.Open();
            foreach (var line in lines)
            {
                using var command = connection.CreateCommand();
                command.CommandText = "INSERT INTO to_ask(line_id) VALUES ($line)";
                command.Parameters.AddWithValue("$line", line);
                command.ExecuteNonQuery();
            }
        }

        private void Line(string owner, string group, string name, decimal amount, Rhythm? rhythm = null,
            LineKind kind = LineKind.Bill, string? part = null, bool through = false) =>
            _lines.Add(Key(owner, name, part), _budget.AddLine(new NewLine(owner, group, name, part, kind,
                new AmountVersion(amount, rhythm ?? Rhythm.Monthly, null), through), UserId));

        private static string Key(string owner, string name, string? part = null) => $"{owner}/{name}/{part}";

        private long Id(string name, string owner = Joint, string? part = null) => _lines[Key(owner, name, part)];

        private void AddAccounts()
        {
            _transactions.AddAccount(JointAccount, "Joint account", AccountKind.Joint, Joint);
            _transactions.AddAccount(BillsAccount, "Savings for bills", AccountKind.Bills, Joint);
            _transactions.AddAccount(PotAccount, "Holiday pot", AccountKind.Pot, Joint);
            _transactions.AddAccount(FoodAccount, "Groceries account", AccountKind.Pot, Joint);
            _transactions.AddAccount(SamAccount, "Sam's account", AccountKind.Personal, Sam);
            _transactions.AddAccount(NoorAccount, "Noor's account", AccountKind.Personal, Noor);
        }

        private void AddPayments()
        {
            var lines = _budget.Lines();
            var shares = Deposits.For(today, lines, new Dictionary<long, ReserveState>(), _budget.Incomes());
            foreach (var (person, account) in new[] { (Sam, "NL00TEST0200000001"), (Noor, "NL00TEST0200000002") })
            {
                var share = Math.Round(shares.Should(person), 0);
                Known(new RuleTarget.Deposit(person), new AmountRange(share * 0.9m, share * 1.1m),
                    Monthly(JointAccount, 1, share, account, $"{person} Voorbeeld", Transfer, "Monthly deposit"));
            }

            Bill(1, "Voorbeeld Mortgages", 1200m, 2, Id("Mortgage", part: "Interest"), Id("Mortgage", part: "Repayment"));
            Bill(2, "Voorbeeld Power", 195m, 3, Id("Power and gas"));
            Bill(3, "Voorbeeld Water", 28m, 5, Id("Water"));
            Bill(4, "Voorbeeld Solar", 42m, 6, Id("Solar lease"));
            Bill(5, "Voorbeeld Insurers", 46.25m, 7, Id("Insurance package", part: "Contents"),
                Id("Insurance package", part: "Liability"), Id("Insurance package", part: "Legal aid"));
            Bill(6, "Voorbeeld Life", 34m, 8, Id("Life insurance"));
            Bill(7, "Voorbeeld Funeral Fund", 12.50m, 9, Id("Funeral insurance"));
            Bill(8, "Voorbeeld Car Cover", 62m, 10, Id("Car insurance"));
            Bill(9, "Voorbeeld Internet", 62.50m, 11, Id("Internet and TV"));
            Bill(10, "Voorbeeld Films", 13.99m, 12, Id("Streaming video"));
            Bill(11, "Voorbeeld Music", 11.99m, 13, Id("Streaming music"));
            Bill(12, "Voorbeeld Owners Association", 95m, 14, Id("Owners' association"));
            Bill(13, "Voorbeeld Health", 158.40m, 15, Id("Health insurance", Noor));

            Yearly(14, "Voorbeeld Home Cover", 214.80m, 2, Id("Home insurance"));
            Yearly(15, "Voorbeeld Town Taxes", 642m, 3, Id("Property tax"));
            Yearly(16, "Voorbeeld Sewage", 228m, 4, Id("Sewage charge"));
            Yearly(17, "Voorbeeld Waste", 312m, 5, Id("Waste charge"));
            Yearly(18, "Voorbeeld Water Board", 389m, 6, Id("Water board levy"));
            Yearly(19, "Voorbeeld Travel Cover", 96m, 7, Id("Travel insurance"));
            Yearly(20, "Voorbeeld Cloud", 99m, 8, Id("Cloud storage"));
            Yearly(21, "Voorbeeld Sweep", 85m, 9, Id("Chimney sweep"));
            foreach (var month in new[] { 1, 4, 7, 10 })
            {
                Known(new RuleTarget.Lines([Id("Road tax")]), null,
                    Pay(JointAccount, month, 20, -174m, Party(22), "Voorbeeld Road Tax", Debit, "Road tax"));
                Known(new RuleTarget.Lines([Id("Newspaper")]), null,
                    Pay(JointAccount, month, 21, -69m, Party(23), "Voorbeeld Daily", Debit, "Newspaper"));
            }

            Personal(SamAccount, 24, "Voorbeeld Mobile", 22m, 4, Id("Mobile subscription", Sam));
            Personal(SamAccount, 26, "Voorbeeld Care", 158.40m, 6, Id("Health insurance", Sam));
            Personal(SamAccount, 28, "Voorbeeld Gym", 29.95m, 8, Id("Gym", Sam));
            Personal(NoorAccount, 29, "Voorbeeld Telecom", 18m, 4, Id("Mobile subscription", Noor));
            Personal(NoorAccount, 31, "Voorbeeld Yoga", 45m, 6, Id("Yoga", Noor));

            for (var month = 0; month < 12; month++)
            {
                Pay(JointAccount, month, 27, -420m, BillsAccount, "Savings for bills", Transfer, "For the bills");
                Pay(BillsAccount, month, 27, 420m, JointAccount, "Joint account", Transfer, "For the bills");
            }

            AddSpendingAccounts();
            AddTogether();
            AddOpen();
            AddTrips();
            AddBorrowing();
            for (var index = 0; _rows.Count < PaymentCount; index++)
                Known(new RuleTarget.Lines([Id("Groceries")]), null,
                    Pay(JointAccount, index % 12, 2 + index / 12 * 3 % 26, -(31.15m + index * 1.37m % 58m), Party(40),
                        "Voorbeeld Supermarket", Card, "Groceries"));
        }

        private void AddSpendingAccounts()
        {
            for (var month = 0; month < 12; month++)
            {
                Pay(JointAccount, month, 2, -250m, PotAccount, "Holiday pot", Transfer, "For the holiday");
                Pay(JointAccount, month, 2, -120m, FoodAccount, "Groceries account", Transfer, "Market money");
            }

            string[] shops = ["Market Baker", "Market Cheese", "Market Fruit", "Market Fish"];
            for (var index = 0; index < 48; index++)
                Pay(FoodAccount, 8 + index % 4, 3 + index % 23, -(6.40m + index % 7 * 2.15m), "",
                    $"Voorbeeld {shops[index % shops.Length]}", Card, "Card payment");
        }

        private void AddTogether()
        {
            string[] shops =
            [
                "Tickets", "Restaurant", "Furniture store", "Toy shop", "Florist", "Bookshop",
                "Camping", "Bicycle shop", "Garden centre", "Theatre", "Hotel", "Bakery",
            ];
            for (var index = 0; index < shops.Length; index++)
            {
                var amount = 111.11m + index * 37.07m;
                Pay(JointAccount, index, 4, -amount, Party(100 + index), $"Voorbeeld {shops[index]}", Card, "Paid for a friend");
                Pay(JointAccount, index, 9, amount, Party(130 + index), $"Friend {(char)('A' + index)}", Transfer, "Paid back");
            }
        }

        private readonly Dictionary<string, string> _borrowed = [];

        private void AddBorrowing()
        {
            _borrowed["food"] = Pay(BillsAccount, 5, 22, -80m, Party(400), "Voorbeeld Bulk Foods", Card, "Advance for bulk food").Reference;
            _borrowed["back"] = Pay(BillsAccount, 6, 22, 45m, FoodAccount, "Groceries account", Transfer, "Bulk food back").Reference;
            _borrowed["desk top"] = Pay(JointAccount, 4, 18, -480m, Party(401), "Voorbeeld Office Supply", Card, "Desk top").Reference;
            _borrowed["desk legs"] = Pay(JointAccount, 4, 19, -130m, Party(401), "Voorbeeld Office Supply", Card, "Desk legs").Reference;
            _borrowed["desk"] = Pay(BillsAccount, 4, 22, -610m, JointAccount, "Joint account", Transfer, "Desk").Reference;
            _borrowed["shed"] = Pay(BillsAccount, 3, 22, -240m, Party(402), "Voorbeeld Timber Yard", Card, "Garden shed").Reference;
            _borrowed["shed back"] = Pay(BillsAccount, 5, 24, 240m, JointAccount, "Joint account", Transfer, "Shed back").Reference;
        }

        private void AddLoans()
        {
            var loans = new LoanStore(database);
            var payments = _transactions.Payments();
            var accounts = _transactions.Accounts();
            Payment Of(string key) => payments.Single(payment => payment.Transaction.Reference == _borrowed[key]);
            long Account(string number) => accounts.Single(account => account.Number == number).Id;

            _transactions.Place(Of("food").Id, new Placement.OnLines([(Id("Groceries"), -80m)]), new PlacedBy.Person(UserId));
            foreach (var key in new[] { "desk top", "desk legs", "shed" })
                _transactions.Place(Of(key).Id, new Placement.Outside("One-time purchase"), new PlacedBy.Person(UserId));
            var food = loans.Borrow(Of("food").Id, Account(BillsAccount), Account(FoodAccount), UserId);
            loans.PutBack(Of("back").Id, [(food, 45m)], UserId);
            loans.BorrowWithTransfer(Of("desk").Id, Account(BillsAccount), null, null,
                [Of("desk top").Id, Of("desk legs").Id], UserId);
            var shed = loans.Borrow(Of("shed").Id, Account(BillsAccount), Account(JointAccount), UserId);
            loans.PutBack(Of("shed back").Id, [(shed, 240m)], UserId);
        }

        private static readonly (int Day, decimal Amount, string Name)[] Weekend =
        [
            (3, -41.50m, "Voorbeeld Beach Cafe"), (3, -62.30m, "Voorbeeld Sea Market"), (4, -118.00m, "Voorbeeld Theme Park"),
            (4, -36.57m, "Voorbeeld Park Kiosk"), (5, -58.20m, "Voorbeeld Fuel Station"),
        ];

        private readonly List<string> _weekend = [];

        private void AddTrips()
        {
            foreach (var (day, amount, name) in Weekend)
                _weekend.Add(Pay(JointAccount, 9, day, amount, "", name, Card, "Card payment Oostende BEL").Reference);
            _weekend.Add(Pay(JointAccount, 9, 1, 150m, "NL00TEST0200000001", $"{Sam} Voorbeeld", Transfer, "For the weekend").Reference);
            _weekend.Add(Pay(JointAccount, 9, 1, 150m, "NL00TEST0200000002", $"{Noor} Voorbeeld", Transfer, "Weekend away").Reference);

            foreach (var (day, amount, name) in new[]
            {
                (12, -96.00m, "Voorbeeld Mountain Hotel"), (13, -34.80m, "Voorbeeld Valley Bakery"),
                (13, -22.50m, "Voorbeeld Cable Car"), (14, -51.15m, "Voorbeeld Border Fuel"),
            })
                Pay(JointAccount, 11, day, amount, "", name, Card, "Card payment Eifel DEU");
            Pay(JointAccount, 11, 11, 125m, "NL00TEST0200000002", $"{Noor} Voorbeeld", Transfer, "For our trip");
        }

        private void AddWeekendAway()
        {
            var references = _weekend.ToHashSet();
            var members = _transactions.Payments().Where(payment => references.Contains(payment.Transaction.Reference))
                .Select(payment => payment.Id).ToList();
            _transactions.SaveEvent(null, "Weekend by the sea", Id("Holiday"), false, members, UserId);
        }

        private void AddOpen()
        {
            string[] parties =
            [
                "Hardware store", "Pharmacy", "Petrol station", "Clothing store", "Shoe shop", "Optician", "Hairdresser",
                "Electronics", "Cinema", "Swimming pool", "Parking", "Butcher", "Greengrocer", "Liquor store",
                "Stationery", "Pet shop", "Dry cleaner", "Car wash", "Market stall", "Zoo",
            ];
            for (var index = 0; index < parties.Length; index++)
            {
                var account = index % 5 == 3 ? SamAccount : index % 5 == 4 ? NoorAccount : JointAccount;
                for (var time = 0; time <= index % 3; time++)
                    Pay(account, (index + time * 4) % 12, 18, -(9.35m + index * 6.83m), Party(200 + index),
                        $"Voorbeeld {parties[index]}", Card, "Card payment");
            }

            foreach (var (name, index) in Proposable.Select((name, index) => (name, index)))
                Pay(JointAccount, 11, 17, -(7.45m + index * 4.20m), Party(300 + index), name, Debit, "Membership");
        }

        private static readonly string[] Proposable =
        [
            "Voorbeeld Repair Club", "Voorbeeld Home Alarm", "Voorbeeld Window Cleaner",
            "Voorbeeld Meal Box", "Voorbeeld Coffee Club", "Voorbeeld Tool Library",
        ];

        private void Bill(int party, string name, decimal amount, int day, params long[] lines) =>
            Known(new RuleTarget.Lines(lines), null, Monthly(JointAccount, day, -amount, Party(party), name, Debit, name));

        private void Personal(string account, int party, string name, decimal amount, int day, long line) =>
            Known(new RuleTarget.Lines([line]), null, Monthly(account, day, -amount, Party(party), name, Debit, name));

        private void Yearly(int party, string name, decimal amount, int month, long line) =>
            Known(new RuleTarget.Lines([line]), null,
                Pay(JointAccount, month, 22, -amount, Party(party), name, Debit, name));

        private BankTransaction Monthly(string account, int day, decimal amount, string counter, string name, string method,
            string text)
        {
            var last = Pay(account, 0, day, amount, counter, name, method, text);
            for (var month = 1; month < 12; month++)
                last = Pay(account, month, day, amount, counter, name, method, text);

            return last;
        }

        private BankTransaction Pay(string account, int month, int day, decimal amount, string counter, string name,
            string method, string text)
        {
            var debit = method == Debit;
            var row = new BankTransaction(account, $"D{_rows.Count + 1:000000}", _first.AddMonths(month).AddDays(day - 1), amount,
                counter, name, method, text, debit ? $"MND-{counter[^4..]}" : null, debit ? $"NL00ZZZ{counter[^12..]}" : null);
            _rows.Add(row);
            return row;
        }

        private static string Party(int number) => $"NL00TEST{900000000 + number:0000000000}";

        private void Known(RuleTarget target, AmountRange? range, BankTransaction example) =>
            _known.Add((example, target, range));

        private void Import()
        {
            foreach (var (example, target, range) in _known.DistinctBy(known => known.Example.CounterAccount))
                _rules.Add(Rules.Suggest(example, target) with { Amounts = range }, UserId);

            _transactions.Import(_rows, "demo.csv", UserId);
            var accounts = _transactions.Accounts();
            var rules = _rules.All();
            var lines = _budget.Lines();
            foreach (var stored in _transactions.Unplaced())
            {
                if (Rules.Place(stored.Transaction, accounts, rules, lines) is var (placement, rule))
                    _transactions.Place(stored.Id, placement,
                        rule is { } id ? new PlacedBy.Rule(id) : new PlacedBy.OwnAccount());
            }
        }

        private void AddMoneyInThePots()
        {
            var accounts = _transactions.Accounts().ToDictionary(account => account.Number, account => account.Id);
            foreach (var (number, amount) in new[] { (JointAccount, 5940.10m), (BillsAccount, 5180.45m), (PotAccount, 3600m) })
                _balances.Add(new Balance(accounts[number], today, amount, UserId));

            var bills = _transactions.Accounts().Single(account => account.Number == BillsAccount);
            var history = AccountHistory.Of(bills, _transactions.Accounts(), _transactions.Payments(),
                _transactions.Files()[bills.Id]);
            var halfway = _first.AddMonths(6);
            var counted = BalanceCount.On([new Balance(bills.Id, today, 5180.45m, UserId)], history, halfway)!.Amount;
            _balances.Add(new Balance(bills.Id, halfway, counted - 12.40m, UserId));
            AddNewYearBalances([(accounts[JointAccount], 5940.10m), (bills.Id, 5180.45m)]);

            var start = new DateOnly(today.Year, today.Month, 1).AddMonths(-6);
            var reserves = new (string Name, string Owner, decimal Amount)[]
            {
                ("Maintenance", Joint, 500m), ("Vet", Joint, 150m), ("Appliances", Joint, 320m), ("Car repairs", Joint, 280m),
                ("Own risk", Sam, 190m), ("Own risk", Noor, 385m),
            };
            _balances.Save(new PotSettings(400m,
                reserves.ToDictionary(reserve => Id(reserve.Name, reserve.Owner),
                    reserve => new ReserveStart(start, reserve.Amount)),
                new Dictionary<long, int?>()), _balances.Revision);
        }

        private void AddNewYearBalances(IReadOnlyList<(long Account, decimal Now)> balances)
        {
            var newYear = new DateOnly(today.Year - 1, 12, 31);
            var accounts = _transactions.Accounts();
            foreach (var (id, now) in balances)
            {
                var account = accounts.Single(account => account.Id == id);
                var history = AccountHistory.Of(account, accounts, _transactions.Payments(), _transactions.Files()[id]);
                var then = BalanceCount.On([new Balance(id, today, now, UserId)], history, newYear)!.Amount;
                _balances.Add(new Balance(id, newYear, then, UserId));
            }
        }

        private void AddCalculations()
        {
            var from = new DateOnly(today.Year, today.Month, 1).AddMonths(-3);
            var car = Filled(Templates.Car(),
                ("Insurance", 62m, null, null), ("Road tax", 58m, null, null), ("Maintenance and inspection", 420m, null, null),
                ("Fuel", 1.95m, null, 18m), ("Tyres", 380m, null, 40000m));
            _budget.UseCalculation(Id("Car costs"),
                car with { Shared = new Dictionary<string, decimal> { ["Kilometres a year"] = 9000m } },
                Rhythm.Monthly, from, UserId);
        }

        private void AddMeters()
        {
            var from = new DateOnly(today.Year, today.Month, 1).AddMonths(-3);
            var energy = Templates.PowerAndGas();
            _budget.UseCalculation(Id("Power and gas"),
                new Calculation(energy.Rows.Select(row => (row.Block, row.Name) switch
                {
                    ("Gas", "Used") => row with { Price = 1.20m, Quantity = 1100m },
                    ("Power", "Used from the grid") => row with { Price = 0.425m, Quantity = 2400m },
                    _ => row,
                }).ToList(), new Dictionary<string, decimal>()),
                Rhythm.Monthly, from, UserId);

            var meters = new MeterStore(database);
            var gas = meters.Add("Gas", "m³");
            var power = meters.Add("Power from the grid", "kWh");
            decimal[] burnt = [0, 180, 160, 130, 90, 50, 30, 20, 25, 45, 90, 190, 240];
            var readings = new List<Reading>();
            for (var month = 0; month < burnt.Length; month++)
            {
                readings.Add(new Reading(gas, _first.AddMonths(month), 4100m + burnt.Take(month + 1).Sum()));
                readings.Add(new Reading(power, _first.AddMonths(month), 12000m + month * 195m));
            }

            meters.AddReadings(readings, UserId);
            meters.Connect(Id("Power and gas"), "Gas", "Used", gas, null);
            meters.Connect(Id("Power and gas"), "Power", "Used from the grid", power, null);
        }

        private static Calculation Filled(CalcTemplate template,
            params (string Name, decimal Price, decimal? Quantity, decimal? PerUnit)[] values) => new(
            template.Rows.Select(row =>
            {
                var value = values.Single(value => value.Name == row.Name);
                return row with { Price = value.Price, Quantity = value.Quantity, PerUnit = value.PerUnit };
            }).ToList(),
            new Dictionary<string, decimal>());

        private void AddChanges()
        {
            var month = new DateOnly(today.Year, today.Month, 1);
            foreach (var (name, amount, ago) in new[]
            {
                ("Internet and TV", 65m, 2), ("Streaming video", 15.99m, 4), ("Water", 31m, 1), ("Solar lease", 44m, 5),
            })
                _budget.ChangeAmount(Id(name), new AmountVersion(amount, Rhythm.Monthly, month.AddMonths(-ago)),
                    "New amount on the bill", UserId);
        }

        private void AddScenario()
        {
            var scenarios = new ScenarioStore(database, time);
            var month = new DateOnly(today.Year, today.Month, 1).AddMonths(1);
            var id = scenarios.Add("Noor stops working", month, UserId);
            var scenario = scenarios.All().Single(scenario => scenario.Id == id);
            scenarios.Save(scenario with
            {
                Savings = new Savings(18500m, 3000m),
                Incomes =
                [
                    new IncomePeriod(Sam, "Salary", 3250m, month, null),
                    new IncomePeriod(Noor, "Salary", 2680m, month, month.AddMonths(2)),
                    new IncomePeriod(Noor, "Benefit", 1850m, month.AddMonths(3), month.AddMonths(14)),
                ],
                OneOffs =
                [
                    new OneOff("Severance pay", 4200m, month.AddMonths(3)),
                    new OneOff("New washing machine", -650m, month.AddMonths(5)),
                ],
                Cuts =
                [
                    new Cut(Id("Holiday"), CutKind.Stops, null, month.AddMonths(3)),
                    new Cut(Id("Groceries"), CutKind.Cheaper, 525m, month.AddMonths(3)),
                    new Cut(Id("Streaming video"), CutKind.Stops, null, month),
                    new Cut(Id("Gym", Sam), CutKind.Stops, null, month.AddMonths(2)),
                ],
            }, UserId);
        }

        private void AddProposals()
        {
            var proposals = new ProposalStore(database);
            var open = _transactions.Unplaced()
                .Where(stored => Proposable.Contains(stored.Transaction.CounterName))
                .Select(stored => new OpenPayment(stored.Id, stored.AccountId, stored.Transaction));
            var line = Id("Household goods");
            foreach (var question in Questions.Group(open))
                proposals.Save(Questions.Key(question),
                    new Proposal(ProposalKind.Lines, [line], 92, "It looks like something for the house."),
                    ModelName, time.GetUtcNow(), _budget.LastLineAddedOrStopped(), PaymentPrompt.Language);
        }
    }
}
