using System.Text.RegularExpressions;

namespace Pennywise.Core;

public sealed record CardTransfer(long PaymentId, long? OtherAccountId);

public sealed record CardPair(long RepaymentId, long PaymentId);

public static partial class CardRepayments
{
    private const int MostDays = 4;
    private const int ShortestNumber = 10;

    public static IReadOnlyList<CardPair> Pairs(IReadOnlyList<Payment> payments, IReadOnlyList<Account> accounts,
        Func<BankTransaction, Placement?>? ruled = null, IReadOnlySet<long>? confirmed = null)
    {
        var cards = Cards(accounts);
        if (cards.Count == 0)
            return [];

        var own = accounts.ToDictionary(account => account.Id, account => Account.Normalize(account.Number));
        var numbers = own.Values.ToHashSet();
        var paid = Paid(payments, cards);
        var mentioned = paid.ToDictionary(payment => payment.Id, payment => Mentioned(payment.Transaction, cards));
        var taken = new HashSet<long>();
        var answered = new HashSet<long>();
        var found = new List<CardPair>();

        var pairs = Repaid(payments, cards)
            .Where(repayment => repayment.Parts is [] or [{ OtherAccountId: not null }])
            .SelectMany(repayment => paid
                .Where(payment => payment.Transaction.Amount == -repayment.Transaction.Amount
                    && Days(payment, repayment) <= MostDays)
                .Select(payment => (Repayment: repayment, Payment: payment, Tier: Tier(payment, repayment))))
            .Where(pair => pair.Tier is not null)
            .OrderBy(pair => pair.Tier)
            .ThenBy(pair => Said(pair.Repayment) is null)
            .ThenBy(pair => Days(pair.Payment, pair.Repayment))
            .ThenBy(pair => pair.Repayment.Transaction.Date)
            .ThenBy(pair => pair.Payment.Transaction.Date)
            .ThenBy(pair => own[pair.Repayment.AccountId], StringComparer.Ordinal)
            .ThenBy(pair => own[pair.Payment.AccountId], StringComparer.Ordinal)
            .ThenBy(pair => pair.Repayment.Transaction.Reference, StringComparer.Ordinal)
            .ThenBy(pair => pair.Payment.Transaction.Reference, StringComparer.Ordinal)
            .ThenBy(pair => pair.Repayment.Id)
            .ThenBy(pair => pair.Payment.Id);
        foreach (var (repayment, payment, _) in pairs)
        {
            if (taken.Contains(payment.Id) || !answered.Add(repayment.Id))
                continue;

            taken.Add(payment.Id);
            found.Add(new CardPair(repayment.Id, payment.Id));
        }

        return found;

        int? Tier(Payment payment, Payment repayment)
        {
            var said = Said(repayment);
            if (said is not null && payment.AccountId != said)
                return null;

            if (!Automatic(payment) && To(payment, repayment.AccountId))
                return 0;
            if (payment.Parts.Any(part => part.SettlementId is not null))
                return null;

            var person = payment.Parts.Any(part => part.UserId is not null);
            if (person && confirmed?.Contains(repayment.Id) != true)
                return null;

            var card = mentioned[payment.Id];
            if (card is not null)
                return card == repayment.AccountId ? 1 : null;

            var stored = payment.Parts.Count > 0
                && !(Automatic(payment) && cards.Any(other => To(payment, other.Id)));
            var byRule = stored ? null : ruled?.Invoke(payment.Transaction);
            if (byRule is Placement.Transfer transfer && transfer.OtherAccountId == repayment.AccountId)
                return 0;

            var counter = Account.Normalize(payment.Transaction.CounterAccount);
            var ofAnotherCompany = OwnAccounts.DirectDebit([payment.Transaction])
                && !CollectedByIng().IsMatch(Text(payment.Transaction));
            if (ofAnotherCompany || numbers.Contains(counter))
                return null;
            if (person)
                return 4;
            if (!stored && byRule is null)
                return 2;
            return said is null ? null : 3;
        }
    }

    public static IReadOnlyList<CardTransfer> Find(IReadOnlyList<Payment> payments, IReadOnlyList<Account> accounts,
        Func<BankTransaction, Placement?>? ruled = null, IReadOnlySet<long>? confirmed = null)
    {
        var cards = Cards(accounts);
        if (cards.Count == 0)
            return [];

        var byId = payments.ToDictionary(payment => payment.Id);
        var cardIds = cards.Select(card => card.Id).ToHashSet();
        var taken = new HashSet<long>();
        var found = new List<CardTransfer>();
        foreach (var pair in Pairs(payments, accounts, ruled, confirmed))
        {
            var (repayment, payment) = (byId[pair.RepaymentId], byId[pair.PaymentId]);
            taken.Add(repayment.Id);
            taken.Add(payment.Id);
            if (!To(repayment, payment.AccountId))
                found.Add(new CardTransfer(repayment.Id, payment.AccountId));
            if (!To(payment, repayment.AccountId))
                found.Add(new CardTransfer(payment.Id, repayment.AccountId));
        }

        var alone = Paid(payments, cards).Where(payment => !taken.Contains(payment.Id)).ToList();
        found.AddRange(alone
            .Where(payment => Mentioned(payment.Transaction, cards) is { } card && !To(payment, card)
                && payment.Parts.All(part => part.UserId is null && part.SettlementId is null))
            .Select(payment => new CardTransfer(payment.Id, Mentioned(payment.Transaction, cards))));
        found.AddRange(alone
            .Where(payment => Mentioned(payment.Transaction, cards) is null && Automatic(payment)
                && cardIds.Any(card => To(payment, card)))
            .Concat(Repaid(payments, cards).Where(repayment => !taken.Contains(repayment.Id) && Automatic(repayment)
                && repayment.Parts[0].OtherAccountId is not null))
            .Select(payment => new CardTransfer(payment.Id, null)));
        return found;
    }

    private static List<Payment> Paid(IReadOnlyList<Payment> payments, List<Account> cards) =>
        payments
            .Where(payment => cards.All(card => card.Id != payment.AccountId) && payment.Transaction.Amount < 0)
            .ToList();

    private static List<Payment> Repaid(IReadOnlyList<Payment> payments, List<Account> cards) =>
        payments
            .Where(payment => cards.Any(card => card.Id == payment.AccountId)
                && IngCardCsv.IsRepayment(payment.Transaction))
            .OrderBy(payment => payment.Transaction.Date)
            .ThenBy(payment => payment.Id)
            .ToList();

    private static long? Said(Payment repayment) =>
        repayment.Parts is [{ UserId: not null } part] ? part.OtherAccountId : null;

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
