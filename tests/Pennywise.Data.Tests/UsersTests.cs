using Microsoft.Data.Sqlite;
using Pennywise.Core;

namespace Pennywise.Data.Tests;

public sealed class UsersTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("pennywise-test-").FullName;
    private readonly Users _users;

    private readonly TransactionStore _accounts;
    private readonly BudgetStore _budget;

    public UsersTests()
    {
        var database = new Database(_root);
        Migrator.Run(database, development: true);
        _users = new Users(database);
        _accounts = new TransactionStore(database);
        _budget = new BudgetStore(database, TimeProvider.System);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void An_added_user_is_found_by_the_exact_id_and_can_be_renamed()
    {
        _users.Add("aad:t:b", "", DateTimeOffset.UnixEpoch);
        _users.Add("aad:t:a", "Robin", DateTimeOffset.UnixEpoch);

        _users.Rename("aad:t:b", "Sam");

        Assert.Equal(new User("aad:t:b", "Sam", null), _users.Find("aad:t:b"));
        Assert.Null(_users.Find("aad:t:c"));
        Assert.Equal([new User("aad:t:a", "Robin", null), new User("aad:t:b", "Sam", null)], _users.All());
    }

    [Fact]
    public void Persons_are_the_owners_of_lines_and_incomes_without_joint()
    {
        Assert.Empty(_users.Persons());

        AddLine("joint");
        AddLine("Sam");
        _budget.AddIncome(new Income("Kim", 100m, null), "aad:t:a");

        Assert.Equal(["Kim", "Sam"], _users.Persons());
    }

    [Fact]
    public void Somebody_with_an_income_is_a_named_person_and_somebody_with_only_a_line_is_not()
    {
        AddLine("Sam");
        _budget.AddIncome(new Income("Kim", 100m, null), "aad:t:a");

        Assert.Equal(["Kim"], _users.NamedPersons());
    }

    [Fact]
    public void A_person_belongs_to_one_user_and_is_free_again_after_that_user_is_removed()
    {
        AddLine("Sam");
        _users.Add("aad:t:a", "Robin", DateTimeOffset.UnixEpoch);
        _users.Add("aad:t:b", "Sam", DateTimeOffset.UnixEpoch);
        _users.SetPerson("aad:t:a", "Sam");

        var taken = Assert.Throws<PersonTakenException>(() => _users.SetPerson("aad:t:b", "Sam"));

        Assert.Equal("aad:t:a", taken.Holder.Id);
        Assert.Null(_users.Find("aad:t:b")!.Person);
        _users.Remove("aad:t:a");
        _users.SetPerson("aad:t:b", "Sam");
        Assert.Equal("Sam", _users.Find("aad:t:b")!.Person);
    }

    [Fact]
    public void Choosing_a_person_moves_the_accounts_under_the_own_sign_in_name_and_no_others()
    {
        AddLine("Sam");
        AddLine("Kim");
        _users.Add("aad:t:a", "Sam Voorbeeld", DateTimeOffset.UnixEpoch);
        _accounts.AddAccount("1000001", "Eigen", AccountKind.Personal, "Sam Voorbeeld");
        _accounts.AddAccount("1000002", "Van Kim", AccountKind.Personal, "Kim");
        _accounts.AddAccount("1000003", "Samen", AccountKind.Joint, "joint");

        _users.SetPerson("aad:t:a", "Sam");
        _users.SetPerson("aad:t:a", "Kim");

        Assert.Equal(["Sam", "Kim", "joint"], _accounts.Accounts().Select(account => account.Owner));
    }

    [Fact]
    public void A_sign_in_name_that_is_a_person_of_the_budget_keeps_its_accounts()
    {
        AddLine("Sam");
        AddLine("Kim");
        _users.Add("aad:t:a", "Sam", DateTimeOffset.UnixEpoch);
        _accounts.AddAccount("1000001", "Eigen", AccountKind.Personal, "Sam");

        _users.SetPerson("aad:t:a", "Kim");

        Assert.Equal("Sam", Assert.Single(_accounts.Accounts()).Owner);
    }

    [Fact]
    public void Choosing_a_person_moves_the_accounts_under_the_own_sign_in_id()
    {
        AddLine("Sam");
        _users.Add("aad:t:a", "", DateTimeOffset.UnixEpoch);
        _accounts.AddAccount("1000001", "Eigen", AccountKind.Personal, "aad:t:a");

        _users.SetPerson("aad:t:a", "Sam");

        Assert.Equal("Sam", Assert.Single(_accounts.Accounts()).Owner);
    }

    [Fact]
    public void Accounts_under_a_sign_in_name_of_two_users_stay()
    {
        AddLine("Kim");
        _users.Add("aad:t:a", "Sam Voorbeeld", DateTimeOffset.UnixEpoch);
        _users.Add("aad:t:b", "Sam Voorbeeld", DateTimeOffset.UnixEpoch);
        _accounts.AddAccount("1000001", "Eigen", AccountKind.Personal, "Sam Voorbeeld");

        _users.Rename("aad:t:a", "Sam de Vries");
        _users.Rename("aad:t:a", "Sam Voorbeeld");
        _users.SetPerson("aad:t:a", "Kim");

        Assert.Equal("Sam Voorbeeld", Assert.Single(_accounts.Accounts()).Owner);
    }

    [Fact]
    public void A_new_sign_in_name_takes_the_accounts_along_until_a_person_is_chosen()
    {
        AddLine("Sam");
        _users.Add("aad:t:a", "Robin Voorbeeld", DateTimeOffset.UnixEpoch);
        _accounts.AddAccount("1000001", "Eigen", AccountKind.Personal, "Robin Voorbeeld");

        _users.Rename("aad:t:a", "Robin de Vries");

        Assert.Equal("Robin de Vries", Assert.Single(_accounts.Accounts()).Owner);
        _users.SetPerson("aad:t:a", "Sam");
        Assert.Equal("Sam", Assert.Single(_accounts.Accounts()).Owner);
    }

    [Theory]
    [InlineData("")]
    [InlineData("joint")]
    public void A_new_sign_in_name_that_cannot_own_an_account_leaves_the_accounts(string name)
    {
        _users.Add("aad:t:a", "Robin Voorbeeld", DateTimeOffset.UnixEpoch);
        _accounts.AddAccount("1000001", "Eigen", AccountKind.Personal, "Robin Voorbeeld");

        _users.Rename("aad:t:a", name);

        Assert.Equal("Robin Voorbeeld", Assert.Single(_accounts.Accounts()).Owner);
    }

    private void AddLine(string owner) => _budget.AddLine(
        new NewLine(owner, "Vrij", "Hobby", null, LineKind.Bill, new AmountVersion(10m, Rhythm.EveryMonths(1), null)),
        "aad:t:a");
}
