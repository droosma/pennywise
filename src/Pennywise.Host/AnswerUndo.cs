using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host;

public sealed class AnswerUndo(TransactionStore store, RuleStore rules, SavedAnswers answers, SavedBatches batches)
{
    public (bool Done, string Text) Undo(string key, SavedBatch saved)
    {
        var current = rules.All().Select(rule => rule.Id).ToHashSet();
        var ruled = saved.Rules.Any(made => current.Contains(made.Id));
        if (store.UndoAll(saved.AsSaved, saved.Rules) is not { } undone)
            return (false, "Not undone: somebody changed a payment of this answer after it. Nothing is changed.");

        batches.Remove(key);
        var text = undone == 1 ? "Undone: 1 payment is a question again." : $"Undone: {undone} payments are questions again.";
        if (ruled)
            text += saved.Rules.Any(made => made.Replaced.Count > 0)
                ? " The earlier rules are back."
                : " The rules of this answer are gone.";

        return (true, text);
    }

    public (bool Done, string Text) Undo(string key, SavedAnswer saved)
    {
        var ruled = saved.Rule is { } made && rules.All().Any(rule => rule.Id == made.Id);
        if (store.Undo(saved.AsSaved, saved.Rule, saved.Paired) is not { } undoneCount)
            return (false, "Not undone: somebody changed a payment of this answer after it. Nothing is changed.");

        answers.Remove(key);
        if (saved.Learned is { } learned && !StillDeposits(learned))
            store.ForgetPersonAccount(learned.Number, learned.Person, saved.Earlier);
        var text = new List<string>
        {
            undoneCount == 1
                ? "Undone: 1 payment is a question again."
                : $"Undone: {undoneCount} payments are questions again.",
        };
        if (saved.Paired.Count > 0)
            text.Add(Differs(saved.Paired)
                ? "Some of what changed with it is placed differently now than before."
                : "What changed with it is placed as before.");
        if (ruled)
            text.Add(saved.Rule!.Replaced.Count > 0 ? "The earlier rule is back." : "The rule of this answer is gone.");

        return (true, string.Join(' ', text));
    }

    private bool Differs(IReadOnlyList<ChangedParts> paired)
    {
        var now = store.Payments().ToDictionary(payment => payment.Id, payment => payment.Parts);
        return paired.Any(one => !now[one.Id].SequenceEqual(one.Before));
    }

    private bool StillDeposits(PersonAccount learned) => store.Payments().Any(payment =>
        Account.Normalize(payment.Transaction.CounterAccount) == learned.Number
        && payment.Parts.Any(part => part.DepositPerson == learned.Person));
}
