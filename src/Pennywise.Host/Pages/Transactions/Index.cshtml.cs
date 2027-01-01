using System.Globalization;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Pages.Transactions;

public sealed record Chip(string Label, string Url, bool On, int? Count);

public abstract class ListFilterModel(TransactionStore store, BudgetStore budget, Users users, BankNames names) : PageModel
{
    private static readonly (PaymentKind Kind, string Value)[] Kinds =
        [(PaymentKind.ToDo, "te-doen"), (PaymentKind.OwnAccounts, "eigen"), (PaymentKind.NotInTheBudget, "buiten")];

    protected TransactionStore Transactions => store;

    public HouseholdMonths Household => budget.Calendar();

    protected Users People => users;

    protected IReadOnlyList<(string Value, string Label)> Owners { get; private set; } = [];

    protected IReadOnlyList<BudgetLine> AllLines { get; private set; } = [];

    public abstract string BasePath { get; }

    public PlacementWords Words { get; private set; } = null!;

    public PaymentFilter Filter { get; protected set; } = new();

    public string? Toon => Filter.Kind is { } kind ? Kinds.Single(known => known.Kind == kind).Value : null;

    public string? AccountName { get; private set; }

    public List<string> Warnings { get; } = [];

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

    protected void ReadFilter(string? regel, string? door, string? van, string? tot, string? zoek, string? rekening,
        string? toon, string? wie, string? winkel)
    {
        var accounts = store.Accounts();
        Owners = AccountForm.Owners(users);
        AllLines = budget.Lines();
        Words = new PlacementWords(AllLines, accounts, Owners, names.Read());
        Owners = Owners
            .Concat(AllLines.Select(known => (Value: known.Owner, Label: known.Owner)))
            .DistinctBy(known => known.Value)
            .ToList();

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
        var owner = Owners.Any(known => known.Value == wie) ? wie : null;
        if ((!string.IsNullOrEmpty(toon) && kind is null) || (!string.IsNullOrEmpty(wie) && owner is null))
            Warnings.Add("This choice does not exist. You see all payments.");

        var (shopOf, shop) = ShopOf(winkel);

        Filter = new PaymentFilter(
            line, rule, from, until, string.IsNullOrWhiteSpace(zoek) ? null : zoek.Trim(), account?.Id, kind, owner, whole,
            shopOf, shop);
    }

    private (long? Of, IReadOnlyList<long>? Ids) ShopOf(string? winkel)
    {
        if (string.IsNullOrEmpty(winkel))
            return (null, null);

        var payments = store.Payments();
        if (payments.FirstOrDefault(known => long.TryParse(winkel, out var id) && known.Id == id) is not { } one)
        {
            Warnings.Add("This shop does not exist. You see the payments of all shops.");
            return (null, null);
        }

        var open = AccountShops.Same(one, AccountPurposes.Open(payments, one.AccountId));
        if (open.Count == 0)
            Warnings.Add("The payments of this shop are all answered. None is left to show here.");
        return (one.Id, open.Select(payment => payment.Id).ToList());
    }

    public string Address(PaymentFilter filter, params string[] more)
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
        if (filter.ShopOf is { } shopOf)
            query.Add($"winkel={shopOf}");
        if (filter.Kind is { } kind)
            query.Add($"toon={Kinds.Single(known => known.Kind == kind).Value}");
        if (filter.Owner is { } owner)
            query.Add($"wie={Uri.EscapeDataString(owner)}");
        query.AddRange(more);

        return query.Count == 0 ? BasePath : $"{BasePath}?{string.Join('&', query)}";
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

public sealed class IndexModel(
    TransactionStore store, BudgetStore budget, RuleStore rules, Users users, SavedNotices notices,
    BankNames names, OpenQuestions open, TimeProvider time, LinePayments counted)
    : ListFilterModel(store, budget, users, names)
{
    public const int PageSize = 100;

    public override string BasePath => "/transacties";

    public PaymentList List { get; private set; } = new([]);

    public LineCosts? Costs { get; private set; }

    public bool WholeLine => Filter is { RuleId: null, AccountId: null, Search: null, Ids: null };

    public bool Empty { get; private set; }

    public int Number { get; private set; } = 1;

    public int Pages { get; private set; } = 1;

    public PaymentRows? Rows { get; private set; }

    public IReadOnlyList<Chip> Chips { get; private set; } = [];

    public Notice? Notice { get; private set; }

    public void OnGet(string? regel, string? door, string? van, string? tot, string? zoek, string? rekening, string? toon, string? wie,
        string? pagina, string? melding, long? rij, string? winkel)
    {
        ReadFilter(regel, door, van, tot, zoek, rekening, toon, wie, winkel);
        Notice = notices.Find(melding);
        var lines = AllLines;
        var (line, from, until) = (Filter.LineId, Filter.From, Filter.Until);

        var payments = line is null && Filter.LineIds is null ? Transactions.Payments() : counted.Read();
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
            rules.All().ToDictionary(known => known.Id), BudgetForms.Names(People), ListUrl(Number), Household)
        {
            WithTransfers = Filter.Kind == PaymentKind.OwnAccounts || Filter.AccountId is not null,
            HiddenLine = Filter.LineId,
            HiddenPerson = Owners.FirstOrDefault(known => known.Value == Filter.Owner).Label,
            HiddenKind = Filter.Kind,
            Open = rij,
            Notice = Notice,
        };
    }

    public string ListUrl(int page) => page > 1 ? Address(Filter, $"pagina={page}") : Address(Filter);

    private IReadOnlyList<Chip> ChipsFor(int questions)
    {
        var rest = Filter with { Kind = null, Owner = null };
        Chip Of(string label, PaymentKind? kind, string? owner, int? count = null) =>
            new(label, Address(rest with { Kind = kind, Owner = owner }), Filter.Kind == kind && Filter.Owner == owner, count);

        return
        [
            Of("All", null, null),
            Of("To do", PaymentKind.ToDo, null, questions),
            .. Owners.Select(owner => Of(owner.Label, null, owner.Value)),
            Of("Own accounts", PaymentKind.OwnAccounts, null),
            Of("Not in the budget", PaymentKind.NotInTheBudget, null),
        ];
    }
}
