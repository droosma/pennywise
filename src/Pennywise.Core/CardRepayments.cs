using System.Text.RegularExpressions;

namespace Pennywise.Core;

public sealed record CardTransfer(long PaymentId, long? OtherAccountId);

public static partial class CardRepayments
{
    private const int MostDays = 4;
    private const int ShortestNumber = 10;

    public static IReadOnlyList<CardTransfer> Find(IReadOnlyList<Payment> payments, IReadOnlyList<Account> accounts,
        Func<BankTransaction, bool>? ruled = null, IReadOnlySet<long>? confirmed = null)
    {
        var cards = Cards(accounts);
        if (cards.Count == 0)
            return [];

        var own = accounts.ToDictionary(account => Account.Normalize(account.Number), account => account.Id);
        var cardIds = cards.Select(card => card.Id).ToHashSet();
        var paid = payments
            .Where(payment => !cardIds.Contains(payment.AccountId) && payment.Transaction.Amount < 0)
            .ToList();
        var repaid = payments
            .Where(payment => cardIds.Contains(payment.AccountId) && IngCardCsv.IsRepayment(payment.Transaction))
            .OrderBy(payment => payment.Transaction.Date)
            .ThenBy(payment => payment.Id)
            .ToList();
        var mentioned = paid.ToDictionary(payment => payment.Id, payment => Mentioned(payment.Transaction, cards));
        var taken = new HashSet<long>();
        var answered = new HashSet<long>();
        var found = new List<CardTransfer>();

        var pairs = repaid
            .Where(repayment => repayment.Parts is [] or [{ OtherAccountId: not null }])
            .SelectMany(repayment => Near(repayment)
                .Select(payment => (Repayment: repayment, Payment: payment, Tier: Tier(payment, repayment))))
            .Where(pair => pair.Tier is not null)
            .OrderBy(pair => pair.Tier)
            .ThenBy(pair => Days(pair.Payment, pair.Repayment))
            .ThenBy(pair => pair.Repayment.Transaction.Date)
            .ThenBy(pair => pair.Repayment.Id)
            .ThenBy(pair => pair.Payment.Id);
        foreach (var (repayment, payment, _) in pairs)
        {
            if (taken.Contains(payment.Id) || !answered.Add(repayment.Id))
                continue;

            taken.Add(payment.Id);
            if (!To(repayment, payment.AccountId))
                found.Add(new CardTransfer(repayment.Id, payment.AccountId));
            if (!To(payment, repayment.AccountId))
                found.Add(new CardTransfer(payment.Id, repayment.AccountId));
        }

        found.AddRange(paid
            .Where(payment => !taken.Contains(payment.Id) && mentioned[payment.Id] is { } card && !To(payment, card)
                && payment.Parts.All(part => part.UserId is null && part.SettlementId is null))
            .Select(payment => new CardTransfer(payment.Id, mentioned[payment.Id])));
        found.AddRange(paid
            .Where(payment => !taken.Contains(payment.Id) && mentioned[payment.Id] is null && Automatic(payment)
                && cardIds.Any(card => To(payment, card)) && !CollectedByIng().IsMatch(Text(payment.Transaction)))
            .Select(payment => new CardTransfer(payment.Id, null)));
        return found;

        IEnumerable<Payment> Near(Payment repayment) => paid.Where(payment => !taken.Contains(payment.Id)
            && payment.Transaction.Amount == -repayment.Transaction.Amount
            && Days(payment, repayment) <= MostDays);

        int? Tier(Payment payment, Payment repayment)
        {
            var answer = repayment.Parts is [var part] ? part : null;
            var saidByPerson = answer?.UserId is not null;
            var answeredNow = confirmed?.Contains(repayment.Id) == true;
            if (saidByPerson && payment.AccountId != answer!.OtherAccountId)
                return null;
            if (To(payment, repayment.AccountId))
                return !Automatic(payment) ? 0 : mentioned[payment.Id] == repayment.AccountId ? 1 : 2;
            if (payment.Parts.Any(part => part.SettlementId is not null))
                return null;
            if (answer is not null && !answeredNow && payment.Parts.Any(part => part.UserId is not null)
                && (mentioned[payment.Id] is not null || !saidByPerson))
            {
                return null;
            }

            if (mentioned[payment.Id] is { } card)
                return card == repayment.AccountId ? 1 : null;

            var counter = Account.Normalize(payment.Transaction.CounterAccount);
            var ofAnotherCompany = OwnAccounts.DirectDebit([payment.Transaction])
                && !CollectedByIng().IsMatch(Text(payment.Transaction));
            if (ofAnotherCompany || own.ContainsKey(counter))
                return null;
            if (payment.Parts.Count == 0 && ruled?.Invoke(payment.Transaction) != true)
                return 2;
            if (!saidByPerson)
                return null;
            if (payment.Parts.All(part => part.RuleId is not null && part.UserId is null))
                return 3;
            return answeredNow ? 4 : null;
        }
    }

    public static IReadOnlyList<Payment> StillOnLines(IReadOnlyList<Payment> payments, IReadOnlyList<Account> accounts)
    {
        var cards = Cards(accounts);
        var cardIds = cards.Select(card => card.Id).ToHashSet();
        var repaid = payments
            .Where(payment => cardIds.Contains(payment.AccountId) && IngCardCsv.IsRepayment(payment.Transaction))
            .ToList();
        return payments
            .Where(payment => !cardIds.Contains(payment.AccountId) && payment.Transaction.Amount < 0
                && payment.Parts.Any(part => part.LineId is not null && part.UserId is not null)
                && Mentioned(payment.Transaction, cards) is { } card
                && !repaid.Any(repayment => repayment.AccountId == card
                    && repayment.Transaction.Amount == -payment.Transaction.Amount
                    && Days(payment, repayment) <= MostDays))
            .ToList();
    }

    public static bool Concerns(Payment payment, IReadOnlyList<Account> accounts)
    {
        var cards = Cards(accounts);
        return cards.Count > 0 && (IngCardCsv.Kind(payment.Transaction) is CardRow.Refund or CardRow.Repayment
            || payment.Parts.Any(part => cards.Any(card => card.Id == part.OtherAccountId))
            || (payment.Transaction.Amount < 0 && Mentioned(payment.Transaction, cards) is not null));
    }

    private static List<Account> Cards(IReadOnlyList<Account> accounts) =>
        accounts.Where(account => account.Kind == AccountKind.CreditCard).ToList();

    private static long? Mentioned(BankTransaction payment, List<Account> cards)
    {
        var counter = Account.Normalize(payment.CounterAccount);
        var text = Text(payment);
        var numbered = cards.FirstOrDefault(card =>
        {
            var number = Account.Normalize(card.Number);
            return counter == number || (number.Length >= ShortestNumber && number.All(char.IsAsciiDigit)
                && Regex.IsMatch(text, $"(?<![0-9]){number}(?![0-9])"));
        });
        return numbered?.Id ?? (cards is [var only] && CollectedByIng().IsMatch(text) ? only.Id : null);
    }

    private static string Text(BankTransaction payment) => $"{payment.CounterName} {payment.Description}";

    private static bool To(Payment payment, long card) => payment.Parts is [{ OtherAccountId: var other }] && other == card;

    private static bool Automatic(Payment payment) =>
        payment.Parts is [{ UserId: null, RuleId: null, SettlementId: null }];

    private static int Days(Payment one, Payment other) =>
        Math.Abs(one.Transaction.Date.DayNumber - other.Transaction.Date.DayNumber);

    [GeneratedRegex(@"\bIncasso\s+ING\s+credit\s?card\b", RegexOptions.IgnoreCase)]
    private static partial Regex CollectedByIng();
}
