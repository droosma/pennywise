using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Pennywise.Core;
using Pennywise.Data;
using Pennywise.Model;

namespace Pennywise.Host.Pages.Transactions;

[ExpiredForm]
public sealed class ProposalsModel(
    OpenQuestions open, OpenProposals proposed, ProposalStore proposals, TransactionStore store, BudgetStore budget,
    Users users, SavedNotices notices, BankNames names, ProposalVisits visits, SavedAnswers answers, AnswerUndo undo,
    TimeProvider time) : PageModel
{
    private const string Here = "/transacties/voorstellen";

    private const string Changed = "Nothing is saved: this proposal changed. Look at it again.";

    private IReadOnlyDictionary<string, Approval> current = new Dictionary<string, Approval>();

    private HashSet<long> placed = [];

    public ProposalVisit Visit { get; private set; } = null!;

    public string VisitKey { get; private set; } = "";

    public PlacementWords Words { get; private set; } = null!;

    public string? Message { get; private set; }

    public Notice? Notice { get; private set; }

    public (string Key, string Message)? Refused { get; private set; }

    public (string Key, IReadOnlyList<string> Lines)? Divided { get; private set; }

    public string? ModelName => proposed.ModelName;

    public Approval? Current(ProposalItem item) => item.Outcome is null || Undone(item)
        ? current.GetValueOrDefault(item.Key)
        : null;

    public bool Undone(ProposalItem item) =>
        item.Outcome is ProposalOutcome.Else other && answers.Find(other.Id) is null;

    public SavedAnswer? Saved(ProposalItem item) =>
        item.Outcome is ProposalOutcome.Else other ? answers.Find(other.Id) : null;

    public bool Placed(ProposalItem item) => item.Shown.Question.Payments.Any(payment => placed.Contains(payment.Id));

    public string Question(Approval approval) =>
        $"/transacties/vragen?vraag={approval.Question.Latest.Id}&terug={Uri.EscapeDataString($"{Here}?bezoek={VisitKey}")}";

    public void OnGet(string? bezoek, string? melding, string? fout, long? verdeeld)
    {
        if (fout == "verlopen")
            Message = "The page had expired, so nothing is saved. Try again.";
        Look();
        if (visits.Find(bezoek) is { } visit)
        {
            (Visit, VisitKey) = (visit, bezoek!);
            lock (visit)
            {
                (Refused, visit.Refused) = (visit.Refused, null);
                if (answers.Find(melding) is { } saved
                    && visit.Items.FirstOrDefault(item => item.Key == saved.Question) is { } item)
                {
                    item.Outcome = new ProposalOutcome.Else(melding!);
                }

                if (notices.Find(melding) is { } divided && verdeeld is { } bill && placed.Contains(bill)
                    && visit.Items.FirstOrDefault(item => item.Outcome is null
                        && item.Shown.Question.Payments.Any(payment => payment.Id == bill)) is { } billed)
                {
                    if (billed.Shown.Question.Payments.Any(payment => !placed.Contains(payment.Id))
                        && proposals.Stored([billed.Key]).Count == 0)
                    {
                        Restore(billed);
                        Look();
                    }

                    visit.LastDivided = billed.Key;
                    if (current.ContainsKey(billed.Key))
                        Divided = (billed.Key, divided.Lines);
                    else
                        billed.Outcome = new ProposalOutcome.Divided(melding!, divided.Lines);
                }

                foreach (var listed in visit.Items)
                    listed.Shown = Current(listed) ?? listed.Shown;
            }
        }
        else
        {
            Notice = notices.Find(melding);
            Visit = new ProposalVisit(current.Select(found => new ProposalItem(found.Key, found.Value)).ToList());
            VisitKey = visits.Add(Visit);
        }
    }

    public IActionResult OnPostAnswer(string? visit, string? item, string? stamp, string? answer)
    {
        if (visits.Find(visit) is not { } found
            || found.Items.FirstOrDefault(asked => asked.Key == item) is not { } asked
            || answer is not ("yes" or "no"))
            return Old();

        lock (found)
        {
            if (asked.Outcome is not null && !Undone(asked))
                return Back(visit!, asked);

            Look();
            if (!current.TryGetValue(asked.Key, out var approval))
                return Back(visit!, asked);

            if (approval.Stamp != stamp)
            {
                asked.Shown = approval;
                found.Refused = (asked.Key, Changed);
                return Back(visit!, asked);
            }

            asked.Shown = approval;
            var id = Guid.NewGuid().ToString("N");
            if (answer == "no")
            {
                proposals.Decline([asked.Key]);
                asked.Outcome = new ProposalOutcome.No(id);
            }
            else if (store.Answer(approval.Placements, approval.Rule, CurrentUser.From(User)!.Id) is { } saved)
            {
                proposals.Forget(asked.Key);
                var ids = approval.Placements.Select(placement => placement.Id).ToHashSet();
                asked.Outcome = new ProposalOutcome.Yes(
                    id, store.Payments().Where(payment => ids.Contains(payment.Id)).ToList(), saved.Rule);
            }
            else
            {
                found.Refused = (asked.Key, Changed);
                return Back(visit!, asked);
            }

            var all = found.Items.ToList();
            var from = all.IndexOf(asked);
            var next = all.Skip(from + 1).Concat(all.Take(from)).FirstOrDefault(other => Current(other) is not null);
            return Back(visit!, next ?? asked);
        }
    }

    public IActionResult OnPostUndo(string? visit, string? answer)
    {
        if (visits.Find(visit) is not { } found)
            return Old();

        lock (found)
        {
            if (found.Items.FirstOrDefault(item => item.Outcome?.Id == answer) is not { } given)
                return Redirect($"{Here}?bezoek={visit}");

            switch (given.Outcome)
            {
                case ProposalOutcome.No:
                    proposals.Allow(given.Key);
                    break;
                case ProposalOutcome.Yes yes when store.Undo(yes.AsSaved, yes.Rule) is null:
                    found.Refused = (given.Key,
                        "Not undone: somebody changed a payment of this answer after it. Nothing is changed.");
                    return Back(visit!, given);
                case ProposalOutcome.Yes:
                    Restore(given);
                    break;
                case ProposalOutcome.Else other when answers.Find(other.Id) is { } saved:
                    var (done, text) = undo.Undo(other.Id, saved);
                    if (!done)
                    {
                        found.Refused = (given.Key, string.Join(' ', text));
                        return Back(visit!, given);
                    }

                    Restore(given);
                    break;
            }

            given.Outcome = null;
            return Back(visit!, given);
        }
    }

    private void Restore(ProposalItem item)
    {
        if (ModelName is { } model)
            proposals.Save(item.Key, item.Shown.Proposal, model, time.GetUtcNow(), budget.LastLineAddedOrStopped(),
                PaymentPrompt.Language);
    }

    private void Look()
    {
        Words = new PlacementWords(budget.Lines(), store.Accounts(), AccountForm.Owners(users), names.Read());
        current = proposed.Approvals(Questions.Group(open.Payments()))
            .ToDictionary(approval => Questions.Key(approval.Question));
        placed = store.Payments().Where(payment => payment.Parts.Count > 0).Select(payment => payment.Id).ToHashSet();
    }

    private RedirectResult Back(string visit, ProposalItem item) =>
        Redirect($"{Here}?bezoek={visit}#q{item.Key}");

    private RedirectToPageResult Old() => RedirectToPage(new
    {
        melding = notices.Add(Notice.Refused(["This page is old, so nothing is changed. Try again."])),
    });
}
