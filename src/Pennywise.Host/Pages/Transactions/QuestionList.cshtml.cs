using Microsoft.AspNetCore.Mvc.RazorPages;
using Pennywise.Core;

namespace Pennywise.Host.Pages.Transactions;

public sealed class QuestionListModel(OpenQuestions open, BankNames names) : PageModel
{
    public IReadOnlyList<Question> Questions { get; private set; } = [];

    public Naming Naming { get; private set; } = Naming.None;

    public void OnGet()
    {
        Naming = names.Read();
        Questions = Core.Questions.Group(open.Payments());
    }
}
