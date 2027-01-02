using System.Collections.Concurrent;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host;

public sealed record NoticeLink(string Text, string Url);

public sealed record NoticeRow(string Name, IReadOnlyList<string> Values, string? Word = null, string? Url = null);

public sealed record NoticeRows(
    IReadOnlyList<NoticeRow> Rows, string? Summary = null, IReadOnlyList<string>? Head = null, string? Note = null)
{
    public int Columns => Math.Max(Head?.Count ?? 0, Rows.Select(row => row.Values.Count).DefaultIfEmpty().Max());
}

public sealed record PageMessage(
    string Title, IReadOnlyList<string>? Lines = null, NoticeRows? Rows = null, NoticeLink? Link = null,
    string Tone = "", bool Button = false, bool Status = false, bool Line = false);

public sealed record OrderNews(PageMessage Message, DepositNews Why);

public sealed record Shown(string Partial, object Model, bool Pinned = false)
{
    public static Shown Of(PageMessage message) => new("/Pages/Shared/_Message.cshtml", message);

    public int Rank => Model switch
    {
        PageMessage message => RankOf(message.Tone),
        MoveNews move => RankOf(move.Tone),
        _ => 2,
    };

    private static int RankOf(string tone) => tone switch { "trouble" => 0, "ask" => 1, _ => 2 };
}

public sealed record Messages(IReadOnlyList<Shown> Items, int Limit = Messages.Most)
{
    public const int Most = 3;

    public IReadOnlyList<Shown> Ordered { get; } = Items.OrderBy(item => item.Rank).ToList();

    public IReadOnlyList<Shown> Visible
    {
        get
        {
            var room = Limit - Ordered.Count(item => item.Pinned);
            return Ordered.Where(item => item.Pinned || room-- > 0).ToList();
        }
    }
}

public sealed record Notice(IReadOnlyList<string> Lines, NoticeLink? Link = null)
{
    public static Notice Expired { get; } = Refused(["The page had expired, so nothing is saved. Try again."]);

    public string Tone { get; init; } = "saved";

    public static Notice Refused(IReadOnlyList<string> lines, NoticeLink? link = null) => new(lines, link) { Tone = "notice" };

    public NoticeRows? Rows { get; init; }

    public SplitShown? Split { get; init; }

    public PostedUndo? Undo { get; init; }

    public bool Stays { get; init; }
}

public sealed record PostedUndo(string Url, IReadOnlyDictionary<string, string>? Fields = null);

public sealed record PlacedAnswer(Payment Before, Payment AsSaved, Correction Correction, LoanSnapshot? Lent);

public sealed record SplitShown(IReadOnlyList<(string Line, decimal Amount)> Parts, string ChangeUrl);

public sealed record AmountText(decimal Amount, string Rhythm)
{
    public static AmountText Of(AmountVersion version) => new(version.Amount, Dutch.Rhythm(version.Rhythm));
}

public sealed record TotalText(string Budget, decimal PerMonth, decimal Difference);

public sealed record UndoAction(string Url, IReadOnlyList<long> Changes, IReadOnlyList<string> Open);

public sealed record ChangeNotice(
    string What, AmountText? Before, AmountText? After, string When, TotalText? Total, NoticeLink? Link, NoticeLink? OtherReading,
    UndoAction? Undo = null)
{
    public string Also { get; init; } = "";

    public IReadOnlyList<NoticeRows> Rows { get; init; } = [];

    public static ChangeNotice Unchanged(string note = "") => new("Saved. Nothing changed.", null, null, note, null, null, null);

    public static TotalText TotalOf(string owner, IReadOnlyList<BudgetLine> before, IReadOnlyList<BudgetLine> after,
        DateOnly date, IReadOnlyList<Income> incomes, ReserveBook book)
    {
        var total = BudgetView.Of(after, incomes, owner, date, book.Added(after, date)).All.Total.PerMonth;
        var earlier = BudgetView.Of(before, incomes, owner, date, book.Added(before, date)).All.Total.PerMonth;
        return new TotalText(Pages.Budget.IndexModel.Label(owner), total, total - earlier);
    }

    public static NoticeLink See(string owner, DateOnly date) => new(
        $"See {Dutch.MonthYear(date)}",
        $"/budget?van={Uri.EscapeDataString(owner)}&datum={BudgetForms.Input(date)}");
}

public class Kept<T>
    where T : class
{
    private const int Most = 50;

    private readonly ConcurrentDictionary<string, T> _kept = new();
    private readonly ConcurrentQueue<string> _order = new();

    public string Add(T item)
    {
        var key = Guid.NewGuid().ToString("N");
        _kept[key] = item;
        _order.Enqueue(key);
        while (_order.Count > Most && _order.TryDequeue(out var oldest))
            _kept.TryRemove(oldest, out _);

        return key;
    }

    public T? Find(string? key) => key is null ? null : _kept.GetValueOrDefault(key);

    public void Change(string key, T item) => _kept.TryUpdate(key, item, _kept.GetValueOrDefault(key)!);

    public bool Remove(string key) => _kept.TryRemove(key, out _);
}

public sealed class SavedNotices
{
    private readonly Kept<object> _notices = new();

    public string Add(Notice notice) => _notices.Add(notice);

    public string Add(ChangeNotice notice) => _notices.Add(notice);

    public Notice? Find(string? key) => _notices.Find(key) as Notice;

    public ChangeNotice? FindChange(string? key) => _notices.Find(key) as ChangeNotice;
}
