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

    public bool MayBeCutOff { get; init; }

    public string Status => Counts is null ? "Not saved"
        : Counts.New > 0 ? "Done"
        : Counts.Changed.Count > 0 ? "Not saved"
        : "Nothing new";
}

[ExpiredForm]
[RequestSizeLimit(BodyLimit)]
[RequestFormLimits(MultipartBodyLengthLimit = BodyLimit, MemoryBufferThreshold = BodyLimit)]
public sealed class ImportModel(
    TransactionStore store, BalanceStore balances, BudgetStore budget, Users users, Importer importer,
    OwnAccountGuesses guesses, OpenQuestions open, OpenProposals proposed, TogetherProposals together,
    BankNames names, RuleStore rules) : PageModel
{
    public const int FileLimit = 10 * 1024 * 1024;
    public const int FileCount = 20;
    private const int BodyLimit = FileCount * FileLimit + 1024 * 1024;
    private const string TooLarge = "This file is larger than 10 MB, so nothing is saved. Download a shorter period at your bank.";

    private sealed record Upload(string FileName, List<BankTransaction> Rows, BankStatement? Read, string? Problem);

    private IReadOnlyDictionary<long, Payment> _stored = new Dictionary<long, Payment>();

    private IReadOnlyDictionary<long, Rule> _rules = new Dictionary<long, Rule>();

    private IReadOnlyDictionary<string, string> _users = new Dictionary<string, string>();

    public string? Message { get; private set; }

    public IReadOnlyList<AccountForm> Unknown { get; private set; } = [];

    public IReadOnlyList<(string Value, string Label)> Owners { get; private set; } = [];

    public IReadOnlyList<ImportedFile> Files { get; private set; } = [];

    public IReadOnlyDictionary<long, Placement> Placed { get; private set; } = new Dictionary<long, Placement>();

    public IReadOnlyList<Gap> Gaps { get; private set; } = [];

    public IReadOnlySet<long> Waiting { get; private set; } = new HashSet<long>();

    public NextSteps Next { get; private set; } = new(0, 0, 0, 0);

    public string? BillsChange { get; private set; }

    public PlacementWords Words { get; private set; } = null!;

    public PaymentRows Listed(IEnumerable<StoredTransaction> added)
    {
        var list = PaymentList.Of(added.Select(row => _stored[row.Id]), new PaymentFilter(), Words.Naming);
        return new PaymentRows(Words, list, list.Rows, _rules, _users, "/transacties") { WithTransfers = true };
    }

    public void OnGet(string? fout)
    {
        if (fout == "verlopen")
            Message = "The page had expired, or the files are too large. Nothing is saved, so try again.";
    }

    public void OnPost(List<IFormFile> file, List<AccountForm> accounts, List<string> notCsv, List<string> tooLarge)
    {
        if (file.Count + notCsv.Count + tooLarge.Count == 0)
        {
            Message = "Choose a file first.";
            return;
        }

        if (file.Count + notCsv.Count + tooLarge.Count > FileCount)
        {
            Message = $"Choose at most {FileCount} files at once. Nothing is saved.";
            return;
        }

        var uploads = file.Select(Read)
            .Concat(notCsv.Select(name => Refused(name, "This is not a CSV file. Nothing is saved.")))
            .Concat(tooLarge.Select(name => Refused(name, TooLarge)))
            .OrderBy(upload => upload.Rows.Count == 0 ? DateOnly.MaxValue : upload.Rows.Min(row => row.Date))
            .ToList();

        AddAccounts(uploads.SelectMany(upload => upload.Rows).Select(row => row.Account).Distinct().ToList(), accounts);
        var unknown = Unknown.Select(form => form.Number).ToHashSet();
        var saved = uploads.Where(upload => upload.Rows.Count > 0 && !upload.Rows.Any(row => unknown.Contains(row.Account)))
            .ToList();

        Gaps = importer.Gaps([.. saved.Select(upload => upload.Rows)]);
        var userId = CurrentUser.From(User)!.Id;
        var imported = saved.ToDictionary(
            upload => upload,
            upload => importer.Import(upload.Rows, upload.FileName, userId, upload.Read!.Balances));
        Placed = imported.Values.SelectMany(result => result.Placed).ToDictionary();
        Waiting = open.Held().SelectMany(held => held.Payments).Select(payment => payment.Id).ToHashSet();

        var known = store.Accounts().ToDictionary(account => account.Number, account => account.Name);
        Files = uploads.Select(upload =>
        {
            var numbers = upload.Rows.Select(row => row.Account).Distinct()
                .Select(number => (known.GetValueOrDefault(number, "Account"), number[Math.Max(0, number.Length - 4)..]))
                .ToList();
            var period = upload.Rows.Count == 0
                ? null
                : new Period(upload.Rows.Min(row => row.Date), upload.Rows.Max(row => row.Date));
            var result = imported.GetValueOrDefault(upload);

            return new ImportedFile(upload.FileName, numbers, period)
            {
                Problem = upload.Problem ?? (result is null
                    ? "Pennywise does not know this account yet. Fill in the details below and choose this file again."
                    : null),
                Errors = upload.Read?.Errors ?? [],
                Counts = result?.Counts,
                Rows = upload.Rows.Count,
                MayBeCutOff = result is not null && upload.Read!.MayBeCutOff,
            };
        }).ToList();

        if (imported.Count == 0)
            return;

        var groups = together.Read();
        var ready = proposed.For(Questions.Group(open.Payments())).Values.Count(proposed.Ready);
        Next = new NextSteps(guesses.Read().Guesses.Count, groups.Count, proposed.ModelName is null ? null : ready,
            open.Questions().Count);
        Words = new PlacementWords(budget.Lines(), store.Accounts(), AccountForm.Owners(users), names.Read());
        _stored = store.Payments().ToDictionary(payment => payment.Id);
        _rules = rules.All().ToDictionary(rule => rule.Id);
        _users = BudgetForms.Names(users);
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

    private void AddAccounts(List<string> numbers, List<AccountForm> filled)
    {
        var known = store.Accounts().Select(account => account.Number).ToHashSet();
        var unknown = numbers.Where(number => !known.Contains(number)).ToList();
        if (unknown.Count == 0)
            return;

        var forms = unknown
            .Select(number => filled.FirstOrDefault(form => Account.Normalize(form.Number ?? "") == number)
                ?? new AccountForm { Number = number, Owner = AccountForm.Joint })
            .ToList();
        var asked = forms.All(form => filled.Contains(form));
        var problem = asked ? forms.Select(form => form.Problem(users)).FirstOrDefault(found => found is not null) : null;
        if (asked && forms.Count(form => form.Kind == nameof(AccountKind.Bills)) > 1)
            problem ??= "Only one account can have the kind Savings for bills. Nothing is saved yet.";

        if (!asked || problem is not null)
        {
            Message = problem;
            foreach (var (form, number) in forms.Zip(unknown))
                form.Number = number;
            Unknown = forms;
            Owners = AccountForm.Owners(users);
            return;
        }

        var before = AccountForm.Bills(store, balances);
        foreach (var form in forms)
            form.AddTo(store);
        BillsChange = AccountForm.BillsChange(before, AccountForm.Bills(store, balances));
    }
}
