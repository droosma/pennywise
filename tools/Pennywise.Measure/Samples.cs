using System.Text.Json;
using System.Text.Json.Serialization;
using Pennywise.Core;

namespace Pennywise.Measure;

public sealed record SampleLine(
    long Id, string Group, string Name, LineKind Kind, decimal Amount,
    string? Part = null, int? Months = null, int? Weeks = null)
{
    public BudgetLine ToBudgetLine() => new(
        Id, "joint", Group, Name, Part, Kind,
        [new AmountVersion(Amount, Rhythm(), null)], null);

    private Rhythm Rhythm() => (Months, Weeks) switch
    {
        ({ } months, null) => Core.Rhythm.EveryMonths(months),
        (null, { } weeks) => Core.Rhythm.EveryWeeks(weeks),
        _ => throw new JsonException($"Line {Id} needs months or weeks, not both."),
    };
}

public sealed record RightAnswer(ProposalKind Kind, IReadOnlyList<long> LineIds)
{
    public bool Matches(Proposal proposal) =>
        proposal.Kind == Kind && proposal.LineIds.ToHashSet().SetEquals(LineIds);
}

public sealed record SampleGroup(PaymentGroup Payment, RightAnswer Right);

public sealed record Samples(
    DateOnly Date, IReadOnlyList<SampleLine> Lines, IReadOnlyList<PlacedExample> Examples, IReadOnlyList<SampleGroup> Groups)
{
    private static readonly JsonSerializerOptions Strict = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
    };

    public static Samples Read(string json) =>
        JsonSerializer.Deserialize<Samples>(json, Strict) ?? throw new JsonException("The file is empty.");
}
