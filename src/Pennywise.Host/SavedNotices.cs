using System.Collections.Concurrent;
using Pennywise.Core;

namespace Pennywise.Host;

public sealed record NoticeLink(string Text, string Url);

public sealed record Notice(IReadOnlyList<string> Lines, NoticeLink? Link = null)
{
    public static Notice Expired { get; } = new(["The page had expired. Nothing is saved. Try again."]);
}

public sealed record AmountText(decimal Amount, string Rhythm)
{
    public static AmountText Of(AmountVersion version) => new(version.Amount, Dutch.Rhythm(version.Rhythm));
}

public sealed record TotalText(string Budget, decimal PerMonth, decimal Difference);

public sealed record ChangeNotice(
    string What, AmountText? Before, AmountText? After, string When, TotalText? Total, NoticeLink? Link, NoticeLink? OtherReading)
{
    public static ChangeNotice Unchanged(string note = "") => new("Saved. Nothing changed.", null, null, note, null, null, null);

    public static NoticeLink See(string owner, DateOnly date) => new(
        $"See {Dutch.MonthYear(date)}",
        $"/budget?van={Uri.EscapeDataString(owner)}&datum={BudgetForms.Input(date)}");
}

public sealed class SavedNotices
{
    private const int Most = 50;

    private readonly ConcurrentDictionary<string, object> _notices = new();
    private readonly ConcurrentQueue<string> _order = new();

    public string Add(Notice notice) => Keep(notice);

    public string Add(ChangeNotice notice) => Keep(notice);

    private string Keep(object notice)
    {
        var key = Guid.NewGuid().ToString("N");
        _notices[key] = notice;
        _order.Enqueue(key);
        while (_order.Count > Most && _order.TryDequeue(out var oldest))
            _notices.TryRemove(oldest, out _);

        return key;
    }

    public Notice? Find(string? key) => Kept(key) as Notice;

    public ChangeNotice? FindChange(string? key) => Kept(key) as ChangeNotice;

    private object? Kept(string? key) => key is null ? null : _notices.GetValueOrDefault(key);
}
