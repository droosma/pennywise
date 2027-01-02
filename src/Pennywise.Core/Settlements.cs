using System.Text.RegularExpressions;

namespace Pennywise.Core;

public enum PaidWith { PaidBack, FromPot, FromBills, PassedOn }

public sealed record Together(
    StoredTransaction Payment, IReadOnlyList<StoredTransaction> Others, PaidWith With, long? AccountId,
    decimal Difference, string? Person = null);

public sealed record Advance(long Id, long PaymentId, string For, decimal Amount, decimal Back, DateOnly Date)
{
    public decimal Difference => Settlements.Closes(Amount, Back) ? Amount - Back : 0;
}

public sealed record Moved(
    StoredTransaction Payment, IReadOnlyList<(StoredTransaction Payment, long AccountId)> Transfers, bool Earlier = false);

public sealed record Linked(long PaymentId, long TransferId, long AccountId);

public sealed record SettledGroup(PaidWith With, IReadOnlyList<long> Members);

public sealed record TogetherList(
    IReadOnlyList<Together> ToSettle, IReadOnlyList<Together> Bills, IReadOnlyList<Moved> Moved);

public static partial class Settlements
{
    private const decimal Smallest = 10m;
    private const int MostDays = 30;
    private const int Standing = 3;

    public static IReadOnlyList<Together> Suggest(
        IReadOnlyList<StoredTransaction> open, IReadOnlyList<Account> own, long? billsAccount,
        IReadOnlySet<string>? declined = null)
    {
        var household = Household(own);
        var numbers = own.ToDictionary(account => Account.Normalize(account.Number), account => account.Id);
        var candidates = LookedAt(open);
        var ownAccounts = candidates.ToDictionary(row => row.Id, OwnAccount);
        var toHousehold = candidates
            .Where(row => HouseholdName(row.Transaction.CounterName, household) is not null)
            .Select(row => row.Id)
            .ToHashSet();
        var taken = new HashSet<long>();
        var found = new List<Together>();

        foreach (var count in new[] { 1, 2 })
        {
            var free = candidates.Where(payment => !taken.Contains(payment.Id)).ToList();
            var groups = free
                .GroupBy(payment => payment.AccountId)
                .SelectMany(account => Groups(account.ToList(), count))
                .GroupBy(group => (Days: group.Others.Sum(other => Days(group.Payment, other)),
                    Difference: Math.Abs(Difference(group.Payment, group.Others))))
                .OrderBy(tier => tier.Key.Days)
                .ThenBy(tier => tier.Key.Difference);

            foreach (var tier in groups)
            {
                var equal = tier
                    .Where(group => !taken.Contains(group.Payment.Id) && !group.Others.Any(other => taken.Contains(other.Id)))
                    .Select(group => (group.Payment, group.Others, Source: Source(group.Payment, group.Others)))
                    .Where(group => group.Source is { } source
                        && !Refused(declined, source.With, group.Payment, group.Others))
                    .ToList();
                var contested = equal
                    .SelectMany(group => Members(group.Payment, group.Others))
                    .GroupBy(id => id)
                    .Where(uses => uses.Count() > 1)
                    .Select(uses => uses.Key)
                    .ToHashSet();

                foreach (var (payment, others, source) in equal)
                {
                    if (Members(payment, others).Any(contested.Contains))
                    {
                        taken.UnionWith(Members(payment, others));
                        continue;
                    }

                    var (with, accountId) = source!.Value;
                    found.Add(new Together(payment, others, with, accountId, Difference(payment, others),
                        with is PaidWith.PaidBack or PaidWith.PassedOn ? Person(payment, others, household) : null));
                    taken.UnionWith(Members(payment, others));
                }
            }
        }

        return found
            .OrderBy(together => together.Payment.Transaction.Date)
            .ThenBy(together => together.Payment.Id)
            .ToList();

        (PaidWith With, long? AccountId)? Source(StoredTransaction payment, IReadOnlyList<StoredTransaction> others)
        {
            var all = others.Prepend(payment).ToList();
            var outgoing = all.Where(row => row.Transaction.Amount < 0).ToList();
            var sources = all
                .Where(row => row.Transaction.Amount > 0)
                .Select(incoming => SourceOf(incoming, outgoing))
                .Distinct()
                .ToList();
            return sources.Count == 1 ? sources[0] : null;
        }

        (PaidWith With, long? AccountId) SourceOf(StoredTransaction incoming, IReadOnlyList<StoredTransaction> outgoing)
        {
            if (ownAccounts[incoming.Id] is { } from)
                return (from == billsAccount ? PaidWith.FromBills : PaidWith.FromPot, from);

            var later = outgoing.Where(row => row.Transaction.Date >= incoming.Transaction.Date).ToList();
            var onTo = later.Select(row => ownAccounts[row.Id]).Distinct().ToList();
            if (later.Count == outgoing.Count && later.All(row =>
                    ownAccounts[row.Id] is not null || toHousehold.Contains(row.Id)))
                return (PaidWith.PassedOn, onTo.Count == 1 ? onTo[0] : null);

            return (PaidWith.PaidBack, null);
        }

        long? OwnAccount(StoredTransaction row) =>
            numbers.TryGetValue(Account.Normalize(row.Transaction.CounterAccount), out var id) && id != row.AccountId
                ? id
                : null;
    }

    public static IReadOnlyList<Together> Repayments(
        IReadOnlyList<Advance> advances, IReadOnlyList<StoredTransaction> paid, IReadOnlyList<StoredTransaction> open,
        IReadOnlyList<Account> own, IReadOnlySet<string>? declined = null)
    {
        var numbers = own.Select(account => Account.Normalize(account.Number)).ToHashSet();
        var names = Household(own)
            .Concat(advances.Select(advance => advance.For))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var back = advances.ToDictionary(advance => advance.Id, advance => advance.Back);
        var found = new List<Together>();

        foreach (var incoming in open
            .Where(payment => payment.Transaction.Amount > 0
                && !numbers.Contains(Account.Normalize(payment.Transaction.CounterAccount)))
            .OrderBy(payment => payment.Transaction.Date)
            .ThenBy(payment => payment.Id))
        {
            var amount = incoming.Transaction.Amount;
            var person = PaidBy(incoming.Transaction, names);
            var advance = advances
                .Where(advance => advance.For.Equals(person, StringComparison.OrdinalIgnoreCase)
                    && advance.Date <= incoming.Transaction.Date
                    && !Refused(declined, PaidWith.PaidBack,
                        paid.Single(payment => payment.Id == advance.PaymentId), [incoming])
                    && !Closes(advance.Amount, back[advance.Id])
                    && (amount <= advance.Amount - back[advance.Id] || Near(amount, advance.Amount - back[advance.Id])))
                .OrderByDescending(advance => Near(amount, advance.Amount - back[advance.Id]))
                .ThenBy(advance => advance.Date)
                .ThenBy(advance => advance.Id)
                .FirstOrDefault();
            if (advance is null)
                continue;

            var stillOpen = advance.Amount - back[advance.Id];
            back[advance.Id] += amount;
            found.Add(new Together(
                paid.Single(payment => payment.Id == advance.PaymentId), [incoming], PaidWith.PaidBack, null,
                Closes(advance.Amount, back[advance.Id]) ? stillOpen - amount : 0, advance.For));
        }

        return found;
    }

    public static TogetherList Propose(
        IReadOnlyList<Payment> payments, IReadOnlySet<long> settled, IReadOnlyList<Advance> advances,
        IReadOnlyList<Account> own, long? billsAccount, IReadOnlySet<string> declined,
        IReadOnlyList<Linked>? linked = null)
    {
        var unplaced = payments
            .Where(payment => payment.Parts.Count == 0 && !CardRepayments.Concerns(payment, own))
            .Select(Stored)
            .ToList();
        var waiting = unplaced.Select(payment => payment.Id).ToHashSet();
        var byId = payments.ToDictionary(payment => payment.Id);
        var links = (linked ?? []).GroupBy(link => link.TransferId).ToList();
        var partly = links
            .Where(link => !Closes(
                Math.Abs(byId[link.Key].Transaction.Amount),
                link.Sum(one => Math.Abs(byId[one.PaymentId].Transaction.Amount))))
            .ToList();
        var again = partly.SelectMany(link => link.Select(one => one.PaymentId).Append(link.Key)).ToHashSet();
        var used = links.Select(link => link.Key).Except(partly.Select(link => link.Key)).ToHashSet();
        var recognised = payments
            .Where(payment => payment.Parts.Count > 0 && (again.Contains(payment.Id)
                || (payment.Parts is [{ OtherAccountId: not null, UserId: null, RuleId: null, SettlementId: null, Event: null }]
                    && !settled.Contains(payment.Id) && !used.Contains(payment.Id)
                    && !CardRepayments.Concerns(payment, own))))
            .Select(Stored);
        var repaid = Repayments(advances, payments.Select(Stored).ToList(), unplaced, own, declined);
        var back = repaid.SelectMany(together => together.Others).Select(other => other.Id).ToHashSet();
        var free = unplaced.Concat(recognised).Where(payment => !back.Contains(payment.Id)).ToList();
        var suggested = Suggest(free, own, billsAccount, declined);
        var moved = suggested.Where(IsMoved).ToList();

        return new TogetherList(
            repaid.Concat(suggested.Where(together => !IsMoved(together) && Places(together))).ToList(),
            suggested
                .Where(together => together.With == PaidWith.FromBills && !Places(together)
                    && Members(together.Payment, together.Others).Any(waiting.Contains))
                .ToList(),
            moved.SelectMany(Asked).Where(one => waiting.Contains(one.Payment.Id)).ToList());

        bool IsMoved(Together together) =>
            together.With != PaidWith.FromBills
            && together.Others.Prepend(together.Payment).Any(member => OwnCounter(member, own) is not null);

        IEnumerable<Moved> Asked(Together together) => Split(together.Others.Prepend(together.Payment), own);

        bool Places(Together together)
        {
            var members = together.Others.Prepend(together.Payment);
            if (together.With == PaidWith.FromBills)
            {
                var number = Account.Normalize(own.Single(account => account.Id == together.AccountId).Number);
                members = members.Where(member => Account.Normalize(member.Transaction.CounterAccount) == number);
            }

            return members.Any(member => waiting.Contains(member.Id));
        }

        static StoredTransaction Stored(Payment payment) => new(payment.Id, payment.AccountId, payment.Transaction);
    }

    public static IReadOnlyList<Moved> Earlier(
        IReadOnlyList<SettledGroup> groups, IReadOnlyList<Payment> payments, IReadOnlyList<Account> own,
        IReadOnlyList<Linked> linked)
    {
        var byId = payments.ToDictionary(payment => payment.Id);
        var answered = linked.Select(link => link.PaymentId).ToHashSet();
        return groups
            .Where(group => group.With is not PaidWith.FromBills)
            .SelectMany(group => Split(
                group.Members.Select(id => byId[id])
                    .Select(payment => new StoredTransaction(payment.Id, payment.AccountId, payment.Transaction)),
                own))
            .Where(one => !answered.Contains(one.Payment.Id))
            .DistinctBy(one => one.Payment.Id)
            .Select(one => one with { Earlier = true })
            .OrderBy(one => one.Payment.Transaction.Date)
            .ThenBy(one => one.Payment.Id)
            .ToList();
    }

    private static IEnumerable<Moved> Split(IEnumerable<StoredTransaction> members, IReadOnlyList<Account> own)
    {
        var all = members.OrderBy(member => member.Transaction.Date).ThenBy(member => member.Id).ToList();
        var transfers = all
            .Where(member => OwnCounter(member, own) is not null)
            .Select(member => (member, OwnCounter(member, own)!.Value))
            .ToList();
        return transfers.Count == 0
            ? []
            : all.Where(member => OwnCounter(member, own) is null).Select(member => new Moved(member, transfers));
    }

    private static long? OwnCounter(StoredTransaction row, IReadOnlyList<Account> own)
    {
        var number = Account.Normalize(row.Transaction.CounterAccount);
        return own.FirstOrDefault(account => account.Id != row.AccountId && Account.Normalize(account.Number) == number)?.Id;
    }

    public static string Key(Together together) => Key(together.With, together.Payment, together.Others);

    private static string Key(PaidWith with, StoredTransaction payment, IReadOnlyList<StoredTransaction> others) =>
        $"{with}:{payment.Id}:{string.Join(',', others.Select(other => other.Id))}";

    private static bool Refused(IReadOnlySet<string>? declined, PaidWith with, StoredTransaction payment,
        IReadOnlyList<StoredTransaction> others) =>
        declined?.Contains(Key(with, payment, others)) == true;

    public static IReadOnlyList<StoredTransaction> PaidNear(
        IReadOnlyList<StoredTransaction> incoming, IReadOnlyList<StoredTransaction> open)
    {
        var total = incoming.Sum(payment => payment.Transaction.Amount);
        return open
            .Where(payment => payment.Transaction.Amount < 0
                && Near(total, -payment.Transaction.Amount)
                && incoming.All(back => Days(payment, back) <= MostDays))
            .OrderBy(payment => incoming.Min(back => Days(payment, back)))
            .ThenBy(payment => payment.Id)
            .ToList();
    }

    public static bool Closes(decimal amount, decimal back) => back > 0 && (back >= amount || Near(amount, back));

    private static List<string> Household(IReadOnlyList<Account> own) =>
        own
            .Select(account => account.Owner.Trim())
            .Where(owner => owner.Length > 0 && !owner.Equals(BudgetView.Joint, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    public static bool Near(decimal one, decimal other) =>
        Math.Abs(one - other) <= Tolerance(Math.Max(Math.Abs(one), Math.Abs(other)));

    private static decimal Tolerance(decimal amount) => Math.Clamp(amount * 0.002m, 1m, 5m);

    private static List<StoredTransaction> LookedAt(IReadOnlyList<StoredTransaction> open)
    {
        var standing = open
            .GroupBy(payment => (Party(payment.Transaction), payment.Transaction.Amount))
            .Where(same => same.Count() >= Standing)
            .SelectMany(same => same.Select(payment => payment.Id))
            .ToHashSet();
        return open
            .Where(payment => Math.Abs(payment.Transaction.Amount) >= Smallest
                && !OwnAccounts.DirectDebit([payment.Transaction])
                && !standing.Contains(payment.Id))
            .OrderBy(payment => payment.Transaction.Date)
            .ThenBy(payment => payment.Id)
            .ToList();
    }

    private static string Party(BankTransaction row)
    {
        var number = Account.Normalize(row.CounterAccount);
        var party = number.Length > 0 ? number : row.CounterName.Trim().ToUpperInvariant();
        if (party.Length == 0)
            return row.Description.Trim().ToUpperInvariant();

        return IsBank(row.CounterName) ? $"{party}|{NameAfterVan(row.Description)?.ToUpperInvariant()}" : party;
    }

    private static IEnumerable<(StoredTransaction Payment, IReadOnlyList<StoredTransaction> Others)> Groups(
        List<StoredTransaction> payments, int count)
    {
        var byAmount = payments.OrderBy(payment => Math.Abs(payment.Transaction.Amount)).ToList();
        var moneyIn = byAmount.Where(payment => payment.Transaction.Amount > 0).ToList();
        var moneyOut = byAmount.Where(payment => payment.Transaction.Amount < 0).ToList();
        var singles = count == 1 ? payments.Where(payment => payment.Transaction.Amount < 0) : payments;

        foreach (var payment in singles)
        {
            var amount = Math.Abs(payment.Transaction.Amount);
            var tolerance = Tolerance(amount + 5m);
            var opposite = (payment.Transaction.Amount < 0 ? moneyIn : moneyOut)
                .Where(other => Days(payment, other) <= MostDays)
                .ToList();
            var amounts = opposite.Select(other => Math.Abs(other.Transaction.Amount)).ToArray();

            if (count == 1)
            {
                for (var index = From(amounts, amount - tolerance, 0);
                    index < amounts.Length && amounts[index] <= amount + tolerance;
                    index++)
                {
                    if (Near(amount, amounts[index]))
                        yield return (payment, [opposite[index]]);
                }

                continue;
            }

            var least = amounts.Length;
            for (var first = 0; first < amounts.Length && 2 * amounts[first] <= amount + tolerance; first++)
            {
                while (least > 0 && amounts[first] + amounts[least - 1] >= amount - tolerance)
                    least--;

                for (var second = Math.Max(least, first + 1);
                    second < amounts.Length && amounts[first] + amounts[second] <= amount + tolerance;
                    second++)
                {
                    if (Near(amount, amounts[first] + amounts[second]))
                        yield return (payment, InOrder(opposite[first], opposite[second]));
                }
            }
        }
    }

    private static int From(decimal[] sorted, decimal least, int start)
    {
        var (low, high) = (start, sorted.Length);
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (sorted[middle] < least)
                low = middle + 1;
            else
                high = middle;
        }

        return low;
    }

    private static StoredTransaction[] InOrder(StoredTransaction one, StoredTransaction other) =>
        (one.Transaction.Date, one.Id).CompareTo((other.Transaction.Date, other.Id)) <= 0 ? [one, other] : [other, one];

    private static int Days(StoredTransaction one, StoredTransaction other) =>
        Math.Abs(one.Transaction.Date.DayNumber - other.Transaction.Date.DayNumber);

    private static decimal Difference(StoredTransaction payment, IReadOnlyList<StoredTransaction> others) =>
        -(payment.Transaction.Amount + others.Sum(other => other.Transaction.Amount));

    private static IEnumerable<long> Members(StoredTransaction payment, IReadOnlyList<StoredTransaction> others) =>
        others.Select(other => other.Id).Prepend(payment.Id);

    private static string? Person(
        StoredTransaction payment, IReadOnlyList<StoredTransaction> others, IReadOnlyList<string> household)
    {
        var persons = others.Prepend(payment)
            .Select(row => row.Transaction)
            .Where(row => row.Amount > 0)
            .Select(row => PaidBy(row, household))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        return persons.Count == 1 ? persons[0] : null;
    }

    private static string? PaidBy(BankTransaction row, IReadOnlyList<string> household)
    {
        var sender = row.CounterName.Trim();
        if (sender.Length > 0 && !IsBank(sender))
            return HouseholdName(sender, household) ?? sender;

        var named = NameAfterVan(row.Description);
        return named is null
            ? HouseholdName($"{sender}\n{row.Description}", household)
            : HouseholdName(named, household) ?? HouseholdInitial(named, household) ?? named;
    }

    private static string? HouseholdName(string text, IReadOnlyList<string> household) =>
        household.Where(person => Mentions(text, person)).ToList() is [var only] ? only : null;

    private static string? HouseholdInitial(string name, IReadOnlyList<string> household) =>
        !DottedInitialsWithoutTitle().IsMatch(name)
        && ByInitial(name, household.Where(person => !person.Contains(' ')).ToList()) is { Persons: [var only] }
            ? only
            : null;

    internal static (IReadOnlyList<string> Persons, string Surname)? ByInitial(string name, IReadOnlyList<string> persons)
    {
        if (InitialAndSurname().Match(name) is not { Success: true } written)
            return null;

        var initial = written.Groups["initial"].Value;
        return (persons.Where(person => person.StartsWith(initial, StringComparison.OrdinalIgnoreCase)).ToList(),
            written.Groups["surname"].Value.Trim());
    }

    internal static bool Mentions(string text, string person) =>
        Regex.IsMatch(text, $@"(?<!\w){Regex.Escape(person)}(?!\w)", RegexOptions.IgnoreCase);

    private static bool IsBank(string name) => Bank().IsMatch(name);

    private static string? NameAfterVan(string description)
    {
        var match = AfterVan().Match(description);
        return match.Success ? match.Groups["name"].Value.Trim() : null;
    }

    [GeneratedRegex(@"\w+bank\b|\bbank n\.?v\.?|\b((?-i:ING)|ING Bank|Knab|bunq|SNS|ASN|ABN AMRO|Triodos|Tikkie)\b",
        RegexOptions.IgnoreCase)]
    private static partial Regex Bank();

    [GeneratedRegex(@"\b[Vv][Aa][Nn]\s+(?<name>\p{Lu}.*?)(?=\s*(?:[,;:/(]|\s-\s|\s(?:voor|for)\s|\d|$))")]
    private static partial Regex AfterVan();

    [GeneratedRegex(
        @"^(?:(?:mw|mevr|mevrouw|hr|dhr|mr|mrs)\.?\s+)?(?<initial>\p{Lu})(?:\.\s*|\s+)(?:\p{Lu}(?:\.\s*|\s+))*(?!.*(?:\ben\b|&|\be/o\b))(?<surname>\p{L}[\p{L}' -]+)$",
        RegexOptions.IgnoreCase)]
    private static partial Regex InitialAndSurname();

    [GeneratedRegex(@"^\p{Lu}\.\s*\p{Lu}\.")]
    private static partial Regex DottedInitialsWithoutTitle();
}
