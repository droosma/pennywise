namespace Pennywise.Core;

public sealed record Amounts(decimal PerMonth, decimal PerYear);

public sealed record BudgetRow(string? Name, Amounts Total, IReadOnlyList<BudgetRow> Rows, AmountVersion? Version, LineKind? Kind,
    long? LineId = null, bool Full = false)
{
    public Amounts Rounding => Rows.Count == 0
        ? new Amounts(0m, 0m)
        : new Amounts(
            Cents(Total.PerMonth) - Rows.Sum(row => Cents(row.Total.PerMonth)),
            Cents(Total.PerYear) - Rows.Sum(row => Cents(row.Total.PerYear)));

    private static decimal Cents(decimal amount) => Math.Round(amount, 2, MidpointRounding.AwayFromZero);
}

public sealed record Member(string Owner, Income? Income, Share? Share);

public sealed record BudgetView(BudgetRow All, decimal JointPerMonth, IReadOnlyList<Member> Members)
{
    public const string Joint = "joint";

    public static IReadOnlyList<string> Owners(IReadOnlyList<BudgetLine> lines, IReadOnlyList<Income> incomes) =>
        lines.Select(line => line.Owner)
            .Concat(incomes.Select(income => income.Owner))
            .Where(owner => owner != Joint)
            .Distinct()
            .Order(StringComparer.Ordinal)
            .Prepend(Joint)
            .ToList();

    public static decimal JointPerMonthOn(IReadOnlyList<BudgetLine> lines, DateOnly date, IReadOnlySet<long>? full) =>
        lines.Where(line => line.Owner == Joint && full?.Contains(line.Id) != true).Sum(line => line.PerYear(date)) / 12;

    public static BudgetView Of(IReadOnlyList<BudgetLine> lines, IReadOnlyList<Income> incomes, string owner, DateOnly date,
        IReadOnlySet<long>? full = null)
    {
        var active = lines.Where(line => line.On(date) is not null).ToList();
        var groups = active
            .Where(line => line.Owner == owner)
            .GroupBy(line => line.Group)
            .Select(group => Sum(group.Key, group.GroupBy(line => line.Name).Select(named => Named(named.Key, named.ToList(), date, full))))
            .ToList();
        var jointPerMonth = JointPerMonthOn(lines, date, full);

        var current = Shares.Current(incomes, date).ToDictionary(income => income.Owner);
        var shares = Shares.Divide(jointPerMonth, incomes, date).ToDictionary(share => share.Owner);
        var members = Owners(lines, incomes)
            .Where(person => person != Joint || current.ContainsKey(person))
            .Select(person => new Member(person, current.GetValueOrDefault(person), shares.GetValueOrDefault(person)))
            .ToList();

        return new BudgetView(Sum(null, groups), jointPerMonth, members);
    }

    private static BudgetRow Named(string name, IReadOnlyList<BudgetLine> lines, DateOnly date, IReadOnlySet<long>? full) =>
        lines is [{ Part: null } only]
            ? Leaf(name, only, date, full)
            : Sum(name, lines.Select(line => Leaf(line.Part, line, date, full)));

    private static BudgetRow Leaf(string? name, BudgetLine line, DateOnly date, IReadOnlySet<long>? full)
    {
        var isFull = full?.Contains(line.Id) == true;
        var total = isFull ? new Amounts(0m, 0m) : new Amounts(line.PerMonth(date), line.PerYear(date));
        return new BudgetRow(name, total, [], line.On(date), line.Kind, line.Id, isFull);
    }

    private static BudgetRow Sum(string? name, IEnumerable<BudgetRow> rows)
    {
        var list = rows.ToList();
        var perYear = list.Sum(row => row.Total.PerYear);
        return new BudgetRow(name, new Amounts(perYear / 12, perYear), list, null, null);
    }
}
