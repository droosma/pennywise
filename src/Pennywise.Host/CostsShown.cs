using Pennywise.Core;

namespace Pennywise.Host;

public sealed record CostsShown(LineCosts Costs, long LineId, string? Link, bool ShowBudget, bool Always = false);
