using System.Globalization;
using Microsoft.Data.Sqlite;
using Pennywise.Core;
using static Pennywise.Data.Sql;

namespace Pennywise.Data;

public sealed record ImportCounts(
    IReadOnlyList<StoredTransaction> Added, IReadOnlyList<BankTransaction> AlreadyKnown, IReadOnlyList<BankTransaction> Changed)
{
    public int New => Added.Count;

    public int Known => AlreadyKnown.Count;
}

public abstract record PlacedBy
{
    private PlacedBy()
    {
    }

    public sealed record Person(string UserId) : PlacedBy;

    public sealed record Rule(long RuleId) : PlacedBy;

    public sealed record OwnAccount : PlacedBy;
}

public sealed record ReplacedRule(Rule Rule, string UserId, string CreatedAt)
{
    public string? AccountNumber { get; init; }
}

public sealed record MadeRule(long Id, IReadOnlyList<ReplacedRule> Replaced);

public sealed record Answered(MadeRule? Rule, IReadOnlyList<ChangedParts> Paired);

public sealed record ChangedParts(long Id, IReadOnlyList<PlacedPart> Before, IReadOnlyList<PlacedPart> After)
{
    public IReadOnlyList<long> Rules { get; init; } = [];

    public IReadOnlyDictionary<long, string> Accounts { get; init; } = new Dictionary<long, string>();
}

public sealed record Ticked(
    IReadOnlyList<ChangedParts> Changed, IReadOnlyList<ChangedParts> Paired, IReadOnlyList<MadeRule> Rules);

public sealed record SaidFor(long PaymentId, IReadOnlyList<ChangedParts> Changed, MadeRule? Rule);

public sealed record Correction(
    MadeRule? Rule, bool Reversible, IReadOnlyList<long> PlacedBy, IReadOnlyList<ChangedParts> Paired)
{
    public IReadOnlyDictionary<long, string> Accounts { get; init; } = new Dictionary<long, string>();
}

public enum PutBackResult { Done, Changed, RuleRemoved }

public sealed partial class TransactionStore(Database database)
{
    private const string WasUnplaced = "unplaced";
    private const string WasWithoutAccount = "no-account";

    public event Action? Written;

    public IReadOnlyList<Account> Accounts()
    {
        using var connection = database.Open();
        return ReadAccounts(connection, null);
    }

    public long AddAccount(string number, string name, AccountKind kind, string owner) => WriteBesideParts((connection, transaction) =>
    {
        if (ReadAccounts(connection, transaction).Any(account => account.Number == number))
            throw new InvalidOperationException($"Account {number} is already known.");

        return Add(connection, transaction, number, name, kind, owner);
    });

    public void ChangeAccount(long id, string name, AccountKind kind, string owner) => Write((connection, transaction) =>
    {
        var old = ReadAccounts(connection, transaction).Single(account => account.Id == id);
        Execute(connection, transaction, "UPDATE account SET name = $name, kind = $kind, owner = $owner WHERE id = $id",
            ("$name", name), ("$kind", kind.ToString()), ("$owner", owner), ("$id", id));
        if (old.Kind != kind && kind == AccountKind.Bills)
            MakeBillsAccount(connection, transaction, id);
        else if (old.Kind != kind)
            Execute(connection, transaction,
                "UPDATE pot_setting SET bills_account_id = NULL WHERE bills_account_id = $id", ("$id", id));

        return id;
    });

    public void ChooseBillsAccount(long id) => Write((connection, transaction) =>
    {
        MakeBillsAccount(connection, transaction, id);
        return id;
    });

    public bool RemoveAccount(long id, string userId) => Write((connection, transaction) =>
    {
        var account = ReadAccounts(connection, transaction).SingleOrDefault(account => account.Id == id);
        using var history = Command(connection, transaction,
            "SELECT EXISTS (SELECT 1 FROM bank_transaction WHERE account_id = $id) " +
            "OR EXISTS (SELECT 1 FROM balance WHERE account_id = $id)", ("$id", id));
        if (account is null || (long)history.ExecuteScalar()! != 0)
            return false;

        SettlementStore.TakeApartAll(connection, transaction,
            "SELECT transaction_id FROM allocation WHERE other_account_id = $id", ("$id", id));
        Execute(connection, transaction, "DELETE FROM paid_with WHERE account_id = $id", ("$id", id));
        Execute(connection, transaction, "DELETE FROM allocation WHERE transaction_id IN " +
            "(SELECT transaction_id FROM allocation WHERE other_account_id = $id)", ("$id", id));
        Execute(connection, transaction, "DELETE FROM rule WHERE other_account_id = $id", ("$id", id));
        DeletePurpose(connection, transaction, id);
        Execute(connection, transaction, "DELETE FROM timeline_hidden WHERE account_id = $id", ("$id", id));
        Execute(connection, transaction,
            "UPDATE pot_setting SET bills_account_id = NULL WHERE bills_account_id = $id", ("$id", id));
        Execute(connection, transaction, "DELETE FROM card_number WHERE account_id = $id", ("$id", id));
        Execute(connection, transaction, "DELETE FROM saved_in WHERE account_id = $id", ("$id", id));
        Execute(connection, transaction, "DELETE FROM account WHERE id = $id", ("$id", id));
        NotOwn(connection, transaction, account.Number, userId);
        return true;
    });

    public IReadOnlyDictionary<string, long> CardNumbers()
    {
        using var connection = database.Open();
        using var command = Command(connection, null, "SELECT number, account_id FROM card_number");
        using var reader = command.ExecuteReader();
        var numbers = new Dictionary<string, long>();
        while (reader.Read())
            numbers.Add(reader.GetString(0), reader.GetInt64(1));

        return numbers;
    }

    public void KeepCardNumbers(long accountId, IReadOnlyList<string> numbers) => WriteBesideParts((connection, transaction) =>
    {
        foreach (var number in numbers)
            Execute(connection, transaction, "INSERT OR IGNORE INTO card_number(number, account_id) VALUES ($number, $id)",
                ("$number", number), ("$id", accountId));

        return accountId;
    });

    public IReadOnlyList<PersonAccount> PersonAccounts()
    {
        using var connection = database.Open();
        using var command = Command(connection, null, "SELECT number, person FROM person_account ORDER BY number");
        using var reader = command.ExecuteReader();
        var accounts = new List<PersonAccount>();
        while (reader.Read())
            accounts.Add(new PersonAccount(reader.GetString(0), reader.GetString(1)));

        return accounts;
    }

    public void KeepPersonAccount(string number, string person, string userId) => WriteBesideParts((connection, transaction) =>
    {
        var normalized = Account.Normalize(number);
        if (normalized.Length == 0)
            throw new ArgumentException("A person needs an account number.", nameof(number));
        RequirePerson(person, nameof(person));
        if (ReadAccounts(connection, transaction).Any(account => Account.Normalize(account.Number) == normalized))
            throw new InvalidOperationException($"Account {normalized} is an own account.");

        Execute(connection, transaction,
            "INSERT INTO person_account(number, person, user_id, answered_at) " +
            "VALUES ($number, $person, $user, strftime('%Y-%m-%dT%H:%M:%SZ', 'now')) " +
            "ON CONFLICT(number) DO UPDATE SET person = $person, user_id = $user, answered_at = excluded.answered_at",
            ("$number", normalized), ("$person", person), ("$user", userId));
        NotOwn(connection, transaction, normalized, userId);
        return true;
    });

    public void ForgetPersonAccount(string number, string person, string? earlier) => WriteBesideParts((connection, transaction) =>
    {
        Execute(connection, transaction,
            earlier is null
                ? "DELETE FROM person_account WHERE number = $number AND person = $person"
                : "UPDATE person_account SET person = $earlier WHERE number = $number AND person = $person",
            ("$number", Account.Normalize(number)), ("$person", person), ("$earlier", earlier));
        return true;
    });

    public IReadOnlySet<string> NotOwnAccounts()
    {
        using var connection = database.Open();
        using var command = Command(connection, null, "SELECT number FROM not_own_account");
        using var reader = command.ExecuteReader();
        var numbers = new HashSet<string>();
        while (reader.Read())
            numbers.Add(reader.GetString(0));

        return numbers;
    }

    public IReadOnlyDictionary<string, string> PartyNames()
    {
        using var connection = database.Open();
        using var command = Command(connection, null, "SELECT party_key, name FROM party_name");
        using var reader = command.ExecuteReader();
        var names = new Dictionary<string, string>();
        while (reader.Read())
            names.Add(reader.GetString(0), reader.GetString(1));

        return names;
    }

    public void NameParty(string key, string name) => WriteBesideParts((connection, transaction) =>
    {
        using var command = Command(connection, transaction,
            name.Length == 0
                ? "DELETE FROM party_name WHERE party_key = $key"
                : "INSERT INTO party_name(party_key, name) VALUES ($key, $name) " +
                  "ON CONFLICT(party_key) DO UPDATE SET name = excluded.name",
            ("$key", key), ("$name", name));
        return command.ExecuteNonQuery();
    });

    public IReadOnlyDictionary<string, string> FamiliarNames()
    {
        using var connection = database.Open();
        using var command = Command(connection, null, "SELECT number, name FROM familiar_account");
        using var reader = command.ExecuteReader();
        var names = new Dictionary<string, string>();
        while (reader.Read())
            names.Add(reader.GetString(0), reader.GetString(1));

        return names;
    }

    public void NameFamiliarAccount(string number, string name, string userId) => WriteBesideParts((connection, transaction) =>
    {
        using var command = Command(connection, transaction,
            name.Length == 0
                ? "DELETE FROM familiar_account WHERE number = $number"
                : "INSERT INTO familiar_account(number, name, user_id, named_at) " +
                  "VALUES ($number, $name, $user, strftime('%Y-%m-%dT%H:%M:%SZ', 'now')) " +
                  "ON CONFLICT(number) DO UPDATE SET name = $name, user_id = $user, named_at = excluded.named_at",
            ("$number", Account.Normalize(number)), ("$name", name), ("$user", userId));
        return command.ExecuteNonQuery();
    });

    public IReadOnlyList<long> ConfirmOwnAccounts(
        IReadOnlyList<(string Number, string Name, AccountKind Kind, string Owner)> own, IReadOnlyList<string> notOwn,
        string userId) => WriteBesideParts((connection, transaction) =>
    {
        var known = ReadAccounts(connection, transaction).Select(account => account.Number).ToHashSet();
        var added = own
            .Where(account => !known.Contains(account.Number))
            .Select(account => Add(connection, transaction, account.Number, account.Name, account.Kind, account.Owner))
            .ToList();
        foreach (var number in notOwn.Where(number => !known.Contains(number)))
            NotOwn(connection, transaction, number, userId);

        return added;
    });

    public ImportCounts Import(IReadOnlyList<BankTransaction> transactions, string fileName, string userId,
        IReadOnlyList<StatementBalance>? balances = null) =>
        WriteBesideParts((connection, transaction) =>
        {
            var accounts = ReadAccounts(connection, transaction).ToDictionary(account => account.Number, account => account.Id);
            var unknown = transactions.Select(row => row.Account).Where(number => !accounts.ContainsKey(number)).Distinct().ToList();
            if (unknown.Count > 0)
                throw new InvalidOperationException(
                    $"Nothing is imported from {fileName}. Add these accounts first: {string.Join(", ", unknown)}.");

            foreach (var number in transactions.Select(row => row.Account).Distinct())
                Execute(connection, transaction,
                    "INSERT OR IGNORE INTO statement_period(account_id, first_date, last_date) VALUES ($account, $first, $last)",
                    ("$account", accounts[number]), ("$first", Text(transactions.Min(row => row.Date))),
                    ("$last", Text(transactions.Max(row => row.Date))));

            long? importId = null;
            var added = new List<StoredTransaction>();
            var known = new List<BankTransaction>();
            var changed = new List<BankTransaction>();
            foreach (var row in transactions)
            {
                var account = accounts[row.Account];
                var cents = Cents(row.Amount);
                switch (Same(connection, transaction, account, row, cents))
                {
                    case true:
                        known.Add(row);
                        break;
                    case false:
                        changed.Add(row);
                        break;
                    default:
                        importId ??= Insert(connection, transaction,
                            "INSERT INTO import_file(name, user_id, imported_at) " +
                            "VALUES ($name, $user, strftime('%Y-%m-%dT%H:%M:%SZ', 'now'))",
                            ("$name", fileName), ("$user", userId));
                        var id = Insert(connection, transaction,
                            "INSERT INTO bank_transaction(account_id, reference, date, cents, counter_account, counter_name, " +
                            "method, description, mandate, creditor_id, import_id) VALUES ($account, $reference, $date, $cents, " +
                            "$counterAccount, $counterName, $method, $description, $mandate, $creditor, $import)",
                            ("$account", account), ("$reference", row.Reference), ("$date", Text(row.Date)), ("$cents", cents),
                            ("$counterAccount", row.CounterAccount), ("$counterName", row.CounterName), ("$method", row.Method),
                            ("$description", row.Description), ("$mandate", row.Mandate), ("$creditor", row.CreditorId),
                            ("$import", importId));
                        added.Add(new StoredTransaction(id, account, row));
                        break;
                }
            }

            var newest = (balances ?? []).GroupBy(balance => balance.Account)
                .ToDictionary(account => account.Key, account => account.Max(balance => balance.Date));
            var inFile = transactions.CountBy(row => (row.Account, row.Date)).ToDictionary();
            foreach (var balance in balances ?? [])
                KeepStatementBalance(connection, transaction, accounts[balance.Account], balance,
                    inFile[(balance.Account, balance.Date)], balance.Date == newest[balance.Account], userId);

            return new ImportCounts(added, known, changed);
        });

    public void Place(long transactionId, Placement placement, PlacedBy by) => Write((connection, transaction) =>
    {
        Place(connection, transaction, transactionId, placement, by);
        return transactionId;
    });

    public IReadOnlyList<ChangedParts> PairCardRepayments() => WriteAndPair((_, _) => true).Paired;

    internal static void PairAndCommit(SqliteConnection connection, SqliteTransaction transaction)
    {
        Pair(connection, transaction, null, RuleIds(connection, transaction));
        transaction.Commit();
    }

    private static HashSet<long> RuleIds(SqliteConnection connection, SqliteTransaction transaction) =>
        RuleStore.All(connection, transaction).Select(rule => rule.Id).ToHashSet();

    private static List<ChangedParts> Pair(SqliteConnection connection, SqliteTransaction transaction,
        IReadOnlySet<long>? confirmed, IReadOnlySet<long> rules)
    {
        var own = ReadAccounts(connection, transaction);
        if (own.All(account => account.Kind != AccountKind.CreditCard))
            return [];

        var unanswered = ReadWithoutAnswer(connection, transaction);
        var before = new Dictionary<long, IReadOnlyList<PlacedPart>>();
        if (confirmed is not null)
            Apply(confirmed);
        Apply(null);

        return before
            .Select(one => new ChangedParts(one.Key, one.Value, Parts(connection, transaction, one.Key)[one.Key].ToList())
            {
                Rules = one.Value.Select(part => part.RuleId).OfType<long>().Where(rules.Contains).ToList(),
                Accounts = Numbers(own),
            })
            .Where(one => !one.Before.SequenceEqual(one.After))
            .ToList();

        void Apply(IReadOnlySet<long>? answeredNow)
        {
            var held = ReadEvents(connection, transaction).SelectMany(one => one.Members).ToHashSet();
            var payments = AsStored(connection, transaction).Where(payment => !held.Contains(payment.Id)).ToList();
            var byId = payments.ToDictionary(payment => payment.Id);
            foreach (var (id, account) in CardRepayments.Find(payments, own,
                row => unanswered.Place(row)?.Placement, answeredNow))
            {
                before.TryAdd(id, byId[id].Parts);
                if (account is { } other)
                {
                    Place(connection, transaction, id, new Placement.Transfer(other), new PlacedBy.OwnAccount());
                    continue;
                }

                Unplace(connection, transaction, id);
                if (unanswered.Place(byId[id].Transaction) is { } found)
                    PlaceByItself(connection, transaction, id, byId[id].AccountId, found);
            }
        }
    }

    public Answered? Answer(IReadOnlyList<(long TransactionId, Placement Placement)> answers, Rule? rule, string userId) =>
        Answer([(answers, rule)], userId)?[0];

    public IReadOnlyList<Answered>? Answer(
        IReadOnlyList<(IReadOnlyList<(long TransactionId, Placement Placement)> Answers, Rule? Rule)> groups, string userId)
    {
        var ids = groups.SelectMany(group => group.Answers).Select(answer => answer.TransactionId).ToHashSet();
        var (made, paired) = WriteAndPair<List<MadeRule?>?>((connection, transaction) =>
        {
            foreach (var (transactionId, _) in groups.SelectMany(group => group.Answers))
            {
                using var placed = Command(connection, transaction,
                    "SELECT (SELECT count(*) FROM allocation WHERE transaction_id = $id) + " +
                    "(SELECT count(*) FROM event_member WHERE transaction_id = $id)", ("$id", transactionId));
                if ((long)placed.ExecuteScalar()! > 0)
                    return null;
            }

            var made = new List<MadeRule?>();
            foreach (var (answers, rule) in groups)
            {
                foreach (var (transactionId, placement) in answers)
                    Place(connection, transaction, transactionId, placement, new PlacedBy.Person(userId));

                made.Add(rule is null ? null : Replace(connection, transaction, rule, userId));
            }

            return made;
        }, result => result is null ? null : ids);

        var others = paired.Where(one => !ids.Contains(one.Id)).ToList();
        return made?.Select(rule => new Answered(rule, others)).ToList();
    }

    public Ticked PlaceTicked(IReadOnlyList<(Payment Seen, Placement Placement)> answers,
        IReadOnlyList<(Rule Rule, IReadOnlyList<long> Ids)> rules, string userId)
    {
        var placed = new HashSet<long>();
        var (ticked, paired) = WriteAndPair((connection, transaction) =>
        {
            var accounts = Numbers(ReadAccounts(connection, transaction));
            var changed = new List<ChangedParts>();
            foreach (var (seen, placement) in answers)
            {
                var now = Parts(connection, transaction, seen.Id)[seen.Id].ToList();
                using var settled = Command(connection, transaction,
                    "SELECT count(*) FROM settlement_member WHERE transaction_id = $id", ("$id", seen.Id));
                if (!now.SequenceEqual(seen.Parts) || (long)settled.ExecuteScalar()! > 0)
                    continue;

                var ruled = RulesOf(connection, transaction, seen);
                Place(connection, transaction, seen.Id, placement, new PlacedBy.Person(userId));
                placed.Add(seen.Id);
                changed.Add(new ChangedParts(seen.Id, seen.Parts, []) { Rules = ruled, Accounts = accounts });
            }

            var made = rules.Where(rule => rule.Ids.Any(placed.Contains))
                .Select(rule => Replace(connection, transaction, rule.Rule, userId))
                .ToList();
            return new Ticked(changed, [], made);
        }, _ => placed);

        return ticked with { Paired = paired.Where(one => !placed.Contains(one.Id)).ToList() };
    }

    public IReadOnlyList<Linked> Linked()
    {
        using var connection = database.Open();
        using var command = Command(connection, null,
            "SELECT transaction_id, transfer_id, account_id FROM paid_with ORDER BY transaction_id, transfer_id");
        using var reader = command.ExecuteReader();
        var linked = new List<Linked>();
        while (reader.Read())
            linked.Add(new Linked(reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2)));

        return linked;
    }

    public SaidFor? SayWhatFor(Moved moved, Placement? placement, Rule? rule, string userId) =>
        Write<SaidFor?>((connection, transaction) =>
        {
            var id = moved.Payment.Id;
            var ids = moved.Transfers.Select(transfer => transfer.Payment.Id).Prepend(id).ToList();
            var before = ids.ToDictionary(one => one, one => Parts(connection, transaction, one)[one].ToList());
            using (var known = Command(connection, transaction,
                "SELECT count(*) FROM paid_with WHERE transaction_id = $id", ("$id", id)))
            {
                var waiting = moved.Earlier
                    ? before[id] is [{ LineId: null, SettlementId: not null }]
                    : before[id].Count == 0 && placement is not null;
                if ((long)known.ExecuteScalar()! > 0 || !waiting)
                    return null;
            }

            var was = moved.Transfers.ToDictionary(
                transfer => transfer.Payment.Id,
                transfer => TransferWas(connection, transaction, transfer.Payment.Id)
                    ?? (before[transfer.Payment.Id] is [] ? WasUnplaced
                        : before[transfer.Payment.Id].Any(IsBare) ? WasWithoutAccount
                        : null));

            if (placement is not null)
            {
                foreach (var (transfer, account) in moved.Transfers)
                {
                    if (before[transfer.Id].Count == 0)
                        Place(connection, transaction, transfer.Id, new Placement.Transfer(account), new PlacedBy.OwnAccount());
                    else
                        Execute(connection, transaction,
                            "UPDATE allocation SET other_account_id = $account " +
                            "WHERE transaction_id = $id AND line_id IS NULL AND outside_reason IS NULL " +
                            "AND other_account_id IS NULL AND deposit_person IS NULL",
                            ("$account", account), ("$id", transfer.Id));
                }

                Unplace(connection, transaction, id);
                Place(connection, transaction, id, placement, new PlacedBy.Person(userId));
            }

            foreach (var (transfer, account) in moved.Transfers)
                Insert(connection, transaction,
                    "INSERT INTO paid_with(transaction_id, transfer_id, account_id, user_id, answered_at, transfer_was) " +
                    "VALUES ($id, $transfer, $account, $user, strftime('%Y-%m-%dT%H:%M:%SZ', 'now'), $was)",
                    ("$id", id), ("$transfer", transfer.Id), ("$account", account), ("$user", userId),
                    ("$was", was[transfer.Id]));

            var made = rule is null ? null : Replace(connection, transaction, rule, userId);
            return new SaidFor(id, ids
                .Select(one => new ChangedParts(one, before[one], Parts(connection, transaction, one)[one].ToList()))
                .ToList(), made);
        });

    public bool TakeBack(SaidFor said) => Write((connection, transaction) =>
    {
        var paidFrom = PaidFrom(connection, transaction, said.PaymentId);
        foreach (var one in said.Changed)
        {
            var now = Parts(connection, transaction, one.Id)[one.Id].ToList();
            var account = paidFrom.GetValueOrDefault(one.Id);
            if (!now.SequenceEqual(one.After) && !now.SequenceEqual(one.After.Select(part =>
                    account is not null && IsBare(part) ? part with { OtherAccountId = account } : part)))
                return false;
        }

        var transfers = said.Changed.Where(one => one.Id != said.PaymentId)
            .Select(one => (one.Id, Was: TransferWas(connection, transaction, one.Id)))
            .ToList();
        Execute(connection, transaction, "DELETE FROM paid_with WHERE transaction_id = $id", ("$id", said.PaymentId));
        foreach (var one in said.Changed.Where(one => one.Id == said.PaymentId && !one.Before.SequenceEqual(one.After)))
        {
            Unplace(connection, transaction, one.Id);
            foreach (var part in one.Before)
                Keep(connection, transaction, one.Id, part);
        }

        foreach (var (id, was) in transfers)
        {
            using var others = Command(connection, transaction,
                "SELECT count(*) FROM paid_with WHERE transfer_id = $id", ("$id", id));
            if ((long)others.ExecuteScalar()! > 0)
                continue;

            if (was == WasUnplaced)
                Unplace(connection, transaction, id);
            else if (was == WasWithoutAccount)
                Execute(connection, transaction,
                    "UPDATE allocation SET other_account_id = NULL " +
                    "WHERE transaction_id = $id AND settlement_id IS NOT NULL", ("$id", id));
        }

        if (said.Rule is not null)
            TakeBack(connection, transaction, said.Rule);

        return true;
    });

    private static bool IsBare(PlacedPart part) =>
        part is { LineId: null, Reason: null, OtherAccountId: null, DepositPerson: null };

    private static Dictionary<long, long?> PaidFrom(SqliteConnection connection, SqliteTransaction transaction, long paymentId)
    {
        using var command = Command(connection, transaction,
            "SELECT transfer_id, account_id FROM paid_with WHERE transaction_id = $id", ("$id", paymentId));
        using var reader = command.ExecuteReader();
        var accounts = new Dictionary<long, long?>();
        while (reader.Read())
            accounts.Add(reader.GetInt64(0), reader.GetInt64(1));

        return accounts;
    }

    private static string? TransferWas(SqliteConnection connection, SqliteTransaction transaction, long transferId)
    {
        using var command = Command(connection, transaction,
            "SELECT max(transfer_was) FROM paid_with WHERE transfer_id = $id", ("$id", transferId));
        return command.ExecuteScalar() as string;
    }

    public int? Undo(IReadOnlyList<Payment> asSaved, MadeRule? rule, IReadOnlyList<ChangedParts>? paired = null) =>
        UndoAll(asSaved, rule is null ? [] : [rule], paired);

    public int? UndoAll(IReadOnlyList<Payment> asSaved, IReadOnlyList<MadeRule> rules,
        IReadOnlyList<ChangedParts>? paired = null) => Write<int?>((connection, transaction) =>
    {
        if (!Unchanged(connection, transaction, asSaved) || !Unchanged(connection, transaction, paired ?? []))
            return null;

        foreach (var payment in asSaved)
        {
            SettlementStore.TakeApartAll(connection, transaction, "$id", ("$id", payment.Id));
            Unplace(connection, transaction, payment.Id);
            Execute(connection, transaction, "DELETE FROM paid_with WHERE transaction_id = $id", ("$id", payment.Id));
        }

        var others = rules.Reverse().Sum(rule => TakeBack(connection, transaction, rule));
        Restore(connection, transaction, paired ?? []);
        return asSaved.Count + others;
    });

    private static bool Unchanged(SqliteConnection connection, SqliteTransaction transaction,
        IReadOnlyList<ChangedParts> changed) =>
        changed.All(one => Parts(connection, transaction, one.Id)[one.Id].SequenceEqual(one.After));

    private static void Restore(SqliteConnection connection, SqliteTransaction transaction,
        IReadOnlyList<ChangedParts> changed)
    {
        foreach (var one in changed)
            Restore(connection, transaction, one.Id, one.Before, one.Rules, one.Accounts);
    }

    private static void Restore(SqliteConnection connection, SqliteTransaction transaction, long transactionId,
        IReadOnlyList<PlacedPart> before, IReadOnlyList<long> ruled, IReadOnlyDictionary<long, string> numbers)
    {
        Unplace(connection, transaction, transactionId);
        var rules = RuleIds(connection, transaction);
        var account = Payment(connection, transaction, transactionId).AccountId;
        var lines = ReadPurposes(connection, transaction)
            .Where(purpose => purpose.AccountId == account && purpose.Shops == ShopsAnswer.All)
            .SelectMany(purpose => purpose.LineIds)
            .ToHashSet();
        var accounts = Numbers(ReadAccounts(connection, transaction));
        if (before.Any(part => (part.OtherAccountId is { } other && !Same(accounts, other, numbers.GetValueOrDefault(other)))
            || (part.RuleId is { } rule && ruled.Contains(rule) && !rules.Contains(rule))
            || (part.ByPurpose && !lines.Contains(part.LineId!.Value))))
            return;

        foreach (var part in before)
            Keep(connection, transaction, transactionId, part);
    }

    private static Dictionary<long, string> Numbers(IReadOnlyList<Account> accounts) =>
        accounts.ToDictionary(account => account.Id, account => account.Number);

    private static bool Same(IReadOnlyDictionary<long, string> accounts, long id, string? number) =>
        accounts.TryGetValue(id, out var now) && now == number;

    public bool PlaceAgain(IReadOnlyList<Payment> asSaved,
        IReadOnlyList<(long TransactionId, Placement Placement)> answers, string userId) => Write((connection, transaction) =>
    {
        if (!Unchanged(connection, transaction, asSaved))
            return false;

        foreach (var (transactionId, placement) in answers)
            Place(connection, transaction, transactionId, placement, new PlacedBy.Person(userId));

        return true;
    });

    public MadeRule? SayWhatIsInIt(long transactionId, IReadOnlyList<BillPart> parts, DateOnly? from, string userId) =>
        Write((connection, transaction) =>
        {
            var payment = Transactions(connection, transaction, "").SingleOrDefault(stored => stored.Id == transactionId)
                ?.Transaction ?? throw new ArgumentException($"There is no transaction {transactionId}.", nameof(transactionId));
            if (payment.Amount >= 0)
                throw new ArgumentException("Only a payment that went out has parts.", nameof(transactionId));
            if (parts.Count == 0 || parts.Any(part => part.Amount == 0m)
                || parts.Select(part => part.LineId).Distinct().Count() != parts.Count)
                throw new ArgumentException("Each part names another budget line and has an amount.", nameof(parts));

            var party = Bills.PartyKey(payment);
            if (from is not null && party is null)
                throw new ArgumentException(
                    "This payment names no company, so its parts count only for this payment.", nameof(from));
            if (from > payment.Date)
                throw new ArgumentException(
                    "Parts for every time cannot start after the date of this payment.", nameof(from));
            if (from is not null && Bills.For(party!, payment.Date, RuleStore.Bills(connection, transaction)) is { From: { } counting }
                && from < counting)
                throw new ArgumentException(string.Create(CultureInfo.InvariantCulture,
                    $"Parts from {counting:d MMMM yyyy} already count for this payment. Start on or after that date."),
                    nameof(from));

            Place(connection, transaction, transactionId,
                Bills.Place(payment.Amount, new BillParts(0, party ?? "", parts, from)), new PlacedBy.Person(userId));

            var bill = Insert(connection, transaction,
                "INSERT INTO bill_parts(party_key, from_date, transaction_id, user_id, said_at) " +
                "VALUES ($party, $from, $payment, $user, strftime('%Y-%m-%dT%H:%M:%SZ', 'now'))",
                ("$party", party ?? ""), ("$from", Text(from)),
                ("$payment", transactionId), ("$user", userId));
            foreach (var part in parts)
                Insert(connection, transaction, "INSERT INTO bill_part(bill_id, line_id, cents) VALUES ($bill, $line, $cents)",
                    ("$bill", bill), ("$line", part.LineId), ("$cents", Cents(part.Amount)));

            return from is null
                ? null
                : Replace(connection, transaction, Rules.Suggest(payment, new RuleTarget.Bill(party!)), userId);
        });

    public int DivideAgain(string partyKey, IReadOnlyList<BudgetLine> lines, string userId) => Write((connection, transaction) =>
    {
        var known = RuleStore.Bills(connection, transaction);
        var kept = Ids(connection, transaction,
            "SELECT transaction_id FROM bill_parts WHERE from_date IS NULL " +
            "AND id IN (SELECT max(id) FROM bill_parts GROUP BY transaction_id)");
        var billed = known
            .Where(bill => bill.From is not null && string.Equals(bill.PartyKey, partyKey, StringComparison.OrdinalIgnoreCase))
            .SelectMany(bill => bill.Parts.Select(part => part.LineId))
            .ToHashSet();
        var placed = Parts(connection, transaction, null);
        var own = ReadAccounts(connection, transaction);
        var rules = RuleStore.All(connection, transaction);
        var divided = 0;
        foreach (var (id, _, payment) in Transactions(connection, transaction, ""))
        {
            var parts = placed[id].ToList();
            if (payment.Amount >= 0 || kept.Contains(id) || parts.Count == 0
                || parts.Any(part => part.LineId is null && !part.Unknown)
                || parts.Any(part => part.UserId is not null && part.LineId is { } line && !billed.Contains(line))
                || !string.Equals(Bills.PartyKey(payment), partyKey, StringComparison.OrdinalIgnoreCase)
                || (parts.Any(part => part.RuleId is not null) && !(Rules.Match(payment, own, rules) is RuleTarget.Bill matched
                    && string.Equals(matched.PartyKey, partyKey, StringComparison.OrdinalIgnoreCase)))
                || Bills.For(partyKey, payment.Date, known) is not { } bill
                || Rules.Running(bill.Parts.Select(part => part.LineId).ToList(), lines, payment.Date) is null)
                continue;

            var placement = Bills.Place(payment.Amount, bill);
            var wanted = placement.Parts.Select(part => ((long?)part.LineId, part.Amount))
                .Concat(placement.Unknown == 0m ? [] : [((long?)null, placement.Unknown)]);
            if (wanted.ToHashSet().SetEquals(parts.Select(part => (part.LineId, part.Amount))))
                continue;

            Place(connection, transaction, id, placement, new PlacedBy.Person(userId));
            divided++;
        }

        return divided;
    });

    private static HashSet<long> Ids(SqliteConnection connection, SqliteTransaction transaction, string sql,
        params (string Name, object? Value)[] parameters)
    {
        using var command = Command(connection, transaction, sql, parameters);
        using var reader = command.ExecuteReader();
        var ids = new HashSet<long>();
        while (reader.Read())
            ids.Add(reader.GetInt64(0));

        return ids;
    }

    private static bool Unchanged(SqliteConnection connection, SqliteTransaction transaction, IReadOnlyList<Payment> asSaved) =>
        asSaved.All(payment => Parts(connection, transaction, payment.Id)[payment.Id].SequenceEqual(payment.Parts));

    private static int TakeBack(SqliteConnection connection, SqliteTransaction transaction, MadeRule made)
    {
        using var delete = Command(connection, transaction, "DELETE FROM rule WHERE id = $id", ("$id", made.Id));
        if (delete.ExecuteNonQuery() == 0)
            return 0;

        using var count = Command(connection, transaction,
            "SELECT count(DISTINCT transaction_id) FROM allocation WHERE placed_by_rule = $rule", ("$rule", made.Id));
        var others = Convert.ToInt32(count.ExecuteScalar(), CultureInfo.InvariantCulture);

        UnplaceRule(connection, transaction, made.Id);

        var current = RuleStore.All(connection, transaction);
        var accounts = Numbers(ReadAccounts(connection, transaction));
        foreach (var old in made.Replaced.Where(old => !current.Any(rule => Rules.SameConditions(rule, old.Rule))
            && (old.Rule.Target is not RuleTarget.Transfer to || Same(accounts, to.AccountId, old.AccountNumber))))
            RuleStore.Restore(connection, transaction, old);

        return others;
    }

    private static void UnplaceRule(SqliteConnection connection, SqliteTransaction transaction, long ruleId)
    {
        SettlementStore.TakeApartAll(connection, transaction,
            "SELECT transaction_id FROM allocation WHERE placed_by_rule = $rule", ("$rule", ruleId));
        Execute(connection, transaction,
            "DELETE FROM paid_with WHERE transaction_id IN (SELECT transaction_id FROM allocation WHERE placed_by_rule = $rule)",
            ("$rule", ruleId));
        Execute(connection, transaction,
            "DELETE FROM account_placed WHERE transaction_id IN (SELECT transaction_id FROM allocation WHERE placed_by_rule = $rule)",
            ("$rule", ruleId));
        using var unplace = Command(connection, transaction, "DELETE FROM allocation WHERE placed_by_rule = $rule",
            ("$rule", ruleId));
        unplace.ExecuteNonQuery();
    }

    internal static void Place(SqliteConnection connection, SqliteTransaction transaction, long transactionId,
        Placement placement, PlacedBy by, long? settlement = null)
    {
        SettlementStore.TakeApartAll(connection, transaction, "$id", ("$id", transactionId));

        var (account, amount) = Payment(connection, transaction, transactionId);
        IReadOnlyList<(long? LineId, long? OtherAccountId, string? Reason, decimal Amount)> parts = placement switch
        {
            Placement.OnLines onLines => OnLines(connection, transaction, amount, onLines),
            Placement.Transfer transfer => [(null, Other(connection, transaction, account, transfer), null, amount)],
            Placement.Outside outside => string.IsNullOrWhiteSpace(outside.Reason)
                ? throw new ArgumentException("A payment outside the budget needs a reason.", nameof(placement))
                : [(null, null, outside.Reason, amount)],
            Placement.Settled => [(null, null, null, amount)],
            Placement.Deposit deposit => [Deposit(connection, transaction, account, amount, deposit)],
            _ => throw new ArgumentOutOfRangeException(nameof(placement)),
        };

        Execute(connection, transaction, "DELETE FROM account_placed WHERE transaction_id = $id", ("$id", transactionId));

        using (var delete = Command(connection, transaction, "DELETE FROM allocation WHERE transaction_id = $id",
            ("$id", transactionId)))
        {
            delete.ExecuteNonQuery();
        }

        var month = placement is Placement.Deposit { Month: var of } ? new DateOnly(of.Year, of.Month, 1) : (DateOnly?)null;
        foreach (var part in parts)
            Insert(connection, transaction,
                "INSERT INTO allocation(transaction_id, cents, line_id, other_account_id, outside_reason, placed_by_user, " +
                "placed_by_rule, settlement_id, deposit_person, deposit_month, open_reason) " +
                "VALUES ($id, $cents, $line, $other, $reason, $user, $rule, $settlement, $person, $month, $open)",
                ("$id", transactionId), ("$cents", Cents(part.Amount)), ("$line", part.LineId),
                ("$other", part.OtherAccountId), ("$reason", part.Reason),
                ("$user", (by as PlacedBy.Person)?.UserId), ("$rule", (by as PlacedBy.Rule)?.RuleId),
                ("$settlement", (placement as Placement.Settled)?.GroupId ?? settlement),
                ("$person", (placement as Placement.Deposit)?.Person),
                ("$month", month is { } first ? Text(first) : null),
                ("$open", placement is Placement.OnLines && part.LineId is null ? "unknown" : null));
    }

    private static void Unplace(SqliteConnection connection, SqliteTransaction transaction, long transactionId)
    {
        Execute(connection, transaction, "DELETE FROM account_placed WHERE transaction_id = $id", ("$id", transactionId));
        Execute(connection, transaction, "DELETE FROM allocation WHERE transaction_id = $id", ("$id", transactionId));
    }

    private static void Keep(SqliteConnection connection, SqliteTransaction transaction, long transactionId, PlacedPart part)
    {
        Insert(connection, transaction,
            "INSERT INTO allocation(transaction_id, cents, line_id, other_account_id, outside_reason, placed_by_user, " +
            "placed_by_rule, settlement_id, deposit_person, deposit_month, open_reason) " +
            "VALUES ($id, $cents, $line, $other, $reason, $user, $rule, $settlement, $person, $month, $open)",
            ("$id", transactionId), ("$cents", Cents(part.Amount)), ("$line", part.LineId),
            ("$other", part.OtherAccountId), ("$reason", part.Reason), ("$user", part.UserId), ("$rule", part.RuleId),
            ("$settlement", part.SettlementId), ("$person", part.DepositPerson),
            ("$month", part.DepositMonth is { } month ? Text(month) : null), ("$open", part.Unknown ? "unknown" : null));
        if (part.ByPurpose)
            MarkPlacedByPurpose(connection, transaction, transactionId);
    }

    public Period? Stored(long accountId)
    {
        using var connection = database.Open();
        using var command = Command(connection, null,
            "SELECT min(date), max(date) FROM bank_transaction WHERE account_id = $account", ("$account", accountId));
        using var reader = command.ExecuteReader();
        return reader.Read() && Date(reader, 0) is { } first ? new Period(first, Date(reader, 1)!.Value) : null;
    }

    public IReadOnlyDictionary<long, IReadOnlyList<Period>> Files()
    {
        using var connection = database.Open();
        using var command = Command(connection, null,
            "SELECT DISTINCT bank_transaction.account_id, file.first_date, file.last_date FROM bank_transaction " +
            "JOIN (SELECT import_id, min(date) AS first_date, max(date) AS last_date FROM bank_transaction " +
            "GROUP BY import_id) AS file USING (import_id) " +
            "UNION SELECT account_id, first_date, last_date FROM statement_period");
        using var reader = command.ExecuteReader();
        var files = new List<(long Account, Period Period)>();
        while (reader.Read())
            files.Add((reader.GetInt64(0), new Period(Date(reader, 1)!.Value, Date(reader, 2)!.Value)));

        return files.GroupBy(file => file.Account)
            .ToDictionary(group => group.Key, group => (IReadOnlyList<Period>)group.Select(file => file.Period).ToList());
    }

    public IReadOnlySet<long> PaidLines()
    {
        using var connection = database.Open();
        using var command = Command(connection, null,
            "SELECT DISTINCT line_id FROM allocation WHERE line_id IS NOT NULL AND cents < 0");
        using var reader = command.ExecuteReader();
        var lines = new HashSet<long>();
        while (reader.Read())
            lines.Add(reader.GetInt64(0));

        return lines;
    }

    public IReadOnlyList<long> LastUsedLines()
    {
        using var connection = database.Open();
        using var command = Command(connection, null,
            "SELECT line_id FROM allocation WHERE line_id IS NOT NULL AND placed_by_user IS NOT NULL " +
            "GROUP BY line_id ORDER BY max(id) DESC");
        using var reader = command.ExecuteReader();
        var lines = new List<long>();
        while (reader.Read())
            lines.Add(reader.GetInt64(0));

        return lines;
    }

    public IReadOnlyList<Payment> Payments()
    {
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction(deferred: true);
        return Core.Events.Counted(AsStored(connection, transaction), ReadEvents(connection, transaction));
    }

    public bool Correct(Payment seen, Placement placement, Rule? rule, string userId) =>
        CorrectAndKeep(seen, placement, rule, userId) is not null;

    public Correction? CorrectAndKeep(Payment seen, Placement placement, Rule? rule, string userId)
    {
        var (correction, paired) = WriteAndPair<Correction?>((connection, transaction) =>
        {
            if (!Parts(connection, transaction, seen.Id)[seen.Id].SequenceEqual(seen.Parts))
                return null;

            using var settled = Command(connection, transaction,
                "SELECT count(*) FROM settlement_member WHERE transaction_id = $id", ("$id", seen.Id));
            var reversible = (long)settled.ExecuteScalar()! == 0 && seen.Parts.All(part => part.SettlementId is null);

            var placedBy = RulesOf(connection, transaction, seen);
            var accounts = Numbers(ReadAccounts(connection, transaction));
            Place(connection, transaction, seen.Id, placement, new PlacedBy.Person(userId));
            var made = rule is null ? null : Replace(connection, transaction, rule, userId);
            return new Correction(made, reversible, placedBy, []) { Accounts = accounts };
        }, result => result is null ? null : new HashSet<long> { seen.Id });

        return correction is null ? null : correction with { Paired = paired.Where(one => one.Id != seen.Id).ToList() };
    }

    public PutBackResult PutBack(Payment asSaved, Payment before, Correction correction) =>
        Write((connection, transaction) =>
    {
        var paired = correction.Paired;
        if (!Unchanged(connection, transaction, [asSaved]) || !Unchanged(connection, transaction, paired))
            return PutBackResult.Changed;

        transaction.Save("undo");
        if (correction.Rule is { } made)
            TakeBack(connection, transaction, made);

        if (correction.PlacedBy.Except(RulesOf(connection, transaction, before)).Any())
        {
            transaction.Rollback("undo");
            return PutBackResult.RuleRemoved;
        }

        Restore(connection, transaction, before.Id, before.Parts, correction.PlacedBy, correction.Accounts);
        Restore(connection, transaction, paired);
        return PutBackResult.Done;
    });

    private static List<long> RulesOf(SqliteConnection connection, SqliteTransaction transaction, Payment payment)
    {
        var known = RuleStore.All(connection, transaction).Select(rule => rule.Id).ToHashSet();
        return payment.Parts.Select(part => part.RuleId).OfType<long>().Where(known.Contains).Distinct().ToList();
    }

    public bool RemoveRule(long ruleId, bool backToQuestions) => Write((connection, transaction) =>
    {
        using var delete = Command(connection, transaction, "DELETE FROM rule WHERE id = $id", ("$id", ruleId));
        if (delete.ExecuteNonQuery() == 0)
            return false;

        if (backToQuestions)
            UnplaceRule(connection, transaction, ruleId);

        return true;
    });

    public IReadOnlyList<StoredTransaction> Unplaced()
    {
        using var connection = database.Open();
        return Transactions(connection, null,
            "WHERE NOT EXISTS (SELECT 1 FROM allocation WHERE transaction_id = t.id) " +
            "AND NOT EXISTS (SELECT 1 FROM event_member WHERE transaction_id = t.id) ");
    }

    private static List<StoredTransaction> Transactions(SqliteConnection connection, SqliteTransaction? transaction, string where)
    {
        using var command = Command(connection, transaction,
            "SELECT t.id, t.account_id, a.number, t.reference, t.date, t.cents, t.counter_account, t.counter_name, " +
            "t.method, t.description, t.mandate, t.creditor_id " +
            "FROM bank_transaction t JOIN account a ON a.id = t.account_id " + where + "ORDER BY t.date, t.id");
        using var reader = command.ExecuteReader();
        var transactions = new List<StoredTransaction>();
        while (reader.Read())
        {
            transactions.Add(new StoredTransaction(reader.GetInt64(0), reader.GetInt64(1), new BankTransaction(
                reader.GetString(2), reader.GetString(3), Date(reader, 4)!.Value, Euros(reader.GetInt64(5)),
                reader.GetString(6), reader.GetString(7), reader.GetString(8), reader.GetString(9),
                reader.IsDBNull(10) ? null : reader.GetString(10),
                reader.IsDBNull(11) ? null : reader.GetString(11))));
        }

        return transactions;
    }

    private static ILookup<long, PlacedPart> Parts(SqliteConnection connection, SqliteTransaction transaction, long? transactionId)
    {
        using var command = Command(connection, transaction,
            "SELECT transaction_id, cents, line_id, other_account_id, outside_reason, placed_by_user, placed_by_rule, " +
            "settlement_id, deposit_person, deposit_month, open_reason, " +
            "EXISTS (SELECT 1 FROM account_placed p WHERE p.transaction_id = allocation.transaction_id) FROM allocation WHERE $id IS NULL OR transaction_id = $id ORDER BY transaction_id, id", ("$id", transactionId));
        using var reader = command.ExecuteReader();
        var parts = new List<(long Transaction, PlacedPart Part)>();
        while (reader.Read())
        {
            parts.Add((reader.GetInt64(0), new PlacedPart(Euros(reader.GetInt64(1)),
                reader.IsDBNull(2) ? null : reader.GetInt64(2),
                reader.IsDBNull(3) ? null : reader.GetInt64(3),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetString(5),
                reader.IsDBNull(6) ? null : reader.GetInt64(6),
                reader.IsDBNull(7) ? null : reader.GetInt64(7),
                reader.IsDBNull(8) ? null : reader.GetString(8),
                Date(reader, 9),
                !reader.IsDBNull(10),
                reader.GetInt64(11) != 0)));
        }

        return parts.ToLookup(part => part.Transaction, part => part.Part);
    }

    private static MadeRule Replace(SqliteConnection connection, SqliteTransaction transaction, Rule rule, string userId)
    {
        var replaced = new List<ReplacedRule>();
        var accounts = Numbers(ReadAccounts(connection, transaction));
        foreach (var old in RuleStore.All(connection, transaction).Where(old => Rules.SameConditions(old, rule)))
        {
            replaced.Add(RuleStore.Keep(connection, transaction, old) with
            {
                AccountNumber = old.Target is RuleTarget.Transfer to ? accounts[to.AccountId] : null,
            });
            using var delete = Command(connection, transaction, "DELETE FROM rule WHERE id = $id", ("$id", old.Id));
            delete.ExecuteNonQuery();
        }

        return new MadeRule(RuleStore.Add(connection, transaction, rule, userId), replaced);
    }

    private static long Add(SqliteConnection connection, SqliteTransaction transaction,
        string number, string name, AccountKind kind, string owner)
    {
        var id = Insert(connection, transaction,
            "INSERT INTO account(number, name, kind, owner) VALUES ($number, $name, $kind, $owner)",
            ("$number", number), ("$name", name), ("$kind", kind.ToString()), ("$owner", owner));
        Execute(connection, transaction, "DELETE FROM not_own_account WHERE number = $number", ("$number", number));
        Execute(connection, transaction, "DELETE FROM person_account WHERE number = $number",
            ("$number", Account.Normalize(number)));
        if (kind == AccountKind.Bills)
            MakeBillsAccount(connection, transaction, id);

        return id;
    }

    private static void MakeBillsAccount(SqliteConnection connection, SqliteTransaction transaction, long id)
    {
        Execute(connection, transaction, "UPDATE account SET kind = $pot WHERE kind = $bills AND id <> $id",
            ("$pot", nameof(AccountKind.Pot)), ("$bills", nameof(AccountKind.Bills)), ("$id", id));
        Execute(connection, transaction, "UPDATE account SET kind = $bills WHERE id = $id AND kind <> $joint",
            ("$bills", nameof(AccountKind.Bills)), ("$joint", nameof(AccountKind.Joint)), ("$id", id));
        Execute(connection, transaction,
            "INSERT INTO pot_setting(id, buffer_cents, bills_account_id, revision) VALUES (1, $buffer, $id, 0) " +
            "ON CONFLICT(id) DO UPDATE SET bills_account_id = $id",
            ("$buffer", Cents(BalanceStore.DefaultBuffer)), ("$id", id));
    }

    private static void NotOwn(SqliteConnection connection, SqliteTransaction transaction, string number, string userId)
    {
        if (Transactions(connection, transaction, "").All(stored => Account.Normalize(stored.Transaction.CounterAccount) != number))
            return;

        Execute(connection, transaction,
            "INSERT OR IGNORE INTO not_own_account(number, user_id, answered_at) " +
            "VALUES ($number, $user, strftime('%Y-%m-%dT%H:%M:%SZ', 'now'))",
            ("$number", number), ("$user", userId));
    }

    private static void Execute(SqliteConnection connection, SqliteTransaction transaction, string sql,
        params (string Name, object? Value)[] parameters)
    {
        using var command = Command(connection, transaction, sql, parameters);
        command.ExecuteNonQuery();
    }

    private T Write<T>(Func<SqliteConnection, SqliteTransaction, T> write) => WriteAndPair(write).Result;

    private (T Result, IReadOnlyList<ChangedParts> Paired) WriteAndPair<T>(
        Func<SqliteConnection, SqliteTransaction, T> write, Func<T, IReadOnlySet<long>?>? confirmed = null) =>
        WriteBesideParts((connection, transaction) =>
        {
            var rules = RuleIds(connection, transaction);
            var result = write(connection, transaction);
            IReadOnlyList<ChangedParts> paired = Pair(connection, transaction, confirmed?.Invoke(result), rules);
            return (result, paired);
        });

    private T WriteBesideParts<T>(Func<SqliteConnection, SqliteTransaction, T> write)
    {
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction();
        var result = write(connection, transaction);
        transaction.Commit();
        Written?.Invoke();
        return result;
    }

    private static bool? Same(SqliteConnection connection, SqliteTransaction transaction, long account,
        BankTransaction row, long cents)
    {
        if (IngKey.Of(row.Reference) is { } key)
            return key.KnownAmong(Keys(connection, transaction, account, key)) ? true : null;

        using var command = Command(connection, transaction,
            "SELECT date = $date AND cents = $cents AND counter_account = $counterAccount " +
            "FROM bank_transaction WHERE account_id = $account AND reference = $reference",
            ("$date", Text(row.Date)), ("$cents", cents), ("$counterAccount", row.CounterAccount),
            ("$account", account), ("$reference", row.Reference));
        return command.ExecuteScalar() is long same ? same == 1 : null;
    }

    private static List<IngKey> Keys(SqliteConnection connection, SqliteTransaction transaction, long account, IngKey key)
    {
        using var command = Command(connection, transaction,
            "SELECT reference FROM bank_transaction WHERE account_id = $account AND reference >= $from AND reference < $before",
            ("$account", account), ("$from", key.SameContentFrom), ("$before", key.SameContentBefore));
        using var reader = command.ExecuteReader();
        var keys = new List<IngKey>();
        while (reader.Read())
            keys.Add(IngKey.Of(reader.GetString(0))!);

        return keys;
    }

    private static void KeepStatementBalance(SqliteConnection connection, SqliteTransaction transaction, long account,
        StatementBalance balance, int inFile, bool newestDay, string userId)
    {
        if (!newestDay)
        {
            using var taken = Command(connection, transaction,
                "SELECT count(*) FROM balance WHERE account_id = $account AND date = $date AND from_statement = 1 " +
                "AND id NOT IN (SELECT balance_id FROM balance_removed)",
                ("$account", account), ("$date", Text(balance.Date)));
            if ((long)taken.ExecuteScalar()! == 0)
                return;
        }

        using var stored = Command(connection, transaction,
            "SELECT count(*) FROM bank_transaction WHERE account_id = $account AND date = $date",
            ("$account", account), ("$date", Text(balance.Date)));
        if ((long)stored.ExecuteScalar()! > inFile)
            return;

        Execute(connection, transaction,
            "INSERT INTO balance(account_id, date, cents, user_id, entered_at, from_statement) " +
            "SELECT $account, $date, $cents, $user, strftime('%Y-%m-%dT%H:%M:%SZ', 'now'), 1 " +
            "WHERE NOT EXISTS (SELECT 1 FROM balance WHERE account_id = $account AND date = $date AND cents = $cents " +
            "AND from_statement = 1 AND id IN (SELECT balance_id FROM balance_removed)) " +
            "AND $cents IS NOT (SELECT cents FROM balance WHERE account_id = $account AND date = $date " +
            "AND from_statement = 1 AND id NOT IN (SELECT balance_id FROM balance_removed) ORDER BY id DESC LIMIT 1)",
            ("$account", account), ("$date", Text(balance.Date)), ("$cents", Cents(balance.Amount)), ("$user", userId));
    }

    private static (long AccountId, decimal Amount) Payment(SqliteConnection connection, SqliteTransaction transaction,
        long transactionId)
    {
        using var command = Command(connection, transaction,
            "SELECT account_id, cents FROM bank_transaction WHERE id = $id", ("$id", transactionId));
        using var reader = command.ExecuteReader();
        return reader.Read()
            ? (reader.GetInt64(0), Euros(reader.GetInt64(1)))
            : throw new ArgumentException($"There is no transaction {transactionId}.", nameof(transactionId));
    }

    private static List<(long? LineId, long? OtherAccountId, string? Reason, decimal Amount)> OnLines(
        SqliteConnection connection, SqliteTransaction transaction, decimal amount, Placement.OnLines placement)
    {
        var total = placement.Parts.Sum(part => part.Amount) + placement.Unknown;
        if (placement.Parts.Count == 0 || total != amount)
            throw new ArgumentException(
                $"The parts add up to € {total.ToString(CultureInfo.InvariantCulture)}, " +
                $"but the amount is € {amount.ToString(CultureInfo.InvariantCulture)}.", nameof(placement));

        foreach (var (lineId, _) in placement.Parts)
        {
            using var command = Command(connection, transaction, "SELECT count(*) FROM budget_line WHERE id = $id", ("$id", lineId));
            if ((long)command.ExecuteScalar()! == 0)
                throw new ArgumentException($"There is no budget line {lineId}.", nameof(placement));
        }

        var parts = placement.Parts.Select(part => ((long?)part.LineId, (long?)null, (string?)null, part.Amount)).ToList();
        if (placement.Unknown != 0m)
            parts.Add((null, null, null, placement.Unknown));

        return parts;
    }

    private static long Other(SqliteConnection connection, SqliteTransaction transaction, long account,
        Placement.Transfer transfer)
    {
        if (transfer.OtherAccountId == account)
            throw new ArgumentException("A transfer goes to another account than its own.", nameof(transfer));

        return ReadAccounts(connection, transaction).Any(other => other.Id == transfer.OtherAccountId)
            ? transfer.OtherAccountId
            : throw new ArgumentException($"There is no account {transfer.OtherAccountId}.", nameof(transfer));
    }

    private static (long? LineId, long? OtherAccountId, string? Reason, decimal Amount) Deposit(
        SqliteConnection connection, SqliteTransaction transaction, long account, decimal amount, Placement.Deposit deposit)
    {
        RequirePerson(deposit.Person, nameof(deposit));
        if (amount <= 0 || ReadAccounts(connection, transaction).Single(other => other.Id == account).Kind != AccountKind.Joint)
            throw new ArgumentException("A deposit is money that comes in on the joint account.", nameof(deposit));

        return (null, null, null, amount);
    }

    internal static void RequirePerson(string person, string argument)
    {
        if (string.IsNullOrWhiteSpace(person) || person == BudgetView.Joint)
            throw new ArgumentException("A deposit is of one person.", argument);
    }

    internal static List<Account> ReadAccounts(SqliteConnection connection, SqliteTransaction? transaction)
    {
        using var command = Command(connection, transaction, "SELECT id, number, name, kind, owner FROM account ORDER BY id");
        using var reader = command.ExecuteReader();
        var accounts = new List<Account>();
        while (reader.Read())
            accounts.Add(new Account(reader.GetInt64(0), reader.GetString(1), reader.GetString(2),
                Enum.Parse<AccountKind>(reader.GetString(3)), reader.GetString(4)));

        return accounts;
    }
}
