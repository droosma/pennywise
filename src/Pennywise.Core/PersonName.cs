namespace Pennywise.Core;

public static class PersonName
{
    public const int Longest = 100;

    public static string? Refusal(string name, IReadOnlyList<string> persons)
    {
        if (name.Length == 0)
            return "Type a name.";
        if (name.Equals(BudgetView.Joint, StringComparison.OrdinalIgnoreCase))
            return "Joint is the budget of both. Type the name of a person.";
        if (name.Length > Longest)
            return $"Use at most {Longest} characters.";
        return persons.FirstOrDefault(person => person.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } taken
            ? $"There is already a person {taken}. Choose that name in the list."
            : null;
    }
}
