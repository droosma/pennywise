using System.Globalization;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host;

public sealed record HistoryEntry(string Who, string When, string What, string? Note);

public static class BudgetForms
{
    public const string DateFormat = "yyyy-MM-dd";
    public const int NameLength = 100;
    public const int NoteLength = 500;

    public static DateOnly Today(TimeProvider time) => DateOnly.FromDateTime(time.GetLocalNow().DateTime);

    public static DateOnly FirstOfNextMonth(TimeProvider time)
    {
        var today = Today(time);
        return new DateOnly(today.Year, today.Month, 1).AddMonths(1);
    }

    public static string Input(DateOnly date) => date.ToString(DateFormat, CultureInfo.InvariantCulture);

    public static string Input(decimal amount) => amount.ToString("0.00", CultureInfo.InvariantCulture).Replace('.', ',');

    public static string? Clean(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    public static decimal Amount(string? text, IDictionary<string, string> errors)
    {
        if (Clean(text) is null)
            errors["Amount"] = "Vul een bedrag in.";
        else if (!Dutch.TryAmount(text!, out var amount))
            errors["Amount"] = "Dit is geen bedrag. Typ bijvoorbeeld 1.234,50.";
        else if (amount < 0)
            errors["Amount"] = "Een bedrag kan niet onder nul zijn.";
        else
            return amount;

        return 0m;
    }

    public static DateOnly Date(string? text, string field, IDictionary<string, string> errors)
    {
        if (DateOnly.TryParseExact(text, DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            && date.Year is >= 2000 and <= 2999)
            return date;

        errors[field] = "Vul een geldige datum in.";
        return default;
    }

    public static void Length(string? text, string field, int most, IDictionary<string, string> errors)
    {
        if (text?.Length > most)
            errors[field] = $"Gebruik hooguit {most} tekens.";
    }

    public static string Owner(string? chosen, string? added, IReadOnlyList<string> owners)
    {
        var name = Clean(added) ?? Clean(chosen) ?? "";
        if (name.Equals("Gezamenlijk", StringComparison.OrdinalIgnoreCase))
            return BudgetView.Joint;

        return owners.FirstOrDefault(owner => owner.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? name;
    }

    public static string Period(DateOnly from, DateOnly? until) => until is { } end
        ? $"van {Dutch.Date(from)} tot en met {Dutch.Date(end.AddDays(-1))}"
        : $"vanaf {Dutch.Date(from)}";

    public static IReadOnlyList<HistoryEntry> History(IEnumerable<Change> changes, Users users, TimeProvider time)
    {
        var names = Names(users);
        return changes
            .OrderByDescending(change => change.Id)
            .Select(change => new HistoryEntry(
                Who(names, change),
                Day(change, time),
                Describe(change),
                change.Note))
            .ToList();
    }

    public static IReadOnlyDictionary<string, string> Names(Users users) =>
        users.All().ToDictionary(user => user.Id, user => user.Name);

    public static string Who(IReadOnlyDictionary<string, string> names, Change change) =>
        names.GetValueOrDefault(change.UserId) is { Length: > 0 } name ? name : change.UserId;

    public static string Day(Change change, TimeProvider time) =>
        Dutch.Date(DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(change.At, time.LocalTimeZone).DateTime));

    private static string Describe(Change change)
    {
        var (old, now) = (change.Old, change.New!);
        return change.Kind switch
        {
            ChangeKind.LineAdded => $"Regel toegevoegd: {Money(now)}{Since(now)}",
            ChangeKind.AmountChanged => $"Bedrag: {(old is null ? "niets" : Money(old))} → {Money(now)}{Since(now)}",
            ChangeKind.LineStopped => $"Stopt vanaf {Dutch.Date(now.From!.Value)}",
            ChangeKind.LineRenamed => $"Naam: {Title(old!)} → {Title(now)}",
            ChangeKind.IncomeAdded =>
                $"Inkomen van {now.Owner}: {(old is null ? "niets" : Dutch.Euro(old.Amount!.Value))} → {Dutch.Euro(now.Amount!.Value)} per maand{Since(now)}",
            _ => change.Kind.ToString(),
        };
    }

    public static string Money(ChangeValue value) => $"{Dutch.Euro(value.Amount!.Value)} {Dutch.Rhythm(value.Rhythm!.Value)}";

    private static string Since(ChangeValue value) => value.From is { } from ? $", vanaf {Dutch.Date(from)}" : "";

    public static string Title(ChangeValue value) =>
        string.Join(" / ", new[] { value.Group, value.Name, value.Part }.Where(text => text is not null));
}
