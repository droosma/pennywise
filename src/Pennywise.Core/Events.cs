using System.Text.RegularExpressions;

namespace Pennywise.Core;

public sealed record InEvent(long Id, string Name);

public sealed record HouseholdEvent(long Id, string Name, long LineId, bool KeepLeftOver, IReadOnlyList<long> Members);

public sealed record EventSums(decimal Cost, decimal CameIn)
{
    public decimal Rest => Cost - CameIn;

    public decimal OnLine(bool keepLeftOver) => Rest > 0 || !keepLeftOver ? Rest : 0m;

    public static EventSums Of(IEnumerable<Payment> members)
    {
        var amounts = members.Select(member => member.Transaction.Amount).ToList();
        return new EventSums(
            -amounts.Where(amount => amount < 0).Sum(), amounts.Where(amount => amount > 0).Sum());
    }
}

public sealed record EventCandidate(Payment Payment, bool Likely, string? Why);

public sealed record EventGuess(
    string Key, long? EventId, string Title, string Why, IReadOnlyList<Payment> Payments);

public sealed record EventInput(
    IReadOnlyList<Payment> Payments, IReadOnlyList<Account> Accounts, IReadOnlyList<HouseholdEvent> Events,
    IReadOnlyList<PersonAccount> PersonAccounts, IReadOnlySet<long> Settled, IReadOnlySet<long> Deposits,
    IReadOnlySet<string> Declined)
{
    public IReadOnlyList<string> Persons { get; init; } = [];
}

public static partial class Events
{
    public const int NameLength = 60;
    public const int DaysBefore = 7;
    public const int DaysAfter = 14;

    private const int MostDaysApart = 3;
    private const int FewestAbroad = 4;
    private const int WeeksOfAShop = 3;

    public static string TripKey(long firstCost) => $"trip:{firstCost}";

    public static string MoreKey(long eventId, long paymentId) => $"more:{eventId}:{paymentId}";

    private static bool LeftOut(string key, long paymentId) =>
        key.StartsWith("more:", StringComparison.Ordinal) && key.EndsWith($":{paymentId}", StringComparison.Ordinal);

    public static IReadOnlyList<Payment> Counted(IReadOnlyList<Payment> payments, IReadOnlyList<HouseholdEvent> events)
    {
        if (events.Count == 0)
            return payments;

        var byId = payments.ToDictionary(payment => payment.Id);
        var changed = new Dictionary<long, Payment>();
        foreach (var one in events)
        {
            var members = one.Members.Where(byId.ContainsKey).Select(id => byId[id]).ToList();
            var onLine = -EventSums.Of(members).OnLine(one.KeepLeftOver);
            var carrier = members
                .Where(member => member.Transaction.Amount < 0)
                .OrderByDescending(member => member.Transaction.Date)
                .ThenByDescending(member => member.Id)
                .FirstOrDefault();
            var marked = new InEvent(one.Id, one.Name);
            foreach (var member in members)
            {
                var other = member.Parts.Select(part => part.OtherAccountId).FirstOrDefault(id => id is not null);
                var parts = new List<PlacedPart>();
                var rest = member.Transaction.Amount;
                if (member.Id == carrier?.Id && onLine != 0m)
                {
                    parts.Add(new PlacedPart(onLine, one.LineId, null, null, null, null, Event: marked));
                    rest -= onLine;
                }

                if (rest != 0m || parts.Count == 0)
                    parts.Add(new PlacedPart(rest, null, other, null, null, null, Event: marked));

                changed[member.Id] = member with { Parts = parts };
            }
        }

        return payments.Select(payment => changed.GetValueOrDefault(payment.Id, payment)).ToList();
    }

    public static string? Refusal(
        Payment payment, IReadOnlyList<Account> accounts, IReadOnlySet<long> settled, long? eventId = null)
    {
        if (payment.Parts.Select(part => part.Event).FirstOrDefault(found => found is not null) is { } other
            && other.Id != eventId)
        {
            return $"is part of {other.Name} already";
        }

        if (settled.Contains(payment.Id) || payment.Parts.Any(part => part.SettlementId is not null))
            return "is settled with another payment";
        if (payment.Parts.Any(part => part.DepositPerson is not null))
            return "is a monthly deposit";

        var cards = accounts.Where(account => account.Kind == AccountKind.CreditCard).Select(account => account.Id).ToHashSet();
        var moved = payment.Parts.Any(part => part.OtherAccountId is not null);
        if (IngCardCsv.IsRepayment(payment.Transaction)
            || (moved && (cards.Contains(payment.AccountId) || payment.Parts.Any(part => cards.Contains(part.OtherAccountId ?? 0)))))
        {
            return "is a repayment of a card";
        }

        return payment.Transaction.Amount < 0 && (moved || ToOwnAccount(payment, accounts))
            ? "is money moved to your own account, not a cost"
            : null;
    }

    public static IReadOnlyList<EventCandidate> Near(
        EventInput input, IReadOnlyList<Payment> members, long? eventId)
    {
        if (members.Count == 0)
            return [];

        var accounts = members.Select(member => member.AccountId).ToHashSet();
        var first = members.Min(member => member.Transaction.Date);
        var last = members.Max(member => member.Transaction.Date);
        var chosen = members.Select(member => member.Id).ToHashSet();
        var household = Household(input);
        var places = Places(members);

        return input.Payments
            .Where(payment => !chosen.Contains(payment.Id) && accounts.Contains(payment.AccountId)
                && payment.Transaction.Date >= first.AddDays(-DaysBefore)
                && payment.Transaction.Date <= last.AddDays(DaysAfter))
            .Select(payment =>
            {
                var why = Refusal(payment, input.Accounts, input.Settled, eventId) is null
                    ? Likely(payment, first, last, places, household, input)
                    : null;
                return new EventCandidate(payment, why is not null, why);
            })
            .OrderByDescending(candidate => candidate.Likely)
            .ThenBy(candidate => candidate.Payment.Transaction.Date)
            .ThenBy(candidate => candidate.Payment.Id)
            .ToList();
    }

    public static IReadOnlyList<EventGuess> Propose(EventInput input)
    {
        var household = Household(input);
        var free = input.Payments
            .Where(payment => Refusal(payment, input.Accounts, input.Settled) is null
                && !input.Deposits.Contains(payment.Id)
                && payment.Parts.All(part => part.Event is null))
            .OrderBy(payment => payment.Transaction.Date)
            .ThenBy(payment => payment.Id)
            .ToList();
        var byId = input.Payments.ToDictionary(payment => payment.Id);
        var found = new List<EventGuess>();
        var taken = new HashSet<long>();
        var shops = free
            .Where(payment => payment.Transaction.Amount < 0
                && (IsAbroad(payment.Transaction) || CardPlace(payment.Transaction) is not null))
            .GroupBy(payment => Shop(payment.Transaction))
            .Where(shop => shop.Select(payment => payment.Transaction.Date.DayNumber / 7).Distinct().Count() >= WeeksOfAShop)
            .Select(shop => shop.Key)
            .ToHashSet();

        foreach (var one in input.Events)
        {
            var members = one.Members.Where(byId.ContainsKey).Select(id => byId[id]).ToList();
            if (members.Count == 0)
                continue;

            var accounts = members.Select(member => member.AccountId).ToHashSet();
            var first = members.Min(member => member.Transaction.Date);
            var last = members.Max(member => member.Transaction.Date);
            var places = Places(members);
            var more = free
                .Where(payment => !taken.Contains(payment.Id) && accounts.Contains(payment.AccountId)
                    && !input.Declined.Contains(MoreKey(one.Id, payment.Id))
                    && (payment.Transaction.Amount < 0
                        ? OnTrip(payment, places) && !shops.Contains(Shop(payment.Transaction))
                            && Within(payment, first, last, MostDaysApart, MostDaysApart)
                        : From(payment, household, input) is not null && Within(payment, first, last, DaysBefore, DaysAfter)))
                .ToList();
            if (more.Count == 0)
                continue;

            taken.UnionWith(more.Select(payment => payment.Id));
            found.Add(new EventGuess($"more:{one.Id}", one.Id, one.Name,
                more.Count == 1 ? "1 more payment near it looks like a part of it."
                    : $"{more.Count} more payments near it look like a part of it.",
                more));
        }

        taken.UnionWith(free
            .Where(payment => input.Declined.Any(key => LeftOut(key, payment.Id)))
            .Select(payment => payment.Id));
        var abroad = free
            .Where(payment => payment.Transaction.Amount < 0 && IsAbroad(payment.Transaction)
                && !taken.Contains(payment.Id) && !shops.Contains(Shop(payment.Transaction)))
            .ToList();

        foreach (var chain in Chains(abroad))
        {
            if (chain.Count < FewestAbroad || chain.Select(payment => payment.Transaction.Date).Distinct().Count() < 2)
                continue;

            var first = chain[0].Transaction.Date;
            var last = chain[^1].Transaction.Date;
            var places = Places(chain);
            var paying = chain.Select(payment => payment.AccountId).ToHashSet();
            var costs = chain
                .Concat(free.Where(payment => payment.Transaction.Amount < 0 && !taken.Contains(payment.Id)
                    && paying.Contains(payment.AccountId) && Within(payment, first, last, MostDaysApart, MostDaysApart)
                    && OnTrip(payment, places) && !shops.Contains(Shop(payment.Transaction))))
                .DistinctBy(payment => payment.Id)
                .ToList();
            Add(costs, $"{costs.Count} card payments abroad on following days.", chain[0]);
        }

        var worded = free.Where(payment => !taken.Contains(payment.Id) && Word(payment.Transaction) is not null
            && !OwnAccounts.DirectDebit([payment.Transaction])).ToList();
        foreach (var chain in Chains(worded))
        {
            var first = chain.Min(payment => payment.Transaction.Date);
            var last = chain.Max(payment => payment.Transaction.Date);
            var costs = chain.Where(payment => payment.Transaction.Amount < 0)
                .Concat(abroad.Where(payment => !taken.Contains(payment.Id) && Within(payment, first, last, 1, 1)))
                .DistinctBy(payment => payment.Id)
                .ToList();
            var accounts = PaidFrom(costs, input.Accounts);
            var money = free.Where(payment => !taken.Contains(payment.Id) && payment.Transaction.Amount > 0
                && accounts.Contains(payment.AccountId)
                && Within(payment, first, last, DaysBefore, DaysBefore) && From(payment, household, input) is not null).ToList();
            if (costs.Count == 0 || money.Count == 0 || costs.Any(payment => taken.Contains(payment.Id)))
                continue;

            var word = Word(chain[0].Transaction)!.ToLowerInvariant();
            var persons = money.Select(payment => From(payment, household, input)!).Distinct().ToList();
            Add(costs, $"The word “{word}” in a description, with money from {Listed(persons)} near it.");
        }

        return found;

        void Add(List<Payment> costs, string why, Payment? start = null)
        {
            var first = costs.Min(payment => payment.Transaction.Date);
            var last = costs.Max(payment => payment.Transaction.Date);
            start ??= costs.OrderBy(payment => payment.Transaction.Date).ThenBy(payment => payment.Id).First();
            var key = TripKey(start.Id);
            var accounts = PaidFrom(costs, input.Accounts);
            var money = free.Where(payment => !taken.Contains(payment.Id) && payment.Transaction.Amount > 0
                && accounts.Contains(payment.AccountId)
                && Within(payment, first, last, DaysBefore, DaysAfter) && From(payment, household, input) is not null);
            var payments = costs.Concat(money)
                .DistinctBy(payment => payment.Id)
                .OrderBy(payment => payment.Transaction.Date)
                .ThenBy(payment => payment.Id)
                .ToList();
            taken.UnionWith(payments.Select(payment => payment.Id));
            if (input.Declined.Contains(key))
                return;

            found.Add(new EventGuess(key, null, "A trip?", why, payments));
        }
    }

    public static string? From(Payment payment, IReadOnlyList<string> household, EventInput input)
    {
        if (payment.Transaction.Amount <= 0 || input.Deposits.Contains(payment.Id))
            return null;

        var number = Account.Normalize(payment.Transaction.CounterAccount);
        if (number.Length > 0)
        {
            if (input.PersonAccounts.FirstOrDefault(known => known.Number == number) is { } known)
                return known.Person;
            if (input.Accounts.FirstOrDefault(account => Account.Normalize(account.Number) == number) is
                { Kind: AccountKind.Personal } own)
            {
                return own.Owner;
            }
        }

        var named = household
            .Where(person => Settlements.Mentions(payment.Transaction.CounterName, person))
            .OrderByDescending(person => person.Length)
            .ToList();
        return named.Count > 0 && named.All(person => Settlements.Mentions(named[0], person)) ? named[0] : null;
    }

    public static IReadOnlyList<string> Household(EventInput input) =>
        input.Accounts.Select(account => account.Owner.Trim())
            .Concat(input.Persons)
            .Where(owner => owner.Length > 0 && !owner.Equals(BudgetView.Joint, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    public static bool IsAbroad(BankTransaction row) =>
        CardPayment().IsMatch($"{row.Method}\n{row.Description}")
        && (CardPlace(row) is not null || ForeignCountry().IsMatch($"{row.Method}\n{row.CounterName}\n{row.Description}"));

    private static string? CardPlace(BankTransaction row) =>
        PlaceOfCard().Match(row.Description) is { Success: true } found ? found.Groups["country"].Value : null;

    private static HashSet<long> PaidFrom(IReadOnlyList<Payment> costs, IReadOnlyList<Account> accounts)
    {
        var used = costs.Select(payment => payment.AccountId).ToHashSet();
        var holders = accounts
            .Where(account => used.Contains(account.Id) && account.Kind == AccountKind.CreditCard)
            .Select(account => account.Owner)
            .ToHashSet();
        if (holders.Count > 0)
            used.UnionWith(accounts
                .Where(account => account.Kind == AccountKind.Joint
                    || (account.Kind == AccountKind.Personal && holders.Contains(account.Owner)))
                .Select(account => account.Id));

        return used;
    }

    private static HashSet<string> Places(IEnumerable<Payment> payments) => payments
        .Where(payment => IsAbroad(payment.Transaction))
        .Select(payment => CardPlace(payment.Transaction))
        .OfType<string>()
        .ToHashSet();

    private static bool OnTrip(Payment payment, IReadOnlySet<string> places) =>
        IsAbroad(payment.Transaction) || (CardPlace(payment.Transaction) is { } place && places.Contains(place));

    public static string? ForeignCountryOf(string text) =>
        ForeignCountry().Match(text.TrimEnd()) is { Success: true } found && found.Index + found.Length == text.TrimEnd().Length
            ? found.Value
            : null;

    private static string? Likely(
        Payment payment, DateOnly first, DateOnly last, IReadOnlySet<string> places, IReadOnlyList<string> household,
        EventInput input)
    {
        if (payment.Transaction.Amount < 0 && OnTrip(payment, places)
            && Within(payment, first, last, MostDaysApart, MostDaysApart))
        {
            return "card payment abroad";
        }

        if (From(payment, household, input) is { } person)
            return $"money from {person}";

        return Word(payment.Transaction) is { } word ? $"says “{word.ToLowerInvariant()}”" : null;
    }

    private static bool ToOwnAccount(Payment payment, IReadOnlyList<Account> accounts)
    {
        var number = Account.Normalize(payment.Transaction.CounterAccount);
        return number.Length > 0
            && accounts.Any(account => account.Id != payment.AccountId && Account.Normalize(account.Number) == number);
    }

    private static bool Within(Payment payment, DateOnly first, DateOnly last, int before, int after) =>
        payment.Transaction.Date >= first.AddDays(-before) && payment.Transaction.Date <= last.AddDays(after);

    private static string? Word(BankTransaction row) =>
        TripWord().Match($"{row.CounterName}\n{row.Description}") is { Success: true } found ? found.Value : null;

    private static string Shop(BankTransaction row) =>
        string.Concat(row.CounterName.Where(character => !char.IsDigit(character))).Trim().ToUpperInvariant();

    private static IEnumerable<List<Payment>> Chains(IReadOnlyList<Payment> sorted)
    {
        var chain = new List<Payment>();
        foreach (var payment in sorted)
        {
            if (chain.Count > 0
                && payment.Transaction.Date.DayNumber - chain[^1].Transaction.Date.DayNumber > MostDaysApart)
            {
                yield return chain;
                chain = [];
            }

            chain.Add(payment);
        }

        if (chain.Count > 0)
            yield return chain;
    }

    private static string Listed(IReadOnlyList<string> names) =>
        names.Count == 1 ? names[0] : $"{string.Join(", ", names.Take(names.Count - 1))} and {names[^1]}";

    [GeneratedRegex("betaalautomaat|pinbetaling|payment terminal|pasvolgnr|card sequence", RegexOptions.IgnoreCase)]
    private static partial Regex CardPayment();

    [GeneratedRegex(@"(?:^|\s)(?<country>AD|AE|AL|AR|AT|AU|AW|BA|BE|BG|BR|CA|CH|CL|CN|CO|CR|CU|CW|CY|CZ|DE|DK|EE|EG|ES|FI|FR|GB|GR|HR|HU|ID|IE|IL|IN|IS|IT|JO|JP|KE|KR|LK|LI|LT|LU|LV|MA|MC|MD|ME|MK|MT|MX|MY|NO|NZ|PE|PH|PL|PT|RO|RS|SE|SG|SI|SK|SM|SN|SR|TH|TN|TR|TZ|UA|US|VN|ZA) \d{2}-\d{2}-\d{4} \d{2}:\d{2} Pas: \d")]
    private static partial Regex PlaceOfCard();

    [GeneratedRegex(@"\b(?:BEL|DEU|FRA|ESP|ITA|PRT|GBR|AUT|CHE|LUX|DNK|SWE|NOR|GRC|HRV|POL|CZE|HUN|IRL|ISL|TUR|USA|SVN|SVK|ROU|BGR|FIN|EST|LVA|LTU|MLT|CYP|MAR)\b")]
    private static partial Regex ForeignCountry();

    [GeneratedRegex(@"\b(?:weekend|weekendje|vakantie|vakantiepark|vacation|holiday|trip|citytrip|uitje|reis|camping|hotel|hostel|huisje|airbnb)\b",
        RegexOptions.IgnoreCase)]
    private static partial Regex TripWord();
}
