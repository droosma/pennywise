using Microsoft.AspNetCore.Mvc.RazorPages;
using Pennywise.Core;

namespace Pennywise.Host.Pages.Transactions;

public sealed class QuestionListModel(OpenQuestions open) : PageModel
{
    public IReadOnlyList<Question> Questions { get; private set; } = [];

    public void OnGet() => Questions = Core.Questions.Group(open.Payments());
}
