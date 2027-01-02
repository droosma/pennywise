using System.Globalization;
using System.Text;

namespace Pennywise.Core;

public sealed record Fit(IReadOnlyList<long> LineIds, string Name, string Why, int Order);

public sealed record LineChoice(IReadOnlyList<long> LineIds, string Name, string Words, string Owner, string Group, AmountVersion? Amount,
    bool ThroughJoint = false);

public static class Fits
{
    public const string LastTime = "chosen last time";
    public const string Guess = "the guess of the model";
    public const string SameAmount = "same amount";
    public const string NameFits = "the name fits";
    public const string PaysPart = "pays a part of this cost";

    private const int Most = 4;
    private const int MostMoved = 3;
    private const int ShortestWord = 4;
    private const int ShortestName = 3;
    private const decimal Off = 0.02m;

    private static readonly string[] AccountNames = ["account", "savings", "pot", "rekening", "spaarrekening"];

    private static readonly string[] Joining = ["and", "for", "the", "van", "voor", "het"];

    public static IReadOnlyList<LineChoice> Choices(IReadOnlyList<BudgetLine> lines, DateOnly date)
    {
        var choices = new List<LineChoice>();
        foreach (var line in lines.Where(line => !(date >= line.StoppedFrom)).GroupBy(line => (line.Owner, line.Group, line.Name)))
        {
            var parts = line.ToList();
            if (parts.Count > 1)
                choices.Add(Choice(parts, $"{line.Key.Name}, all {parts.Count} parts", line.Key.Name, date));

            choices.AddRange(parts.Select(part => part.Part is null
                ? Choice([part], part.Name, part.Name, date)
                : Choice([part], $"{part.Name}, {part.Part}", parts.Count > 1 ? part.Part : $"{part.Name} {part.Part}", date)));
        }

        return choices;
    }

    public static IReadOnlyList<BudgetLine> NamedAfter(IReadOnlyList<BudgetLine> lines, string account)
    {
        var said = NamesIn(account).Except(AccountNames).ToHashSet();
        return lines.Where(line => NamesIn($"{line.Name} {line.Part} {line.Group}").Overlaps(said)).ToList();
    }

    public static IReadOnlyList<Fit> Moved(
        Question question, string account, IReadOnlyList<BudgetLine> lines, IReadOnlyList<PlacedExample> earlier,
        Naming naming)
    {
        var latest = question.Latest.Transaction;
        var asked = question.ForModel(naming);
        var choices = Choices(lines, latest.Date);
        var found = new List<Fit>();
        var last = earlier.FirstOrDefault(example => SameParty(latest, asked.Holder, example));
        var party = $"{naming.Of(latest).Title} {latest.CounterName}";

        if (latest.Amount < 0)
        {
            AddLast();
            foreach (var name in new[] { party, account })
            {
                var said = NamesIn(name);
                foreach (var choice in choices.Where(choice => NamesIn($"{choice.Words} {choice.Group}").Overlaps(said)))
                    Add(found, choices, choice.LineIds, NameFits, 2);
            }

            AddKind(LineKind.Saving, "saved for", 3);
            AddSameAmount(found, choices, latest.Amount, 4);
        }
        else
        {
            var costs = lines.Where(line => LineCosts.IsCost(line.Kind)).Select(line => line.Id).ToHashSet();
            var said = WordsOf($"{latest.Description} {party}");
            foreach (var choice in choices.Where(choice =>
                choice.LineIds.All(costs.Contains) && WordsOf($"{choice.Words} {choice.Group}").Overlaps(said)))
            {
                Add(found, choices, choice.LineIds, PaysPart, 1);
            }

            AddLast();
            AddKind(LineKind.Refund, "money that comes back", 3);
        }

        return found.Take(MostMoved).ToList();

        void AddLast()
        {
            if (last is { Kind: ProposalKind.Lines })
                Add(found, choices, last.LineIds, LastTime, 1);
        }

        void AddKind(LineKind kind, string why, int order)
        {
            var ids = lines.Where(line => line.Kind == kind).Select(line => line.Id).ToHashSet();
            foreach (var choice in choices.Where(choice => choice.LineIds.All(ids.Contains)))
                Add(found, choices, choice.LineIds, why, order);
        }
    }

    public static IReadOnlyList<Fit> For(
        Question question, IReadOnlyList<BudgetLine> lines, IReadOnlyList<PlacedExample> earlier, Proposal? proposal,
        Naming naming, IReadOnlyList<Account>? own = null, Suggestions? known = null)
    {
        var latest = question.Latest.Transaction;
        var asked = question.ForModel(naming);
        var choices = Choices(lines, latest.Date);
        var found = new List<Fit>();
        var person = own?.FirstOrDefault(account => account.Id == question.Latest.AccountId
            && (DepositFind.OfPerson(account) || account.Kind == AccountKind.CreditCard && account.Owner != BudgetView.Joint))?.Owner;
        var theirs = lines.Where(line => line.Owner == person).Select(line => line.Id).ToHashSet();

        if (known?.For(question, lines) is { } suggested)
            Add(found, choices, suggested.LineIds, suggested.Why, 0);

        foreach (var used in known?.UsedBy(question) ?? [])
            Add(found, choices, used.LineIds, used.Why, 1);

        if (earlier.FirstOrDefault(example => SameParty(latest, asked.Holder, example)) is { Kind: ProposalKind.Lines } last)
            Add(found, choices, last.LineIds, LastTime, 1);

        if (proposal is { Kind: ProposalKind.Lines })
            Add(found, choices, proposal.LineIds, Guess, 2);

        var said = WordsOf(latest.Description);
        var named = choices.Where(choice => WordsOf(choice.Words).Overlaps(said)).ToList();
        if (latest.Amount > 0)
        {
            var costs = lines.Where(line => LineCosts.IsCost(line.Kind)).Select(line => line.Id).ToHashSet();
            foreach (var choice in named.Where(choice => choice.LineIds.All(costs.Contains)))
                Add(found, choices, choice.LineIds, PaysPart, 3);
        }

        AddSameAmount(found, choices, latest.Amount, 3);
        foreach (var choice in named)
            Add(found, choices, choice.LineIds, NameFits, 4);

        return found
            .OrderByDescending(fit => fit.Order == 0)
            .ThenByDescending(fit => fit.LineIds.All(theirs.Contains))
            .Take(Most)
            .ToList();
    }

    public static IReadOnlyList<Fit> Shown(IReadOnlyList<Fit> fits, int room)
    {
        var shown = fits.Take(room).ToList();
        if (shown.Count > 0 && fits.Skip(room).FirstOrDefault(fit => fit.Why == Guess) is { } guess)
            shown[^1] = guess;

        return shown;
    }

    private static void AddSameAmount(List<Fit> found, IReadOnlyList<LineChoice> choices, decimal amount, int order)
    {
        var paid = Math.Abs(amount);
        foreach (var choice in choices
            .Where(choice => choice.Amount is { Amount: not 0m } version
                && Math.Abs(paid - Math.Abs(version.Amount)) <= Math.Abs(version.Amount) * Off)
            .OrderBy(choice => Math.Abs(paid - Math.Abs(choice.Amount!.Amount))))
        {
            Add(found, choices, choice.LineIds, SameAmount, order);
        }
    }

    private static void Add(
        List<Fit> found, IReadOnlyList<LineChoice> choices, IReadOnlyList<long> ids, string why, int order)
    {
        var wanted = ids.ToHashSet();
        if (wanted.Count == 0 || found.Any(fit => wanted.SetEquals(fit.LineIds)))
            return;

        if (choices.FirstOrDefault(choice => wanted.SetEquals(choice.LineIds)) is { } whole)
        {
            found.Add(new Fit(whole.LineIds, whole.Name, why, order));
            return;
        }

        var singles = ids.Distinct()
            .Select(id => choices.FirstOrDefault(choice => choice.LineIds.Count == 1 && choice.LineIds[0] == id))
            .ToList();
        if (singles.All(choice => choice is not null))
            found.Add(new Fit(ids, string.Join(" and ", singles.Select(choice => choice!.Name)), why, order));
    }

    private static LineChoice Choice(List<BudgetLine> parts, string name, string words, DateOnly date)
    {
        var versions = parts.Select(part => part.On(date)).OfType<AmountVersion>().ToList();
        var amount = versions.Count == 0 ? null
            : versions.All(version => version.Rhythm == versions[0].Rhythm)
                ? versions[0] with { Amount = versions.Sum(version => version.Amount) }
                : new AmountVersion(
                    versions.Sum(version => BudgetLine.PerYear(LineKind.Bill, version)), Rhythm.Yearly, null);

        return new LineChoice(
            parts.Select(part => part.Id).ToList(), name, words, parts[0].Owner, parts[0].Group, amount,
            parts.All(part => part.ThroughJoint));
    }

    private static bool SameParty(BankTransaction payment, string holder, PlacedExample example)
    {
        var group = example.Group;
        if (!string.IsNullOrWhiteSpace(payment.CreditorId) || !string.IsNullOrWhiteSpace(group.CreditorId))
            return string.Equals(payment.CreditorId, group.CreditorId, StringComparison.OrdinalIgnoreCase);

        return payment.CounterName.Length > 0
            && group.MoneyIn == (payment.Amount > 0 && IngCardCsv.Kind(payment) != CardRow.Refund)
            && (string.Equals(holder, group.Holder, StringComparison.OrdinalIgnoreCase)
                || string.Equals(payment.CounterName, example.BankName, StringComparison.OrdinalIgnoreCase));
    }

    private static HashSet<string> NamesIn(string text) =>
        WordsOf(text, ShortestName).Except(Joining).ToHashSet();

    private static HashSet<string> WordsOf(string text, int shortest = ShortestWord)
    {
        var plain = new StringBuilder();
        foreach (var letter in text.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(letter) != UnicodeCategory.NonSpacingMark)
                plain.Append(char.IsLetter(letter) ? char.ToLowerInvariant(letter) : ' ');
        }

        return plain.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(word => word.Length >= shortest)
            .ToHashSet();
    }
}
