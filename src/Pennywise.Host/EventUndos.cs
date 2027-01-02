using Pennywise.Data;

namespace Pennywise.Host;

public sealed record EventUndo(EventChange Change, IReadOnlyList<string> Declined);

public sealed class EventUndos : Kept<EventUndo>;
