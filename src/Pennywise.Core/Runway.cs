namespace Pennywise.Core;

public sealed record IncomePeriod(string Owner, string Name, decimal PerMonth, DateOnly From, DateOnly? UpTo);

public sealed record OneOff(string Name, decimal Amount, DateOnly Month);

public sealed record Savings(decimal Amount, decimal KeepAtLeast);

public sealed record RunwayMonth(DateOnly Month, decimal In, decimal OneOffs, decimal Out, decimal Left);

public sealed record Runway(IReadOnlyList<RunwayMonth> Months, DateOnly? RunsOutIn, decimal LowestLeft);

public sealed record CutEffect(Cut Cut, decimal SavesPerMonth, DateOnly? RunsOutWithout, DateOnly? RunsOutWith)
{
    public int? MonthsAdded => (RunsOutWithout, RunsOutWith) switch
    {
        (null, null) => 0,
        ({ } without, { } with) => (with.Year - without.Year) * 12 + with.Month - without.Month,
        _ => null,
    };

    public bool DoesNotRunOutAnyMore => RunsOutWithout is not null && RunsOutWith is null;
}

public sealed record PersonIncome(string Owner, decimal PerMonth);

public sealed record Phase(DateOnly From, DateOnly UpTo, IReadOnlyList<PersonIncome> Incomes, IReadOnlyList<ScenarioLine> Costs);

public static class Runways
{
    public const int Horizon = 60;

    public static Runway Make(DateOnly start, IReadOnlyList<IncomePeriod> incomes, IReadOnlyList<OneOff> oneOffs, Savings savings,
        IReadOnlyList<BudgetLine> lines, IReadOnlyList<Cut> cuts)
    {
        var months = new List<RunwayMonth>(Horizon);
        var left = savings.Amount;
        DateOnly? runsOutIn = null;
        for (var index = 0; index < Horizon; index++)
        {
            var month = FirstDay(start).AddMonths(index);
            var moneyIn = Active(incomes, month).Sum(income => income.PerMonth);
            var oneOff = oneOffs.Where(one => FirstDay(one.Month) == month).Sum(one => one.Amount);
            var moneyOut = Out(month, lines, cuts);
            left += moneyIn + oneOff - moneyOut;
            months.Add(new RunwayMonth(month, moneyIn, oneOff, moneyOut, left));

            if (runsOutIn is null && IsBelow(left, savings))
            {
                runsOutIn = month;
            }
        }

        return new Runway(months, runsOutIn, months.Min(month => month.Left));
    }

    public static IReadOnlyList<CutEffect> Effects(DateOnly start, IReadOnlyList<IncomePeriod> incomes, IReadOnlyList<OneOff> oneOffs,
        Savings savings, IReadOnlyList<BudgetLine> lines, IReadOnlyList<Cut> cuts)
    {
        var withAll = Make(start, incomes, oneOffs, savings, lines, cuts).RunsOutIn;
        var defaults = lines
            .Where(line => ScenarioCosts.Default(line) != CutKind.MustStay && cuts.All(cut => cut.LineId != line.Id))
            .Select(line => new Cut(line.Id, ScenarioCosts.Default(line), null, FirstDay(start)));
        return cuts.Concat(defaults)
            .Where(cut => cut.Kind != CutKind.MustStay)
            .Select(cut =>
            {
                var others = cuts.Where(other => other.LineId != cut.LineId)
                    .Append(cut with { Kind = CutKind.MustStay, PerMonth = null })
                    .ToList();
                var month = FirstDay(cut.From > start ? cut.From : start);
                return new CutEffect(
                    cut,
                    Out(month, lines, others) - Out(month, lines, cuts),
                    Make(start, incomes, oneOffs, savings, lines, others).RunsOutIn,
                    withAll);
            })
            .ToList();
    }

    public static IReadOnlyList<Phase> Phases(Runway runway, IReadOnlyList<string> persons, IReadOnlyList<IncomePeriod> incomes,
        IReadOnlyList<BudgetLine> lines, IReadOnlyList<Cut> cuts)
    {
        var phases = new List<Phase>();
        foreach (var month in runway.Months.Select(month => month.Month))
        {
            var active = Active(incomes, month).ToList();
            var perPerson = persons
                .Select(person => new PersonIncome(person, active.Where(income => income.Owner == person).Sum(income => income.PerMonth)))
                .ToList();
            var costs = ScenarioCosts.In(month, lines, cuts);
            if (phases.Count > 0 && phases[^1].Incomes.SequenceEqual(perPerson)
                && phases[^1].Costs.Select(line => line.Then).SequenceEqual(costs.Select(line => line.Then)))
            {
                phases[^1] = phases[^1] with { UpTo = month };
            }
            else
            {
                phases.Add(new Phase(month, month, perPerson, costs));
            }
        }

        return phases;
    }

    public static bool IsBelow(decimal left, Savings savings) => decimal.Round(left, 6) < savings.KeepAtLeast;

    private static IEnumerable<IncomePeriod> Active(IReadOnlyList<IncomePeriod> incomes, DateOnly month) =>
        incomes.Where(income => FirstDay(income.From) <= month && (income.UpTo is not { } upTo || month <= upTo));

    private static decimal Out(DateOnly month, IReadOnlyList<BudgetLine> lines, IReadOnlyList<Cut> cuts) =>
        ScenarioCosts.In(month, lines, cuts).Sum(line => line.Then);

    private static DateOnly FirstDay(DateOnly date) => new(date.Year, date.Month, 1);
}
