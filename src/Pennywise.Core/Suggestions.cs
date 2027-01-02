namespace Pennywise.Core;

public sealed record Suggestion(IReadOnlyList<long> LineIds, string Why);

public sealed class Suggestions
{
    public const string Account = "almost everything of this account";

    private const int FewestOfParty = 2;
    private const int FewestOfAccount = 10;

    private sealed record Placed(string Shop, string Lines, IReadOnlyList<long> LineIds);

    private readonly ILookup<(string Key, bool In), Placed> _parties;
    private readonly ILookup<(long Account, bool In), Placed> _accounts;

    private Suggestions(
        IReadOnlyList<(string? Party, bool In, long Account, Placed Placed)> placed)
    {
        _parties = placed.Where(one => one.Party is not null).ToLookup(one => (one.Party!, one.In), one => one.Placed);
        _accounts = placed.ToLookup(one => (one.Account, one.In), one => one.Placed);
    }

    public static Suggestions Of(IReadOnlyList<Payment> payments) => new(payments
        .Where(payment => payment.Parts.Count > 0 && payment.Parts.All(part =>
            !part.Unknown && part.OtherAccountId is null && part.SettlementId is null && part.DepositPerson is null)
            && (payment.Parts.All(part => part.LineId is null) || payment.Parts.All(part => part.LineId is not null)))
        .Select(payment =>
        {
            var ids = payment.Parts.Select(part => part.LineId).OfType<long>().Distinct().Order().ToList();
            var shop = ShopName.Of(payment.Transaction);
            return (Party(payment.Transaction, shop), payment.Transaction.Amount > 0, payment.AccountId,
                new Placed(shop ?? "", string.Join(',', ids), ids));
        })
        .ToList());

    public Suggestion? For(Question question, IReadOnlyList<BudgetLine> lines)
    {
        var latest = question.Latest.Transaction;
        if (IngCardCsv.IsRepayment(latest))
            return null;

        var party = OfParty(question);
        var top = Top(party);
        if (top is { } often && Clear(often.Times, party.Count, FewestOfParty) && Running(often.LineIds, lines, latest.Date))
            return new Suggestion(often.LineIds, $"{often.Times} of {party.Count} times");

        if (latest.Amount > 0)
            return null;

        var usual = question.Payments.Select(payment => payment.AccountId).Distinct().Select(UsualOf).ToList();
        return usual[0] is { } lineIds
            && usual.All(other => other is not null && other.SequenceEqual(lineIds))
            && party.All(placed => placed.LineIds.SequenceEqual(lineIds))
            && Running(lineIds, lines, latest.Date)
                ? new Suggestion(lineIds, Account)
                : null;
    }

    private IReadOnlyList<long>? UsualOf(long accountId)
    {
        var account = _accounts[(accountId, false)].ToList();
        return Top(account) is { } usual && Clear(usual.Times, account.Count, FewestOfAccount) ? usual.LineIds : null;
    }

    public IReadOnlyList<Suggestion> UsedBy(Question question)
    {
        var party = OfParty(question);
        return party
            .Where(placed => placed.LineIds.Count > 0)
            .GroupBy(placed => placed.Lines)
            .OrderByDescending(used => used.Count())
            .Select(used => new Suggestion(used.First().LineIds,
                party.Count == 1 ? Fits.LastTime : $"{used.Count()} of {party.Count} times"))
            .ToList();
    }

    private List<Placed> OfParty(Question question)
    {
        var latest = question.Latest.Transaction;
        var shop = question.Shop;
        return Party(latest, shop) is { } key
            ? _parties[(key, latest.Amount > 0)].Where(placed => shop is null || ShopName.Same(shop, placed.Shop)).ToList()
            : [];
    }

    private static string? Party(BankTransaction payment, string? shop) =>
        shop is not null ? $"shop:{ShopName.First(shop)}"
        : !string.IsNullOrWhiteSpace(payment.CreditorId) ? $"creditor:{payment.CreditorId.Trim().ToUpperInvariant()}"
        : Core.Account.Normalize(payment.CounterAccount) is { Length: > 0 } number ? $"account:{number}"
        : null;

    private static (int Times, IReadOnlyList<long> LineIds)? Top(IReadOnlyList<Placed> placed) =>
        placed.Count == 0 ? null : placed
            .GroupBy(one => one.Lines)
            .Select(used => (Times: used.Count(), used.First().LineIds))
            .MaxBy(used => used.Times);

    private static bool Clear(int times, int of, int fewest) => times >= fewest && times * 5 >= of * 4;

    private static bool Running(IReadOnlyList<long> ids, IReadOnlyList<BudgetLine> lines, DateOnly date) =>
        ids.Count > 0 && Rules.Running(ids, lines, date)?.Count == ids.Count;
}
