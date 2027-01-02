using System.ComponentModel.DataAnnotations;
using Pennywise.Core;

namespace Pennywise.Host.Pages.Budget;

public sealed class RowForm
{
    public const string AddGroup = ":new";

    public long Line { get; set; }
    [DisplayFormat(ConvertEmptyStringToNull = false)]
    public string? Name { get; set; }
    public string? Group { get; set; }
    public string? NewGroup { get; set; }
    public string? Amount { get; set; }
    public string? Every { get; set; }
    public string? Unit { get; set; }
    public string? From { get; set; }
    public long Seen { get; set; }
    public long[] Offered { get; set; } = [];
    public long[] Also { get; set; } = [];
    public string[] Open { get; set; } = [];
    public string? Month { get; set; }
    public string? OpenedMonth { get; set; }
    public string? SetAside { get; set; }
    public string? OpenedSetAside { get; set; }
    public bool Confirmed { get; set; }
    public long PotSeen { get; set; }
    public bool Dragged { get; set; }
}

public sealed class AnswerForm
{
    public long Line { get; set; }
    public string? Kind { get; set; }
    public string? There { get; set; }
}

public sealed record AskedLine(long Id, string Name, AmountVersion Amount, string Kind, string? There, string? Error,
    bool Saving = false);

public sealed record AskedLines(string Owner, long Seen, IReadOnlyList<AskedLine> Lines);

public sealed record Row(long Id, RowForm Form, IReadOnlyList<Offer> Offers, IReadOnlyDictionary<string, string> Errors,
    IReadOnlyList<string> Messages, bool Open, DateOnly Shown, bool Calculated = false, BillMonth? Bill = null,
    SetAside? Held = null, string? Focus = null)
{
    public IReadOnlyList<string> Groups { get; init; } = [];

    public int Parts { get; init; } = 1;

    public TakenLine? Taken { get; init; }

    public decimal Now(Offer offer) => (offer.Line.On(Shown) ?? offer.Now).Amount;
}
