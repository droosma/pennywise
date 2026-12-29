using System.Collections.Concurrent;

namespace Pennywise.Host;

public sealed record NoticeLink(string Text, string Url);

public sealed record Notice(IReadOnlyList<string> Lines, NoticeLink? Link = null)
{
    public static Notice Expired { get; } = new(["De pagina was verlopen. Er is niets opgeslagen. Probeer het opnieuw."]);
}

public sealed class SavedNotices
{
    private const int Kept = 50;

    private readonly ConcurrentDictionary<string, Notice> _notices = new();
    private readonly ConcurrentQueue<string> _order = new();

    public string Add(Notice notice)
    {
        var key = Guid.NewGuid().ToString("N");
        _notices[key] = notice;
        _order.Enqueue(key);
        while (_order.Count > Kept && _order.TryDequeue(out var oldest))
            _notices.TryRemove(oldest, out _);

        return key;
    }

    public Notice? Find(string? key) => key is null ? null : _notices.GetValueOrDefault(key);
}
