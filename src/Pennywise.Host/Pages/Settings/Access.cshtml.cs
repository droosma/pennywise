using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Pennywise.Data;

namespace Pennywise.Host.Pages.Settings;

[ExpiredForm]
public sealed class AccessModel(Users users, AccessRequests requests, TimeProvider time) : PageModel
{
    private const string NotWaiting =
        "Dit account wacht niet op toegang. Vraag de persoon om af te melden en opnieuw aan te melden.";

    public IReadOnlyList<User> Listed { get; private set; } = [];
    public IReadOnlyList<AccessRequest> Waiting { get; private set; } = [];
    public IReadOnlyList<string> Persons { get; private set; } = [];
    public AccessRequest? Asked { get; private set; }
    public string? Message { get; private set; }
    public string Me => CurrentUser.From(User)!.Id;

    public void OnGet(string? toevoegen, string? fout)
    {
        Load();
        if (fout == "verlopen")
            Message = "De pagina was verlopen. Er is niets veranderd. Probeer het opnieuw.";

        if (toevoegen is null)
            return;

        Asked = Waiting.SingleOrDefault(request => request.Id == toevoegen);
        if (Asked is null)
            Message = NotWaiting;
    }

    public IActionResult OnPostToevoegen(string? id)
    {
        if (requests.Waiting.SingleOrDefault(request => request.Id == id) is not { } request)
            return Show(NotWaiting);

        users.Add(request.Id, request.Name, time.GetUtcNow());
        requests.Forget(request.Id);
        return RedirectToPage();
    }

    public IActionResult OnPostWeigeren(string? id)
    {
        requests.Forget(id ?? "");
        return RedirectToPage();
    }

    public IActionResult OnPostVerwijderen(string? id)
    {
        if (id == Me)
            return Show("Je kunt je eigen account niet verwijderen.");

        users.Remove(id ?? "");
        return RedirectToPage();
    }

    public IActionResult OnPostPersoon(string? id, string? person, string? van)
    {
        if (users.Find(id ?? "") is not { } user)
            return Show("Dit account staat niet meer op de lijst. Er is niets veranderd.");
        if (person is null || !users.Persons().Contains(person))
            return Show("Kies een persoon uit het budget. Er is niets veranderd.");

        try
        {
            users.SetPerson(user.Id, person);
        }
        catch (PersonTakenException taken)
        {
            return Show(
                $"{person} is al gekozen door {Name(taken.Holder.Name)}. Een persoon hoort bij één account. " +
                "Er is niets veranderd.");
        }

        return van == "start" ? Redirect("/") : RedirectToPage();
    }

    public string When(DateTimeOffset at)
    {
        var local = TimeZoneInfo.ConvertTime(at, time.LocalTimeZone);
        return $"{Dutch.Date(DateOnly.FromDateTime(local.DateTime))} om {local.Hour:00}:{local.Minute:00}";
    }

    public static string Name(string name) => name.Length == 0 ? "Zonder naam" : AccessRequests.Short(name);

    private PageResult Show(string message)
    {
        Load();
        Message = message;
        return Page();
    }

    private void Load()
    {
        Listed = users.All();
        Persons = users.Persons();
        Waiting = requests.Waiting;
    }
}
