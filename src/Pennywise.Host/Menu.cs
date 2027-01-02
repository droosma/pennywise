namespace Pennywise.Host;

public sealed record MenuPage(string Name, string Address, string Sign, params string[] Pages)
{
    public bool Holds(string? page) => Pages.Contains(page);
}

public sealed record MenuPlace(MenuPage Top, params MenuPage[] Below)
{
    public bool Holds(string? page) => Top.Holds(page) || Below.Any(below => below.Holds(page));

    public string? Current(string? page) => !Holds(page) ? null : Below.Length == 0 ? "page" : "true";
}

public static class Menu
{
    public const string ToDoList = "/Transactions/Index?toon=te-doen";

    public static readonly MenuPlace Overview = new(new MenuPage("Overview", "/", "overview", "/Index"));

    public static readonly MenuPlace ToDo = new(new MenuPage("To do", "/transacties?toon=te-doen", "todo",
        ToDoList, "/Transactions/Questions", "/Transactions/Proposals", "/Transactions/Together"));

    public static readonly MenuPlace Transactions = new(
        new MenuPage("Transactions", "/transacties", "transactions"),
        new MenuPage("List", "/transacties", "list",
            "/Transactions/Index", "/Transactions/Place", "/Transactions/Parts", "/Transactions/Name",
            "/Transactions/Event"),
        new MenuPage("Timeline", "/transacties/tijdlijn", "timeline", "/Transactions/Timeline"),
        new MenuPage("Rules", "/transacties/regels", "rules", "/Transactions/Rules"));

    public static readonly MenuPlace Budget = new(
        new MenuPage("Budget", "/budget", "budget"),
        new MenuPage("Lines", "/budget", "lines",
            "/Budget/Index", "/Budget/Line", "/Budget/Calculation", "/Budget/Update", "/Budget/Start",
            "/Budget/Extra"),
        new MenuPage("Income and deposit", "/budget/inkomen", "income", "/Budget/Incomes", "/Budget/Deposit"),
        new MenuPage("Meters", "/budget/meters", "meters", "/Budget/Meters"),
        new MenuPage("What changed", "/budget/geschiedenis", "changes", "/Budget/History"));

    public static readonly MenuPlace Accounts = new(new MenuPage("Accounts", "/rekeningen", "accounts",
        "/Accounts/Index", "/Accounts/Type", "/Transactions/Accounts", "/Transactions/OwnAccounts"));

    public static readonly MenuPlace Scenarios = new(new MenuPage("Scenarios", "/scenarios", "scenarios",
        "/Scenarios/Index", "/Scenarios/Edit", "/Scenarios/Lines", "/Scenarios/Result"));

    public static readonly MenuPage Import = new("Import bank files", "/transacties/inlezen", "import",
        "/Transactions/Import");

    public static readonly MenuPage Access = new("Access", "/instellingen/toegang", "me", "/Settings/Access");

    public static readonly IReadOnlyList<MenuPlace> Places =
        [Overview, ToDo, Transactions, Budget, Accounts, Scenarios];

    public static readonly IReadOnlyList<MenuPlace> OnAPhone = [Overview, ToDo, Budget, Accounts];
}
