using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Pages.Transactions;

public sealed record UsedRule(Rule Rule, string Sentence, int Used);

[ExpiredForm]
public sealed class RulesModel(
    TransactionStore store, BudgetStore budget, RuleStore rules, Users users, SavedNotices notices) : PageModel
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
            Notice = new Notice(["Deze regel is al verwijderd."]);
    }

    public IActionResult OnPost(long id, bool? back)
    {
        var payments = store.Payments().Where(payment => payment.Parts.Any(part => part.RuleId == id)).ToList();
        if (back is not { } backToQuestions || !store.RemoveRule(id, backToQuestions))
            return Redirected(["Er is niets veranderd. Deze regel is al verwijderd, of de keuze ontbrak."]);

        var text = new List<string> { "De regel is verwijderd." };
        if (payments.Count > 0)
        {
            text.Add(backToQuestions
                ? $"Terug naar de vragen: {AnswerPageModel.Count(payments.Count)}."
                : $"Blijven staan waar ze stonden: {AnswerPageModel.Count(payments.Count)}.");
        }

        if (backToQuestions)
        {
            var own = store.Accounts();
            var known = rules.All();
            var lines = budget.Lines();
            var matched = payments.Count(payment => Core.Rules.Place(payment.Transaction, own, known, lines) is not null);
            if (matched > 0)
                text.Add($"Let op: een andere regel past ook bij {AnswerPageModel.Count(matched)} hiervan. " +
                    "Die plaatst ze weer bij het volgende bestand dat je inleest.");
        }

        return Redirected(text);
    }

    private RedirectResult Redirected(List<string> text) =>
        Redirect($"/transacties/regels?melding={notices.Add(new Notice(text))}");

    private void Read()
    {
        var words = new PlacementWords(budget.Lines(), store.Accounts(), AccountForm.Owners(users));
        var used = store.Payments()
            .SelectMany(payment => payment.Parts.Select(part => part.RuleId).Distinct())
            .OfType<long>()
            .CountBy(id => id)
            .ToDictionary();
        Rules = rules.All()
            .Select(rule => new UsedRule(rule,
                $"{PlacementWords.Sentence(PlacementWords.Conditions(rule))}, {words.Goes(rule.Target)}.",
                used.GetValueOrDefault(rule.Id)))
            .ToList();
    }
}
