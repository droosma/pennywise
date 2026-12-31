using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Pages.Transactions;

[ExpiredForm]
[RequestFormLimits(ValueCountLimit = 20_000)]
public sealed class ProposalsModel(
    OpenQuestions open, OpenProposals proposed, ProposalStore proposals, TransactionStore store, BudgetStore budget,
    Users users, SavedNotices notices, BankNames names) : PageModel
{
    public IReadOnlyList<Approval> Approvals { get; private set; } = [];

    private HashSet<long> unticked = [];

    public PlacementWords Words { get; private set; } = null!;

    public string? Message { get; private set; }

    public Notice? Notice { get; private set; }

    public static string Value(Approval approval) =>
        $"{string.Join(',', approval.Question.Payments.Select(payment => payment.Id))}|{approval.Stamp}";

    public bool Unticked(Approval approval) =>
        approval.Question.Payments.Any(payment => unticked.Contains(payment.Id));

    private static IEnumerable<long> PaymentIds(string value) =>
        value.Split('|')[0].Split(',').Select(id => long.TryParse(id, out var number) ? number : 0);

    public static string Payments(Question question)
    {
        if (question.Payments.Count == 1)
            return $"1 payment, {Dutch.Date(question.Latest.Transaction.Date)}";

        var amounts = question.Payments.Select(payment => payment.Transaction.Amount).OrderBy(Math.Abs).ToList();
        var range = amounts[0] == amounts[^1]
            ? $"of {Dutch.Euro(amounts[0])}"
            : $"from {Dutch.Euro(amounts[0])} to {Dutch.Euro(amounts[^1])}";
        return $"{question.Payments.Count} payments {range}";
    }

    public void OnGet(string? melding, string? fout)
    {
        Notice = notices.Find(melding);
        if (fout == "verlopen")
            Message = "The page had expired. Nothing is saved. Try again.";
        Show();
    }

    public IActionResult OnPost(List<string> shown, List<string> ticked)
    {
        unticked = shown.Except(ticked).SelectMany(PaymentIds).ToHashSet();
        Show();
        var listed = Approvals.ToDictionary(Value);
        var unknown = ticked.Where(value => !listed.ContainsKey(value)).ToList();
        if (unknown.Count > 0)
            return Refuse(unknown);

        var chosen = ticked.Distinct().Select(value => listed[value]).ToList();
        if (store.Answer(chosen.Select(approval => (approval.Placements, approval.Rule)).ToList(), CurrentUser.From(User)!.Id) is null)
            return Refuse(ticked);

        foreach (var approval in chosen)
            proposals.Forget(Questions.Key(approval.Question));

        var declined = listed.Values.Except(chosen).Where(Unticked).ToList();
        proposals.Decline(declined.Select(approval => Questions.Key(approval.Question)).ToList());

        var rules = chosen.Count(approval => approval.Rule is not null);
        var text = new List<string>
        {
            $"Saved: {AnswerPageModel.Count(chosen.Sum(approval => approval.Placements.Count))} placed. " +
            (rules == 1 ? "1 rule made." : $"{rules} rules made."),
        };
        if (declined.Count > 0)
            text.Add(declined.Count == 1
                ? "1 proposal without a tick: it is a question."
                : $"{declined.Count} proposals without a tick: they are questions.");

        return RedirectToPage(new { melding = notices.Add(new Notice(text, new NoticeLink("Go to the questions", "/transacties/vragen"))) });
    }

    private PageResult Refuse(IReadOnlyList<string> values)
    {
        var asked = values.SelectMany(PaymentIds).ToHashSet();
        var placed = store.Payments().Where(payment => payment.Parts.Count > 0).Select(payment => payment.Id).ToHashSet();
        Message = asked.Overlaps(placed)
            ? "This was already done. Nothing is placed twice. Check the list and try again."
            : "This list is not the same any more. Nothing is saved. Check the list and try again.";
        Show();
        return Page();
    }

    private void Show()
    {
        Words = new PlacementWords(budget.Lines(), store.Accounts(), AccountForm.Owners(users), names.Read());
        Approvals = proposed.Approvals(Questions.Group(open.Payments()));
    }
}
