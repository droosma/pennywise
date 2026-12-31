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

    public IReadOnlyList<string?> Missing
    {
        get
        {
            var missing = new List<string?>(Rows.Count);
            var incompleteBlocks = new HashSet<string>();
            foreach (var row in Rows)
            {
                var what = row.Kind == CalcKind.Percent && incompleteBlocks.Contains(row.Block)
                    ? "a row above"
                    : MissingIn(row);
                if (what is not null)
                {
                    incompleteBlocks.Add(row.Block);
                }

                missing.Add(what);
            }

            return missing;
        }
    }

    public IReadOnlyList<decimal?> Results(int year)
    {
        var missing = Missing;
        var results = new List<decimal?>(Rows.Count);
        var blockSums = new Dictionary<string, decimal>();
        for (var index = 0; index < Rows.Count; index++)
        {
            var row = Rows[index];
            var above = blockSums.GetValueOrDefault(row.Block);
            decimal? result = missing[index] is null ? Result(row, above, year) : null;
            blockSums[row.Block] = above + (result ?? 0m);
            results.Add(result);
        }

        return results;
    }

    public decimal PerYear(int year) => Cents(Sum(year));

    public decimal For(Rhythm rhythm, int year) => Cents(rhythm.Months > 0
        ? Sum(year) * rhythm.Months / 12
        : Sum(year) * 7 * rhythm.Weeks / 365.25m);

    private decimal Sum(int year) => Results(year).Sum(result =>
        result ?? throw new InvalidOperationException("A calculation with a missing number has no total."));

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

    private string? MissingIn(CalcRow row)
    {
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
