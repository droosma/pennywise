using Pennywise.Data;

namespace Pennywise.Host;

public sealed record LoanUndo(IReadOnlyList<LoanSnapshot> Loans, string? Declined = null);

public sealed class LoanUndos : Kept<LoanUndo>;
