using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Pennywise.Data;

namespace Pennywise.Host.Pages.Settings;

public sealed record RefusedChoice(string Id, string? Person, string? NewName, string Error);

public sealed record PersonChoice(IReadOnlyList<string> Persons, string Empty, string? Chosen, RefusedChoice? Refused, bool Required = false);

[ExpiredForm]
public sealed class AccessModel(Users users, AccessRequests requests, TimeProvider time) : PageModel
{
    private const string NotWaiting =
        "This account is not waiting for access. Ask the person to sign out and sign in again.";

    public const string NewPerson = "*new";

    public IReadOnlyList<User> Listed { get; private set; } = [];
    public IReadOnlyList<AccessRequest> Waiting { get; private set; } = [];
    public IReadOnlyList<string> Persons { get; private set; } = [];
    public AccessRequest? Asked { get; private set; }
    public User? Removing { get; private set; }
    public string? Message { get; private set; }
    public RefusedChoice? Refused { get; private set; }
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

    public IActionResult OnPostToevoegen(string? id, string? person, string? newName)
    {
        if (users.Find(id ?? "") is { } listed)
            return AlreadyIn(listed);
        if (requests.Waiting.SingleOrDefault(request => request.Id == id) is not { } request)
            return Show(NotWaiting);

        var isNew = person == NewPerson;
        var chosen = isNew ? Typed(newName) : BudgetForms.Clean(person);
        if (!isNew && chosen is not null && !users.Persons().Contains(chosen))
            return Refuse(request.Id, person, newName, "Choose a person from the list.");

        try
        {
            users.LetIn(request.Id, request.Name, time.GetUtcNow(), chosen, isNew);
        }
        catch (AlreadyLetInException already)
        {
            return AlreadyIn(already.User);
        }
        catch (PersonTakenException taken)
        {
            return Refuse(request.Id, person, newName, Taken(taken, chosen!));
        }
        catch (PersonRefusedException refused)
        {
            return Refuse(request.Id, person, newName, refused.Message);
        }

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

    public IActionResult OnPostPersoon(string? id, string? person, string? newName, string? van)
    {
        if (users.Find(id ?? "") is not { } user)
            return Show("This account is not on the list any more. Nothing changed.");
        var isNew = person == NewPerson;
        var chosen = isNew ? Typed(newName) : person;
        if (chosen is null || (!isNew && !users.Persons().Contains(chosen)))
            return Show("Choose a person from the budget. Nothing changed.");

        try
        {
            users.SetPerson(user.Id, chosen, isNew);
        }
        catch (PersonTakenException taken)
        {
            return Refuse(user.Id, person, newName, Taken(taken, chosen));
        }
        catch (PersonRefusedException refused)
        {
            return Refuse(user.Id, person, newName, refused.Message);
        }

        return van == "start" ? Redirect("/") : RedirectToPage();
    }

    public string When(DateTimeOffset at)
    {
        var local = TimeZoneInfo.ConvertTime(at, time.LocalTimeZone);
        return $"{Dutch.Date(DateOnly.FromDateTime(local.DateTime))} at {local.Hour:00}:{local.Minute:00}";
    }

    public static string Name(string name) => name.Length == 0 ? "No name" : AccessRequests.Short(name);

    private static string Typed(string? newName) => BudgetForms.Owner(null, newName, []);

    private static string Taken(PersonTakenException taken, string person) =>
        $"{Name(taken.Holder.Name)} already chose {person}, and a person belongs to one account. Nothing changed.";

    private PageResult AlreadyIn(User user) =>
        Show($"{Name(user.Name)} is already let in. Nothing changed.");

    private PageResult Refuse(string id, string? person, string? newName, string error)
    {
        Load();
        Asked = Waiting.SingleOrDefault(request => request.Id == id);
        Refused = new RefusedChoice(id, person, newName, error);
        return Page();
    }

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
