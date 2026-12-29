using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Pennywise.Core;
using Pennywise.Data;
using Pennywise.Excel;

namespace Pennywise.Host.Pages.Budget;

[RequestFormLimits(MemoryBufferThreshold = (int)MaxRequestBytes)]
public sealed class StartModel(BudgetStore store, TimeProvider time, IDataProtectionProvider protection) : PageModel
{
    public const string Path = "/budget/start";
    public const long MaxFileBytes = 5 * 1024 * 1024;
    public const long MaxRequestBytes = MaxFileBytes + 64 * 1024;

    private const string TooLarge = "Het bestand is groter dan 5 MB. Er is niets opgeslagen.";

    private readonly IDataProtector _protector = protection.CreateProtector("Pennywise.StartSheet");

    public bool Empty { get; private set; }
    public string? Problem { get; private set; }
    public StartResult? Result { get; private set; }
    public IReadOnlyList<(string Owner, BudgetView View)> Views { get; private set; } = [];
    public string? Payload { get; private set; }

    public void OnGet(string? fout)
    {
        Look();
        if (fout == "groot")
            Problem = TooLarge;
    }

    public FileContentResult OnGetLeeg() =>
        File(StartSheet.Template(), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "startblad.xlsx");

    public void OnPostControleren(IFormFile? bestand)
    {
        Look();
        if (!Empty)
            return;

        if (bestand is null)
            Problem = "Kies eerst een bestand.";
        else if (bestand.Length > MaxFileBytes)
            Problem = TooLarge;
        else
            Check(bestand);
    }

    public IActionResult OnPostOpslaan(string? rijen)
    {
        Look();
        if (!Empty)
            return Page();

        if (Unpack(rijen) is not { } checkedSheet || CurrentUser.From(User) is not { } user)
        {
            Problem = "De controle is verlopen. Kies het bestand opnieuw. Er is niets opgeslagen.";
            return Page();
        }

        if (store.FillEmpty(checkedSheet.Lines.Select(ToNewLine).ToList(), checkedSheet.Incomes, user.Id))
            return Redirect("/budget");

        Empty = false;
        return Page();
    }

    private void Look() => Empty = store.Lines().Count == 0 && store.Incomes().Count == 0;

    private void Check(IFormFile file)
    {
        using var stream = file.OpenReadStream();
        Result = StartSheet.Read(stream);

        var sheet = new Sheet(
            Result.Rows.Select(row => new Line(row.Owner, row.Group, row.Name, row.Part, row.Kind, row.Amount,
                row.Rhythm.Months, row.Rhythm.Weeks)).ToList(),
            Result.Incomes.Select(income => new Income(income.Owner, income.Amount, null)).ToList());
        if (Result.Errors.Count == 0)
            Payload = _protector.Protect(JsonSerializer.Serialize(sheet));

        if (sheet.Lines.Count == 0 && sheet.Incomes.Count == 0)
            return;

        var lines = sheet.Lines.Select(ToNewLine)
            .Select((line, index) => new BudgetLine(index, line.Owner, line.Group, line.Name, line.Part, line.Kind, [line.Amount], null))
            .ToList();
        var today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
        Views = BudgetView.Owners(lines, sheet.Incomes)
            .Select(owner => (owner, BudgetView.Of(lines, sheet.Incomes, owner, today)))
            .ToList();
    }

    private Sheet? Unpack(string? payload)
    {
        if (string.IsNullOrEmpty(payload))
            return null;

        try
        {
            return JsonSerializer.Deserialize<Sheet>(_protector.Unprotect(payload));
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    private static NewLine ToNewLine(Line line) =>
        new(line.Owner, line.Group, line.Name, line.Part, line.Kind, new AmountVersion(line.Amount,
            line.Months > 0 ? Rhythm.EveryMonths(line.Months) : Rhythm.EveryWeeks(line.Weeks), null));

    private sealed record Line(
        string Owner, string Group, string Name, string? Part, LineKind Kind, decimal Amount, int Months, int Weeks);

    private sealed record Sheet(IReadOnlyList<Line> Lines, IReadOnlyList<Income> Incomes);
}
