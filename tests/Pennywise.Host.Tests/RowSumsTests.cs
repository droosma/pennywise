using System.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Razor;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Pennywise.Core;

namespace Pennywise.Host.Tests;

public sealed class RowSumsTests : IDisposable
{
    private const string Rounded = "Rows are rounded to the cent, the total is exact.";
    private const string Fault = "The rows do not add up to the total. This is more than rounding: it is a fault in Pennywise.";

    private readonly TemporaryHost _host = new();

    public void Dispose() => _host.Dispose();

    [Theory]
    [InlineData(2, 0, false, false)]
    [InlineData(2, 0.02, true, false)]
    [InlineData(2, -0.02, true, false)]
    [InlineData(2, 0.03, false, true)]
    [InlineData(2, -0.03, false, true)]
    public async Task A_difference_of_more_than_a_cent_for_each_row_is_shown_and_logged_as_an_error(
        int rows, double difference, bool rounded, bool fault)
    {
        var parts = Enumerable.Range(0, rows).Select(_ => Row(10m)).ToArray();
        var total = Row(rows * 10m + (decimal)difference, parts);

        var page = await Render(RowSum.Of(total).ToList());

        Assert.Equal(rounded, page.Contains(Rounded, StringComparison.Ordinal));
        Assert.Equal(fault, page.Contains($"<p class=\"notice error\" role=\"alert\">{Fault}</p>", StringComparison.Ordinal));
        Assert.Equal(fault, _host.Log.Any(entry => entry.Level == LogLevel.Error && entry.Message.Contains("more than rounding")));
    }

    [Fact]
    public async Task The_logged_fault_names_the_page_and_each_wrong_sum()
    {
        var sums = new[] { new RowSum(2, [0.03m, 0.36m]), new RowSum(3, [0.01m, 0m]), new RowSum(4, [-0.05m]) };

        await Render(sums, "/budget");

        Assert.Equal(
            "Rows differ from their total by more than rounding on /budget: 2 rows, differences 0.03 and 0.36; 4 rows, differences -0.05",
            Assert.Single(_host.Log, entry => entry.Level == LogLevel.Error).Message);
    }

    private static BudgetRow Row(decimal amount, params BudgetRow[] rows) =>
        new(null, new Amounts(amount, amount), rows, null, null);

    private async Task<string> Render(IReadOnlyList<RowSum> sums, string path = "")
    {
        using var scope = _host.Services.CreateScope();
        var services = scope.ServiceProvider;
        var context = new ActionContext(new DefaultHttpContext { RequestServices = services, Request = { Path = path } }, new RouteData(), new PageActionDescriptor());
        var view = services.GetRequiredService<IRazorViewEngine>().GetView(null, "/Pages/Shared/_RowSums.cshtml", false).View!;
        var data = new ViewDataDictionary<IReadOnlyList<RowSum>>(new EmptyModelMetadataProvider(), new ModelStateDictionary())
        {
            Model = sums,
        };
        await using var writer = new StringWriter();
        var temp = services.GetRequiredService<ITempDataDictionaryFactory>().GetTempData(context.HttpContext);

        await view.RenderAsync(new ViewContext(context, view, data, temp, writer, new HtmlHelperOptions()));

        return WebUtility.HtmlDecode(writer.ToString());
    }
}
