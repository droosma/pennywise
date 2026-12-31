using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Pages.Transactions;

public sealed record UsedRule(Rule Rule, string Sentence, int Used);

[ExpiredForm]
public sealed class RulesModel(
    TransactionStore store, BudgetStore budget, RuleStore rules, Users users, SavedNotices notices,
    BankNames names) : PageModel
{
    public IReadOnlyList<UsedRule> Rules { get; private set; } = [];

    public long? Removing { get; private set; }

    public Notice? Notice { get; private set; }

    public void OnGet(long? weg, string? melding, string? fout)
    {
        Read();
        Removing = weg;
        Notice = fout == "verlopen" ? Notice.Expired : notices.Find(melding);
        if (weg is not null && Rules.All(used => used.Rule.Id != weg))
            Notice = new Notice(["This rule is already removed."]);
    }

    public IActionResult OnPost(long id, bool? back)
    {
        var payments = store.Payments().Where(payment => payment.Parts.Any(part => part.RuleId == id)).ToList();
        if (back is not { } backToQuestions || !store.RemoveRule(id, backToQuestions))
            return Redirected(["Nothing changed. This rule is already removed, or the choice was missing."]);

        var text = new List<string> { "The rule is removed." };
        if (payments.Count > 0)
        {
            text.Add(backToQuestions
                ? $"Back to the questions: {AnswerPageModel.Count(payments.Count)}."
                : $"Left where they were: {AnswerPageModel.Count(payments.Count)}.");
        }

        if (backToQuestions)
        {
            var own = store.Accounts();
            var known = rules.All();
            var lines = budget.Lines();
            var matched = payments.Count(payment => Core.Rules.Place(payment.Transaction, own, known, lines) is not null);
            if (matched > 0)
                text.Add($"Note: another rule also matches {AnswerPageModel.Count(matched)} of these. " +
                    "It places them again at the next file that you import.");
        }

        return Redirected(text);
    }

    private RedirectResult Redirected(List<string> text) =>
        Redirect($"/transacties/regels?melding={notices.Add(new Notice(text))}");

    private void Read()
    {
        var words = new PlacementWords(budget.Lines(), store.Accounts(), AccountForm.Owners(users), names.Read());
        var payments = store.Payments();
        var used = payments
            .SelectMany(payment => payment.Parts.Select(part => part.RuleId).Distinct())
            .OfType<long>()
            .CountBy(id => id)
            .ToDictionary();
        Rules = rules.All()
            .Select(rule => new UsedRule(rule,
                $"{PlacementWords.Sentence(words.Conditions(rule, Example(rule, payments)))}, {words.Goes(rule.Target)}.",
                used.GetValueOrDefault(rule.Id)))
            .ToList();
    }

    private static BankTransaction? Example(Rule rule, IReadOnlyList<Payment> payments) =>
        payments
            .Select(payment => payment.Transaction)
            .LastOrDefault(row => rule.TextContains is null
                ? string.Equals(row.CreditorId, rule.CreditorId, StringComparison.OrdinalIgnoreCase)
                : Core.Rules.Match(row, [], [rule]) is not null);
}
