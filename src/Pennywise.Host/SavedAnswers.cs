using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host;

public sealed record SavedAnswer(
    string Question,
    IReadOnlyList<long> Answered,
    IReadOnlyList<Payment> AsSaved,
    MadeRule? Rule,
    IReadOnlyList<string> Done)
{
    public PersonAccount? Learned { get; init; }

    public string? Earlier { get; init; }

    public IReadOnlyList<ChangedParts> Paired { get; init; } = [];

    public Payment Latest => AsSaved.Single(payment => payment.Id == Answered[0]);
}

public sealed class SavedAnswers : Kept<SavedAnswer>;

public sealed record SavedBatch(
    IReadOnlyList<long> Answered,
    IReadOnlyList<Payment> AsSaved,
    IReadOnlyList<MadeRule> Rules,
    int Questions,
    LineChoice? Line,
    IReadOnlyList<string> Done);

public sealed class SavedBatches : Kept<SavedBatch>;

public sealed class PlacedAnswers : Kept<PlacedAnswer>;
