using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Pages.Transactions;

[ExpiredForm]
[RequestFormLimits(MultipartBodyLengthLimit = BodyLimit, MemoryBufferThreshold = BodyLimit)]
public sealed class ImportModel(TransactionStore store, BudgetStore budget, Users users, Importer importer, OwnAccountGuesses guesses)
    : PageModel
{
    private const int FileLimit = 10 * 1024 * 1024;
    private const int BodyLimit = FileLimit + 1024 * 1024;

    public string? Message { get; private set; }

    public IReadOnlyList<RowError> Errors { get; private set; } = [];

    public IReadOnlyList<AccountForm> Unknown { get; private set; } = [];

    public IReadOnlyList<(string Value, string Label)> Owners { get; private set; } = [];

    public Imported? Result { get; private set; }

    public int Guessed { get; private set; }

    public int Rows { get; private set; }

    public Period? Period { get; private set; }

    public bool MayBeCutOff { get; private set; }

    public IReadOnlyDictionary<long, BudgetLine> Lines { get; private set; } = new Dictionary<long, BudgetLine>();

    public IReadOnlyDictionary<long, Account> Accounts { get; private set; } = new Dictionary<long, Account>();

    public void OnGet(string? fout)
    {
        if (fout == "verlopen")
            Message = "De pagina was verlopen, of het bestand is groter dan 10 MB. Er is niets opgeslagen. Probeer het opnieuw.";
    }

    public void OnPost(IFormFile? file, List<AccountForm> accounts)
    {
        if (file is null)
        {
            Message = "Kies eerst een bestand.";
            return;
        }

        if (file.Length > FileLimit)
        {
            Message = "Dit bestand is groter dan 10 MB. Er is niets opgeslagen. Download een kortere periode bij Knab.";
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
            Message = "Dit bestand heeft geen betalingen. Er is niets opgeslagen.";
            return;
        }

        if (!AddAccounts(rows, accounts))
            return;

        var userId = CurrentUser.From(User)!.Id;
        Result = importer.Import(rows, Path.GetFileName(file.FileName), userId);
        Guessed = guesses.Read().Guesses.Count;
        Rows = rows.Count;
        Period = new Period(rows.Min(row => row.Date), rows.Max(row => row.Date));
        MayBeCutOff = read.MayBeCutOff;
        Lines = budget.Lines().ToDictionary(line => line.Id);
        Accounts = store.Accounts().ToDictionary(account => account.Id);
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
        if (!asked || problem is not null)
        {
            Message = problem;
            Unknown = forms;
            Owners = AccountForm.Owners(users);
            return false;
        }

        foreach (var form in forms)
            form.AddTo(store);

        return true;
    }
}
