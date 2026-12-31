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
    private const int ShortestWord = 4;
    private const decimal Off = 0.02m;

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

    public static IReadOnlyList<Fit> For(
        Question question, IReadOnlyList<BudgetLine> lines, IReadOnlyList<PlacedExample> earlier, Proposal? proposal,
        Naming naming)
    {
        var latest = question.Latest.Transaction;
        var asked = question.ForModel(naming);
        var choices = Choices(lines, latest.Date);
        var found = new List<Fit>();

        if (earlier.FirstOrDefault(example => SameParty(latest, asked.Holder, example)) is { Kind: ProposalKind.Lines } last)
            Add(last.LineIds, LastTime, 1);

        if (proposal is { Kind: ProposalKind.Lines })
            Add(proposal.LineIds, Guess, 2);

        var said = WordsOf(latest.Description);
        var named = choices.Where(choice => WordsOf(choice.Words).Overlaps(said)).ToList();
        if (latest.Amount > 0)
        {
            var costs = lines.Where(line => LineCosts.IsCost(line.Kind)).Select(line => line.Id).ToHashSet();
            foreach (var choice in named.Where(choice => choice.LineIds.All(costs.Contains)))
                Add(choice.LineIds, PaysPart, 3);
        }

        var paid = Math.Abs(latest.Amount);
        foreach (var choice in choices
            .Where(choice => choice.Amount is { Amount: not 0m } version
                && Math.Abs(paid - Math.Abs(version.Amount)) <= Math.Abs(version.Amount) * Off)
            .OrderBy(choice => Math.Abs(paid - Math.Abs(choice.Amount!.Amount))))
        {
            Add(choice.LineIds, SameAmount, 3);
        }

        foreach (var choice in named)
            Add(choice.LineIds, NameFits, 4);

        return found.Take(Most).ToList();

        void Add(IReadOnlyList<long> ids, string why, int order)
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
            && group.MoneyIn == payment.Amount > 0
            && (string.Equals(holder, group.Holder, StringComparison.OrdinalIgnoreCase)
                || string.Equals(payment.CounterName, example.BankName, StringComparison.OrdinalIgnoreCase));
    }

    private static HashSet<string> WordsOf(string text)
    {
        var plain = new StringBuilder();
        foreach (var letter in text.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(letter) != UnicodeCategory.NonSpacingMark)
                plain.Append(char.IsLetter(letter) ? char.ToLowerInvariant(letter) : ' ');
        }

        return plain.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(word => word.Length >= ShortestWord)
            .ToHashSet();
    }
}
