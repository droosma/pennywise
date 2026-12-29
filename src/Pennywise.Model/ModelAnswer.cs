using System.Text.Json;

namespace Pennywise.Model;

public abstract record ModelAnswer
{
    public sealed record Json(JsonElement Value) : ModelAnswer;

    public sealed record Away(string Reason) : ModelAnswer;

    public sealed record Unusable(string Reason) : ModelAnswer;
}
