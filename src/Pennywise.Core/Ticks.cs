namespace Pennywise.Core;

public static class Ticks
{
    public static bool Keeps(Payment payment) =>
        payment.Parts.Count > 1 || payment.Parts.Any(part => part.Unknown || part.OtherAccountId is not null
            || part.DepositPerson is not null || part.SettlementId is not null || part.Event is not null);

    public static IReadOnlyList<Question> Groups(
        IReadOnlyList<OpenPayment> chosen, IReadOnlyList<Question> open, IReadOnlyList<OpenPayment> unplaced, bool every)
    {
        var wanted = chosen.Select(payment => payment.Id).ToHashSet();
        var groups = new List<Question>();
        foreach (var question in open)
        {
            var members = question.Payments.Where(payment => wanted.Remove(payment.Id)).ToList();
            if (members.Count == question.Payments.Count)
                groups.Add(question);
            else if (members.Count > 0)
                groups.Add(new Question(members, every ? question.Conditions : null));
        }

        groups.AddRange(Questions.Group(chosen.Where(payment => wanted.Contains(payment.Id)), unplaced)
            .Select(question => every ? question : question with { Conditions = null }));
        return groups;
    }
}
