namespace Pennywise.Model;

public sealed class ModelOptions
{
    public required Uri Url { get; init; }

    public required string Name { get; init; }

    public string? Key { get; init; }

    public bool Think { get; init; } = true;
}
