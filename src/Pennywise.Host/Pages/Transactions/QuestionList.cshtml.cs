using Microsoft.AspNetCore.Mvc.RazorPages;
using Pennywise.Core;
using Pennywise.Data;

namespace Pennywise.Host.Pages.Transactions;

public sealed class QuestionListModel(OpenQuestions open, TransactionStore store, BankNames names) : PageModel
{
    public IReadOnlyList<Question> Questions { get; private set; } = [];

    public IReadOnlyList<Difference> Differences { get; private set; } = [];

    public Naming Naming { get; private set; } = Naming.None;

    public void OnGet()
    {
        Naming = names.Read();
        Questions = open.Questions();
        Differences = Bills.Differences(store.Payments());
    }
}
