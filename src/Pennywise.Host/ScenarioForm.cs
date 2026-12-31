using System.Globalization;
using Pennywise.Core;
using Pennywise.Data;
using static Pennywise.Host.BudgetForms;

namespace Pennywise.Host;

public sealed class IncomeRow
{
    public string? Owner { get; set; }
    public string? Name { get; set; }
    public string? From { get; set; }
    public string? UpTo { get; set; }
    public string? Amount { get; set; }
}

public sealed class OneOffRow
{
    public string? Name { get; set; }
    public string? Month { get; set; }
    public string? Amount { get; set; }
}

public sealed class StopRow
{
    public string? Owner { get; set; }
    public string? Month { get; set; }
}

public sealed class ScenarioForm
{
    public const string BenefitName = "Benefit";
    public const string NewJobName = "New job";
    private const string MonthFormat = "yyyy-MM";

    public string? Name { get; set; }
    public string? Start { get; set; }
    public string? Savings { get; set; }
    public string? Keep { get; set; }
    public List<IncomeRow> Incomes { get; set; } = [];
    public List<OneOffRow> OneOffs { get; set; } = [];
    public List<StopRow> Stops { get; set; } = [];

    public static string InputMonth(DateOnly month) => month.ToString(MonthFormat, CultureInfo.InvariantCulture);

    public static ScenarioForm Of(Scenario scenario) => new()
    {
        Name = scenario.Name,
        Start = InputMonth(scenario.Start),
        Savings = Input(scenario.Savings.Amount),
        Keep = Input(scenario.Savings.KeepAtLeast),
        Incomes = scenario.Incomes.Select(income => new IncomeRow
        {
            Owner = income.Owner,
            Name = income.Name,
            From = InputMonth(income.From),
            UpTo = income.UpTo is { } upTo ? InputMonth(upTo) : null,
            Amount = Input(income.PerMonth),
        }).ToList(),
        OneOffs = scenario.OneOffs.Select(one => new OneOffRow
        {
            Name = one.Name,
            Month = InputMonth(one.Month),
            Amount = Input(one.Amount),
        }).ToList(),
    };

    public static DateOnly? TryMonth(string? text) =>
        DateOnly.TryParseExact(Clean(text), MonthFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var month)
        && month.Year is >= 2000 and <= 2999
            ? month
            : null;

    public static DateOnly Month(string? text, string field, IDictionary<string, string> errors)
    {
        if (TryMonth(text) is { } month)
            return month;

        errors[field] = "Enter a month as year-month, for example 2027-03.";
        return default;
    }

    public void StopSalary(int person, IDictionary<string, string> errors)
    {
        var stop = Stops[person];
        var field = $"Stops[{person}].Month";
        var month = Month(stop.Month, field, errors);
        if (errors.ContainsKey(field))
            return;

        var salary = Incomes.FirstOrDefault(income => income.Owner == stop.Owner);
        if (salary is null)
            errors[field] = $"{stop.Owner} has no income to stop.";
        else if (TryMonth(salary.From) > month)
            errors[field] = $"This income starts after {Dutch.MonthYear(month)}.";
        else
        {
            salary.UpTo = InputMonth(month);
            stop.Month = null;
        }
    }

    public void AddIncome(string owner, string name)
    {
        var last = TryMonth(Incomes.LastOrDefault(income => income.Owner == owner)?.UpTo);
        Incomes.Add(new IncomeRow
        {
            Owner = owner,
            Name = name,
            From = last is { } month ? InputMonth(month.AddMonths(1)) : null,
        });
    }

    public Scenario? Read(Scenario stored, IDictionary<string, string> errors)
    {
        var name = Clean(Name) ?? "";
        if (name.Length == 0)
            errors["Name"] = "Enter a name.";
        Length(name, "Name", NameLength, errors);
        var start = Month(Start, "Start", errors);
        var savings = BudgetForms.Amount(Savings, errors, "Savings");
        var keep = BudgetForms.Amount(Keep, errors, "Keep");
        if (!errors.ContainsKey("Savings") && keep > savings)
            errors["Keep"] = "This is more than the savings that count.";

        var incomes = Incomes.Select((row, index) => Read(row, $"Incomes[{index}]", errors)).ToList();
        var oneOffs = OneOffs.Select((row, index) => Read(row, $"OneOffs[{index}]", errors)).ToList();

        return errors.Count > 0
            ? null
            : stored with
            {
                Name = name,
                Start = start,
                Savings = new Savings(savings, keep),
                Incomes = incomes,
                OneOffs = oneOffs,
                Cuts = stored.Cuts.Select(cut => cut.From == stored.Start ? cut with { From = start } : cut).ToList(),
            };
    }

    public static IncomePeriod Read(IncomeRow row, string key, IDictionary<string, string> errors)
    {
        var name = Required(row.Name, $"{key}.Name", errors);
        var from = Month(row.From, $"{key}.From", errors);
        DateOnly? upTo = null;
        if (Clean(row.UpTo) is not null)
        {
            var month = Month(row.UpTo, $"{key}.UpTo", errors);
            if (!errors.ContainsKey($"{key}.UpTo"))
            {
                if (!errors.ContainsKey($"{key}.From") && month < from)
                    errors[$"{key}.UpTo"] = "The end is before the start.";
                upTo = month.AddMonths(1).AddDays(-1);
            }
        }

        var amount = BudgetForms.Amount(row.Amount, errors, $"{key}.Amount");
        return new IncomePeriod(row.Owner ?? "", name, amount, from, upTo);
    }

    private static OneOff Read(OneOffRow row, string key, IDictionary<string, string> errors) => new(
        Required(row.Name, $"{key}.Name", errors),
        BudgetForms.Amount(row.Amount, errors, $"{key}.Amount", canBeBelowZero: true),
        Month(row.Month, $"{key}.Month", errors));

    private static string Required(string? text, string field, IDictionary<string, string> errors)
    {
        var value = Clean(text) ?? "";
        if (value.Length == 0)
            errors[field] = "Enter a name.";
        Length(value, field, NameLength, errors);
        return value;
    }
}
