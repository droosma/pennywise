using Pennywise.Core;

namespace Pennywise.Host.Pages.Budget;

public sealed class RowForm
{
    public long Line { get; set; }
    public string? Amount { get; set; }
    public string? Every { get; set; }
    public string? Unit { get; set; }
    public string? From { get; set; }
    public long Seen { get; set; }
    public long[] Offered { get; set; } = [];
    public long[] Also { get; set; } = [];
    public string[] Open { get; set; } = [];
}

public sealed record Row(long Id, RowForm Form, IReadOnlyList<Offer> Offers, IReadOnlyDictionary<string, string> Errors,
    IReadOnlyList<string> Messages, bool Open, DateOnly Shown, bool Calculated = false)
{
    public decimal Now(Offer offer) => (offer.Line.On(Shown) ?? offer.Now).Amount;
}
