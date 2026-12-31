using System.Globalization;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Pages.Transactions;

public sealed class IndexModel(
    TransactionStore store, BudgetStore budget, RuleStore rules, Users users, SavedNotices notices,
    BankNames names, TimeProvider time, LinePayments counted) : PageModel
{
    public const int PageSize = 50;

    private IReadOnlyDictionary<string, string> _names = new Dictionary<string, string>();

    private IReadOnlyDictionary<long, Rule> _rules = new Dictionary<long, Rule>();

    public PlacementWords Words { get; private set; } = null!;

    public PaymentFilter Filter { get; private set; } = new();

    public PaymentList List { get; private set; } = new([]);

    public LineCosts? Costs { get; private set; }

    public bool WholeLine => Filter is { RuleId: null, AccountId: null, Search: null };

    public bool Empty { get; private set; }

    public int Number { get; private set; } = 1;

    public int Pages { get; private set; } = 1;

    public IEnumerable<ListedPayment> Shown => List.Rows.Skip((Number - 1) * PageSize).Take(PageSize);

    public Notice? Notice { get; private set; }

    public string? AccountName { get; private set; }

    public List<string> Warnings { get; } = [];

    public void OnGet(string? regel, string? door, string? van, string? tot, string? zoek, string? rekening, string? pagina, string? melding)
    {
        _names = BudgetForms.Names(users);
        var accounts = store.Accounts();
        Words = new PlacementWords(budget.Lines(), accounts, AccountForm.Owners(users), names.Read());
        _rules = rules.All().ToDictionary(rule => rule.Id);
        Notice = notices.Find(melding);

        var from = Day(van);
        var until = Day(tot);
        if (from > until)
            Warnings.Add("“From” is after “Up to and including”, so nothing falls in this period.");

        long? line = null;
        if (!string.IsNullOrEmpty(regel))
        {
            if (long.TryParse(regel, out var id) && Words.Lines.Any(known => known.Id == id))
                line = id;
            else
                Warnings.Add("This budget line does not exist. You see the payments of all budget lines.");
        }

        long? rule = long.TryParse(door, out var number) ? number : null;
        var account = accounts.FirstOrDefault(known => long.TryParse(rekening, out var id) && known.Id == id);
        if (!string.IsNullOrEmpty(rekening) && account is null)
            Warnings.Add("This account does not exist. You see the payments of all accounts.");
        AccountName = account?.Name;

        Filter = new PaymentFilter(line, rule, from, until, string.IsNullOrWhiteSpace(zoek) ? null : zoek.Trim(), account?.Id);

        var payments = line is null ? store.Payments() : counted.Read();
        Empty = payments.Count == 0;
        List = PaymentList.Of(payments, Filter, Words.Naming);
        if (Words.Lines.FirstOrDefault(known => known.Id == line) is { } chosen)
            Costs = LineCosts.Of(List, chosen, from, until, BudgetForms.Today(time));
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
        if (Filter.AccountId is { } account)
            query.Add($"rekening={account}");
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
            var name = _names.TryGetValue(user, out var known)
                ? known.Length > 0 ? known : user
                : "somebody who is no longer on the list";
            return ($"Placed by {name}", null);
        }

        if (part.RuleId is not { } id)
            return ("Recognised as an own account", null);

        return _rules.TryGetValue(id, out var rule)
            ? ($"By the rule: {Words.Conditions(rule, row.Payment.Transaction)}", $"/transacties/regels#regel-{id}")
            : ("By a rule that no longer exists", null);
    }

    private DateOnly? Day(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return null;

        if (DateOnly.TryParseExact(text, BudgetForms.DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            return date;

        Warnings.Add($"That date is not right: “{text}”. Pennywise ignores it.");
        return null;
    }
}
