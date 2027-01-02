using Microsoft.AspNetCore.Mvc;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Pages.Transactions;

public sealed record MonthBar(DateOnly Month, IReadOnlyList<decimal?> Balances);

[ExpiredForm]
public sealed class TimelineModel(
    TransactionStore store, BudgetStore budget, RuleStore rules, Users users, SavedNotices notices, BankNames names,
    BalanceStore balances, LinePayments counted, TimeProvider time, OpenQuestions questions)
    : ListFilterModel(store, budget, users, names)
{
    public const int FirstMonths = 2;
    public const int MostQuestionsInWords = 20;

    private Dictionary<long, ListedPayment> _listed = [];

    private Dictionary<long, SuggestedLine> _suggested = [];

    private IReadOnlyDictionary<string, int> _colours = new Dictionary<string, int>();

    public override string BasePath => PaymentReturn.Timeline;

    public TimelineDrawing Drawing { get; private set; } = null!;

    public IReadOnlyList<DrawnRow> Drawn { get; private set; } = [];

    public IReadOnlyDictionary<DateOnly, MonthBar> Months { get; private set; } = new Dictionary<DateOnly, MonthBar>();

    public IReadOnlyList<Account> Accounts => Words.Accounts;

    public IReadOnlySet<long> Hidden { get; private set; } = new HashSet<long>();

    public PaymentRows Rows { get; private set; } = null!;

    public IReadOnlyList<Chip> Chips { get; private set; } = [];

    public IReadOnlyList<(string Group, int Colour)> Colours =>
        _colours.OrderBy(colour => colour.Value).Select(colour => (colour.Key, colour.Value)).ToList();

    public bool Empty { get; private set; }

    public int Shown { get; private set; } = FirstMonths;

    public int Earlier { get; private set; }

    public int LeftOut { get; private set; }

    public long? Open { get; private set; }

    public long? Focus { get; private set; }

    public Notice? Notice { get; private set; }

    public string Back => Here();

    public bool AskOnce => Drawn.SelectMany(row => row.Cells).SelectMany(cell => cell)
        .Count(text => text.Ask is not null) > MostQuestionsInWords;

    public void OnGet(string? regel, string? door, string? van, string? tot, string? zoek, string? rekening, string? toon,
        string? wie, int? maanden, long? open, string? melding, long? rij, string? fout,
        string? winkel)
    {
        ReadFilter(regel, door, van, tot, zoek, rekening, toon, wie, winkel);
        Notice = fout == "verlopen" ? Host.Notice.Expired : notices.Find(melding);
        Shown = Math.Clamp(maanden ?? FirstMonths, FirstMonths, 1200);
        (Open, Focus) = (open, rij);

        var today = BudgetForms.Today(time);
        var household = Household;
        var stored = Transactions.Payments();
        var payments = Filter.LineId is null && Filter.LineIds is null ? stored : counted.Read();
        Empty = payments.Count == 0;
        var list = PaymentList.Of(payments, Filter, Words.Naming, AllLines, Transactions.Accounts());
        _listed = list.Rows.ToDictionary(row => row.Payment.Id);
        _colours = GroupColours.Of(AllLines, today);
        Hidden = Transactions.HiddenOnTimeline(CurrentUser.From(User)!.Id);
        var files = Transactions.Files();
        var statements = payments.Select(payment => payment.AccountId).Concat(files.Keys).ToHashSet();
        var lanes = Accounts
            .Where(account => !Hidden.Contains(account.Id))
            .Select(account => (Account: account, Wide: statements.Contains(account.Id)))
            .OrderByDescending(lane => lane.Wide)
            .ThenBy(lane => lane.Account.Kind)
            .ThenBy(lane => lane.Account.Id)
            .ToList();
        Drawing = new TimelineDrawing(lanes, Text);

        var timeline = Core.Timeline.Of(
            lanes.Select(lane => new Lane(lane.Account.Id, lane.Wide)).ToList(),
            list.Rows.Select(row => new TimelinePayment(row.Payment.Id, row.Payment.AccountId, row.Payment.Transaction.Date,
                row.Amount, Core.Timeline.OtherAccount(row.Payment, Accounts))).ToList(),
            Transactions.Linked());
        LeftOut = timeline.LeftOut.Count;
        var shown = Filter.Kind == PaymentKind.ToDo ? timeline : timeline.Latest(Shown, open ?? rij, household);
        if (Filter.Kind != PaymentKind.ToDo)
            Shown = Math.Max(Shown, shown.Rows.Select(row => household.Of(row.Date)).Distinct().Count());
        Earlier = timeline.Rows.SelectMany(row => row.PaymentIds).Count() - shown.Rows.SelectMany(row => row.PaymentIds).Count();
        Rows = new PaymentRows(Words, list, list.Rows, rules.All().ToDictionary(rule => rule.Id),
            BudgetForms.Names(People), Here(), household)
        {
            WithTransfers = true,
        };

        var known = Suggestions.Of(stored);
        var owners = AccountForm.Owners(People);
        _suggested = questions.Questions()
            .Select(question => (question.Payments,
                Line: SuggestedLine.For(question, known, AllLines, owner => AccountForm.Label(owners, owner))))
            .Where(found => found.Line is not null)
            .SelectMany(found => found.Payments.Select(payment => (payment.Id, Line: found.Line!)))
            .ToDictionary(found => found.Id, found => found.Line);

        Drawn = Drawing.Draw(shown.Rows, household);

        var histories = Drawing.Lanes
            .Select(lane => (
                History: AccountHistory.Of(lane.Account, Accounts, stored, files.GetValueOrDefault(lane.Account.Id) ?? []),
                Typed: (IReadOnlyList<Balance>)balances.All(lane.Account.Id)))
            .ToList();
        Months = Drawn.Select(row => row.NewMonth).OfType<DateOnly>().Distinct().ToDictionary(month => month, month =>
        {
            var end = household.EndOf(month);
            var date = end > today ? today : end;
            return new MonthBar(month, histories
                .Select(found => Core.Timeline.Balance(found.Typed, found.History, date))
                .ToList());
        });

        var unknown = PaymentList.Of(
            payments, Filter with { Kind = PaymentKind.ToDo }, Words.Naming, AllLines, Transactions.Accounts()).Rows
            .Count(row => !Hidden.Contains(row.Payment.AccountId));
        Chips = ChipsFor(unknown);
    }

    public IActionResult OnPostAccounts(long[] shown, string? terug)
    {
        var back = Url.IsLocalUrl(terug) && PaymentReturn.IsTimeline(terug) ? terug : BasePath;
        var hidden = Transactions.Accounts().Select(account => account.Id).Except(shown).ToList();
        if (hidden.Count == Transactions.Accounts().Count)
        {
            var refused = notices.Add(Host.Notice.Refused(["Choose at least one account. Nothing is changed."]));
            return Redirect($"{back}{(back.Contains('?') ? '&' : '?')}melding={refused}");
        }

        Transactions.HideOnTimeline(CurrentUser.From(User)!.Id, hidden);
        return Redirect(back);
    }

    public string Here(params string[] more) =>
        Address(Filter, [.. Shown > FirstMonths ? [$"maanden={Shown}"] : Array.Empty<string>(), .. more]);

    public string ListUrl => Address(Filter).Replace(BasePath, "/transacties", StringComparison.Ordinal);

    public string Details(long paymentId) =>
        Open == paymentId ? $"{Here()}#r{paymentId}" : $"{Here($"open={paymentId}")}#r{paymentId}";

    public IReadOnlyList<ListedPayment> Opened(TimelineRow row) =>
        Open is { } id && row.PaymentIds.Contains(id)
            ? OpenedIds(row, id).Where(_listed.ContainsKey).Select(found => _listed[found]).ToList()
            : [];

    private static IEnumerable<long> OpenedIds(TimelineRow row, long id) => row is MovesRow moves
        ? moves.Legs.First(leg => leg.PaymentIds.Contains(id)).PaymentIds
        : [id];

    private TimelineText Text(long id, TimelineItem? item)
    {
        var row = _listed[id];
        var read = Words.Read(row.Payment.Transaction);
        var account = Words.Account(row.Payment.AccountId);
        if (item is null)
            return new TimelineText("mv", read.Title, row.Amount, account) { PaymentId = id };

        if (item.OtherAccountId is { } other)
        {
            var moved = $"{(item.Amount > 0 ? "from" : "to")} {Words.Account(other)}";
            return new TimelineText(item.Amount > 0 ? "in" : "o", read.Title, item.Amount,
                Words.Account(Drawing.Lanes[item.Lane].Account.Id))
            {
                PaymentId = id,
                Tag = moved,
                TagClass = item.Amount > 0 ? "in" : "",
            };
        }

        var shown = Rows.Show(row, read);
        var unknown = shown.Class == "todo";
        var line = row.Parts.Select(part => part.LineId).OfType<long>().Select(Words.Find).FirstOrDefault();
        var group = line is not null && _colours.TryGetValue(line.Group, out var colour) ? $"g{colour}" : "o";
        return new TimelineText(unknown ? "q" : item.Amount > 0 ? "in" : group, read.Title, item.Amount, account)
        {
            PaymentId = id,
            Ask = unknown ? $"/transacties/anders/{id}?terug={Uri.EscapeDataString(Here())}" : null,
            Tag = unknown ? null : shown.Label,
            TagClass = item.Amount > 0 ? "in" : group,
            Person = unknown ? null : shown.Person,
            Suggested = unknown && _suggested.GetValueOrDefault(id) is { } suggested
                ? $"{(suggested.Person is null ? "" : $"{suggested.Person}: ")}{suggested.Name}, {suggested.Why}"
                : null,
        };
    }

    private IReadOnlyList<Chip> ChipsFor(int unknown)
    {
        var months = Shown > FirstMonths ? new[] { $"maanden={Shown}" } : [];
        Chip Toggle(string label, PaymentKind kind, int? count = null) => new(
            label, Address(Filter with { Kind = Filter.Kind == kind ? null : kind }, months), Filter.Kind == kind, count);
        Chip Person(string label, string value) => new(
            label, Address(Filter with { Owner = Filter.Owner == value ? null : value }, months), Filter.Owner == value, null);

        return
        [
            Toggle("Unknown", PaymentKind.ToDo, unknown),
            Toggle("Only between accounts", PaymentKind.OwnAccounts),
            .. Owners.Select(owner => Person(owner.Label, owner.Value)),
        ];
    }
}
