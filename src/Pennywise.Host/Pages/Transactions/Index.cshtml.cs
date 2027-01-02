using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Pages.Transactions;

public sealed record Chip(string Label, string Url, bool On, int? Count);

public sealed record ToDoGroup(
    long Id, string Title, IReadOnlyList<ListedPayment> Rows, decimal Total, DateOnly First, DateOnly Last, int Size,
    bool Repayment, string? Hint, string? HintUrl)
{
    public string Value => $"{string.Join(',', Rows.Select(row => Ticking.Value(row.Payment)))}|{Size}";
}

public sealed record WaitingChip(string Label, string Url, int Count);

public sealed record ToDoView(
    IReadOnlyList<ToDoGroup> Groups, IReadOnlyList<Difference> Differences, IReadOnlyList<Chip> Accounts,
    IReadOnlyList<WaitingChip> Waiting, Chip Sort, int Guessed, IReadOnlyDictionary<long, int> Unknown, bool Asks)
{
    public string Order => string.Join(',', Groups.Select(group => group.Id));
}

public abstract class ListFilterModel(TransactionStore store, BudgetStore budget, Users users, BankNames names) : PageModel
{
    private static readonly (PaymentKind Kind, string Value)[] Kinds =
        [(PaymentKind.ToDo, "te-doen"), (PaymentKind.OwnAccounts, "eigen"), (PaymentKind.NotInTheBudget, "buiten"),
            (PaymentKind.ToComeBack, "tegoed")];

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

    public IReadOnlyList<HouseholdEvent> EventChoices { get; private set; } = [];

    public string? EventName { get; private set; }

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
        string? toon, string? wie, string? winkel, string? evenement = null)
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

        EventChoices = store.Events();
        var held = EventChoices.FirstOrDefault(one => long.TryParse(evenement, out var id) && one.Id == id);
        if (!string.IsNullOrEmpty(evenement) && held is null)
            Warnings.Add("This event does not exist. You see all payments.");
        EventName = held?.Name;

        Filter = new PaymentFilter(
            line, rule, from, until, string.IsNullOrWhiteSpace(zoek) ? null : zoek.Trim(), account?.Id, kind, owner, whole,
            shopOf, shop, held?.Id);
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
        if (filter.EventId is { } held)
            query.Add($"evenement={held}");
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

[ExpiredForm]
[RequestFormLimits(ValueCountLimit = 20_000)]
public sealed class IndexModel(
    TransactionStore store, BudgetStore budget, RuleStore rules, Users users, SavedNotices notices,
    BankNames names, OpenQuestions open, TimeProvider time, LinePayments counted, Ticking ticking,
    OwnAccountGuesses guesses, LoanReader lending, SettlementStore settlements)
    : ListFilterModel(store, budget, users, names)
{
    public const int PageSize = 100;
    public const string Newest = "date";
    private const string SortCookie = "sort";

    public override string BasePath => "/transacties";

    public PaymentList List { get; private set; } = new([]);

    public LineCosts? Costs { get; private set; }

    public bool WholeLine => Filter is { RuleId: null, AccountId: null, Search: null, Ids: null, EventId: null };

    public bool Empty { get; private set; }

    public int Number { get; private set; } = 1;

    public int Pages { get; private set; } = 1;

    public PaymentRows? Rows { get; private set; }

    public IReadOnlyList<Chip> Chips { get; private set; } = [];

    public Notice? Notice { get; private set; }

    public ToDoView? ToDo { get; private set; }

    public Pages.StillToCome? StillToCome { get; private set; }

    private LoanView? _loans;

    private LoanView Lending => _loans ??= lending.Read();

    public void OnGet(string? regel, string? door, string? van, string? tot, string? zoek, string? rekening, string? toon, string? wie,
        string? pagina, string? melding, long? rij, string? winkel, string? sort, string? fout, string? evenement)
    {
        toon ??= fout == "verlopen" ? "te-doen" : null;
        ReadFilter(regel, door, van, tot, zoek, rekening, toon, wie, winkel, evenement);
        Notice = fout == "verlopen" ? Host.Notice.Expired : notices.Find(melding);
        var lines = AllLines;
        var (line, from, until) = (Filter.LineId, Filter.From, Filter.Until);

        var payments = line is null && Filter.LineIds is null ? Transactions.Payments() : counted.Read();
        Empty = payments.Count == 0;
        var advanced = settlements.Open();
        var expected = Lending.Open
            .SelectMany(lent => lent.Costs.Select(cost => cost.Id)
                .Concat(lent.Borrowed is { } borrowed ? [borrowed.Row.Id] : Array.Empty<long>()))
            .Concat(advanced.Select(one => one.PaymentId)).ToHashSet();
        if (Filter.Kind == PaymentKind.ToComeBack)
        {
            var byId = Lending.Payments.ToDictionary(payment => payment.Id);
            StillToCome = new Pages.StillToCome(advanced.Select(one => new Pages.ToCome(
                one.PaymentId, byId[one.PaymentId].Transaction, Words.Naming.Of(byId[one.PaymentId].Transaction).Title,
                one.For, one.Date, one.Amount - one.Back, [])).ToList(), Lending) { InList = true };
        }

        List = PaymentList.Of(
            Filter.Kind == PaymentKind.ToComeBack
                ? payments.Where(payment => expected.Contains(payment.Id)).ToList()
                : payments,
            Filter, Words.Naming, lines, Transactions.Accounts());
        if (Words.Lines.FirstOrDefault(known => known.Id == line) is { } chosen)
            Costs = LineCosts.Of(List, chosen, from, until, BudgetForms.Today(time));
        Pages = Math.Max(1, (List.Rows.Count + PageSize - 1) / PageSize);
        var at = List.Rows.Select((row, index) => (row.Payment.Id, index)).FirstOrDefault(found => found.Id == rij);
        Number = at.Id != 0 ? (at.index / PageSize) + 1
            : int.TryParse(pagina, out var page) ? Math.Clamp(page, 1, Pages)
            : 1;
        var shown = List.Rows.Skip((Number - 1) * PageSize).Take(PageSize).ToList();
        if (Filter.Kind == PaymentKind.ToDo)
        {
            (ToDo, shown) = ReadToDo(payments, sort);
            Number = 1;
            Pages = 1;
        }

        Chips = ChipsFor(open.ToDo(), expected.Count);

        var ticks = ticking.Bar(shown.Select(row => row.Payment).ToList(), ListUrl(Number), melding);
        Notice = ticks.Draft?.Notice ?? Notice;
        var oneRow = Filter.LineId is not null || Filter.LineIds is not null;
        Rows = new PaymentRows(
            Words, List, shown, rules.All().ToDictionary(known => known.Id), BudgetForms.Names(People), ListUrl(Number),
            Household)
        {
            Ticks = ticks,
            Grouped = ToDo is not null,
            WithTransfers = Filter.Kind == PaymentKind.OwnAccounts || Filter.AccountId is not null,
            HiddenLine = Filter.LineId,
            HiddenPerson = Owners.FirstOrDefault(known => known.Value == Filter.Owner).Label,
            HiddenKind = Filter.Kind,
            Members = oneRow ? PaymentRows.MembersOf(payments) : null,
            Open = rij,
            Notice = Notice,
        };
    }

    private Dictionary<long, int> _perAccount = [];

    private (ToDoView, List<ListedPayment>) ReadToDo(IReadOnlyList<Payment> payments, string? sort)
    {
        if (sort is not null)
        {
            Response.Cookies.Append(SortCookie, sort == Newest ? Newest : "count", new CookieOptions
            {
                MaxAge = TimeSpan.FromDays(365), HttpOnly = true, SameSite = SameSiteMode.Lax, IsEssential = true,
            });
        }

        var newest = (sort ?? Request.Cookies[SortCookie]) == Newest;
        var within = PaymentList.Of(
                payments, Filter with { Search = null }, Words.Naming, AllLines, Transactions.Accounts()).Rows
            .ToDictionary(row => row.Payment.Id);
        var found = List.Rows.Select(row => row.Payment.Id).ToHashSet();
        var questions = open.All();
        var hints = open.Hints();
        var groups = questions
            .Select(question =>
            {
                var members = question.Payments
                    .Select(payment => within.GetValueOrDefault(payment.Id))
                    .OfType<ListedPayment>()
                    .ToList();
                var matching = members.Where(row => found.Contains(row.Payment.Id)
                    || ManyAnswers.Finds(Filter.Search, Texts(row.Payment.Transaction))).ToList();
                if (matching.Count == 0 && members.Count > 0 && ManyAnswers.Finds(Filter.Search,
                    members.SelectMany(row => Texts(row.Payment.Transaction))
                        .Append(Dutch.Euro(Math.Abs(members.Sum(row => row.Amount))))))
                {
                    matching = members;
                }

                return (Question: question, Rows: matching);
            })
            .Where(group => group.Rows.Count > 0)
            .Select(group => (group.Question, group.Rows, Hint: HintFor(group.Rows, hints)))
            .Select(group => new ToDoGroup(
                group.Question.Latest.Id, Words.Naming.Of(group.Question.Latest.Transaction).Title, group.Rows,
                group.Rows.Sum(row => row.Amount),
                group.Rows.Min(row => row.Payment.Transaction.Date), group.Rows.Max(row => row.Payment.Transaction.Date),
                group.Question.Payments.Count, IngCardCsv.IsRepayment(group.Question.Latest.Transaction),
                group.Hint.Text, group.Hint.Url))
            .ToList();
        groups = (newest
            ? groups.OrderByDescending(group => group.Last)
            : groups.OrderByDescending(group => group.Rows.Count))
            .ThenByDescending(group => Math.Abs(group.Total))
            .ThenBy(group => group.Id)
            .ToList();

        var differences = Bills.Differences(payments.Where(payment => within.ContainsKey(payment.Id)))
            .Where(difference => found.Contains(difference.Payment.Id)).ToList();

        var held = open.Held();
        List<WaitingChip> waiting = [];
        if (hints.TogetherGroups > 0)
            waiting.Add(new WaitingChip("Belong together", "/transacties/samen", hints.TogetherGroups));
        waiting.AddRange(held.Select(one => new WaitingChip(
            one.Account.Name, $"/transacties/rekeningen#held-{one.Account.Id}", one.Payments.Count)));
        if (Lending.Questions is var borrowed and > 0)
            waiting.Add(new WaitingChip("Borrowed money", BorrowedModel.Path, borrowed));
        if (hints.ReadyQuestions > 0)
            waiting.Add(new WaitingChip("Proposals", "/transacties/voorstellen", hints.ReadyQuestions));

        var perAccount = _perAccount = payments.Where(payment => payment.ToDo).CountBy(payment => payment.AccountId).ToDictionary();
        var accounts = Transactions.Accounts()
            .Where(account => perAccount.ContainsKey(account.Id) || account.Id == Filter.AccountId)
            .Where(account => Filter.Owner is null || account.Owner == Filter.Owner)
            .Select(account => new Chip(account.Name, Address(Filter with { AccountId = account.Id }),
                Filter.AccountId == account.Id, perAccount.GetValueOrDefault(account.Id)))
            .ToList();
        if (accounts.Count > 0)
        {
            accounts.Insert(0, new Chip("All accounts", Address(Filter with { AccountId = null }), Filter.AccountId is null,
                accounts.Sum(chip => chip.Count)));
        }

        var chip = new Chip(newest ? "Newest first" : "Most payments first",
            Address(Filter, $"sort={(newest ? "count" : Newest)}"), false, null);

        var unknown = differences.ToDictionary(
            difference => difference.Payment.Id,
            difference => payments.Count(payment => payment.Parts.Any(part => part.Unknown)
                && string.Equals(Bills.PartyKey(payment.Transaction), Bills.PartyKey(difference.Payment.Transaction),
                    StringComparison.OrdinalIgnoreCase)));

        return (new ToDoView(groups, differences, accounts, waiting, chip, guesses.Read().Guesses.Count, unknown,
            differences.Count > 0 || questions.Any(question => question.Payments.Any(payment => hints.IsAsked(payment.Id)))),
            groups.SelectMany(group => group.Rows).ToList());
    }

    private (string? Text, string? Url) HintFor(IReadOnlyList<ListedPayment> rows, Hints hints)
    {
        var ids = rows.Select(row => row.Payment.Id).ToList();
        var paired = ids.Count(hints.IsPaired);
        var some = paired < ids.Count ? $"{paired} of {ids.Count} " : "";
        if (ids.Where(hints.With.ContainsKey).Select(id => hints.With[id]).FirstOrDefault() is { } with)
            return ($"{some}with {Words.Naming.Of(with.Transaction).Title}?", "/transacties/samen");
        if (ids.Where(hints.Deposits.ContainsKey).Select(id => hints.Deposits[id]).FirstOrDefault() is { } person)
            return ($"{some}deposit of {person}?", "/transacties/samen");
        if (ids.Where(hints.Ready.ContainsKey).Select(id => hints.Ready[id]).FirstOrDefault() is { } thought)
        {
            var target = thought.Kind == ProposalKind.Outside ? "not in the budget"
                : string.Join(" and ", thought.LineIds.Select(Words.PersonFirst));
            return ($"{target}?", "/transacties/voorstellen");
        }

        return (null, null);
    }

    private IEnumerable<string> Texts(BankTransaction row) =>
        [row.CounterName, row.Description, Dutch.Euro(Math.Abs(row.Amount)), Words.Naming.Of(row).Title];

    public IActionResult OnPostTick() => Redirect(ticking.Save(Request.Form, CurrentUser.From(User)!.Id));

    public IActionResult OnPostUndo(string? key, string? terug) =>
        Redirect(ticking.Undo(key, Url.IsLocalUrl(terug) ? terug : "/transacties?toon=te-doen"));

    public string ListUrl(int page) => page > 1 ? Address(Filter, $"pagina={page}") : Address(Filter);

    private IReadOnlyList<Chip> ChipsFor(int questions, int expected)
    {
        var rest = Filter with { Kind = null, Owner = null };
        var toDo = Filter.Kind == PaymentKind.ToDo;
        var perPerson = Transactions.Accounts()
            .GroupBy(account => account.Owner)
            .ToDictionary(held => held.Key, held => held.Sum(account => _perAccount.GetValueOrDefault(account.Id)));
        Chip Of(string label, PaymentKind? kind, string? owner, int? count = null) =>
            new(label, Address(rest with { Kind = kind, Owner = owner }), Filter.Kind == kind && Filter.Owner == owner, count);

        Chip Holder(string label, string owner)
        {
            var on = Filter.Owner == owner;
            return new(label, Address(Filter with { Owner = on ? null : owner, AccountId = null }), on,
                perPerson.GetValueOrDefault(owner) is var count and > 0 ? count : null);
        }

        return
        [
            Of("All", null, null),
            Of("To do", PaymentKind.ToDo, null, questions) with { On = toDo },
            .. Owners.Select(owner => toDo ? Holder(owner.Label, owner.Value) : Of(owner.Label, null, owner.Value)),
            Of("Own accounts", PaymentKind.OwnAccounts, null),
            Of("Not in the budget", PaymentKind.NotInTheBudget, null),
            .. expected > 0 || Filter.Kind == PaymentKind.ToComeBack
                ? [Of("Still to come back", PaymentKind.ToComeBack, null, expected)]
                : Array.Empty<Chip>(),
        ];
    }
}
