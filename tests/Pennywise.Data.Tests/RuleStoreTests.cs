using Microsoft.Data.Sqlite;
using Pennywise.Core;

namespace Pennywise.Data.Tests;

public sealed class RuleStoreTests : IDisposable
{
    private const string Sam = "aad:t:sam";

    private readonly string _root = Directory.CreateTempSubdirectory("pennywise-test-").FullName;
    private readonly Database _database;

    public RuleStoreTests()
    {
        _database = new Database(Path.Combine(_root, "data"));
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void Rules_of_each_kind_are_read_back()
    {
        Migrator.Run(_database, development: true);
        var account = new TransactionStore(_database).AddAccount("1000001", "Sparen", AccountKind.Pot, "joint");
        var line = new BudgetStore(_database, TimeProvider.System).AddLine(
            new NewLine("joint", "Wonen", "Water", null, LineKind.Bill, new AmountVersion(10m, Rhythm.EveryMonths(1), null)), Sam);
        var store = new RuleStore(_database);
        Rule[] rules =
        [
            new(0, "NL00TEST0000000002", "TEST-CREDITOR", "MND-TEST-001", null, false, new RuleTarget.Lines([line])),
            new(0, null, null, null, "sparen", null, new RuleTarget.Transfer(account)),
            new(0, "NL00TEST0000000003", null, null, null, true, new RuleTarget.Outside("gift")),
        ];

        var ids = rules.Select(rule => store.Add(rule, Sam)).ToList();

        Assert.Equal(rules.Select((rule, index) => rule with { Id = ids[index] }), store.All());
        Assert.Throws<ArgumentException>(() => store.Add(rules[0] with { Target = new RuleTarget.Lines([]) }, Sam));
    }

    [Fact]
    public void The_update_keeps_where_payments_were_placed()
    {
        var before = Migrator.Embedded().Where(script => script.Number < 4).ToList();
        Migrator.Run(_database, before);
        const long account = 1;
        const long payment = 1;
        using (var old = _database.Open())
        using (var insert = old.CreateCommand())
        {
            insert.CommandText = "INSERT INTO account(id, number, name, kind, owner) " +
                "VALUES (1, 'NL00TEST0123456789', 'Lasten', 'Bills', 'joint'); " +
                "INSERT INTO import_file(id, name, user_id, imported_at) " +
                $"VALUES (1, 'knab.csv', '{Sam}', '2026-12-01T00:00:00Z'); " +
                "INSERT INTO bank_transaction(id, account_id, reference, date, cents, counter_account, counter_name, " +
                "method, description, import_id) " +
                "VALUES (1, 1, 'T1', '2026-12-01', -1000, '', 'Voorbeeld', '', '', 1); " +
                "INSERT INTO allocation(transaction_id, cents, outside_reason, placed_by_user) " +
                $"VALUES (1, -1000, 'gift', '{Sam}')";
            insert.ExecuteNonQuery();
        }

        Migrator.Run(_database, development: false);

        using var connection = _database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT group_concat(transaction_id || ' ' || cents || ' ' || outside_reason) FROM allocation";
        Assert.Equal($"{payment} -1000 gift", command.ExecuteScalar());
        Assert.Equal(account, Assert.Single(new TransactionStore(_database).Payments()).AccountId);
    }
}
