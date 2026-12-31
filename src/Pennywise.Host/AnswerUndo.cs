using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host;

public sealed class AnswerUndo(TransactionStore store, RuleStore rules, SavedAnswers answers)
{
    public (bool Done, string Text) Undo(string key, SavedAnswer saved)
    {
        var ruled = saved.Rule is { } made && rules.All().Any(rule => rule.Id == made.Id);
        if (store.Undo(saved.AsSaved, saved.Rule) is not { } undoneCount)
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
        if (ruled)
            text.Add(saved.Rule!.Replaced.Count > 0 ? "The earlier rule is back." : "The rule of this answer is gone.");

        return (true, string.Join(' ', text));
    }

    private bool StillDeposits(PersonAccount learned) => store.Payments().Any(payment =>
        Account.Normalize(payment.Transaction.CounterAccount) == learned.Number
        && payment.Parts.Any(part => part.DepositPerson == learned.Person));
}
