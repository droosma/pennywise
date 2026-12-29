using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Core.Infrastructure;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Pennywise.Host;

public sealed class ExpiredFormAttribute : Attribute, IAlwaysRunResultFilter
{
    public void OnResultExecuting(ResultExecutingContext context)
    {
        if (context.Result is IAntiforgeryValidationFailedResult)
            context.Result = new LocalRedirectResult($"{context.HttpContext.Request.Path}?fout=verlopen");
    }

    public void OnResultExecuted(ResultExecutedContext context)
    {
    }
}
