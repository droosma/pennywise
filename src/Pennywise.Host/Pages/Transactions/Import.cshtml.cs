using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Pages.Transactions;

public sealed record NextSteps(int OwnAccounts, int Together, int? Proposals, int Rest);

[ExpiredForm]
[RequestFormLimits(MultipartBodyLengthLimit = BodyLimit, MemoryBufferThreshold = BodyLimit)]
public sealed class ImportModel(
    TransactionStore store, BalanceStore balances, BudgetStore budget, Users users, Importer importer,
    OwnAccountGuesses guesses, OpenQuestions open, OpenProposals proposed, TogetherProposals together,
    BankNames names) : PageModel
{
    private const int FileLimit = 10 * 1024 * 1024;
    private const int BodyLimit = FileLimit + 1024 * 1024;

    public string? Message { get; private set; }

    public IReadOnlyList<RowError> Errors { get; private set; } = [];

    public IReadOnlyList<AccountForm> Unknown { get; private set; } = [];

    public IReadOnlyList<(string Value, string Label)> Owners { get; private set; } = [];

    public Imported? Result { get; private set; }

    public int Guessed { get; private set; }

    public NextSteps Next { get; private set; } = new(0, 0, 0, 0);

    public int Rows { get; private set; }

    public Period? Period { get; private set; }

    public bool MayBeCutOff { get; private set; }

    public string? BillsChange { get; private set; }

    public PlacementWords Words { get; private set; } = null!;

    public void OnGet(string? fout)
    {
        if (fout == "verlopen")
            Message = "The page had expired, or the file is larger than 10 MB. Nothing is saved. Try again.";
    }

    public void OnPost(IFormFile? file, List<AccountForm> accounts)
    {
        if (file is null)
        {
            Message = "Choose a file first.";
            return;
        }

        if (file.Length > FileLimit)
        {
            Message = "This file is larger than 10 MB. Nothing is saved. Download a shorter period at Knab.";
            return;
        }

        KnabResult read;
        using (var reader = new StreamReader(file.OpenReadStream()))
            read = KnabCsv.Read(reader);

        if (read.Errors.Count > 0)
        {
            Errors = read.Errors;
            return;
        }

        var rows = read.Transactions.Select(row => row with { Account = Account.Normalize(row.Account) }).ToList();
        if (rows.Count == 0)
        {
            Message = "This file has no payments. Nothing is saved.";
            return;
        }

        if (!AddAccounts(rows, accounts))
            return;

        var userId = CurrentUser.From(User)!.Id;
        Result = importer.Import(rows, Path.GetFileName(file.FileName), userId);
        Guessed = guesses.Read().Guesses.Count;
        var waiting = open.Payments();
        var groups = together.Read().ToSettle;
        var grouped = groups.SelectMany(group => group.Others.Prepend(group.Payment)).Select(payment => payment.Id).ToHashSet();
        var ready = proposed.For(Questions.Group(waiting)).Values.Count(proposed.Ready);
        var rest = Questions.Group(waiting.Where(payment => !grouped.Contains(payment.Id)));
        Next = new NextSteps(Guessed, groups.Count, proposed.ModelName is null ? null : ready,
            rest.Count - proposed.For(rest).Values.Count(proposed.Ready));
        Rows = rows.Count;
        Period = new Period(rows.Min(row => row.Date), rows.Max(row => row.Date));
        MayBeCutOff = read.MayBeCutOff;
        Words = new PlacementWords(budget.Lines(), store.Accounts(), AccountForm.Owners(users), names.Read());
    }

    private bool AddAccounts(List<BankTransaction> rows, List<AccountForm> filled)
    {
        var known = store.Accounts().Select(account => account.Number).ToHashSet();
        var unknown = rows.Select(row => row.Account).Distinct().Where(number => !known.Contains(number)).ToList();
        if (unknown.Count == 0)
            return true;

        var forms = unknown
            .Select(number => filled.FirstOrDefault(form => Account.Normalize(form.Number ?? "") == number)
                ?? new AccountForm { Number = number, Owner = AccountForm.Joint })
            .ToList();
        var asked = forms.All(form => filled.Contains(form));
        var problem = asked ? forms.Select(form => form.Problem(users)).FirstOrDefault(found => found is not null) : null;
        if (asked && forms.Count(form => form.Kind == nameof(AccountKind.Bills)) > 1)
            problem ??= "Only one account can be the bills account. Nothing is saved yet.";

        if (!asked || problem is not null)
        {
            Message = problem;
            Unknown = forms;
            Owners = AccountForm.Owners(users);
            return false;
        }

        var before = AccountForm.Bills(store, balances);
        foreach (var form in forms)
            form.AddTo(store);
        BillsChange = AccountForm.BillsChange(before, AccountForm.Bills(store, balances));

        return true;
    }
}
