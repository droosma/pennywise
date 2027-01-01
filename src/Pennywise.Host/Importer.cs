using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host;

public sealed record Gap(Account Account, Period Without);

public sealed record CardChange(long Id, IReadOnlyList<PlacedPart> Before, bool Released)
{
    public bool NewTransfer => !Released && Before is not [{ OtherAccountId: not null }];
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

    public IReadOnlyDictionary<long, Placement> PlaceUnplaced(
        List<CardChange>? cards = null, IReadOnlySet<long>? confirmed = null)
    {
        var own = transactions.Accounts();
        var known = rules.All();
        var lines = budget.Lines();
        var bills = rules.Bills();
        var months = budget.Calendar();
        var placed = new Dictionary<long, Placement>();
        if (own.Any(account => account.Kind == AccountKind.CreditCard))
        {
            var payments = transactions.Payments();
            var before = payments.ToDictionary(payment => payment.Id, payment => payment.Parts);
            foreach (var (id, account) in CardRepayments.Find(payments, own,
                transaction => Rules.Place(transaction, own, known, lines, bills) is not null, confirmed))
            {
                cards?.Add(new CardChange(id, before[id], account is null));
                if (account is not { } other)
                {
                    transactions.Release(id);
                    continue;
                }

                var transfer = new Placement.Transfer(other);
                transactions.Place(id, transfer, new PlacedBy.OwnAccount());
                placed.Add(id, transfer);
            }
        }

        foreach (var stored in transactions.Unplaced())
        {
            if (IngCardCsv.IsRepayment(stored.Transaction))
                continue;

            if (Rules.Place(stored.Transaction, own, known, lines, bills, months) is not var (placement, ruleId))
                continue;

            transactions.Place(stored.Id, placement, ruleId is { } id ? new PlacedBy.Rule(id) : new PlacedBy.OwnAccount());
            placed.Add(stored.Id, placement);
        }

        foreach (var (id, placement) in transactions.PlaceForAccounts(lines, balances.BillsAccount))
            placed.Add(id, placement);

        return placed;
    }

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
