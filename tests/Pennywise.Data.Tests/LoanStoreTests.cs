using Microsoft.Data.Sqlite;
using Pennywise.Core;

namespace Pennywise.Data.Tests;

public sealed class LoanStoreTests : IDisposable
{
    private const string Sam = "aad:t:sam";
    private const string Bills = "NL00TEST0000000001";
    private const string Pot = "1000001";

    private readonly string _root = TemporaryFolders.Create("test");
    private readonly TransactionStore _transactions;
    private readonly LoanStore _store;
    private readonly long _bills;
    private readonly long _pot;
    private int _references;

    public LoanStoreTests()
    {
        var database = new Database(Path.Combine(_root, "data"));
        Migrator.Run(database, development: true);
        _transactions = new TransactionStore(database);
        _store = new LoanStore(database);
        _bills = _transactions.AddAccount(Bills, "Bills", AccountKind.Bills, "joint");
        _pot = _transactions.AddAccount(Pot, "Pot", AccountKind.Pot, "joint");
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void A_loan_is_stored_as_links_with_a_role_and_a_snapshot_brings_it_back()
    {
        var cost = Row(-80m);
        var back = Row(45m);
        var loan = _store.Borrow(cost, _bills, _pot, Sam);
        _store.PutBack(back, [(loan, 45m)], Sam);
        _store.StillComing(loan, new DateOnly(2026, 8, 1));

        Assert.Equal(loan, _store.Borrow(cost, _bills, null, Sam));
        var snapshot = _store.Snapshot(loan);
        Assert.Equal([LoanRole.Cost, LoanRole.PutBack], snapshot.Links.Select(link => link.Role));
        _store.Unborrow(loan);
        Assert.Empty(_store.Book().Links);

        _store.Restore(snapshot, Sam);

        var restored = _store.Book();
        Assert.Equal(new Loan(loan, _bills, null, null, new DateOnly(2026, 8, 1)), Assert.Single(restored.Loans));
        Assert.Equal(snapshot.Links, restored.Links);
    }

    [Fact]
    public void More_than_is_open_cannot_come_back_and_nothing_is_saved()
    {
        var loan = _store.Borrow(Row(-80m), _bills, _pot, Sam);
        var first = Row(60m);
        var second = Row(60m);
        _store.PutBack(first, [(loan, 60m)], Sam);

        var refused = Assert.Throws<InvalidOperationException>(() => _store.PutBack(second, [(loan, 30m)], Sam));

        Assert.Equal("Nothing is saved: more would come back than is still open.", refused.Message);
        Assert.Equal(2, _store.Book().Links.Count);
    }

    [Fact]
    public void A_transfer_is_borrowed_only_once()
    {
        var transfer = Row(-610m);
        _store.BorrowWithTransfer(transfer, _bills, null, "Desk", [], Sam);

        var refused = Assert.Throws<InvalidOperationException>(
            () => _store.BorrowWithTransfer(transfer, _bills, null, "Desk", [], Sam));

        Assert.Equal("Nothing is saved: this transfer is borrowed money already.", refused.Message);
        Assert.Single(_store.Book().Loans);
    }

    private long Row(decimal amount)
    {
        var reference = $"R{++_references}";
        _transactions.Import(
            [new BankTransaction(Bills, reference, new DateOnly(2026, 5, 1), amount, "", "Shop", "", "", null, null)],
            "test.csv", Sam);
        return _transactions.Payments().Single(payment => payment.Transaction.Reference == reference).Id;
    }
}
