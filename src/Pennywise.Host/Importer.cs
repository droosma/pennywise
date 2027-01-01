using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host;

public sealed record Gap(Account Account, Period Without);

public sealed record CardChange(long Id, IReadOnlyList<PlacedPart> Before, IReadOnlyList<PlacedPart> After)
{
    public bool NewTransfer => After is [{ OtherAccountId: not null }] && Before is not [{ OtherAccountId: not null }];

    public bool Released => Before is [{ OtherAccountId: not null }] && After is not [{ OtherAccountId: not null }];
}

public sealed record Imported(
    ImportCounts Counts, IReadOnlyDictionary<long, Placement> Placed, IReadOnlyList<CardChange> Cards);

public sealed class Importer(
    TransactionStore transactions, RuleStore rules, BudgetStore budget, BalanceStore balances)
{
    public event Action? FileImported;

    public Imported Import(IReadOnlyList<BankTransaction> file, string fileName, string userId,
        IReadOnlyList<StatementBalance>? statement = null)
    {
        var counts = transactions.Import(file, fileName, userId, statement);
        var cards = new List<CardChange>();
        var placed = PlaceUnplaced(cards);
        FileImported?.Invoke();
        return new Imported(counts, placed, cards);
    }

    public IReadOnlyDictionary<long, Placement> PlaceUnplaced(List<CardChange>? cards = null)
    {
        var own = transactions.Accounts();
        var known = rules.All();
        var lines = budget.Lines();
        var bills = rules.Bills();
        var months = budget.Calendar();
        var placed = new Dictionary<long, Placement>();
        foreach (var (id, before, after) in transactions.PairCardRepayments())
        {
            cards?.Add(new CardChange(id, before, after));
            if (Automatic(after) is { } placement)
                placed.Add(id, placement);
        }

        foreach (var stored in transactions.Unplaced())
        {
            if (IngCardCsv.IsRepayment(stored.Transaction))
                continue;

            if (Rules.Place(stored.Transaction, own, known, lines, bills, months) is not var (placement, ruleId))
                continue;

            transactions.Place(stored.Id, placement, ruleId is { } id ? new PlacedBy.Rule(id) : new PlacedBy.OwnAccount());
            placed[stored.Id] = placement;
        }

        foreach (var (id, placement) in transactions.PlaceForAccounts(lines, balances.BillsAccount))
            placed[id] = placement;

        return placed;
    }

    private static Placement? Automatic(IReadOnlyList<PlacedPart> parts) => parts switch
    {
        [] => null,
        _ when parts.Any(part => part.UserId is not null) => null,
        [{ OtherAccountId: { } other }] => new Placement.Transfer(other),
        [{ Reason: { } reason }] => new Placement.Outside(reason),
        [{ DepositPerson: { } person, DepositMonth: { } month }] => new Placement.Deposit(person, month),
        _ => new Placement.OnLines(
            parts.Where(part => part.LineId is not null).Select(part => (part.LineId!.Value, part.Amount)).ToList()),
    };

    public IReadOnlyList<Gap> Gaps(IReadOnlyList<IReadOnlyList<BankTransaction>> files)
    {
        var accounts = transactions.Accounts().ToDictionary(account => account.Number);
        var periods = files.SelectMany(file => file.GroupBy(row => row.Account)
            .Select(rows => (rows.Key, Period: new Period(rows.Min(row => row.Date), rows.Max(row => row.Date)))));

        return periods
            .GroupBy(file => file.Key, file => file.Period)
            .SelectMany(group =>
            {
                var account = accounts[group.Key];
                return ImportGap.Among(transactions.Stored(account.Id), group).Select(without => new Gap(account, without));
            })
            .ToList();
    }
}
