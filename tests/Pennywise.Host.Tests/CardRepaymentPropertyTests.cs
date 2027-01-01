using Microsoft.Extensions.DependencyInjection;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Tests;

public sealed class CardRepaymentPropertyTests
{
    private const string User = "aad:test:sam";
    private const string Joint = "NL00TEST0000000011";
    private const string Personal = "NL00TEST0000000022";
    private const string CardNumber = "000000000000";
    private const int Steps = 60;

    private static readonly string[] Names = ["Move", "Shop", "Top up", "Incasso ING creditcard"];
    private static readonly decimal[] Amounts = [20m, 50m];

    public static TheoryData<int> Seeds => new(Enumerable.Range(1, 40));

    [Theory]
    [MemberData(nameof(Seeds))]
    public void After_each_step_no_amount_counts_twice_and_no_answer_has_changed(int seed)
    {
        var random = new Random(seed);
        using var world = new World();
        var facts = new Dictionary<string, Said>();
        var undoable = new List<(Func<bool> Undo, Dictionary<string, Said?> Facts)>();
        var rows = new List<BankTransaction>();

        for (var step = 0; step < Steps; step++)
        {
            var payments = world.Store.Payments();
            switch (payments.Count == 0 ? 0 : random.Next(8))
            {
                case 0:
                    var file = Enumerable.Range(0, random.Next(1, 4)).Select(_ => Row(random, rows.Count)).ToList();
                    rows.AddRange(file);
                    world.Importer.Import(file, $"{step}.csv", User);
                    break;
                case 1:
                    var open = payments.Where(payment => payment.Parts.Count == 0).ToList();
                    if (open.Count == 0)
                        break;

                    var asked = open[random.Next(open.Count)];
                    var answer = world.Choice(random, asked);
                    var answered = world.Store.Answer([(asked.Id, answer)], null, User)!;
                    var saved = world.Store.Payments().Where(payment => payment.Id == asked.Id).ToList();
                    undoable.Add((() => world.Store.Undo(saved, null, answered.Paired) is not null,
                        Remember(facts, payments, asked, answered.Paired, world.Said(answer))));
                    break;
                case 2:
                    var seen = payments[random.Next(payments.Count)];
                    var placement = world.Choice(random, seen);
                    var correction = world.Store.CorrectAndKeep(seen, placement, null, User)!;
                    var now = world.Store.Payments().Single(payment => payment.Id == seen.Id);
                    undoable.Add((() => world.Store.PutBack(now, seen, correction) == PutBackResult.Done,
                        Remember(facts, payments, seen, correction.Paired, world.Said(placement))));
                    break;
                case 3:
                    world.MakeRule(random);
                    break;
                case 4:
                    world.RemoveRule(random);
                    break;
                case 5:
                    world.ChangePurpose(random);
                    break;
                case 6:
                    var outgoing = payments.Where(payment => payment.Transaction.Amount < 0).ToList();
                    if (outgoing.Count == 0)
                        break;

                    var divided = outgoing[random.Next(outgoing.Count)];
                    world.Divide(divided);
                    facts[divided.Transaction.Reference] = world.Said(new Placement.OnLines([]));
                    break;
                default:
                    if (undoable.Count == 0)
                        break;

                    var index = random.Next(2) == 0 ? undoable.Count - 1 : random.Next(undoable.Count);
                    var (undo, before) = undoable[index];
                    undoable.RemoveAt(index);
                    var kept = world.State();
                    if (!undo())
                    {
                        Assert.Equal(kept, world.State());
                        break;
                    }

                    foreach (var (reference, said) in before)
                    {
                        if (said is null)
                            facts.Remove(reference);
                        else
                            facts[reference] = said;
                    }

                    break;
            }

            AssertHolds(world, facts, random);
        }

        using var other = new World();
        other.TakeOver(world);
        foreach (var row in rows.OrderBy(_ => random.Next()))
            other.Importer.Import([row], "other.csv", User);
        var stored = other.Store.Payments().ToDictionary(payment => payment.Transaction.Reference);
        foreach (var left in world.LeftBehind())
        {
            var same = stored[left.Transaction.Reference];
            other.Store.Place(same.Id, other.As(Said.Of(left.Parts[0]), same), new PlacedBy.Rule(0));
        }
        foreach (var (reference, said) in facts.OrderBy(_ => random.Next()))
            other.Store.Place(stored[reference].Id, other.As(said, stored[reference]), new PlacedBy.Person(User));
        other.Store.PairCardRepayments();

        Assert.Equal(world.Pairs(world.Store.Payments()), other.Pairs(other.Store.Payments()));
    }

    private static void AssertHolds(World world, Dictionary<string, Said> facts, Random random)
    {
        world.AssertNothingPlacedByWhatIsGone();
        var payments = world.Store.Payments();
        var pairs = CardRepayments.Pairs(payments, world.Store.Accounts(), world.Ruled);
        var paired = pairs.SelectMany(pair => new[] { pair.RepaymentId, pair.PaymentId }).ToList();
        Assert.Equal(paired.Count, paired.Distinct().Count());
        Assert.Empty(CardRepayments.Find(payments, world.Store.Accounts(), world.Ruled));

        Assert.All(payments.Where(payment => paired.Contains(payment.Id)),
            payment => Assert.Null(Assert.Single(payment.Parts).LineId));
        Assert.All(
            payments.Where(payment => payment.Parts is [{ UserId: null, RuleId: null, OtherAccountId: not null }]
                && payment.Transaction.CounterName != "Incasso ING creditcard"),
            payment => Assert.Contains(payment.Id, paired));

        var said = payments
            .Where(payment => payment.Parts.Any(part => part.Answered))
            .ToDictionary(payment => payment.Transaction.Reference, payment => Said.Of(payment.Parts[0]));
        Assert.Equal(facts.OrderBy(fact => fact.Key), said.OrderBy(fact => fact.Key));

        Assert.Equal(world.Pairs(payments), world.Pairs(payments.OrderBy(_ => random.Next()).ToList()));
    }

    private static Dictionary<string, Said?> Remember(Dictionary<string, Said> facts, IReadOnlyList<Payment> payments,
        Payment answered, IReadOnlyList<ChangedParts> paired, Said said)
    {
        var before = new Dictionary<string, Said?>();
        foreach (var one in paired.Where(one => one.Before.Any(part => part.Answered)))
        {
            var reference = payments.Single(payment => payment.Id == one.Id).Transaction.Reference;
            before[reference] = facts.GetValueOrDefault(reference);
            facts.Remove(reference);
        }

        before[answered.Transaction.Reference] = facts.GetValueOrDefault(answered.Transaction.Reference);
        facts[answered.Transaction.Reference] = said;
        return before;
    }

    private static BankTransaction Row(Random random, int number)
    {
        var date = new DateOnly(2026, 12, random.Next(1, 9));
        var amount = Amounts[random.Next(Amounts.Length)];
        return random.Next(5) < 2
            ? new BankTransaction(CardNumber, $"CARD:Repayment:x:{number}-{random.Next()}", date, amount, "", "AFLOSSING",
                "", "", null, null)
            : new BankTransaction(random.Next(3) == 0 ? Personal : Joint, $"K{number}-{random.Next()}", date, -amount, "",
                Names[random.Next(Names.Length)], "", "", null, null);
    }

    private sealed record Said(string? Line, string? Account, string? Reason)
    {
        public static Said Of(PlacedPart part) =>
            new(part.LineId?.ToString(), part.OtherAccountId?.ToString(), part.Reason);
    }

    private sealed class World : IDisposable
    {
        private readonly TemporaryHost _host = new();
        private readonly long _line;
        private readonly long _second;
        private readonly HashSet<(string, long)> _leftByRemoval = [];

        public World()
        {
            Store = _host.Services.GetRequiredService<TransactionStore>();
            Importer = _host.Services.GetRequiredService<Importer>();
            Store.AddAccount(Joint, "Joint", AccountKind.Joint, "joint");
            Store.AddAccount(Personal, "Personal", AccountKind.Personal, "joint");
            var card = Store.AddAccount(CardNumber, "Card", AccountKind.CreditCard, "joint");
            _line = _host.Services.GetRequiredService<BudgetStore>().AddLine(new NewLine(
                "joint", "Household", "Costs", null, LineKind.Bill, new AmountVersion(100m, Rhythm.Monthly, null)), User);
            _second = _host.Services.GetRequiredService<BudgetStore>().AddLine(new NewLine(
                "joint", "Household", "Other costs", null, LineKind.Bill, new AmountVersion(50m, Rhythm.Monthly, null)), User);
            var rules = _host.Services.GetRequiredService<RuleStore>();
            rules.Add(new Rule(0, null, null, null, "Shop", false, new RuleTarget.Lines([_line])), User);
            rules.Add(new Rule(0, null, null, null, "Top up", false, new RuleTarget.Transfer(card)), User);
        }

        public TransactionStore Store { get; }

        public Importer Importer { get; }

        public void Dispose() => _host.Dispose();

        private RuleStore RuleStore => _host.Services.GetRequiredService<RuleStore>();

        public Placement? Ruled(BankTransaction row) => new WithoutAnswer(Store.Accounts(), RuleStore.All(),
            _host.Services.GetRequiredService<BudgetStore>().Lines(), [], HouseholdMonths.Calendar, Store.Purposes(), null)
            .Place(row)?.Placement;

        public void MakeRule(Random random)
        {
            var name = Names[random.Next(Names.Length)];
            if (RuleStore.All().All(rule => rule.TextContains != name))
                RuleStore.Add(new Rule(0, null, null, null, name, false, new RuleTarget.Lines([_line])), User);

            Importer.PlaceUnplaced();
        }

        public void Divide(Payment payment) => Store.SayWhatIsInIt(payment.Id,
            [new BillPart(_line, -payment.Transaction.Amount - 5m), new BillPart(_second, 5m)], null, User);

        public void AssertNothingPlacedByWhatIsGone()
        {
            var rules = RuleStore.All().Select(rule => rule.Id).ToHashSet();
            var purposes = Store.Purposes().ToDictionary(purpose => purpose.AccountId, purpose => purpose.LineIds);
            foreach (var payment in Store.Payments())
            {
                foreach (var part in payment.Parts)
                {
                    if (part.RuleId is { } rule && !rules.Contains(rule))
                        Assert.Contains((payment.Transaction.Reference, rule), _leftByRemoval);
                    if (part.ByPurpose)
                        Assert.Contains(part.LineId!.Value, purposes.GetValueOrDefault(payment.AccountId) ?? []);
                }
            }
        }

        public void RemoveRule(Random random)
        {
            var rules = RuleStore.All();
            if (rules.Count > 0)
            {
                var removed = rules[random.Next(rules.Count)].Id;
                var back = random.Next(2) == 0;
                if (!back)
                {
                    _leftByRemoval.UnionWith(Store.Payments()
                        .Where(payment => payment.Parts.Any(part => part.RuleId == removed))
                        .Select(payment => (payment.Transaction.Reference, removed)));
                }

                Store.RemoveRule(removed, back);
            }

            Importer.PlaceUnplaced();
        }

        public void ChangePurpose(Random random)
        {
            var account = Store.Accounts().Single(one => one.Number == Personal).Id;
            Store.SetPurpose(account,
                random.Next(3) == 0 ? null : new AccountPurpose(account, [_line], ShopsAnswer.All), User);
            Importer.PlaceUnplaced();
        }

        public void TakeOver(World world)
        {
            foreach (var rule in RuleStore.All())
                Store.RemoveRule(rule.Id, false);
            foreach (var rule in world.RuleStore.All())
                RuleStore.Add(rule, User);
            foreach (var purpose in world.Store.Purposes())
                Store.SetPurpose(purpose.AccountId, purpose, User);
        }

        public IReadOnlyList<Payment> LeftBehind() => Store.Payments()
            .Where(payment => payment.Parts is [{ Answered: false } part]
                && (part.RuleId is not null || part.ByPurpose)
                && (Ruled(payment.Transaction) is not { } now || Said(now) != CardRepaymentPropertyTests.Said.Of(part)))
            .ToList();

        public Placement Choice(Random random, Payment payment)
        {
            var others = Store.Accounts()
                .Where(account => account.Id != payment.AccountId)
                .Where(account => IngCardCsv.IsRepayment(payment.Transaction) || account.Kind == AccountKind.CreditCard)
                .ToList();
            return random.Next(4) switch
            {
                0 => new Placement.OnLines([(_line, payment.Transaction.Amount)]),
                1 => new Placement.Outside("One-time purchase"),
                _ => new Placement.Transfer(others[random.Next(others.Count)].Id),
            };
        }

        public Said Said(Placement placement) => placement switch
        {
            Placement.OnLines => new Said($"{_line}", null, null),
            Placement.Transfer transfer => new Said(null, $"{transfer.OtherAccountId}", null),
            Placement.Outside outside => new Said(null, null, outside.Reason),
            _ => throw new ArgumentOutOfRangeException(nameof(placement)),
        };

        public Placement As(Said said, Payment payment) =>
            said.Line is not null ? new Placement.OnLines([(_line, payment.Transaction.Amount)])
            : said.Account is { } account ? new Placement.Transfer(long.Parse(account))
            : new Placement.Outside(said.Reason!);

        public IReadOnlyList<string> Pairs(IReadOnlyList<Payment> payments)
        {
            var byId = payments.ToDictionary(payment => payment.Id, payment => payment.Transaction.Reference);
            return CardRepayments.Pairs(payments, Store.Accounts(), Ruled)
                .Select(pair => $"{byId[pair.RepaymentId]} = {byId[pair.PaymentId]}")
                .Order(StringComparer.Ordinal)
                .ToList();
        }

        public IReadOnlyList<string> State() => Store.Payments()
            .Select(payment => $"{payment.Id}: {string.Join(", ", payment.Parts)}")
            .ToList();
    }
}
