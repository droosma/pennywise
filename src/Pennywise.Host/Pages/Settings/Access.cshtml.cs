using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Pennywise.Data;

namespace Pennywise.Host.Pages.Settings;

[ExpiredForm]
public sealed class AccessModel(Users users, AccessRequests requests, TimeProvider time) : PageModel
{
    private const string NotWaiting =
        "This account is not waiting for access. Ask the person to sign out and sign in again.";

    public IReadOnlyList<User> Listed { get; private set; } = [];
    public IReadOnlyList<AccessRequest> Waiting { get; private set; } = [];
    public IReadOnlyList<string> Persons { get; private set; } = [];
    public AccessRequest? Asked { get; private set; }
    public User? Removing { get; private set; }
    public string? Message { get; private set; }
    public string Me => CurrentUser.From(User)!.Id;

    public void OnGet(string? toevoegen, string? verwijderen, string? fout)
    {
        Load();
        if (fout == "verlopen")
            Message = "The page had expired, so nothing changed. Try again.";

        Removing = Listed.SingleOrDefault(user => user.Id == verwijderen && user.Id != Me);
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
            return Show("You cannot remove your own account.");

        users.Remove(id ?? "");
        return RedirectToPage();
    }

    public IActionResult OnPostPersoon(string? id, string? person, string? van)
    {
        if (users.Find(id ?? "") is not { } user)
            return Show("This account is not on the list any more. Nothing changed.");
        if (person is null || !users.Persons().Contains(person))
            return Show("Choose a person from the budget. Nothing changed.");

        try
        {
            users.SetPerson(user.Id, person);
        }
        catch (PersonTakenException taken)
        {
            return Show(
                $"{Name(taken.Holder.Name)} already chose {person}, and a person belongs to one account. " +
                "Nothing changed.");
        }

        return van == "start" ? Redirect("/") : RedirectToPage();
    }

    public string When(DateTimeOffset at)
    {
        var local = TimeZoneInfo.ConvertTime(at, time.LocalTimeZone);
        return $"{Dutch.Date(DateOnly.FromDateTime(local.DateTime))} at {local.Hour:00}:{local.Minute:00}";
    }

    public static string Name(string name) => name.Length == 0 ? "No name" : AccessRequests.Short(name);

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
