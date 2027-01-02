using Pennywise.Core;
using Pennywise.Data;
using Pennywise.Demo;

namespace Pennywise.Host.Tests;

public sealed class DemoLoansTests : IDisposable
{
    private readonly string _folder = TemporaryFolders.Create("demo-loans");

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void The_demo_household_gets_the_loans_that_were_put_in_it_proposed_and_no_others()
    {
        var today = new DateOnly(2027, 1, 10);
        Household.Fill(_folder, today, "Development");
        var database = new Database(_folder);
        var store = new TransactionStore(database);
        var nothing = new LoanBook([], [], new HashSet<string>());
        var payments = store.Payments();
        var accounts = store.Accounts();
        var lines = new BudgetStore(database, TimeProvider.System).Lines();

        var fromTransfers = Loans.FromTransfers(payments, accounts, lines, nothing, today);
        var earlier = Loans.Earlier(payments, accounts, lines, nothing, [], today);

        var desk = Assert.Single(fromTransfers);
        Assert.Equal("Desk", desk.Transfer.Row.Transaction.Description);
        Assert.Equal(["Desk top", "Desk legs"], desk.Costs.Select(cost => cost.Transaction.Description));
        var shed = Assert.Single(earlier);
        Assert.Equal(("Garden shed", "Shed back"),
            (shed.Payment.Transaction.Description, shed.Transfer.Row.Transaction.Description));
    }
}
