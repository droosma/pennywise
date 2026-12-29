namespace Pennywise.Host;

public sealed record AccessRequest(string Id, string Name, DateTimeOffset At);

public sealed class AccessRequests(TimeProvider time)
{
    private const int Most = 20;
    private const int LongestName = 60;

    private readonly List<AccessRequest> _waiting = [];
    private readonly Lock _lock = new();

    public IReadOnlyList<AccessRequest> Waiting
    {
        get
        {
            lock (_lock)
                return [.. _waiting];
        }
    }

    public void Refused(CurrentUser user)
    {
        lock (_lock)
        {
            _waiting.RemoveAll(request => request.Id == user.Id);
            _waiting.Add(new AccessRequest(user.Id, Short(user.Name), time.GetUtcNow()));
            if (_waiting.Count > Most)
                _waiting.RemoveAt(0);
        }
    }

    public void Forget(string id)
    {
        lock (_lock)
            _waiting.RemoveAll(request => request.Id == id);
    }

    internal static string Short(string name)
    {
        if (name.Length <= LongestName)
            return name;

        var end = char.IsHighSurrogate(name[LongestName - 2]) ? LongestName - 2 : LongestName - 1;
        return name[..end] + "…";
    }
}
