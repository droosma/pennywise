namespace Pennywise.Core;

public interface ILineDetail
{
    string Type { get; }
    int Version { get; }
    decimal PerYear(int year);
}

public sealed record UnknownDetail(string Type, int Version, string Data) : ILineDetail
{
    public decimal PerYear(int year) =>
        throw new InvalidOperationException($"Details of type {Type}, version {Version}, cannot be opened.");
}

public enum CalcKind { PerDay, PerMonth, PerYear, Usage, Distance, Wear, Percent }

public sealed record CalcRow(string Block, string Name, string? Note, CalcKind Kind, decimal? Price, decimal? Quantity,
    string? Unit, decimal? PerUnit, string? SharedName);

public sealed record Calculation(IReadOnlyList<CalcRow> Rows, IReadOnlyDictionary<string, decimal> Shared) : ILineDetail
{
    public string Type => "calculation";
    public int Version => 1;

    public IReadOnlyList<string?> Missing => Rows.Select(MissingIn).ToList();

    public Calculation WithoutIncompleteRows() =>
        this with { Rows = Rows.Where(row => MissingIn(row) is null).ToList() };

    public IReadOnlyList<decimal?> Results(int year)
    {
        var results = new List<decimal?>(Rows.Count);
        var blockSums = new Dictionary<string, decimal>();
        foreach (var row in Rows)
        {
            var countedAbove = blockSums.TryGetValue(row.Block, out var above);
            var counts = !IsEmpty(row) && MissingIn(row) is null && (row.Kind != CalcKind.Percent || countedAbove);
            decimal? result = counts ? Result(row, above, year) : null;
            if (result is { } counted)
            {
                blockSums[row.Block] = above + counted;
            }

            results.Add(result);
        }

        return results;
    }

    public decimal PerYear(int year) => Cents(Sum(year));

    public decimal For(Rhythm rhythm, int year) => Cents(rhythm.Months > 0
        ? Sum(year) * rhythm.Months / 12
        : Sum(year) * 7 * rhythm.Weeks / 365.25m);

    private decimal Sum(int year) => Missing.All(what => what is null)
        ? Results(year).Sum(result => result ?? 0m)
        : throw new InvalidOperationException("A calculation with a missing number has no total.");

    private decimal Result(CalcRow row, decimal above, int year) => row.Kind switch
    {
        CalcKind.PerDay => row.Price!.Value * (DateTime.IsLeapYear(year) ? 366 : 365),
        CalcKind.PerMonth => row.Price!.Value * 12,
        CalcKind.PerYear => row.Price!.Value,
        CalcKind.Usage => QuantityOf(row)!.Value * row.Price!.Value,
        CalcKind.Distance or CalcKind.Wear => QuantityOf(row)!.Value * row.Price!.Value / row.PerUnit!.Value,
        CalcKind.Percent => above * row.Price!.Value / 100,
        _ => throw new ArgumentOutOfRangeException(nameof(row), row.Kind, "Unknown kind of row."),
    };

    private static bool IsEmpty(CalcRow row) => row is { Price: null, Quantity: null, PerUnit: null };

    private string? MissingIn(CalcRow row)
    {
        if (IsEmpty(row))
        {
            return null;
        }

        if (row.Price is null)
        {
            return "the price";
        }

        if (row.Kind is not (CalcKind.Usage or CalcKind.Distance or CalcKind.Wear))
        {
            return null;
        }

        if (QuantityOf(row) is null)
        {
            return row.SharedName ?? "how much";
        }

        if (row.Kind == CalcKind.Usage || row.PerUnit is not (null or 0m))
        {
            return null;
        }

        return row.Kind == CalcKind.Wear ? "how long it lasts" : "how far one unit of fuel goes";
    }

    private decimal? QuantityOf(CalcRow row) =>
        row.SharedName is not { } name ? row.Quantity
        : Shared.TryGetValue(name, out var shared) ? shared
        : null;

    private static decimal Cents(decimal amount) => Math.Round(amount, 2, MidpointRounding.AwayFromZero);
}
