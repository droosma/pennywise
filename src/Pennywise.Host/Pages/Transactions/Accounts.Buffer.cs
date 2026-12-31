using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Pages.Transactions;

public sealed partial class AccountsModel
{
    private const string Stays = "stays";

    public string? TypedBuffer { get; private set; }

    public string? BufferError { get; private set; }

    public bool StaysOpen { get; private set; }

    public string BufferShown => TypedBuffer ?? BudgetForms.Input(balances.Buffer);

    public long PotSeen => balances.Revision;

    public IActionResult OnPostBuffer(string? buffer, long seen)
    {
        if (seen != balances.Revision)
            return BufferChanged();

        TypedBuffer = buffer;
        var amount = 0m;
        if (BudgetForms.Clean(buffer) is null)
            BufferError = "Enter an amount.";
        else if (!Dutch.TryAmount(buffer!, out amount))
            BufferError = "This is not an amount. Type for example 250,00.";
        else if (amount < 0)
            BufferError = "A buffer cannot be below zero.";

        if (BufferError is not null)
            return Refuse("Nothing is saved. Look at the field with a message.", Stays);

        if (amount == balances.Buffer)
            return Saved(null, ["Saved. Nothing changed."], tellChange: false);

        try
        {
            balances.Save(new PotSettings(amount, new Dictionary<long, ReserveStart>(), new Dictionary<long, int?>()), seen);
        }
        catch (ChangedMeanwhileException)
        {
            return BufferChanged();
        }

        return Saved(null, [$"Saved: {Dutch.Euro(amount)} always stays on {AccountForm.Bills(store, balances)?.Name}."],
            tellChange: false);
    }

    private PageResult BufferChanged()
    {
        ModelState.Clear();
        TypedBuffer = null;
        StaysOpen = true;
        return Refuse("The amount was changed while you were busy, so nothing is saved. You now see what is saved.", null);
    }

    public string? TypedJoint { get; private set; }

    public string? JointError { get; private set; }

    public string JointStaysShown => BudgetForms.Input(balances.Stays);

    public IActionResult OnPostJointStays(long id, string? stays, string? was)
    {
        if (!Dutch.TryAmount(was ?? "", out var seen) || seen != balances.Stays)
        {
            ModelState.Clear();
            return Refuse("The amount was changed while you were busy, so nothing is saved. You now see what is saved.",
                $"joint-stays-{id}");
        }

        TypedJoint = stays;
        var amount = 0m;
        if (BudgetForms.Clean(stays) is null)
            JointError = "Enter an amount.";
        else if (!Dutch.TryAmount(stays!, out amount))
            JointError = "This is not an amount. Type for example 250,00.";
        else if (amount < 0)
            JointError = "An amount cannot be below zero.";

        if (JointError is not null)
            return Refuse("Nothing is saved. Look at the field with a message.", $"joint-stays-{id}");

        if (amount == balances.Stays)
            return Saved(null, ["Saved. Nothing changed."], tellChange: false);

        balances.SetStays(amount, BudgetForms.Today(time));
        return Saved(null, [$"Saved: {Dutch.Euro(amount)} always stays on the joint account."], tellChange: false);
    }
}
