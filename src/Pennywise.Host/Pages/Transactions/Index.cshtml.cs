using System.Globalization;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Pages.Transactions;

public sealed record Chip(string Label, string Url, bool On, int? Count);

public sealed class IndexModel(
    TransactionStore store, BudgetStore budget, RuleStore rules, Users users, SavedNotices notices,
    BankNames names, OpenQuestions open, TimeProvider time, LinePayments counted) : PageModel
{
    public const int PageSize = 100;

    private IReadOnlyList<(string Value, string Label)> _owners = [];

    private static readonly (PaymentKind Kind, string Value)[] Kinds =
        [(PaymentKind.ToDo, "te-doen"), (PaymentKind.OwnAccounts, "eigen"), (PaymentKind.NotInTheBudget, "buiten")];

    public PlacementWords Words { get; private set; } = null!;

    public PaymentFilter Filter { get; private set; } = new();

    public PaymentList List { get; private set; } = new([]);

    public LineCosts? Costs { get; private set; }

    public bool WholeLine => Filter is { RuleId: null, AccountId: null, Search: null };

    public bool Empty { get; private set; }

    public int Number { get; private set; } = 1;

    public int Pages { get; private set; } = 1;

    public PaymentRows? Rows { get; private set; }

    public IReadOnlyList<Chip> Chips { get; private set; } = [];

    public string? Toon => Filter.Kind is { } kind ? Kinds.Single(known => known.Kind == kind).Value : null;

    public Notice? Notice { get; private set; }

    public string? AccountName { get; private set; }

    public List<string> Warnings { get; } = [];

    public void OnGet(string? regel, string? door, string? van, string? tot, string? zoek, string? rekening, string? toon, string? wie,
        string? pagina, string? melding, long? rij)
    {
        var accounts = store.Accounts();
        _owners = AccountForm.Owners(users);
        var lines = budget.Lines();
        Words = new PlacementWords(lines, accounts, _owners, names.Read());
        _owners = _owners
            .Concat(lines.Select(known => (Value: known.Owner, Label: known.Owner)))
            .DistinctBy(known => known.Value)
            .ToList();
        Notice = notices.Find(melding);

        var from = Day(van);
        var until = Day(tot);
        if (from > until)
            Warnings.Add("“From” is after “Up to and including”, so nothing falls in this period.");

        long? line = null;
        IReadOnlyList<long>? whole = null;
        if (!string.IsNullOrEmpty(regel))
        {
            var ids = LineChooserField.Ids(regel);
            if (ids.Count == 0 || ids.Any(id => Words.Lines.All(known => known.Id != id)))
                Warnings.Add("This budget line does not exist. You see the payments of all budget lines.");
            else if (ids.Count == 1)
                line = ids[0];
            else
                whole = ids;
        }

        long? rule = long.TryParse(door, out var number) ? number : null;
        var account = accounts.FirstOrDefault(known => long.TryParse(rekening, out var id) && known.Id == id);
        if (!string.IsNullOrEmpty(rekening) && account is null)
            Warnings.Add("This account does not exist. You see the payments of all accounts.");
        AccountName = account?.Name;

        PaymentKind? kind = Kinds.Where(known => known.Value == toon).Select(known => (PaymentKind?)known.Kind).FirstOrDefault();
        var owner = _owners.Any(known => known.Value == wie) ? wie : null;
        if ((!string.IsNullOrEmpty(toon) && kind is null) || (!string.IsNullOrEmpty(wie) && owner is null))
            Warnings.Add("This choice does not exist. You see all payments.");

        Filter = new PaymentFilter(
            line, rule, from, until, string.IsNullOrWhiteSpace(zoek) ? null : zoek.Trim(), account?.Id, kind, owner, whole);

        var payments = line is null && whole is null ? store.Payments() : counted.Read();
        Empty = payments.Count == 0;
        List = PaymentList.Of(payments, Filter, Words.Naming, lines);
        if (Words.Lines.FirstOrDefault(known => known.Id == line) is { } chosen)
            Costs = LineCosts.Of(List, chosen, from, until, BudgetForms.Today(time));
        Pages = Math.Max(1, (List.Rows.Count + PageSize - 1) / PageSize);
        var at = List.Rows.Select((row, index) => (row.Payment.Id, index)).FirstOrDefault(found => found.Id == rij);
        Number = at.Id != 0 ? (at.index / PageSize) + 1
            : int.TryParse(pagina, out var page) ? Math.Clamp(page, 1, Pages)
            : 1;
        Chips = ChipsFor(open.Count());
        Rows = new PaymentRows(
            Words, List, List.Rows.Skip((Number - 1) * PageSize).Take(PageSize).ToList(),
            rules.All().ToDictionary(known => known.Id), BudgetForms.Names(users), ListUrl(Number))
        {
            WithTransfers = Filter.Kind == PaymentKind.OwnAccounts || Filter.AccountId is not null,
            HiddenLine = Filter.LineId,
            HiddenPerson = _owners.FirstOrDefault(known => known.Value == Filter.Owner).Label,
            HiddenKind = Filter.Kind,
            Open = rij,
            Notice = Notice,
        };
    }

    public string ChosenLines => Filter.LineIds is { } ids ? string.Join(',', ids) : $"{Filter.LineId}";

    public string? ChosenName => Filter.LineIds is { } ids ? Words.WholeLine(ids)
        : Filter.LineId is { } id ? Words.PersonFirst(id) : null;

    public LineChooserModel Chooser()
    {
        var tabs = LineChooser.Tabs(Words.Lines, DateOnly.MinValue);
        var chosen = Filter.LineIds ?? (Filter.LineId is { } id ? [id] : []);
        var open = Words.Lines.FirstOrDefault(line => chosen.Contains(line.Id))?.Owner
            ?? LineChooser.FirstTab([], [], tabs, Words.Lines);

        return new LineChooserModel(tabs, owner => AccountForm.Label(AccountForm.Owners(users), owner), open, "regel",
            chosen.ToHashSet());
    }

    public string ListUrl(int page) => Address(Filter, page);

    private IReadOnlyList<Chip> ChipsFor(int questions)
    {
        var rest = Filter with { Kind = null, Owner = null };
        Chip Of(string label, PaymentKind? kind, string? owner, int? count = null) =>
            new(label, Address(rest with { Kind = kind, Owner = owner }, 1), Filter.Kind == kind && Filter.Owner == owner, count);

        return
        [
            Of("All", null, null),
            Of("To do", PaymentKind.ToDo, null, questions),
            .. _owners.Select(owner => Of(owner.Label, null, owner.Value)),
            Of("Own accounts", PaymentKind.OwnAccounts, null),
            Of("Not in the budget", PaymentKind.NotInTheBudget, null),
        ];
    }

    private static string Address(PaymentFilter filter, int page)
    {
        var query = new List<string>();
        if (filter.LineIds is { } ids)
            query.Add($"regel={string.Join(',', ids)}");
        else if (filter.LineId is { } line)
            query.Add($"regel={line}");
        if (filter.RuleId is { } rule)
            query.Add($"door={rule}");
        if (filter.From is { } from)
            query.Add($"van={BudgetForms.Input(from)}");
        if (filter.Until is { } until)
            query.Add($"tot={BudgetForms.Input(until)}");
        if (filter.Search is { } search)
            query.Add($"zoek={Uri.EscapeDataString(search)}");
        if (filter.AccountId is { } account)
            query.Add($"rekening={account}");
        if (filter.Kind is { } kind)
            query.Add($"toon={Kinds.Single(known => known.Kind == kind).Value}");
        if (filter.Owner is { } owner)
            query.Add($"wie={Uri.EscapeDataString(owner)}");
        if (page > 1)
            query.Add($"pagina={page}");

        return query.Count == 0 ? "/transacties" : $"/transacties?{string.Join('&', query)}";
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
