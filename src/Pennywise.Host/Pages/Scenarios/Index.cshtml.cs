using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Pennywise.Data;
using static Pennywise.Host.BudgetForms;

namespace Pennywise.Host.Pages.Scenarios;

[ExpiredForm]
public sealed class IndexModel(ScenarioStore store, SavedNotices notices, TimeProvider time) : PageModel
{
    public const string Gone = "This scenario does not exist any more.";

    public IReadOnlyList<Scenario> Scenarios { get; private set; } = [];
    public Dictionary<string, string> Errors { get; } = [];
    public string? Name { get; private set; }
    public string? Start { get; private set; }
    public long? Removing { get; private set; }
    public Notice? Notice { get; private set; }

    public void OnGet(long? weg, string? melding, string? fout)
    {
        Scenarios = store.All();
        Start = ScenarioForm.InputMonth(FirstOfNextMonth(time));
        Removing = weg;
        Notice = fout == "verlopen" ? Notice.Expired : notices.Find(melding);
        if (weg is not null && Scenarios.All(scenario => scenario.Id != weg))
            Notice = Notice.Refused([Gone]);
    }

    public IActionResult OnPost(string? name, string? start)
    {
        Name = name;
        Start = start;
        var clean = Clean(name) ?? "";
        if (clean.Length == 0)
            Errors["Name"] = "Enter a name.";
        Length(clean, "Name", NameLength, Errors);
        var month = ScenarioForm.Month(start, "Start", Errors);
        if (Errors.Count == 0)
        {
            try
            {
                return Redirect($"/scenarios/{store.Add(clean, month, CurrentUser.From(User)!.Id)}");
            }
            catch (InvalidOperationException exception)
            {
                Errors["Name"] = exception.Message;
            }
        }

        Scenarios = store.All();
        return Page();
    }

    public IActionResult OnPostCopy(long id)
    {
        var all = store.All();
        if (all.FirstOrDefault(scenario => scenario.Id == id) is not { } original)
            return Redirect($"/scenarios?melding={notices.Add(Notice.Refused([Gone]))}");

        var name = CopyName(original.Name, all);
        store.Copy(id, name, CurrentUser.From(User)!.Id);
        return Redirected($"Copied “{original.Name}” to “{name}”.");
    }

    public IActionResult OnPostRemove(long id)
    {
        if (store.All().FirstOrDefault(scenario => scenario.Id == id) is not { } scenario)
            return Redirect($"/scenarios?melding={notices.Add(Notice.Refused([Gone]))}");

        store.Remove(id);
        return Redirected($"Removed “{scenario.Name}”.");
    }

    private static string CopyName(string name, IReadOnlyList<Scenario> all)
    {
        for (var number = 1; ; number++)
        {
            var suffix = number == 1 ? " (copy)" : $" (copy {number})";
            var copy = name[..Math.Min(name.Length, NameLength - suffix.Length)] + suffix;
            if (all.All(scenario => !scenario.Name.Equals(copy, StringComparison.OrdinalIgnoreCase)))
                return copy;
        }
    }

    private RedirectResult Redirected(string text) => Redirect($"/scenarios?melding={notices.Add(new Notice([text]))}");
}
