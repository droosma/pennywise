using System.Globalization;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Pages.Transactions;

public sealed class IndexModel(
    TransactionStore store, BudgetStore budget, RuleStore rules, Users users, SavedNotices notices) : PageModel
{
    public const int PageSize = 50;

    private IReadOnlyList<(string Value, string Label)> _owners = [];

    private IReadOnlyDictionary<long, Rule> _rules = new Dictionary<long, Rule>();

    public PlacementWords Words { get; private set; } = null!;

    public PaymentFilter Filter { get; private set; } = new();

    public PaymentList List { get; private set; } = new([]);

    public bool Empty { get; private set; }

    public int Number { get; private set; } = 1;

    public int Pages { get; private set; } = 1;

    public IEnumerable<ListedPayment> Shown => List.Rows.Skip((Number - 1) * PageSize).Take(PageSize);

    public Notice? Notice { get; private set; }

    public List<string> Warnings { get; } = [];

    public void OnGet(string? regel, string? door, string? van, string? tot, string? zoek, string? pagina, string? melding)
    {
        _owners = AccountForm.Owners(users);
        Words = new PlacementWords(budget.Lines(), store.Accounts(), _owners);
        _rules = rules.All().ToDictionary(rule => rule.Id);
        Notice = notices.Find(melding);

        var from = Day(van);
        var until = Day(tot);
        if (from > until)
            Warnings.Add("“Van” ligt na “Tot en met”, dus er valt niets in deze periode.");

        long? line = null;
        if (!string.IsNullOrEmpty(regel))
        {
            if (long.TryParse(regel, out var id) && Words.Lines.Any(known => known.Id == id))
                line = id;
            else
                Warnings.Add("Deze budgetregel bestaat niet. Je ziet de betalingen van alle budgetregels.");
        }

        long? rule = long.TryParse(door, out var number) ? number : null;
        Filter = new PaymentFilter(line, rule, from, until, string.IsNullOrWhiteSpace(zoek) ? null : zoek.Trim());

        var payments = store.Payments();
        Empty = payments.Count == 0;
        List = PaymentList.Of(payments, Filter);
        Pages = Math.Max(1, (List.Rows.Count + PageSize - 1) / PageSize);
        Number = int.TryParse(pagina, out var page) ? Math.Clamp(page, 1, Pages) : 1;
    }

    public string ListUrl(int page)
    {
        var query = new List<string>();
        if (Filter.LineId is { } line)
            query.Add($"regel={line}");
        if (Filter.RuleId is { } rule)
            query.Add($"door={rule}");
        if (Filter.From is { } from)
            query.Add($"van={BudgetForms.Input(from)}");
        if (Filter.Until is { } until)
            query.Add($"tot={BudgetForms.Input(until)}");
        if (Filter.Search is { } search)
            query.Add($"zoek={Uri.EscapeDataString(search)}");
        if (page > 1)
            query.Add($"pagina={page}");

        return query.Count == 0 ? "/transacties" : $"/transacties?{string.Join('&', query)}";
    }

    public (string Text, string? Link)? PlacedBy(ListedPayment row)
    {
        if (row.Parts.Count == 0)
            return null;

        var part = row.Parts[0];
        if (part.UserId is { } user)
        {
            var name = _owners.FirstOrDefault(owner => owner.Value == user).Label;
            return ($"Geplaatst door {name ?? "iemand die niet meer op de lijst staat"}", null);
        }

        if (part.RuleId is not { } id)
            return ("Herkend als eigen rekening", null);

        return _rules.TryGetValue(id, out var rule)
            ? ($"Door de regel: {PlacementWords.Conditions(rule)}", $"/transacties/regels#regel-{id}")
            : ("Door een regel die er niet meer is", null);
    }

    private DateOnly? Day(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return null;

        if (DateOnly.TryParseExact(text, BudgetForms.DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            return date;

        Warnings.Add($"Die datum klopt niet: “{text}”. Pennywise kijkt er niet naar.");
        return null;
    }
}
