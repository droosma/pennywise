using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Pages.Transactions;

public sealed record PartRow(
    BudgetLine Line, string Name, string Under, AmountVersion Budgeted, string Typed, bool Comparable, decimal? More, DateOnly ChangeFrom, bool Wrong);

public sealed class PartsForm
{
    public List<long> Lines { get; set; } = [];

    public Dictionary<long, string?> Amounts { get; set; } = [];

    public string? Add { get; set; }

    public bool Every { get; set; }

    public bool New { get; set; }
}

[ExpiredForm]
public sealed class PartsModel(
    TransactionStore store, BudgetStore budget, RuleStore rules, Users users, Importer importer, SavedNotices notices,
    ProposalStore proposals, BankNames names, DepositReader deposits,
    OpenQuestions open) : PageModel
{
    private const decimal Rounding = 0.02m;

    private const string Changed = "This payment was changed in the meantime, so nothing is saved. Below is how it is now.";

    private IReadOnlyList<Payment> _payments = [];

    private Payment _payment = null!;

    private bool _ownAccount;

    public PlacementWords Words { get; private set; } = null!;

    public Payment Payment => _payment;

    public Question Question { get; private set; } = null!;

    public string Back { get; private set; } = "";

    public string? Refused { get; private set; }

    public string? Message { get; private set; }

    public string? Done { get; private set; }

    public IReadOnlyList<PartRow> Rows { get; private set; } = [];

    public IReadOnlyList<BudgetLine> Choices { get; private set; } = [];

    public PartsForm Form { get; private set; } = new();

    public DateOnly? From { get; private set; }

    public DateOnly? Since { get; private set; }

    public decimal? Rise { get; private set; }

    public bool Higher { get; private set; }

    public decimal Together { get; private set; }

    public decimal Paid => -_payment.Transaction.Amount;

    public decimal Left => Math.Abs(Paid - Together) <= Rounding ? 0m : Paid - Together;

    public string Seen => string.Join(';', _payment.Parts);

    public string? Impossible => _payment.Transaction.Amount >= 0m
        ? "Only a payment that went out has parts."
        : _ownAccount
            ? "This payment is a transfer between your own accounts, so it has no parts."
            : null;

    public IActionResult OnGet(long id, string? terug, string? fout, [FromQuery(Name = "new")] bool isNew)
    {
        if (!Load(id, terug))
            return Missing();

        if (fout == "verlopen")
            Message = "The page had expired, so nothing is saved. Try again.";
        if (Impossible is null)
            Start(isNew);

        return Page();
    }

    public IActionResult OnPost(long id, string? terug, string? seen, [FromForm(Name = "do")] string? press, PartsForm form)
    {
        if (!Load(id, terug))
            return Missing();

        if (Impossible is not null)
            return Page();

        if ((seen ?? "") != Seen)
            return Stale();

        Form = form;
        Form.Lines = Form.Lines.Distinct().Where(line => Choices.Any(known => known.Id == line)).ToList();
        Add();
        var (verb, line) = Press(press);
        if (verb == "drop")
            Drop(line);

        Show();
        return verb switch
        {
            "save" => Save(),
            "change" => ChangeBudget(line),
            _ => Page(),
        };
    }

    public IActionResult OnPostWhich(long id, string? seen, string? part)
    {
        if (!Load(id, "/transacties/vragen"))
            return Missing();

        var difference = Bills.Differences(_payments).FirstOrDefault(open => open.Payment.Id == id);
        if (difference is null || (seen ?? "") != Seen)
            return Redirected(Notice.Refused(["Nothing is saved: this question changed in the meantime."]));

        if (part == "new")
            return Redirect($"/transacties/rekening/{id}?new=true&terug=%2Ftransacties%2Fvragen");

        if (!long.TryParse(part, out var line) || difference.Parts.All(known => known.LineId != line))
            return Redirected(Notice.Refused(["Nothing is saved. Choose which part it is."]));

        var parts = difference.Parts
            .Select(known => known.LineId == line ? known with { Amount = known.Amount + difference.Amount } : known)
            .ToList();
        if (parts.Any(known => known.Amount == 0m || (known.LineId == line && known.Amount < 0m)))
            return Redirected(Notice.Refused([$"Nothing is saved: the difference is more than {Words.Line(line)}. Change the parts by hand."]));

        var every = Standing() is not null;
        return Keep(parts, every ? Start(Bills.Since(_payment, _payments)) : null);
    }

    private BillParts? Standing() =>
        rules.SaidOnce(_payment.Id) is null && Bills.PartyKey(_payment.Transaction) is { } party
            ? Bills.For(party, _payment.Transaction.Date, rules.Bills())
            : null;

    private DateOnly Start(DateOnly since)
    {
        var counting = Bills.PartyKey(_payment.Transaction) is { } party
            ? Bills.For(party, _payment.Transaction.Date, rules.Bills())?.From
            : null;
        return counting > since ? counting.Value : since;
    }

    private void Start(bool isNew)
    {
        var (lines, amounts) = Before();
        Form = new PartsForm
        {
            Lines = lines,
            Amounts = amounts.ToDictionary(part => part.Key, part => (string?)BudgetForms.Input(part.Value)),
            Every = Standing() is not null
                || (Bills.PartyKey(_payment.Transaction) is not null
                    && Bills.PaidTo(_payment, _payments).Count > 1
                    && rules.SaidOnce(_payment.Id) is null),
            New = isNew,
        };
        Show();
    }

    private (List<long> Lines, Dictionary<long, decimal> Amounts) Before()
    {
        var date = _payment.Transaction.Date;
        var known = rules.SaidOnce(_payment.Id)
            ?? (Bills.PartyKey(_payment.Transaction) is { } party ? Bills.For(party, date, rules.Bills()) : null);
        if (known is not null)
        {
            var parts = known.Parts.Where(part => Choices.Any(line => line.Id == part.LineId)).ToList();
            return (parts.Select(part => part.LineId).ToList(), parts.ToDictionary(part => part.LineId, part => part.Amount));
        }

        var chosen = LinesOf(_payment);
        if (chosen.Count == 0)
        {
            chosen = Bills.PaidTo(_payment, _payments)
                .Where(other => other.Id != _payment.Id)
                .Reverse()
                .Select(LinesOf)
                .FirstOrDefault(lines => lines.Count > 0) ?? [];
        }

        if (chosen.Count == 0
            && Core.Rules.Match(_payment.Transaction, Words.Accounts, rules.All()) is RuleTarget.Lines named)
        {
            chosen = named.Ids.ToList();
        }

        var lines = Choices.Where(line => chosen.Contains(line.Id)).ToList();
        return (lines.Select(line => line.Id).ToList(),
            lines.ToDictionary(line => line.Id, line => Bills.Budgeted(line, date).Amount));
    }

    private List<long> LinesOf(Payment payment) => payment.Parts
        .Where(part => part.LineId is { } id && Choices.Any(line => line.Id == id))
        .Select(part => part.LineId!.Value)
        .ToList();

    private void Add()
    {
        var added = LineChooserField.Ids(Form.Add)
            .Distinct()
            .Where(id => !Form.Lines.Contains(id) && Choices.Any(line => line.Id == id))
            .ToList();
        foreach (var id in added)
        {
            var line = Choices.First(known => known.Id == id);
            var left = Paid - Form.Lines.Sum(known => Typed(known) ?? 0m);
            Form.Amounts[id] = BudgetForms.Input(
                Form.New && added.Count == 1 && left != 0m ? left : Bills.Budgeted(line, _payment.Transaction.Date).Amount);
            Form.Lines.Add(id);
        }

        if (added.Count > 0)
            Form.New = false;
    }

    public LineChooserModel Chooser()
    {
        var date = _payment.Transaction.Date;
        var left = Words.Lines.Where(line => !Form.Lines.Contains(line.Id)).ToList();
        var tabs = LineChooser.Tabs(left, date);
        var chosen = Words.Lines.Where(line => Form.Lines.Contains(line.Id)).ToList();
        var earlier = chosen.All(line => line.Owner != BudgetView.Joint) ? Form.Lines : [];
        var open = LineChooser.FirstTab(
            deposits.WhoPaid(_payment.AccountId, _payment.Transaction), earlier, tabs, Words.Lines);

        return new LineChooserModel(tabs, owner => AccountForm.Label(AccountForm.Owners(users), owner), open, "Add",
            new HashSet<long>())
        {
            Focus = Form.New,
            AllUsed = LineChooser.Tabs(Words.Lines, date).Any(tab => tab.Count > 0),
        };
    }

    private void Drop(long line)
    {
        if (Form.Lines.Count == 1 && Form.Lines[0] == line)
        {
            Refused = "A bill has at least one part. Add another part first, then take this one out.";
            return;
        }

        Form.Lines.Remove(line);
    }

    private static (string? Verb, long Line) Press(string? press) =>
        press?.Split(':') is [var verb, var id] && long.TryParse(id, out var line) ? (verb, line) : (press, 0);

    private decimal? Typed(long line) =>
        Dutch.TryAmount(Form.Amounts.GetValueOrDefault(line) ?? "", out var amount) && amount != 0m ? amount : null;

    private void Show()
    {
        var date = _payment.Transaction.Date;
        var paid = Bills.PaidTo(_payment, _payments);
        var lines = Form.Lines.Select(id => Choices.Single(line => line.Id == id)).ToList();
        var usual = lines.GroupBy(line => Bills.Budgeted(line, date).Rhythm).MaxBy(group => group.Count())?.Key;
        Since = Bills.Since(_payment, _payments);
        var before = Bills.Before(_payment, _payments);
        Rise = before is not null && -before.Transaction.Amount < Paid ? Paid + before.Transaction.Amount : null;
        From = Bills.PartyKey(_payment.Transaction) is null ? null : Start(Since.Value);
        Together = lines.Sum(line => Typed(line.Id) ?? 0m);
        Higher = Rise is not null && Bills.Changed(_payment, _payments, Left);
        Rows = lines.Select(line =>
        {
            var budgeted = Bills.Budgeted(line, date);
            var comparable = Bills.SameRhythm(budgeted.Rhythm, paid.Select(other => other.Transaction.Date).ToList(), usual!.Value);
            var typed = Typed(line.Id);
            var start = From ?? date;
            return new PartRow(line, line.Part ?? line.Name, Under(line), budgeted, Form.Amounts.GetValueOrDefault(line.Id) ?? "",
                comparable, comparable && typed is { } amount && amount != budgeted.Amount ? amount - budgeted.Amount : null,
                budgeted.From > start ? budgeted.From.Value : start, Refused is not null && typed is null);
        }).ToList();
    }

    private string Under(BudgetLine line)
    {
        var where = line.Part is null ? line.Group : $"{line.Group} · {line.Name}";
        return line.Owner == BudgetView.Joint
            ? where
            : $"{where} · own costs of {AccountForm.Label(AccountForm.Owners(users), line.Owner)}";
    }

    private IActionResult Save()
    {
        if (Form.Lines.Count == 0)
        {
            Refused = "Add at least one part.";
            return Page();
        }

        if (Form.Lines.Any(line => Typed(line) is null))
        {
            Refused = "Enter an amount for each part, such as 1.234,56, or take the line out. Nothing is saved.";
            Show();
            return Page();
        }

        return Keep(Form.Lines.Select(line => new BillPart(line, Typed(line)!.Value)).ToList(),
            Form.Every ? From : null);
    }

    private RedirectResult Keep(IReadOnlyList<BillPart> parts, DateOnly? from)
    {
        var userId = CurrentUser.From(User)!.Id;
        var question = Question;
        store.SayWhatIsInIt(_payment.Id, parts, from, userId);
        proposals.Forget(Core.Questions.Key(question));

        var title = Words.Read(_payment.Transaction).Title;
        var count = parts.Count == 1 ? "1 part" : $"{parts.Count} parts";
        var text = new List<string> { $"Saved: {title} is divided over {count}." };
        if (from is { } start)
        {
            var party = Bills.PartyKey(_payment.Transaction)!;
            store.DivideAgain(party, budget.Lines(), userId);
            importer.PlaceUnplaced();
            var others = DividedSince(party, start);
            text.Add($"Every bill from {Dutch.Date(start)} is divided in this way." +
                (others > 0 ? $" Also divided now: {AnswerPageModel.Count(others)}." : ""));
        }

        var unknown = Bills.Divide(Paid, new BillParts(0, "", parts, from)).Unknown;
        if (unknown != 0m)
            text.Add($"{Dutch.Euro(Math.Abs(unknown))} stays unknown.");

        return Redirected(new Notice(text));
    }

    private int DividedSince(string party, DateOnly start)
    {
        var before = _payments.ToDictionary(payment => payment.Id, Division);
        return store.Payments().Count(payment => payment.Id != _payment.Id
            && payment.Transaction.Amount < 0m
            && payment.Transaction.Date >= start
            && string.Equals(Bills.PartyKey(payment.Transaction), party, StringComparison.OrdinalIgnoreCase)
            && !(before.TryGetValue(payment.Id, out var was) && was.SetEquals(Division(payment))));
    }

    private static HashSet<(long?, decimal)> Division(Payment payment) =>
        payment.Parts.Select(part => (part.LineId, part.Amount)).ToHashSet();

    private IActionResult ChangeBudget(long lineId)
    {
        if (Rows.FirstOrDefault(row => row.Line.Id == lineId) is not { Comparable: true } row
            || Typed(lineId) is not { } amount || amount < 0m)
        {
            Refused = "The budget is not changed: enter an amount of more than zero for this part.";
            return Page();
        }

        var from = row.ChangeFrom;
        try
        {
            budget.ChangeAmount(lineId, new AmountVersion(amount, row.Budgeted.Rhythm, from), null,
                CurrentUser.From(User)!.Id);
        }
        catch (InvalidOperationException)
        {
            Refused = $"The budget is not changed: {row.Name} is stopped on {Dutch.Date(from)}.";
            return Page();
        }

        Done = $"Saved in the budget: {row.Name} is {Dutch.Euro(amount)} from {Dutch.Date(from)}.";
        ReadLines();
        Show();
        return Page();
    }

    private RedirectResult Redirected(Notice notice)
    {
        var target = Back.Length > 0 ? Back : $"/transacties/anders/{_payment.Id}";
        return Redirect(PaymentReturn.To(target, notices.Add(notice), _payment.Id, "#saved"));
    }

    private PageResult Stale()
    {
        Message = Changed;
        ModelState.Clear();
        Start(false);
        return Page();
    }

    private void ReadLines()
    {
        Words = new PlacementWords(budget.Lines(), store.Accounts(), AccountForm.Owners(users), names.Read());
        Choices = Words.Lines.Where(line => !(_payment.Transaction.Date >= line.StoppedFrom)).ToList();
    }

    private bool Load(long id, string? terug)
    {
        _payments = store.Payments();
        if (_payments.SingleOrDefault(payment => payment.Id == id) is not { } payment)
            return false;

        _payment = payment;
        if (Url.IsLocalUrl(terug) && PaymentReturn.Allowed(terug))
            Back = terug;

        ReadLines();
        Question = open.Group([new OpenPayment(payment.Id, payment.AccountId, payment.Transaction)])[0];
        _ownAccount = Core.Rules.Match(payment.Transaction, Words.Accounts, []) is RuleTarget.Transfer;
        return true;
    }

    private ContentResult Missing() => new()
    {
        StatusCode = StatusCodes.Status404NotFound,
        ContentType = "text/plain; charset=utf-8",
        Content = "This payment does not exist.",
    };
}
