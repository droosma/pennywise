using Pennywise.Core;

namespace Pennywise.Host;

public sealed record RowShown(string Class, string Note, string? Person, string Label, string Group);

public sealed record PaymentRows(
    PlacementWords Words, PaymentList List, IReadOnlyList<ListedPayment> Shown, IReadOnlyDictionary<long, Rule> Rules,
    IReadOnlyDictionary<string, string> Users, string Back, HouseholdMonths Household)
{
    public bool WithTransfers { get; init; }

    public long? HiddenLine { get; init; }

    public string? HiddenPerson { get; init; }

    public PaymentKind? HiddenKind { get; init; }

    public long? Open { get; init; }

    public Notice? Notice { get; init; }

    public TickBar? Ticks { get; init; }

    public bool Grouped { get; init; }

    public ILookup<long, Payment>? Members { get; init; }

    public static string EventUrl(long id) => $"/transacties/gebeurtenis/{id}";

    public static ILookup<long, Payment> MembersOf(IEnumerable<Payment> payments) => payments
        .SelectMany(payment => payment.Parts.Select(part => part.Event?.Id).OfType<long>().Distinct()
            .Select(id => (Id: id, Payment: payment)))
        .ToLookup(one => one.Id, one => one.Payment);

    public InEvent? OneRowFor(ListedPayment row) =>
        Members is not null && row.Parts is [{ Event: { } held, LineId: not null }] ? held : null;

    public static PaymentRows ReadOnly(
        PlacementWords words, IEnumerable<BankTransaction> transactions, HouseholdMonths household)
    {
        var list = PaymentList.Of(transactions.Select(row => new Payment(0, 0, row, [])), new PaymentFilter(), words.Naming);
        return new PaymentRows(words, list, list.Rows, new Dictionary<long, Rule>(), new Dictionary<string, string>(), "", household);
    }

    public IReadOnlyDictionary<DateOnly, MonthTotal> Months => List.Months(WithTransfers, Household).ToDictionary(total => total.Month);

    public RowShown Show(ListedPayment row, Readable read)
    {
        var shown = Describe(row, read);
        return shown.Person == HiddenPerson ? shown with { Person = null } : shown;
    }

    private RowShown Describe(ListedPayment row, Readable read)
    {
        var parts = row.Parts;
        var payment = row.Payment.Transaction;
        var note = row.Amount != payment.Amount ? $"Part of {Dutch.Euro(payment.Amount)}" : read.Below;

        if (row.Payment.Id == 0)
            return new RowShown("", note, null, "", "");

        if (parts.Count == 0)
            return new RowShown("todo", note, null, "", "");

        if (parts.FirstOrDefault(part => part.Event is not null)?.Event is { } held)
            return new RowShown("", note, null, $"part of {held.Name}", "");

        if (parts.All(part => part is { OtherAccountId: not null, LineId: null }))
        {
            var others = parts.Select(part => Words.Account(part.OtherAccountId!.Value)).Distinct();
            return new RowShown("move", HiddenKind == PaymentKind.OwnAccounts ? note : "moved between own accounts", null, string.Join(", ", others), "");
        }

        if (parts is [{ DepositPerson: { } person } deposit])
            return new RowShown("", $"deposit for {Dutch.Month(deposit.DepositMonth!.Value.Month)}", person, "Monthly deposit", "");

        if (parts.All(part => part is { LineId: null, OtherAccountId: null, DepositPerson: null, Unknown: false }))
        {
            var reason = parts[0].Reason ?? "settled";
            return new RowShown("out", note, null, HiddenKind == PaymentKind.NotInTheBudget ? "" : "Not in the budget", reason);
        }

        var state = parts.Any(part => part.Unknown) ? "todo" : "";
        var lines = parts.Where(part => part.LineId is not null).Select(part => Words.Find(part.LineId!.Value)).ToList();
        var whose = lines.Count == parts.Count && lines.Select(line => line.Owner).Distinct().Count() == 1
            ? Words.Person(lines[0])
            : null;
        var group = lines.Count == parts.Count && lines.Select(line => line.Group).Distinct().Count() == 1 ? lines[0].Group : "";

        if (parts.Count == 1)
        {
            return lines.Count == 0
                ? new RowShown(state, note, null, Words.Belongs(parts[0]), "")
                : lines[0].Id == HiddenLine
                    ? new RowShown(state, note, null, "", "")
                    : new RowShown(state, note, whose, Words.Named(lines[0]), lines[0].Group);
        }

        var names = lines.Select(line => line.Name).Distinct().ToList();
        var label = lines.Count == parts.Count && names is [var name] ? $"{name}, {parts.Count} parts" : $"{parts.Count} parts";
        return new RowShown(state, note, whose, label, group);
    }

    public (string Text, string? Link)? PlacedBy(ListedPayment row)
    {
        if (row.Parts.Count == 0 || row.Parts.Any(part => part.Event is not null))
            return null;

        var part = row.Parts[0];
        if (part.UserId is { } user)
        {
            var name = Users.TryGetValue(user, out var known)
                ? known.Length > 0 ? known : user
                : "somebody who is no longer on the list";
            return ($"Placed by {name}", null);
        }

        if (part.RuleId is not { } id)
            return ("Recognised as an own account", null);

        return Rules.TryGetValue(id, out var rule)
            ? ($"By the rule: {Words.Conditions(rule, row.Payment.Transaction)}", $"/transacties/regels#regel-{id}")
            : ("By a rule that no longer exists", null);
    }

    public string? SplitUrl(ListedPayment row)
    {
        var payment = row.Payment;
        if (payment.Parts.Any(part => part.Event is not null))
            return null;

        var back = Uri.EscapeDataString(Back);
        if (payment.Parts.Count > 1 && payment.Parts.All(part => part is { LineId: not null, OtherAccountId: null }))
            return $"/transacties/anders/{payment.Id}?split=true&terug={back}";

        var own = Core.Rules.Match(payment.Transaction, Words.Accounts, []) is RuleTarget.Transfer;
        return payment.Transaction.Amount < 0 && !own ? $"/transacties/rekening/{payment.Id}?terug={back}" : null;
    }
}
