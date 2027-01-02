using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host;

public sealed class AnswerUndo(
    TransactionStore store, RuleStore rules, BudgetStore budget, SavedAnswers answers, SavedBatches batches)
{
    public (bool Done, IReadOnlyList<string> Text) Undo(string key, SavedBatch saved)
    {
        var current = rules.All().Select(rule => rule.Id).ToHashSet();
        var ruled = saved.Rules.Any(made => current.Contains(made.Id));
        var before = store.Payments();
        if (store.UndoAll(saved.AsSaved, saved.Rules, saved.Changed) is null)
            return (false, ["Not undone: somebody changed a payment of this answer after it. Nothing is changed."]);

        batches.Remove(key);
        var now = store.Payments();
        var ids = saved.Changed.Select(one => one.Id).Concat(saved.AsSaved.Select(payment => payment.Id)).ToHashSet();
        var affected = PlacedNow.Changed(before, now).Concat(now.Where(payment => ids.Contains(payment.Id)))
            .DistinctBy(payment => payment.Id).ToList();
        var text = Now(affected, affected.Count);
        if (ruled)
            text[^1] += saved.Rules.Any(EarlierIsBack)
                ? " The earlier rules are back."
                : " The rules of this answer are gone.";

        return (true, text);
    }

    public (bool Done, IReadOnlyList<string> Text) Undo(string key, SavedAnswer saved)
    {
        var ruled = saved.Rule is { } made && rules.All().Any(rule => rule.Id == made.Id);
        var before = store.Payments();
        if (store.Undo(saved.AsSaved, saved.Rule, saved.Paired) is not { } undoneCount)
            return (false, ["Not undone: somebody changed a payment of this answer after it. Nothing is changed."]);

        answers.Remove(key);
        if (saved.Learned is { } learned && !StillDeposits(learned))
            store.ForgetPersonAccount(learned.Number, learned.Person, saved.Earlier);
        var payments = store.Payments();
        var now = payments.ToDictionary(payment => payment.Id);
        var paired = saved.Paired.Select(one => one.Id).ToHashSet();
        var changed = PlacedNow.Changed(before, payments).Where(payment => !paired.Contains(payment.Id));
        var text = Now(Affected(changed, saved.AsSaved, payments), undoneCount);
        if (saved.Paired.Count > 0)
        {
            var differing = saved.Paired.Where(one => !now[one.Id].Parts.SequenceEqual(one.Before))
                .Select(one => now[one.Id]).ToList();
            if (differing.Count > 0)
                text.AddRange(["Some of what changed with it is placed differently now than before.", .. Said(differing)]);
            else
                text.Add("What changed with it is placed as before.");
        }

        if (ruled)
        {
            var rule = EarlierIsBack(saved.Rule!) ? "The earlier rule is back." : "The rule of this answer is gone.";
            if (saved.Paired.Count > 0)
                text.Add(rule);
            else
                text[^1] = $"{text[^1]} {rule}";
        }

        return (true, text);
    }

    private static List<Payment> Affected(
        IEnumerable<Payment> changed, IReadOnlyList<Payment> asSaved, IReadOnlyList<Payment> now) =>
        changed.Concat(asSaved.Select(payment => payment.Id)
                .Join(now, id => id, payment => payment.Id, (_, payment) => payment))
            .DistinctBy(payment => payment.Id).ToList();

    private List<string> Now(IReadOnlyList<Payment> payments, int undone) =>
        payments.Any(payment => payment.Parts.Count > 0)
            ? Said(payments, "Undone: ")
            : [undone == 1
                ? "Undone: 1 payment is a question again."
                : $"Undone: {undone} payments are questions again."];

    private List<string> Said(IReadOnlyList<Payment> payments, string start = "") =>
        PlacedNow.Say(payments, store.Accounts(), budget.Lines())
            .Select((said, index) => $"{(index == 0 ? start : "")}{said}.")
            .ToList();

    private bool EarlierIsBack(MadeRule made)
    {
        var current = rules.All().Select(rule => rule.Id).ToHashSet();
        return made.Replaced.Any(old => current.Contains(old.Rule.Id));
    }

    private bool StillDeposits(PersonAccount learned) => store.Payments().Any(payment =>
        Account.Normalize(payment.Transaction.CounterAccount) == learned.Number
        && payment.Parts.Any(part => part.DepositPerson == learned.Person));
}
