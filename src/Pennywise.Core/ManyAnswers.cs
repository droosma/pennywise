using System.Globalization;
using System.Text;

namespace Pennywise.Core;

public sealed record ManyAnswer(
    Question Question, RuleTarget Target, IReadOnlyList<(long TransactionId, Placement Placement)> Placements);

public static class ManyAnswers
{
    public const string OutsideReason = "Not in the budget";

    public static bool Repeats(Question question) =>
        question.Conditions is not null
        && (question.Payments.Count > 1 || !string.IsNullOrWhiteSpace(question.Latest.Transaction.CreditorId));

    public static IReadOnlyList<LineChoice> Lines(IReadOnlyList<BudgetLine> lines, DateOnly date)
    {
        var choices = Fits.Choices(lines, date);
        return choices
            .Where(choice => !choices.Any(whole => whole.LineIds.Count > choice.LineIds.Count
                && choice.LineIds.All(whole.LineIds.Contains)))
            .Select(choice => choice.LineIds.Count == 1
                ? choice
                : choice with { Name = $"{choice.Words}, {choice.LineIds.Count} parts" })
            .ToList();
    }

    public static ManyAnswer? OnLines(Question question, IReadOnlyList<long> lineIds, IReadOnlyList<BudgetLine> lines)
    {
        var date = question.Latest.Transaction.Date;
        var chosen = lines.Where(line => lineIds.Contains(line.Id) && !(date >= line.StoppedFrom)).ToList();
        if (chosen.Count == 0)
            return null;

        return new ManyAnswer(question, new RuleTarget.Lines(chosen.Select(line => line.Id).ToList()), question.Payments
            .Select(payment => (payment.Id, (Placement)new Placement.OnLines(
                Split.ByBudget(payment.Transaction.Amount, chosen, payment.Transaction.Date))))
            .ToList());
    }

    public static ManyAnswer Outside(Question question) => new(
        question, new RuleTarget.Outside(OutsideReason),
        question.Payments.Select(payment => (payment.Id, (Placement)new Placement.Outside(OutsideReason))).ToList());

    public static IReadOnlyList<(IReadOnlyList<(long TransactionId, Placement Placement)> Answers, Rule? Rule)> WithRules(
        IReadOnlyList<ManyAnswer> answers, bool always, bool every)
    {
        var made = new List<Rule>();
        return answers.Select(answer => (answer.Placements, Make(answer))).ToList();

        Rule? Make(ManyAnswer answer)
        {
            if (!always || answer.Question.Conditions is not { } conditions || !(every || Repeats(answer.Question)))
                return null;

            var rule = conditions with { Target = answer.Target };
            if (made.Any(other => Rules.SameConditions(other, rule)))
                return null;

            made.Add(rule);
            return rule;
        }
    }

    public static bool Finds(string? search, IEnumerable<string> texts)
    {
        var all = Plain(string.Join('\n', texts));
        return Plain(search ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .All(word => all.Contains(word, StringComparison.Ordinal));
    }

    private static string Plain(string text)
    {
        var plain = new StringBuilder();
        foreach (var letter in text.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(letter) != UnicodeCategory.NonSpacingMark)
                plain.Append(char.ToLowerInvariant(letter));
        }

        return plain.ToString();
    }
}
