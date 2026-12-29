using Microsoft.Data.Sqlite;

namespace Pennywise.Data.Tests;

public sealed class UsersTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("pennywise-test-").FullName;
    private readonly Users _users;

    public UsersTests()
    {
        var database = new Database(_root);
        Migrator.Run(database);
        _users = new Users(database);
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

        Assert.Equal(new AppUser("aad:t:b", "Sam"), _users.Find("aad:t:b"));
        Assert.Null(_users.Find("aad:t:c"));
        Assert.Equal([new AppUser("aad:t:a", "Robin"), new AppUser("aad:t:b", "Sam")], _users.All());
    }
}
