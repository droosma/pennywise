using System.Globalization;
using Pennywise.Core;
using Pennywise.Data;
using Pennywise.Excel;
using Pennywise.Host.Pages.Budget;

namespace Pennywise.Host;

public sealed record HistoryEntry(string Who, string When, string What, string? Note);

public sealed record TakenLine(string Field, long Id, string Said)
{
    public string Address => $"/budget/regel/{Id}";
}

public static class BudgetForms
{
    public const string DateFormat = "yyyy-MM-dd";
    public const int NameLength = 100;
    public const int NoteLength = 500;
    public const string Months = "months";
    public const string Weeks = "weeks";
    public const string Years = "years";

    private const int MostEvery = 600;

    public static DateOnly Today(TimeProvider time) => DateOnly.FromDateTime(time.GetLocalNow().DateTime);

    public static DateOnly FirstOfNextMonth(TimeProvider time)
    {
        var today = Today(time);
        return new DateOnly(today.Year, today.Month, 1).AddMonths(1);
    }

    public static DateOnly ChangeFrom(TimeProvider time)
    {
        var next = FirstOfNextMonth(time);
        return Today(time).Month >= 11 ? new DateOnly(Today(time).Year + 1, 1, 1) : next;
    }

    public static string NoLongerFollows(DateOnly typed, DateOnly today) =>
        (typed > today ? $"From {Dutch.Date(typed)} this line" : "This line") +
        " no longer follows its calculation: the amount was typed by hand.";

    public static string Named(BudgetLine line) => line.Part is null ? line.Name : $"{line.Name}, {line.Part}";

    public static TakenLine Refuse(
        IDictionary<string, string> errors, string field, BudgetLine taken, string name, string advice)
    {
        var said = $"{name} is already in {taken.Group}";
        errors[field] = $"{said}. {advice}";
        return new TakenLine(field, taken.Id, said);
    }

    public static (string Every, string Unit) Every(Rhythm rhythm) => rhythm switch
    {
        { Weeks: > 0 } => ($"{rhythm.Weeks}", Weeks),
        _ when rhythm.Months % 12 == 0 => ($"{rhythm.Months / 12}", Years),
        _ => ($"{rhythm.Months}", Months),
    };

    public static Rhythm ReadRhythm(string? every, string? unit, IDictionary<string, string> errors)
    {
        var most = unit == Years ? MostEvery / 12 : MostEvery;
        if (!int.TryParse(every, out var count) || count < 1 || count > most)
            errors["Every"] = $"Enter a whole number from 1 to {most}.";
        else if (unit == Months)
            return Rhythm.EveryMonths(count);
        else if (unit == Years)
            return Rhythm.EveryMonths(count * 12);
        else if (unit == Weeks)
            return Rhythm.EveryWeeks(count);
        else
            errors["Every"] = "Choose months, weeks or years.";

        return Rhythm.Monthly;
    }

    public static string Input(DateOnly date) => date.ToString(DateFormat, CultureInfo.InvariantCulture);

    public static string On(DateOnly date, DateOnly month, HouseholdMonths? months) =>
        (months ?? HouseholdMonths.Calendar).Of(date) == month
            ? $"datum={Input(date)}"
            : $"datum={Input(date)}&maand={Input(month)}";

    public static string Input(decimal amount) => amount.ToString("0.00", CultureInfo.InvariantCulture).Replace('.', ',');

    public static string Count(int count, string word) => count == 1 ? $"1 {word}" : $"{count} {word}s";

    public static string? Clean(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    public static decimal Amount(
        string? text, IDictionary<string, string> errors, string field = "Amount", bool canBeBelowZero = false)
    {
        if (Clean(text) is null)
            errors[field] = "Enter an amount.";
        else if (!Dutch.TryAmount(text!, out var amount))
            errors[field] = "This is not an amount. Type for example 1.234,50.";
        else if (amount < 0 && !canBeBelowZero)
            errors[field] = "An amount cannot be below zero.";
        else
            return amount;

        return 0m;
    }

    public static DateOnly Date(string? text, string field, IDictionary<string, string> errors)
    {
        if (DateOnly.TryParseExact(text, DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            && date.Year is >= 2000 and <= 2999)
            return date;

        errors[field] = "Enter a valid date.";
        return default;
    }

    public static void Length(string? text, string field, int most, IDictionary<string, string> errors)
    {
        if (text?.Length > most)
            errors[field] = $"Use at most {most} characters.";
    }

    public static string Owner(string? chosen, string? added, IReadOnlyList<string> owners)
    {
        var name = Clean(added) ?? Clean(chosen) ?? "";
        if (name.Equals(StartSheet.JointWord, StringComparison.OrdinalIgnoreCase)
            || name.Equals(BudgetView.Joint, StringComparison.OrdinalIgnoreCase))
            return BudgetView.Joint;

        return owners.FirstOrDefault(owner => owner.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? name;
    }

    public static string From(DateOnly from, DateOnly? later) => later is { } next
        ? $"From {Dutch.Date(from)} until {Dutch.Date(next.AddDays(-1))}"
        : $"From {Dutch.Date(from)}";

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
            ChangeKind.LineAdded =>
                $"Line added: {Money(now)}{Since(now)}{(now.ThroughJoint == true ? ", paid through the joint account" : "")}",
            ChangeKind.AmountChanged => $"{(change.Calculated ? "Calculated" : "Amount")}: {(old is null ? "nothing" : Money(old))} → {Money(now)}{Since(now)}",
            ChangeKind.LineStopped => $"Stops from {Dutch.Date(now.From!.Value)}",
            ChangeKind.LineKept => $"Stop from {Dutch.Date(old!.From!.Value)} taken back",
            ChangeKind.LineRenamed => $"Name: {Title(old!)} → {Title(now)}",
            ChangeKind.IncomeAdded =>
                $"Income of {now.Owner}: {(old is null ? "nothing" : Dutch.Euro(old.Amount!.Value))} → {Dutch.Euro(now.Amount!.Value)} per month{Since(now)}",
            ChangeKind.LineCorrected => Correction(old!, now),
            ChangeKind.MonthStartSet => $"The new month starts on {MonthStartDay(old!.Day!.Value)} → {MonthStartDay(now.Day!.Value)}",
            _ => change.Kind.ToString(),
        };
    }

    public static string MonthStartDay(int day) => day == HouseholdMonths.LastDay ? "the last day" : $"day {day}";

    public static string Correction(ChangeValue old, ChangeValue now)
    {
        var parts = new List<string>();
        if (now.Kind is { } kind)
            parts.Add($"Kind: {LineModel.KindLabel(old.Kind!.Value)} → {LineModel.KindLabel(kind)}");
        if (now.Owner is { } owner)
            parts.Add($"Owner: {IndexModel.Label(old.Owner!)} → {IndexModel.Label(owner)}");
        if (now.ThroughJoint is { } through)
            parts.Add($"Paid through the joint account: {YesNo(old.ThroughJoint!.Value)} → {YesNo(through)}");
        return string.Join(". ", parts);
    }

    private static string YesNo(bool value) => value ? "yes" : "no";

    public static string Money(ChangeValue value) => $"{Dutch.Euro(value.Amount!.Value)} {Dutch.Rhythm(value.Rhythm!.Value)}";

    private static string Since(ChangeValue value) => value.From is { } from ? $", from {Dutch.Date(from)}" : "";

    public static string Title(ChangeValue value) =>
        string.Join(" / ", new[] { value.Group, value.Name, value.Part }.Where(text => text is not null));
}
