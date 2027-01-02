using System.Globalization;
using Pennywise.Core;

namespace Pennywise.Host;

public sealed record TimelineLane(Account Account, bool Wide, int X, int PhoneX);

public sealed record DrawnPath(string Data, string Width, int Leg, string Title);

public sealed record DrawnDot(int X, int Y, string Radius, string Class);

public sealed record Drawing(int Width, int Height, IReadOnlyList<DrawnPath> Paths, IReadOnlyList<DrawnDot> Dots)
{
    public bool Fluid { get; init; }

    public string Across(int x) =>
        Fluid ? string.Create(CultureInfo.InvariantCulture, $"{100m * x / Width:0.###}%") : x.ToString(CultureInfo.InvariantCulture);
}

public sealed record TimelineText(string Class, string Title, decimal Amount, string Said)
{
    public long PaymentId { get; init; }

    public IReadOnlyList<long> PaymentIds { get; init; } = [];

    public string? Ask { get; init; }

    public string? Tag { get; init; }

    public Readable? Family { get; init; }

    public string TagClass { get; init; } = "";

    public string? Person { get; init; }

    public int Leg { get; init; } = -1;

    public string? Tip { get; init; }

    public string Shown { get; init; } = "";
}

public sealed record DrawnRow(
    TimelineRow Row, IReadOnlyList<IReadOnlyList<TimelineText>> Cells, Drawing Desk, Drawing Phone)
{
    public bool NewDay { get; init; }

    public DateOnly? NewMonth { get; init; }
}

public sealed class TimelineDrawing
{
    public const int DateColumn = 70;
    public const int Narrow = 56;
    public const int PhoneLane = 18;
    private const int PhoneBreakpoint = 819;
    private const int PageMargins = 236 + 72;
    private const int NarrowestWideLane = 150;
    private const int NarrowestNarrowLane = 44;
    public const int RowHeight = 46;
    private const int DateLine = 22;
    private const int Top = 13;
    private const int Bend = 10;

    private readonly Func<long, TimelineItem?, TimelineText> _payment;

    public TimelineDrawing(IReadOnlyList<(Account Account, bool Wide)> accounts, Func<long, TimelineItem?, TimelineText> payment)
    {
        _payment = payment;
        WideWidth = accounts.Count(account => account.Wide) switch { <= 3 => 240, 4 or 5 => 220, _ => 180 };
        var left = DateColumn;
        Lanes = accounts.Select((found, index) =>
        {
            var lane = new TimelineLane(found.Account, found.Wide, left + (found.Wide ? Bend : Narrow / 2),
                PhoneLane / 2 + index * PhoneLane);
            left += found.Wide ? WideWidth : Narrow;
            return lane;
        }).ToList();
        Width = left;
    }

    public IReadOnlyList<TimelineLane> Lanes { get; }

    public int WideWidth { get; }

    public int Width { get; }

    public int PhoneUpTo => Math.Max(PhoneBreakpoint, (int)Math.Ceiling(Width * SmallestScale) + PageMargins - 1);

    private decimal SmallestScale => Math.Max(
        Lanes.Any(lane => lane.Wide) ? (decimal)NarrowestWideLane / WideWidth : 0m,
        (decimal)NarrowestNarrowLane / Narrow);

    public int PhoneWidth => Lanes.Count * PhoneLane;

    public string Across(int x) => new Drawing(Width, 0, [], []) { Fluid = true }.Across(x);

    public IReadOnlyList<DrawnRow> Draw(IReadOnlyList<TimelineRow> rows, HouseholdMonths months)
    {
        var drawn = new List<DrawnRow>();
        DateOnly? day = null;
        DateOnly? month = null;
        foreach (var row in rows)
        {
            var newDay = day != row.Date;
            var first = months.Of(row.Date);
            var next = row switch
            {
                MovesRow moves => Moves(moves, newDay),
                _ => Payments((PaymentsRow)row, newDay),
            };
            drawn.Add(next with { NewDay = newDay, NewMonth = month == first ? null : first });
            (day, month) = (row.Date, first);
        }

        return drawn;
    }

    private DrawnRow Payments(PaymentsRow row, bool dated)
    {
        var cells = Empty();
        var desk = new List<DrawnDot>();
        var phone = new List<DrawnDot>();
        var offset = dated ? DateLine : 0;
        foreach (var (item, index) in row.Items.OrderBy(item => item.Lane).Select((item, index) => (item, index)))
        {
            var text = _payment(item.PaymentId, item) with { PaymentIds = item.PaymentIds };
            if (item.Date != row.Date)
                text = text with { Tag = $"{(text.Tag is null ? "" : $"{text.Tag} · ")}paid {Dutch.Date(item.Date)}" };
            cells[item.Lane].Add(text);
            var radius = Core.Timeline.Size(item.Amount) switch { 1 => "5", 2 => "7.5", _ => "10" };
            desk.Add(new DrawnDot(Lanes[item.Lane].X, Top, radius, $"dot {text.Class}"));
            phone.Add(new DrawnDot(Lanes[item.Lane].PhoneX, offset + index * RowHeight + Top, radius, $"dot {text.Class}"));
        }

        return new DrawnRow(row, cells,
            new Drawing(Width, RowHeight, [], desk) { Fluid = true },
            new Drawing(PhoneWidth, offset + row.Items.Count * RowHeight, [], phone));
    }

    private DrawnRow Moves(MovesRow row, bool dated)
    {
        var cells = Empty();
        var source = Lanes[row.From];
        var legs = row.Legs.Count;
        var targets = string.Join(" and ", row.Legs.Select(leg => Lanes[leg.Lane].Account.Name));
        var header = source.Wide ? row.From
            : legs == 1 && Lanes[row.Legs[0].Lane].Wide ? row.Legs[0].Lane
            : legs > 1 ? Enumerable.Range(0, Lanes.Count).Where(lane => lane != row.From && Lanes[lane].Wide)
                .Select(lane => (int?)lane).FirstOrDefault()
            : null;
        var single = legs == 1 ? _payment(row.Legs[0].PaymentIds[0], null) : null;

        if (header is { } at)
        {
            var title = single?.Title ?? $"{legs} accounts";
            var said = legs == 1 ? $"{source.Account.Name} to {targets}" : $"{source.Account.Name} to {legs} accounts";
            cells[at].Add(new TimelineText("mv", title, row.Total, said)
            {
                PaymentId = legs == 1 ? row.Legs[0].PaymentIds[0] : 0,
                PaymentIds = legs == 1 ? row.Legs[0].PaymentIds : [],
                Leg = legs == 1 ? 0 : -1,
                Tip = Tip(source, targets, row.Date, row.Total),
                Shown = Dutch.Euro(row.Total),
            });
        }

        var deskPaths = new List<DrawnPath>();
        var deskDots = new List<DrawnDot> { new(source.X, Top, "6", "src") };
        var lastLevel = 30 + 11 * (legs - 1);
        var reached = lastLevel + 26;
        foreach (var (leg, index) in row.Legs.Select((leg, index) => (leg, index)))
        {
            var target = Lanes[leg.Lane];
            var tip = Tip(source, target.Account.Name, leg.Date, leg.Amount);
            deskPaths.Add(Curve(source.X, Top, target.X, 30 + 11 * index, reached, leg.Amount, index, tip));
            deskDots.Add(new DrawnDot(target.X, reached, "5", "end"));
            if (header is null || legs > 1)
            {
                cells[leg.Lane].Add(new TimelineText(
                    "end", "", leg.Amount, $"{source.Account.Name} to {target.Account.Name}")
                {
                    PaymentId = leg.PaymentIds[0],
                    PaymentIds = leg.PaymentIds,
                    Leg = index,
                    Tip = tip,
                    Shown = target.Wide ? $"+ {Dutch.Euro(leg.Amount)}" : $"€ {Dutch.Grouped(leg.Amount)}",
                });
            }
        }

        var offset = dated ? DateLine : 0;
        var phonePaths = new List<DrawnPath>();
        var phoneDots = new List<DrawnDot> { new(source.PhoneX, offset + Top, "6", "src") };
        var line = header is not null && legs > 1 ? 1 : 0;
        foreach (var (leg, index) in row.Legs.Select((leg, index) => (leg, index)).OrderBy(found => found.leg.Lane))
        {
            var target = Lanes[leg.Lane];
            var y = offset + (legs == 1 ? 33 : line++ * RowHeight + Top);
            phonePaths.Add(Curve(source.PhoneX, offset + Top, target.PhoneX, y, y, leg.Amount, index,
                Tip(source, target.Account.Name, leg.Date, leg.Amount)));
            phoneDots.Add(new DrawnDot(target.PhoneX, y, "5", "end"));
        }

        var texts = cells.Sum(cell => cell.Count);
        return new DrawnRow(row, cells,
            new Drawing(Width, reached + 28, deskPaths, deskDots) { Fluid = true },
            new Drawing(PhoneWidth, offset + Math.Max(1, texts) * RowHeight, phonePaths, phoneDots));
    }

    private static string Tip(TimelineLane source, string target, DateOnly date, decimal amount) =>
        $"From {source.Account.Name} to {target}, {Dutch.Date(date)}, {Dutch.Euro(amount)}";

    private static DrawnPath Curve(int x0, int y0, int x1, int level, int end, decimal amount, int leg, string tip)
    {
        var direction = Math.Sign(x1 - x0);
        var bend = Math.Min(Bend, Math.Abs(x1 - x0) / 2);
        var down = end > level ? $"Q{x1} {level} {x1} {level + bend}V{end}" : $"H{x1}";
        var data = string.Create(CultureInfo.InvariantCulture,
            $"M{x0} {y0}V{level - bend}Q{x0} {level} {x0 + direction * bend} {level}H{x1 - direction * bend}{down}");
        var width = Core.Timeline.Size(amount) switch { 1 => "2", 2 => "3.5", _ => "5" };
        return new DrawnPath(data, width, leg, tip);
    }

    private List<List<TimelineText>> Empty() => Lanes.Select(_ => new List<TimelineText>()).ToList();
}
