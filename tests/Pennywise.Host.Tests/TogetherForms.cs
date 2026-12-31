using System.Net;
using System.Text.RegularExpressions;

namespace Pennywise.Host.Tests;

internal sealed record Ask(string Label, string Visit, string Item, string? Month, string? Months);

internal static class TogetherForms
{
    private const string Page = "/transacties/samen";

    public static List<Ask> Asks(string page) => Regex
        .Matches(page, "<form class=\"yn\"[^>]*aria-label=\"(?<label>[^\"]*)\"[^>]*>(?<body>.*?)</form>", RegexOptions.Singleline)
        .Select(form => new Ask(WebUtility.HtmlDecode(form.Groups["label"].Value),
            Field(form.Groups["body"].Value, "visit")!, Field(form.Groups["body"].Value, "item")!,
            Field(form.Groups["body"].Value, "month"), Field(form.Groups["body"].Value, "months")))
        .ToList();

    public static Ask Ask(string page, string label) =>
        Assert.Single(Asks(page), ask => ask.Label.StartsWith(label, StringComparison.Ordinal));

    public static Task<string> Yes(HttpClient browser, Ask ask) => Answer(browser, ask, "yes");

    public static Task<string> No(HttpClient browser, Ask ask) => Answer(browser, ask, "no");

    public static async Task YesToAll(HttpClient browser)
    {
        var page = await browser.GetStringAsync(Page);
        while (Asks(page).FirstOrDefault(ask => ask.Month is null) is { } next)
            page = await Yes(browser, next);
    }

    public static Task<string> Undo(HttpClient browser, string page, string label)
    {
        var form = Regex.Matches(page, "<form method=\"post\"[^>]*>(?<body>.*?)</form>", RegexOptions.Singleline)
            .Select(match => match.Groups["body"].Value)
            .Single(body => WebUtility.HtmlDecode(body).Contains($"aria-label=\"Undo {label}", StringComparison.Ordinal));
        List<(string, string)> fields = [("visit", Field(form, "visit")!), ("answer", Field(form, "answer")!)];
        if (Field(form, "month") is { } month)
            fields.Add(("month", month));

        return Post(browser, "Undo", [.. fields]);
    }

    private static Task<string> Answer(HttpClient browser, Ask ask, string answer)
    {
        List<(string, string)> fields = [("visit", ask.Visit), ("item", ask.Item), ("answer", answer)];
        if (ask.Month is not null)
            fields.Add(("month", ask.Month));
        if (ask.Months is not null)
            fields.Add(("months", ask.Months));

        return Post(browser, "Answer", [.. fields]);
    }

    private static async Task<string> Post(HttpClient browser, string handler, params (string, string)[] fields)
    {
        var response = await TemporaryHost.Submit(browser, Page, $"{Page}?handler={handler}", fields);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return (await browser.GetStringAsync(response.Headers.Location)).ReplaceLineEndings("\n");
    }

    private static string? Field(string form, string name) =>
        Regex.Match(form, $"name=\"{name}\" value=\"(?<value>[^\"]*)\"") is { Success: true } found
            ? WebUtility.HtmlDecode(found.Groups["value"].Value)
            : null;
}
