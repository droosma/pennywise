using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Pages.Scenarios;

public sealed record PersonIncomes(string Owner, IReadOnlyList<int> Rows, IReadOnlyList<string> Gaps);

[ExpiredForm]
public sealed class EditModel(ScenarioStore store, BudgetStore budget, SavedNotices notices) : PageModel
{
    public long Id { get; private set; }
    public string Title { get; private set; } = "";
    public ScenarioForm Form { get; private set; } = new();
    public IReadOnlyList<PersonIncomes> People { get; private set; } = [];
    public Dictionary<string, string> Errors { get; } = [];
    public Notice? Notice { get; private set; }
    public bool Unsaved { get; private set; }

    public IActionResult OnGet(long id, string? melding, string? fout)
    {
        if (Find(id) is not { } scenario)
            return Gone();

        Form = ScenarioForm.Of(scenario);
        Notice = fout == "verlopen" ? Notice.Expired : notices.Find(melding);
        Show(scenario);
        return Page();
    }

    public IActionResult OnPost(long id, ScenarioForm form, string? add, string? remove)
    {
        if (Find(id) is not { } scenario)
            return Gone();

        Form = form;
        var people = Owners(scenario);
        if (form.Incomes.Any(row => row.Owner is null || !people.Contains(row.Owner)))
            return BadRequest();

        if (add is not null || remove is not null)
        {
            if (!Change(add, remove, people))
                return BadRequest();

            Unsaved = true;
            Show(scenario);
            return Page();
        }

        for (var person = 0; person < form.Stops.Count; person++)
        {
            if (BudgetForms.Clean(form.Stops[person].Month) is not null)
                Errors[$"Stops[{person}].Month"] = "Select “Salary stops after this month” to use this month, or empty the field.";
        }

        if (form.Read(scenario, Errors) is { } changed)
        {
            try
            {
                store.Save(changed, CurrentUser.From(User)!.Id);
                return Redirect($"/scenarios/{id}?melding={notices.Add(Saved(changed))}");
            }
            catch (InvalidOperationException exception)
            {
                Errors["Name"] = exception.Message;
            }
        }

        Unsaved = true;
        Show(scenario);
        return Page();
    }

    private bool Change(string? add, string? remove, IReadOnlyList<string> people)
    {
        switch ((add ?? remove)!.Split(':'))
        {
            case ["stop", var text] when add is not null && Index(text, Form.Stops.Count) is { } person:
                Form.StopSalary(person, Errors);
                return true;
            case ["benefit", var text] when add is not null && Index(text, Form.Stops.Count) is { } person
                && Form.Stops[person].Owner is { } owner && people.Contains(owner):
                Form.AddIncome(owner, ScenarioForm.BenefitName);
                return true;
            case ["job", var text] when add is not null && Index(text, Form.Stops.Count) is { } person
                && Form.Stops[person].Owner is { } owner && people.Contains(owner):
                Form.AddIncome(owner, ScenarioForm.NewJobName);
                return true;
            case ["oneoff"] when add is not null:
                Form.OneOffs.Add(new OneOffRow());
                return true;
            case ["income", var text] when remove is not null && Index(text, Form.Incomes.Count) is { } row:
                Form.Incomes.RemoveAt(row);
                return true;
            case ["oneoff", var text] when remove is not null && Index(text, Form.OneOffs.Count) is { } row:
                Form.OneOffs.RemoveAt(row);
                return true;
            default:
                return false;
        }
    }

    private static int? Index(string text, int count) =>
        int.TryParse(text, out var index) && index >= 0 && index < count ? index : null;

    private Scenario? Find(long id) => store.All().FirstOrDefault(scenario => scenario.Id == id);

    private RedirectResult Gone() => Redirect($"/scenarios?melding={notices.Add(Notice.Refused([IndexModel.Gone]))}");

    private IReadOnlyList<string> Owners(Scenario scenario) => BudgetView.Owners(budget.Lines(), budget.Incomes())
        .Where(owner => owner != BudgetView.Joint)
        .Union(scenario.Incomes.Select(income => income.Owner))
        .ToList();

    private void Show(Scenario scenario)
    {
        Id = scenario.Id;
        Title = scenario.Name;
        var start = ScenarioForm.TryMonth(Form.Start);
        People = Owners(scenario).Select(owner =>
        {
            var rows = Enumerable.Range(0, Form.Incomes.Count).Where(index => Form.Incomes[index].Owner == owner).ToList();
            return new PersonIncomes(owner, rows, start is { } month ? Gaps(month, rows) : []);
        }).ToList();
        var typed = Form.Stops;
        Form.Stops = People.Select(person => new StopRow
        {
            Owner = person.Owner,
            Month = typed.FirstOrDefault(stop => stop.Owner == person.Owner)?.Month,
        }).ToList();
    }

    private IReadOnlyList<string> Gaps(DateOnly start, IReadOnlyList<int> rows)
    {
        var problems = new Dictionary<string, string>();
        var incomes = rows.Select(index => ScenarioForm.Read(Form.Incomes[index], "row", problems)).ToList();
        if (problems.Count > 0)
            return [];

        return IncomeGaps.In(start, incomes).Select(Sentence).ToList();
    }

    private static string Sentence(IncomeGap gap) => gap.UpTo switch
    {
        null => $"No income from {Dutch.MonthYear(gap.From)} on.",
        { } upTo when upTo == gap.From => $"No income in {Dutch.MonthYear(gap.From)}.",
        { } upTo => $"No income from {Dutch.MonthYear(gap.From)} up to and including {Dutch.MonthYear(upTo)}.",
    };

    private static Notice Saved(Scenario scenario)
    {
        var rows = scenario.Incomes.Select(income => new NoticeRow(
                $"{income.Owner}, {income.Name}", [Dutch.Euro(income.PerMonth)],
                $"per month from {Dutch.MonthYear(income.From)}" +
                (income.UpTo is { } upTo ? $" up to and including {Dutch.MonthYear(upTo)}" : "")))
            .Concat(scenario.OneOffs.Select(one => new NoticeRow(
                one.Name, [Dutch.Euro(one.Amount)], $"in {Dutch.MonthYear(one.Month)}")))
            .Append(new NoticeRow("Savings that count", [Dutch.Euro(scenario.Savings.Amount)]))
            .Append(new NoticeRow("Stays untouched", [Dutch.Euro(scenario.Savings.KeepAtLeast)]))
            .ToList();
        return new Notice([$"Saved. The scenario starts in {Dutch.MonthYear(scenario.Start)}."])
        {
            Rows = new NoticeRows(rows, "What is saved"),
        };
    }
}
