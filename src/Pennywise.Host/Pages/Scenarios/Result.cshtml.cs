using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Pages.Scenarios;

public sealed record PersonShare(string Owner, Share? Now, Share? Then);

public sealed record ResultLine(long Id, string Name, Monthly Total);

public sealed record ResultGroup(string Owner, string Name, Monthly Total, IReadOnlyList<ResultLine> Lines);

public sealed record ResultPhase(DateOnly From, string Label, IReadOnlyList<(string Owner, Monthly Total)> Incomes, Monthly Income,
    IReadOnlyList<ResultGroup> Groups, Monthly Costs, Monthly Left, IReadOnlyList<PersonShare> Shares)
{
    public IEnumerable<RowSum> Sums => Groups
        .Select(group => group.Total.Sum(group.Lines.Select(line => line.Total).ToList()))
        .Append(Costs.Sum(Groups.Select(group => group.Total).ToList()));
}

public sealed record ResultCut(long LineId, string Group, string? Whose, string Name, decimal SavesPerMonth, string Longer);

public sealed record SavingsChart(string Savings, string Keep, string? Zero, decimal Highest, decimal Lowest)
{
    public const int Width = 600;
    public const int Height = 200;

    public static SavingsChart Of(Runway runway, Savings savings)
    {
        var values = runway.Months.Select(month => month.Left).ToList();
        var lowest = Math.Min(0m, Math.Min(values.Min(), savings.KeepAtLeast));
        var highest = Math.Max(values.Max(), savings.KeepAtLeast);
        if (highest == lowest)
            highest = lowest + 1;

        string Y(decimal value) => Number(Height - (value - lowest) / (highest - lowest) * Height);
        var points = values.Select((value, index) => $"{Number((decimal)index * Width / (values.Count - 1))},{Y(value)}");

        return new SavingsChart(string.Join(' ', points), Y(savings.KeepAtLeast), lowest < 0 ? Y(0m) : null, highest, lowest);
    }

    private static string Number(decimal value) => Math.Round(value, 2).ToString(CultureInfo.InvariantCulture);
}

public sealed record ScenarioResult(Scenario Scenario, Runway Runway, string Sentence, IReadOnlyList<ResultPhase> Phases,
    IReadOnlyList<ResultCut> Cuts, SavingsChart Chart);

public sealed class ResultModel(ScenarioStore store, BudgetStore budget, ReserveReader reserves, SavedNotices notices,
    TimeProvider time) : PageModel
{
    public long Id { get; private set; }
    public IReadOnlyList<ScenarioResult> Results { get; private set; } = [];
    public IEnumerable<RowSum> Sums => Results.SelectMany(result => result.Phases).SelectMany(phase => phase.Sums);
    public IReadOnlyList<Scenario> Others { get; private set; } = [];
    public long? With { get; private set; }
    public bool NoLines { get; private set; }
    public bool SetAside { get; private set; }
    public Notice? Notice { get; private set; }

    public IActionResult OnGet(long id, long? met)
    {
        var all = store.All();
        if (all.FirstOrDefault(scenario => scenario.Id == id) is not { } scenario)
            return Redirect($"/scenarios?melding={notices.Add(Notice.Refused([IndexModel.Gone]))}");

        Id = id;
        Others = all.Where(other => other.Id != id).ToList();
        var other = Others.FirstOrDefault(other => other.Id == met);
        With = other?.Id;
        if (met is not null && met != id && other is null)
            Notice = Notice.Refused([IndexModel.Gone]);

        var today = BudgetForms.Today(time);
        var lines = budget.Lines();
        var incomes = budget.Incomes();
        var added = reserves.Read().Added(lines, today)
            .Where(pair => lines.Any(line => line.Id == pair.Key && line.Owner == BudgetView.Joint))
            .ToDictionary();
        NoLines = lines.Count == 0;
        SetAside = added.Any(pair => lines.Any(line => line.Id == pair.Key && line.PerMonth(today) != pair.Value));

        Results = new[] { scenario, other }
            .OfType<Scenario>()
            .Select(shown => Result(shown, lines, incomes, added, today))
            .ToList();
        return Page();
    }

    private static ScenarioResult Result(Scenario scenario, IReadOnlyList<BudgetLine> lines, IReadOnlyList<Income> incomes,
        IReadOnlyDictionary<long, decimal> added, DateOnly today)
    {
        var runway = Runways.Make(scenario.Start, scenario.Incomes, scenario.OneOffs, scenario.Savings, lines, scenario.Cuts);
        var persons = BudgetView.Owners(lines, incomes)
            .Union(scenario.Incomes.Select(income => income.Owner))
            .Where(owner => owner != BudgetView.Joint)
            .Order(StringComparer.Ordinal)
            .ToList();
        var now = lines.ToDictionary(line => line.Id,
            line => added.TryGetValue(line.Id, out var perMonth) ? perMonth : line.PerMonth(today));
        var current = Shares.Current(incomes, today).ToDictionary(income => income.Owner, income => income.Amount);
        var incomeNow = persons.Select(person => new PersonIncome(person, current.GetValueOrDefault(person))).ToList();
        var sharesNow = Divide(BudgetView.JointPerMonthOn(lines, today, added), incomeNow, today);

        var phases = Runways.Phases(runway, persons, scenario.Incomes, lines, scenario.Cuts);
        var shown = phases.Select((phase, index) => Phase(phase, index == phases.Count - 1, incomeNow, sharesNow, now, today)).ToList();

        var names = lines.ToDictionary(line => line.Id);
        var cuts = Runways.Effects(scenario.Start, scenario.Incomes, scenario.OneOffs, scenario.Savings, lines, scenario.Cuts)
            .Where(effect => names.ContainsKey(effect.Cut.LineId) && (effect.SavesPerMonth != 0 || effect.MonthsAdded != 0))
            .OrderByDescending(effect => effect.SavesPerMonth)
            .Select(effect =>
            {
                var line = names[effect.Cut.LineId];
                return new ResultCut(line.Id, $"{line.Owner}/{line.Group}",
                    line.Owner == BudgetView.Joint ? null : line.Owner, BudgetForms.Named(line), effect.SavesPerMonth, Longer(effect));
            })
            .ToList();

        return new ScenarioResult(scenario, runway, Sentence(runway), shown, cuts, SavingsChart.Of(runway, scenario.Savings));
    }

    private static ResultPhase Phase(Phase phase, bool last, IReadOnlyList<PersonIncome> incomeNow,
        IReadOnlyDictionary<string, Share> sharesNow, IReadOnlyDictionary<long, decimal> now, DateOnly today)
    {
        var lastDayNow = new DateOnly(today.Year, today.Month, 1).AddMonths(1).AddDays(-1);
        var lastDay = phase.From.AddMonths(1).AddDays(-1);
        var groups = phase.Costs
            .Where(cost => cost.Line.On(today) is not null || cost.Line.On(lastDay) is not null || cost.Line.On(lastDayNow) is not null)
            .GroupBy(cost => (cost.Line.Owner, cost.Line.Group))
            .Select(group =>
            {
                var rows = group.Select(cost => new ResultLine(cost.Line.Id, BudgetForms.Named(cost.Line),
                        Monthly.Of(now[cost.Line.Id], cost.Then)))
                    .Where(row => row.Total != Monthly.Of(0m, 0m))
                    .ToList();
                return new ResultGroup(group.Key.Owner, group.Key.Group,
                    Monthly.Of(rows.Sum(row => row.Total.Now), rows.Sum(row => row.Total.Then)), rows);
            })
            .Where(group => group.Lines.Count > 0)
            .OrderBy(group => group.Owner != BudgetView.Joint)
            .ThenBy(group => group.Owner, StringComparer.Ordinal)
            .ThenByDescending(group => group.Total.Now)
            .ToList();

        var people = incomeNow.Zip(phase.Incomes, (before, then) => (before.Owner, Total: Monthly.Of(before.PerMonth, then.PerMonth)))
            .ToList();
        var income = Monthly.Of(people.Sum(person => person.Total.Now), people.Sum(person => person.Total.Then));
        var costs = Monthly.Of(groups.Sum(group => group.Total.Now), groups.Sum(group => group.Total.Then));
        var sharesThen = Divide(phase.Costs.Where(cost => cost.Line.Owner == BudgetView.Joint).Sum(cost => cost.Then),
            phase.Incomes, phase.From);
        var shares = incomeNow.Select(person => new PersonShare(person.Owner,
            sharesNow.GetValueOrDefault(person.Owner), sharesThen.GetValueOrDefault(person.Owner))).ToList();

        return new ResultPhase(phase.From, Label(phase, last), people, income, groups, costs,
            Monthly.Of(income.Now - costs.Now, income.Then - costs.Then), shares);
    }

    private static Dictionary<string, Share> Divide(decimal joint, IReadOnlyList<PersonIncome> incomes, DateOnly date) =>
        Shares.Divide(joint, incomes.Select(income => new Income(income.Owner, income.PerMonth, null)).ToList(), date)
            .ToDictionary(share => share.Owner);

    private static string Label(Phase phase, bool last)
    {
        if (last)
            return $"{Dutch.MonthYear(phase.From)} and later";
        if (phase.From == phase.UpTo)
            return Dutch.MonthYear(phase.From);

        var from = phase.From.Year == phase.UpTo.Year ? Dutch.Month(phase.From.Month) : Dutch.MonthYear(phase.From);
        return $"{from} up to and including {Dutch.MonthYear(phase.UpTo)}";
    }

    private static string Sentence(Runway runway)
    {
        if (runway.RunsOutIn is not { } month)
            return $"With these choices, the savings do not run out within {Runways.Horizon / 12} years.";

        var lasted = runway.Months.TakeWhile(other => other.Month < month).Count();
        if (lasted > 0)
            return $"With these choices, the savings are used up in {Dutch.MonthYear(month)}, after {Months(lasted)}.";

        var first = runway.Months[0];
        return first.In + first.OneOffs < first.Out
            ? $"With these choices, there is a shortage from the first month, {Dutch.MonthYear(month)}."
            : $"With these choices, the savings are below the amount that must not be touched from the first month, {Dutch.MonthYear(month)}.";
    }

    private static string Longer(CutEffect effect)
    {
        if (effect.DoesNotRunOutAnyMore)
            return "no longer runs out";

        if (effect.RunsOutWithout is null && effect.RunsOutWith is null)
            return "does not run out either way";

        return effect.MonthsAdded switch
        {
            null => "runs out",
            0 => "no month longer",
            { } months when months < 0 => $"{Months(-months)} shorter",
            { } months => $"{Months(months)} longer",
        };
    }

    private static string Months(int count) => count == 1 ? "1 month" : $"{count} months";
}
