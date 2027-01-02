using System.Globalization;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host;

public static class PotFields
{
    public const string MonthRefused = "A month is only for a bill that comes less than once a month.";

    public static bool TakesSetAside(BudgetLine line, DateOnly today) =>
        line.SavesUp && !(today >= line.StoppedFrom);

    public static string Often(Rhythm rhythm) => rhythm switch
    {
        { Weeks: 1 } => "every week",
        { Weeks: > 1 } => $"every {rhythm.Weeks} weeks",
        { Months: 1 } => "every month",
        { Months: 12 } => "every year",
        _ when rhythm.Months % 12 == 0 => $"every {rhythm.Months / 12} years",
        _ => $"every {rhythm.Months} months",
    };

    public static string When(Rhythm rhythm, BillMonth? bill)
    {
        if (bill?.Next is not { } next || bill.Months != rhythm.Months)
            return Often(rhythm);

        var month = Dutch.Month(next.Month);
        if (rhythm.Months == 12)
            return $"{Often(rhythm)} in {month}";

        return $"{Often(rhythm)}, next in {month}{(rhythm.Months > 12 ? $" {next.Year}" : "")}";
    }

    public static bool MonthChanged(string? chosen, string? opened) =>
        (BudgetForms.Clean(chosen) ?? "") != (BudgetForms.Clean(opened) ?? "");

    public static int? Month(string? text, IDictionary<string, string> errors, string field = "Month")
    {
        if (BudgetForms.Clean(text) is null)
            return null;
        if (int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var month) && month is >= 1 and <= 12)
            return month;

        errors[field] = "Choose a month from the list.";
        return null;
    }

    public static ReserveStart? Start(string? typed, string? opened, bool confirmed, SetAside now, DateOnly today,
        IDictionary<string, string> errors, string field = "SetAside")
    {
        var confirms = confirmed && now.Known is null;
        if (typed is null && opened is null && !confirms)
            return null;

        var before = Dutch.TryAmount(opened ?? "", out var shown) ? shown : now.Known?.Amount;
        if (BudgetForms.Clean(typed) is null)
            errors[field] = "Enter an amount.";
        else if (!Dutch.TryAmount(typed!, out var amount))
            errors[field] = "This is not an amount. Type for example 150,00.";
        else if (!confirms && amount == before)
            return null;
        else if (amount < 0)
            errors[field] = "An amount cannot be below zero.";
        else if (!now.Unlimited && amount > now.FullYear)
            errors[field] = TooMuch(now.FullYear, now.LongRound);
        else
            return new ReserveStart(today, amount);

        return null;
    }

    public static string TooMuch(decimal goal, bool longRound) =>
        $"This is more than {(longRound ? "the amount" : "a full year")}. Enter at most {Dutch.Euro(goal)}.";

    public static string Said(PotChange change, Func<long, BudgetLine> line,
        Func<long, ReserveStart, decimal>? there = null)
    {
        var said = change.DueMonths
            .Select(month => month.Value.Saved is { } chosen
                ? $"{Often(Current(line(month.Key)))} in {Dutch.Month(chosen)}"
                : "the month is no longer typed")
            .Concat(change.ReserveStarts.Select(start =>
                $"{Dutch.Euro(there?.Invoke(start.Key, start.Value.Saved) ?? start.Value.Saved.Amount)} set aside now"))
            .ToList();
        return string.Join(". ", said.Select(part => char.ToUpperInvariant(part[0]) + part[1..]));
    }

    public static bool TryRevert(BalanceStore balances, PotChange change)
    {
        try
        {
            balances.Revert(change);
            return true;
        }
        catch (ChangedMeanwhileException)
        {
            return false;
        }
    }

    private static Rhythm Current(BudgetLine line) => line.Versions.MaxBy(version => version.From ?? DateOnly.MinValue)!.Rhythm;
}

public sealed class PotUndos : Kept<PotChange>;
