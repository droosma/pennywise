using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Pages.Transactions;

[ExpiredForm]
[RequestFormLimits(ValueCountLimit = 20_000)]
public sealed class TogetherModel(
    TogetherProposals proposals, SettlementStore settlements, TransactionStore store, OpenQuestions open,
    ProposalStore thoughts, SavedSettlements answers, SavedNotices notices,
    BankNames names) : PageModel
{
    private HashSet<string> _unticked = [];

    public TogetherList List { get; private set; } = null!;

    public TogetherWords Words { get; private set; } = null!;

    public SavedTogether? Saved { get; private set; }

    public string? SavedKey { get; private set; }

    public Notice? Notice { get; private set; }

    public string? Message { get; private set; }

    public bool Ticked(Together together) => !_unticked.Contains(Settlements.Key(together));

    public void OnGet(string? melding, string? fout)
    {
        if (answers.Find(melding) is { } saved)
            (Saved, SavedKey) = (saved, melding);
        else
            Notice = notices.Find(melding);
        if (fout == "verlopen")
            Message = "The page had expired. Nothing is saved. Try again.";
        Show();
    }

    public IActionResult OnPost(List<string> shown, List<string> ticked)
    {
        Show();
        var listed = List.ToSettle.ToDictionary(Settlements.Key);
        _unticked = shown.Except(ticked).ToHashSet();
        if (ticked.Any(key => !listed.ContainsKey(key)))
            return Refuse("This list is not the same any more. Nothing is saved. Check the list and try again.");

        var chosen = ticked.Distinct().Select(key => listed[key]).ToList();
        var before = open.Payments();
        var userId = CurrentUser.From(User)!.Id;
        IReadOnlyList<long> groups;
        try
        {
            groups = settlements.Settle(chosen, userId);
        }
        catch (InvalidOperationException refused)
        {
            Show();
            return Refuse(refused.Message);
        }

        var declined = _unticked.Where(listed.ContainsKey).ToList();
        settlements.Decline(declined, userId);

        var waiting = open.Payments().Select(payment => payment.Id).ToHashSet();
        var placed = before.Where(payment => !waiting.Contains(payment.Id)).Select(payment => payment.Id).ToHashSet();
        foreach (var question in Questions.Group(before)
            .Where(question => question.Payments.All(payment => placed.Contains(payment.Id))))
        {
            thoughts.Forget(Questions.Key(question));
        }

        var lines = new List<string>
        {
            chosen.Count == 0 ? "Saved: nothing is settled."
                : $"Saved: {Groups(chosen.Count)} settled, {AnswerPageModel.Count(placed.Count)} placed.",
        };
        if (declined.Count > 0)
            lines.Add(declined.Count == 1
                ? "1 group without a tick: its open payments are questions."
                : $"{declined.Count} groups without a tick: their open payments are questions.");

        return RedirectToPage(new { melding = answers.Add(new SavedTogether(groups, declined, lines)) });
    }

    public IActionResult OnPostUndo(string? key)
    {
        if (answers.Find(key) is not { } saved)
            return RedirectToPage(new
            {
                melding = notices.Add(new Notice(["This can no longer be undone here. Nothing is changed."])),
            });

        foreach (var group in saved.Groups)
            settlements.Undo(group);
        settlements.Allow(saved.Declined);
        answers.Remove(key!);

        return RedirectToPage(new { melding = notices.Add(new Notice(["Undone: the payments are as they were."])) });
    }

    public static string Groups(int count) => count == 1 ? "1 group" : $"{count} groups";

    private PageResult Refuse(string message)
    {
        Message = message;
        return Page();
    }

    private void Show()
    {
        Words = new TogetherWords(store.Accounts(), names.Read());
        List = proposals.Read();
    }
}
