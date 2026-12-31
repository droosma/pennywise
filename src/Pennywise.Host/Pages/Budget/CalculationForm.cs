using Pennywise.Core;

namespace Pennywise.Host.Pages.Budget;

public sealed class CalcRowInput
{
    public string? Block { get; set; }
    public string? Name { get; set; }
    public string? Note { get; set; }
    public string? Kind { get; set; }
    public string? Unit { get; set; }
    public string? Shared { get; set; }
    public string? Price { get; set; }
    public string? Quantity { get; set; }
    public string? PerUnit { get; set; }
    public bool Out { get; set; }

    public CalcKind Read() => Enum.TryParse<CalcKind>(Kind, out var kind) && Enum.IsDefined(kind)
        ? kind
        : throw new BadHttpRequestException($"Unknown kind of row: {Kind}.");
}

public sealed class SharedInput
{
    public string? Name { get; set; }
    public string? Value { get; set; }
}

public sealed class NewCalcRow
{
    public string? Name { get; set; }
    public string? Kind { get; set; }
    public string? Block { get; set; }
    public string? Unit { get; set; }
}

public sealed class CalcForm
{
    public List<CalcRowInput> Rows { get; set; } = [];
    public List<SharedInput> Shared { get; set; } = [];
    public NewCalcRow New { get; set; } = new();
    public string? From { get; set; }
    public long Seen { get; set; }
    public string? Do { get; set; }

    public static CalcForm Of(IReadOnlyList<CalcRow> rows, IReadOnlyDictionary<string, decimal> shared)
    {
        var form = new CalcForm
        {
            Rows = rows.Select(row => new CalcRowInput
            {
                Block = row.Block, Name = row.Name, Note = row.Note, Kind = row.Kind.ToString(), Unit = row.Unit,
                Shared = row.SharedName, Price = Text(row.Price), Quantity = Text(row.Quantity), PerUnit = Text(row.PerUnit),
            }).ToList(),
            Shared = shared.Select(pair => new SharedInput { Name = pair.Key, Value = Dutch.Number(pair.Value) }).ToList(),
        };
        form.TidyShared();
        return form;
    }

    public void TidyShared() => Shared = Rows.Select(row => row.Shared).OfType<string>().Distinct()
        .Select(name => new SharedInput { Name = name, Value = Shared.FirstOrDefault(other => other.Name == name)?.Value })
        .ToList();

    private static string? Text(decimal? number) => number is { } value ? Dutch.Number(value) : null;
}

public sealed record ReadCalculation(Calculation Calculation, Calculation Kept,
    IReadOnlySet<(int Row, string Field)> Wrong, IReadOnlySet<string> WrongShared)
{
    public static ReadCalculation Of(CalcForm form)
    {
        var wrong = new HashSet<(int, string)>();
        var wrongShared = new HashSet<string>();
        var shared = new Dictionary<string, decimal>();
        foreach (var input in form.Shared)
        {
            if (Number(input.Value, false, out var value))
            {
                if (value is { } typed)
                    shared[input.Name!] = typed;
            }
            else
                wrongShared.Add(input.Name!);
        }

        var rows = form.Rows.Select((input, index) =>
        {
            decimal? Read(string? text, string field, bool canBeBelowZero)
            {
                if (!Number(text, canBeBelowZero, out var value))
                    wrong.Add((index, field));
                return value;
            }

            var kind = input.Read();
            if (input.Out)
                return new CalcRow(input.Block ?? "", input.Name ?? "", input.Note, kind, null, null, input.Unit, null,
                    input.Shared);

            var counted = kind is CalcKind.Usage or CalcKind.Distance or CalcKind.Wear;
            return new CalcRow(input.Block ?? "", input.Name ?? "", input.Note, kind,
                Read(input.Price, "Price", true),
                counted && input.Shared is null ? Read(input.Quantity, "Quantity", true) : null,
                input.Unit,
                kind is CalcKind.Distance or CalcKind.Wear ? Read(input.PerUnit, "PerUnit", false) : null,
                input.Shared);
        }).ToList();

        var kept = rows.Where((_, index) => !form.Rows[index].Out).ToList();
        var used = kept.Select(row => row.SharedName).OfType<string>().ToHashSet();
        wrongShared.IntersectWith(used);
        return new ReadCalculation(new Calculation(rows, shared),
            new Calculation(kept, shared.Where(pair => used.Contains(pair.Key)).ToDictionary()), wrong, wrongShared);
    }

    private static bool Number(string? text, bool canBeBelowZero, out decimal? number)
    {
        number = null;
        if (BudgetForms.Clean(text) is null)
            return true;
        if (!Dutch.TryNumber(text!, out var typed) || (typed < 0 && !canBeBelowZero))
            return false;

        number = typed;
        return true;
    }
}
