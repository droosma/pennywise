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

    public Proposed List { get; private set; } = null!;

    public TogetherWords Words { get; private set; } = null!;

    public SavedTogether? Saved { get; private set; }

    public string? SavedKey { get; private set; }

    public Notice? Notice { get; private set; }

    public string? Message { get; private set; }

    public bool Ticked(Together together) => !_unticked.Contains(Settlements.Key(together));

    public bool Ticked(PersonDeposits deposits) => !_unticked.Contains(deposits.Key);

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
        var persons = List.Deposits.ToDictionary(deposits => deposits.Key);
        _unticked = shown.Except(ticked).ToHashSet();
        if (ticked.Any(key => !listed.ContainsKey(key) && !persons.ContainsKey(key)))
            return Refuse("This list is not the same any more. Nothing is saved. Check the list and try again.");

        var chosen = ticked.Distinct().Where(listed.ContainsKey).Select(key => listed[key]).ToList();
        var deposits = ticked.Distinct().Where(persons.ContainsKey)
            .SelectMany(key => persons[key].Deposits).ToList();
        var before = open.Payments();
        var userId = CurrentUser.From(User)!.Id;
        var placedDeposits = deposits.Select(deposit => deposit.Payment.Id).ToHashSet();
        if (deposits.Count > 0 && store.Answer(
                deposits.Select(deposit => (deposit.Payment.Id,
                    (Placement)new Placement.Deposit(deposit.Person, deposit.Month))).ToList(), null, userId) is null)
        {
            Show();
            return Refuse("A deposit was placed in the meantime. Nothing is saved. Check the list and try again.");
        }

        var saved = store.Payments().Where(payment => placedDeposits.Contains(payment.Id)).ToList();
        IReadOnlyList<long> groups;
        try
        {
            groups = settlements.Settle(chosen, userId);
        }
        catch (InvalidOperationException refused)
        {
            store.Undo(saved, null);
            Show();
            return Refuse(refused.Message);
        }

        var declinedGroups = _unticked.Where(listed.ContainsKey).ToList();
        var declinedPersons = _unticked.Where(persons.ContainsKey).Select(key => persons[key]).ToList();
        var declined = declinedGroups
            .Concat(declinedPersons.SelectMany(person => person.Deposits)
                .Select(deposit => PersonDeposits.Declined(deposit.Payment.Id)))
            .ToList();
        settlements.Decline(declined, userId);

        var waiting = open.Payments().Select(payment => payment.Id).ToHashSet();
        var placed = before.Where(payment => !waiting.Contains(payment.Id)).Select(payment => payment.Id).ToHashSet();
        foreach (var question in Questions.Group(before)
            .Where(question => question.Payments.All(payment => placed.Contains(payment.Id))))
        {
            thoughts.Forget(Questions.Key(question));
        }

        var done = new List<string>();
        if (chosen.Count > 0)
            done.Add($"{Groups(chosen.Count)} settled");
        if (deposits.Count > 0)
            done.Add(deposits.Count == 1 ? "1 deposit" : $"{deposits.Count} deposits");
        var lines = new List<string>
        {
            done.Count == 0 ? "Saved: nothing is settled."
                : $"Saved: {string.Join(", ", done)}, {AnswerPageModel.Count(placed.Count)} placed.",
        };
        var unticked = declinedGroups.Count + declinedPersons.Count;
        if (unticked > 0)
            lines.Add(unticked == 1
                ? "1 group without a tick: its open payments are questions."
                : $"{unticked} groups without a tick: their open payments are questions.");

        return RedirectToPage(new { melding = answers.Add(new SavedTogether(groups, declined, lines, saved)) });
    }

    public IActionResult OnPostUndo(string? key)
    {
        if (answers.Find(key) is not { } saved)
            return RedirectToPage(new
            {
                melding = notices.Add(new Notice(["This can no longer be undone here. Nothing is changed."])),
            });

        if (saved.Deposits.Count > 0 && store.Undo(saved.Deposits, null) is null)
            return RedirectToPage(new
            {
                melding = notices.Add(new Notice(["Not undone: somebody changed a deposit after it. Nothing is changed."])),
            });

        foreach (var group in saved.Groups)
            settlements.Undo(group);
        settlements.Allow(saved.Declined);
        answers.Remove(key!);

        return RedirectToPage(new { melding = notices.Add(new Notice(["Undone: the payments are as they were."])) });
    }

    public static string Groups(int count) => count == 1 ? "1 group" : $"{count} groups";

    public static string Sentence(PersonDeposits person)
    {
        var (first, last) = (person.Deposits[0].Month, person.Deposits[^1].Month);
        var count = person.Deposits.Count == 1 ? "1 deposit" : $"{person.Deposits.Count} deposits";
        var period = first == last ? Dutch.Month(first.Month)
            : first.Year == last.Year ? $"{Dutch.Month(first.Month)} to {Dutch.Month(last.Month)}"
            : $"{Dutch.MonthYear(first)} to {Dutch.MonthYear(last)}";
        return $"{person.Person}: {count}, {period}";
    }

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
