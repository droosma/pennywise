using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Pages.Transactions;

public sealed record NextSteps(int OwnAccounts, int Together, int? Proposals, int Rest);

public sealed record ImportedFile(
    string FileName, IReadOnlyList<(string Name, string LastDigits)> Accounts, Period? Period)
{
    public string? Problem { get; init; }

    public IReadOnlyList<RowError> Errors { get; init; } = [];

    public ImportCounts? Counts { get; init; }

    public int Rows { get; init; }

    public bool LeftOut { get; init; }

    public bool MayBeCutOff { get; init; }

    public string Status => LeftOut ? "Left out"
        : Counts is null ? "Not saved"
        : Counts.New > 0 ? "Done"
        : Counts.Changed.Count > 0 ? "Not saved"
        : "Nothing new";
}

[ExpiredForm]
[RequestSizeLimit(BodyLimit)]
[RequestFormLimits(MultipartBodyLengthLimit = BodyLimit, MemoryBufferThreshold = BodyLimit)]
public sealed partial class ImportModel(
    TransactionStore store, BalanceStore balances, BudgetStore budget, Users users, Importer importer,
    OwnAccountGuesses guesses, OpenQuestions open, OpenProposals proposed, TogetherProposals together,
    BankNames names, RuleStore rules) : PageModel
{
    public const int FileLimit = 10 * 1024 * 1024;
    public const int FileCount = 20;
    private const int BodyLimit = FileCount * FileLimit + 1024 * 1024;
    private const string TooLarge = "This file is larger than 10 MB, so nothing is saved. Download a shorter period at your bank.";

    private sealed record Upload(string FileName, List<BankTransaction> Rows, BankStatement? Read, string? Problem)
    {
        public int? Chosen { get; init; }
    }

    private IReadOnlyDictionary<long, Payment> _stored = new Dictionary<long, Payment>();

    private IReadOnlyDictionary<long, Rule> _rules = new Dictionary<long, Rule>();

    private IReadOnlyDictionary<string, string> _users = new Dictionary<string, string>();

    public string? Message { get; private set; }

    public IReadOnlyList<AccountForm> Unknown { get; private set; } = [];

    public IReadOnlyList<string> Left { get; private set; } = [];

    public bool Saved { get; private set; }

    public IReadOnlyList<int> Held { get; private set; } = [];

    public IReadOnlyList<(string Value, string Label)> Owners { get; private set; } = [];

    public int Repaid { get; private set; }

    public int Released { get; private set; }

    public int AskedAgain { get; private set; }

    public IReadOnlyList<Payment> CountedTwice { get; private set; } = [];

    public IReadOnlyList<ImportedFile> Files { get; private set; } = [];

    public IReadOnlyDictionary<long, Placement> Placed { get; private set; } = new Dictionary<long, Placement>();

    public IReadOnlyList<Gap> Gaps { get; private set; } = [];

    public IReadOnlySet<long> Waiting { get; private set; } = new HashSet<long>();

    public NextSteps Next { get; private set; } = new(0, 0, 0, 0);

    public string? BillsChange { get; private set; }

    public PlacementWords Words { get; private set; } = null!;

    public HouseholdMonths Household => budget.Calendar();

    public PaymentRows Listed(IEnumerable<StoredTransaction> added)
    {
        var list = PaymentList.Of(added.Select(row => _stored[row.Id]), new PaymentFilter(), Words.Naming);
        return new PaymentRows(Words, list, list.Rows, _rules, _users, "/transacties", Household) { WithTransfers = true };
    }

    public void OnGet(string? fout)
    {
        if (fout == "verlopen")
            Message = "The page had expired, or the files are too large. Nothing is saved, so try again.";
    }

    public void OnPost(
        List<IFormFile> file, List<AccountForm> accounts, List<CardForm> cards, List<string> left, string? leave,
        List<string> notCsv, List<string> tooLarge, bool saved)
    {
        Saved = saved;
        Left = left.Append(leave ?? "").Select(Account.Normalize).Where(number => number.Length > 0).Distinct().ToList();
        foreach (var form in accounts)
            form.Number = Account.Normalize(form.Number ?? "");

        if (file.Count + notCsv.Count + tooLarge.Count == 0)
        {
            Ask(accounts.Where(form => !Left.Contains(form.Number)).ToList());
            AskCards(cards, store.Accounts());
            Message = accounts.Count + cards.Count == 0 ? "Choose a file first."
                : leave is null ? "Nothing is added yet."
                : null;
            return;
        }

        if (file.Count + notCsv.Count + tooLarge.Count > FileCount)
        {
            Message = $"Choose at most {FileCount} files at once. Nothing is saved.";
            return;
        }

        var uploads = file.Select((chosen, index) => Read(chosen) with { Chosen = index })
            .Concat(notCsv.Select(name => Refused(name, "This is not a CSV file. Nothing is saved.")))
            .Concat(tooLarge.Select(name => Refused(name, TooLarge)))
            .OrderBy(upload => upload.Rows.Count == 0 ? DateOnly.MaxValue : upload.Rows.Min(row => row.Date))
            .ToList();

        var leftOut = uploads.Where(upload => upload.Rows.Any(row => Left.Contains(row.Account))).ToHashSet();
        var wanted = FindCards(uploads.Except(leftOut).ToList(), cards, adding: leave is null);
        uploads = [.. wanted, .. leftOut];
        var unknown = AddAccounts(
            wanted.SelectMany(upload => upload.Rows).Select(row => row.Account)
                .Where(number => number.Length > 0).Distinct().ToList(),
            accounts, adding: leave is null);
        var waiting = wanted
            .Where(upload => upload.Rows.Any(row => row.Account.Length == 0 || unknown.Contains(row.Account)))
            .ToList();
        var readable = wanted.Except(waiting).Where(upload => upload.Rows.Count > 0).ToList();

        Gaps = importer.Gaps([.. readable.Select(upload => upload.Rows)]);
        var userId = CurrentUser.From(User)!.Id;
        var imported = readable.ToDictionary(
            upload => upload,
            upload => importer.Import(upload.Rows, upload.FileName, userId, upload.Read!.Balances));
        var placed = new Dictionary<long, Placement>();
        foreach (var result in imported.Values)
        {
            foreach (var card in result.Cards.Where(card => card.Released))
                placed.Remove(card.Id);
            foreach (var (id, placement) in result.Placed)
                placed[id] = placement;
        }

        Placed = placed;
        var added = imported.Values.SelectMany(result => result.Counts.Added).Select(row => row.Id).ToHashSet();
        var changed = imported.Values.SelectMany(result => result.Cards).Where(card => !added.Contains(card.Id)).ToList();
        Repaid = changed.Where(card => card.NewTransfer).Select(card => card.Id).Distinct().Count();
        Waiting = open.Held().SelectMany(held => held.Payments).Select(payment => payment.Id).ToHashSet();

        Ask(unknown.Select(number => Describe(number, waiting, accounts)).ToList());
        Held = waiting.Select(upload => upload.Chosen!.Value).Order().ToList();

        var known = store.Accounts().ToDictionary(account => account.Number, account => account.Name);
        Files = uploads.Except(waiting).Select(upload =>
        {
            var skipped = leftOut.Contains(upload);
            var numbers = upload.Rows.Select(row => row.Account).Distinct()
                .Where(_ => !skipped)
                .Select(number => (known.GetValueOrDefault(number, "Account"), number[Math.Max(0, number.Length - 4)..]))
                .ToList();
            var period = upload.Rows.Count == 0
                ? null
                : new Period(upload.Rows.Min(row => row.Date), upload.Rows.Max(row => row.Date));
            var result = imported.GetValueOrDefault(upload);

            return new ImportedFile(upload.FileName, numbers, period)
            {
                Problem = upload.Problem,
                Errors = upload.Read?.Errors ?? [],
                Counts = result?.Counts,
                Rows = upload.Rows.Count,
                MayBeCutOff = result is not null && upload.Read!.MayBeCutOff,
                LeftOut = skipped,
            };
        }).ToList();

        Saved |= Files.Any(file => file.Counts is not null && file.Status != "Not saved");
        if (imported.Count == 0 && !Saved)
            return;

        var groups = together.Read();
        var ready = proposed.For(Questions.Group(open.Payments())).Values.Count(proposed.Ready);
        Next = new NextSteps(guesses.Read().Guesses.Count, groups.Count, proposed.ModelName is null ? null : ready,
            open.Questions().Count);
        Words = new PlacementWords(budget.Lines(), store.Accounts(), AccountForm.Owners(users), names.Read());
        _stored = store.Payments().ToDictionary(payment => payment.Id);
        var cardIds = store.Accounts().Where(account => account.Kind == AccountKind.CreditCard)
            .Select(account => account.Id).ToHashSet();
        var released = changed.Where(card => card.Released).Select(card => card.Id).Distinct().ToList();
        AskedAgain = released.Count(id => cardIds.Contains(_stored[id].AccountId));
        Released = released.Count - AskedAgain;
        if (readable.Any(upload => upload.Read!.CardNumbers is not null))
            CountedTwice = CardRepayments.StillOnLines([.. _stored.Values], store.Accounts());
        _rules = rules.All().ToDictionary(rule => rule.Id);
        _users = BudgetForms.Names(users);
    }

    private void Ask(IReadOnlyList<AccountForm> forms)
    {
        Unknown = forms;
        if (forms.Count > 0)
            Owners = AccountForm.Owners(users);
    }

    private AccountForm Describe(string number, List<Upload> waiting, List<AccountForm> filled)
    {
        var uploads = waiting.Where(upload => upload.Rows.Any(row => row.Account == number)).ToList();
        var rows = uploads.SelectMany(upload => upload.Rows).Where(row => row.Account == number).ToList();
        var form = filled.FirstOrDefault(form => form.Number == number) ?? Suggest(number, uploads[0].Read!.Bank);
        form.Bank = uploads[0].Read!.Bank;
        form.First = rows.Min(row => row.Date);
        form.Last = rows.Max(row => row.Date);
        form.Payments = rows.Select(row => row.Reference).Distinct().Count();
        return form;
    }

    private AccountForm Suggest(string number, string bank)
    {
        var kind = NewAccount.Kind(
            number, [.. store.Payments().Select(payment => new StoredTransaction(payment.Id, payment.AccountId, payment.Transaction))],
            store.Accounts());
        var persons = users.Persons();
        var person = users.Find(CurrentUser.From(User)!.Id)?.Person;
        return new AccountForm
        {
            Number = number,
            Name = NewAccount.Name(bank, number),
            Kind = kind?.ToString() ?? "",
            Owner = kind != AccountKind.Personal || persons.Count == 0 ? AccountForm.Joint : person ?? "",
        };
    }

    private static Upload Refused(string fileName, string problem) => new(Path.GetFileName(fileName), [], null, problem);

    private static Upload Read(IFormFile file)
    {
        if (file.Length > FileLimit)
            return Refused(file.FileName, TooLarge);

        BankStatement read;
        using (var reader = new StreamReader(file.OpenReadStream()))
            read = BankFile.Read(reader);

        if (read.Errors.Count > 0)
            return Refused(file.FileName, "Nothing is saved. Pennywise only saves a file when all of it can be read.")
                with { Read = read };

        var rows = read.Transactions.Select(row => row with { Account = Account.Normalize(row.Account) }).ToList();
        return rows.Count == 0
            ? Refused(file.FileName, "This file has no payments. Nothing is saved.")
            : new Upload(Path.GetFileName(file.FileName), rows, read, null);
    }

    private List<string> AddAccounts(List<string> numbers, List<AccountForm> filled, bool adding)
    {
        var known = store.Accounts().Select(account => account.Number).ToHashSet();
        var unknown = numbers.Where(number => !known.Contains(number)).ToList();
        var forms = unknown.Select(number => filled.FirstOrDefault(form => form.Number == number)).OfType<AccountForm>().ToList();
        if (!adding || unknown.Count == 0 || forms.Count < unknown.Count)
            return unknown;

        Message = forms.Select(form => form.Problem(users)).FirstOrDefault(found => found is not null)
            ?? (forms.Count(form => form.Kind == nameof(AccountKind.Bills)) > 1
                ? "Only one account can have the kind Savings for bills."
                : null)
            ?? Taken(forms);
        if (Message is not null)
            return unknown;

        var before = AccountForm.Bills(store, balances);
        foreach (var form in forms)
            form.AddTo(store);
        BillsChange = AccountForm.BillsChange(before, AccountForm.Bills(store, balances));
        return [];
    }

    private string? Taken(List<AccountForm> forms)
    {
        var names = store.Accounts().Select(account => account.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var taken = forms.FirstOrDefault(form => !names.Add(form.Name.Trim()));
        return taken is null ? null : $"There is already an account with the name {taken.Name.Trim()}. Give another name.";
    }
}
