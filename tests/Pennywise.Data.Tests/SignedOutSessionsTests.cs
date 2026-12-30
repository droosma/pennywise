namespace Pennywise.Data.Tests;

public sealed class SignedOutSessionsTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2027, 1, 4, 9, 0, 0, TimeSpan.Zero);

    private readonly string _folder = Directory.CreateTempSubdirectory("pennywise-test-").FullName;
    private readonly Database _database;

    public SignedOutSessionsTests()
    {
        _database = new Database(_folder);
        Migrator.Run(_database, development: true);
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public void A_signed_out_session_is_still_signed_out_after_a_restart()
    {
        new SignedOutSessions(_database).Add("first", Now.AddDays(90), Now);

        var restarted = new SignedOutSessions(_database);

        Assert.True(restarted.Contains("first"));
        Assert.False(restarted.Contains("second"));
    }

    [Fact]
    public void A_later_sign_out_removes_the_sessions_that_cannot_be_used_any_more()
    {
        var sessions = new SignedOutSessions(_database);
        sessions.Add("old", Now.AddDays(90), Now);

        sessions.Add("new", Now.AddDays(181), Now.AddDays(91));

        var restarted = new SignedOutSessions(_database);
        Assert.False(restarted.Contains("old"));
        Assert.True(restarted.Contains("new"));
    }
}
