using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Pages.Transactions;

public sealed record RuleGoes(string Label, string? Person = null, string? Small = null);

public sealed record UsedRule(Rule Rule, string Who, RuleGoes Goes, string Sentence, int Used, long? Bill);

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
            Notice = Notice.Refused(["This rule is already removed."]);
    }

    public IActionResult OnPost(long id, bool? back)
    {
        var payments = store.Payments().Where(payment => payment.Parts.Any(part => part.RuleId == id)).ToList();
        if (back is not { } backToQuestions || !store.RemoveRule(id, backToQuestions))
            return Redirect($"/transacties/regels?melding={notices.Add(Notice.Refused(
                ["Nothing changed. This rule is already removed, or the choice was missing."]))}");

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
            var bills = rules.Bills();
            var matched = payments.Count(payment => Core.Rules.Place(payment.Transaction, own, known, lines, bills) is not null);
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
        var described = rules.All()
            .Select(rule => (Rule: rule, Example: Example(rule, payments)))
            .Select(one => (one.Rule, one.Example, Conditions: words.Conditions(one.Rule, one.Example)))
            .ToList();
        var alike = described
            .GroupBy(one => one.Conditions, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1)
            .SelectMany(group => group.Select((one, index) =>
                (one.Rule.Id, Mark: $" ({index + 1} of {group.Count()} that read the same)")))
            .ToDictionary(one => one.Id, one => one.Mark);
        Rules = described
            .Select(one => new UsedRule(one.Rule, words.Who(one.Rule, one.Example), GoesShort(words, one.Rule.Target),
                $"{PlacementWords.Sentence(one.Conditions)}{alike.GetValueOrDefault(one.Rule.Id)}, {words.Goes(one.Rule.Target)}.",
                used.GetValueOrDefault(one.Rule.Id), BillOf(one.Rule, payments)))
            .ToList();
    }

    private static RuleGoes GoesShort(PlacementWords words, RuleTarget? target) => target switch
    {
        RuleTarget.Lines { Ids: [var id] } => OneLine(words, words.Find(id)),
        RuleTarget.Lines many => new RuleGoes($"Divided over {many.Ids.Count} lines"),
        RuleTarget.Transfer transfer => new RuleGoes("Transfer", Small: words.Account(transfer.AccountId)),
        RuleTarget.Outside outside => new RuleGoes("Not in the budget", Small: outside.Reason),
        RuleTarget.Deposit deposit => new RuleGoes("Monthly deposit", deposit.Person),
        RuleTarget.Bill => new RuleGoes("By what is in the bill"),
        _ => new RuleGoes("You choose each time"),
    };

    private static RuleGoes OneLine(PlacementWords words, BudgetLine line) =>
        new(words.Named(line), words.Person(line), line.Group);

    private static long? BillOf(Rule rule, IReadOnlyList<Payment> payments) =>
        rule.Target is RuleTarget.Bill or RuleTarget.Lines { Ids.Count: > 1 }
            ? payments
                .Where(payment => payment.Transaction.Amount < 0m
                    && (payment.Parts.Any(part => part.RuleId == rule.Id)
                        || Core.Rules.Match(payment.Transaction, [], [rule]) is not null))
                .OrderBy(payment => payment.Transaction.Date)
                .ThenBy(payment => payment.Id)
                .LastOrDefault()?.Id
            : null;

    private static BankTransaction? Example(Rule rule, IReadOnlyList<Payment> payments) =>
        payments
            .Select(payment => payment.Transaction)
            .Where(row => Core.Rules.Match(row, [], [rule]) is not null)
            .OrderBy(row => BankWords.WordsWithoutDue(row).Length > 0)
            .ThenBy(row => row.Date)
            .LastOrDefault();
}
