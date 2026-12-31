using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Pennywise.Host.Tests;

public static partial class ShortMessages
{
    private const int LongestSentence = 120;
    private const int MostSentences = 2;
    private const int MostAmounts = 1;
    private const int MostMessages = 3;

    private static readonly string[] Marks = ["notice", "warning", "saved", "news"];
    private static readonly string[] Roles = ["alert", "status"];
    private static readonly string[] Void = ["area", "base", "br", "col", "embed", "hr", "img", "input", "link", "meta", "source", "track", "wbr"];
    private static readonly string[] Inline = ["a", "abbr", "b", "bdi", "code", "em", "i", "small", "span", "strong", "s", "u"];

    public static IReadOnlyList<string> Problems(string html)
    {
        var messages = new List<Element>();
        var later = new List<Element>();
        Find(Parse(html), messages, later);
        var problems = new List<string>();
        if (messages.Count > MostMessages)
            problems.Add($"{messages.Count} messages on one page: {string.Join(" | ", messages.Select(Start))}");

        foreach (var paragraph in messages.Concat(later).SelectMany(Paragraphs))
        {
            var sentences = SentenceEnd().Split(paragraph);
            problems.AddRange(sentences.Where(sentence => sentence.Length > LongestSentence)
                .Select(sentence => $"A sentence of {sentence.Length} characters: {sentence}"));
            if (sentences.Length > MostSentences)
                problems.Add($"{sentences.Length} sentences in one paragraph: {paragraph}");
            if (OldAmount().Replace(paragraph, "").Count(character => character == '€') > MostAmounts)
                problems.Add($"More than one amount in one paragraph: {paragraph}");
        }

        return problems;
    }

    private static string Start(Element message)
    {
        var text = string.Join(' ', Paragraphs(message));
        return text[..Math.Min(text.Length, 60)];
    }

    private static void Find(Element element, List<Element> messages, List<Element> later)
    {
        if (element.Classes.Intersect(Marks).Any() || Roles.Contains(element.Role))
        {
            if (Paragraphs(element).Any())
                messages.Add(element);
            return;
        }

        if (element.Classes.Contains("more-messages"))
        {
            foreach (var child in element.Children.OfType<Element>())
                Find(child, later, later);
            return;
        }

        foreach (var child in Shown(element).OfType<Element>())
            Find(child, messages, later);
    }

    private static IEnumerable<object> Shown(Element element) => element.Name == "details" && !element.Open
        ? element.Children.Where(child => child is Element { Name: "summary" })
        : element.Children;

    private static IEnumerable<string> Paragraphs(Element message)
    {
        var paragraphs = new List<string>();
        var text = new StringBuilder();
        Read(message);
        End();
        return paragraphs;

        void Read(Element element)
        {
            foreach (var child in Shown(element))
            {
                if (child is string words)
                {
                    text.Append(words);
                    continue;
                }

                var inner = (Element)child;
                var block = !Inline.Contains(inner.Name) || element.Classes.Contains("r");
                if (block)
                    End();
                Read(inner);
                if (block)
                    End();
            }
        }

        void End()
        {
            var paragraph = Space().Replace(WebUtility.HtmlDecode(text.ToString()), " ").Trim();
            if (paragraph.Length > 0)
                paragraphs.Add(paragraph);
            text.Clear();
        }
    }

    private static Element Parse(string html)
    {
        var root = new Element("", [], "", false);
        var open = new Stack<Element>([root]);
        foreach (Match token in Token().Matches(Skipped().Replace(html, "")))
        {
            var name = token.Groups["name"].Value.ToLowerInvariant();
            if (name.Length == 0)
            {
                open.Peek().Children.Add(token.Value);
                continue;
            }

            if (token.Groups["end"].Length > 0)
            {
                if (open.Any(element => element.Name == name))
                    while (open.Pop().Name != name)
                    {
                    }

                continue;
            }

            var attributes = token.Groups["attributes"].Value;
            var element = new Element(
                name,
                ClassList().Match(attributes).Groups[1].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries),
                RoleName().Match(attributes).Groups[1].Value,
                OpenAttribute().IsMatch(attributes));
            open.Peek().Children.Add(element);
            if (!Void.Contains(name) && !attributes.EndsWith('/'))
                open.Push(element);
        }

        return root;
    }

    private sealed record Element(string Name, string[] Classes, string Role, bool Open)
    {
        public List<object> Children { get; } = [];
    }

    [GeneratedRegex("<!--.*?-->|<!DOCTYPE[^>]*>|<(script|style|svg|select|textarea)\\b.*?</\\1>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex Skipped();

    [GeneratedRegex("<(?<end>/?)(?<name>[a-zA-Z][a-zA-Z0-9]*)(?<attributes>(?>\"[^\"]*\"|'[^']*'|[^'\">]+)*)>|[^<]+")]
    private static partial Regex Token();

    [GeneratedRegex("\\bclass=\"([^\"]*)\"")]
    private static partial Regex ClassList();

    [GeneratedRegex("\\brole=\"([^\"]*)\"")]
    private static partial Regex RoleName();

    [GeneratedRegex("(^|\\s)open(\\s|=|$)")]
    private static partial Regex OpenAttribute();

    [GeneratedRegex("€[^€→]{0,40}→")]
    private static partial Regex OldAmount();

    [GeneratedRegex("(?<=[.?!])\\s+(?=[\\p{Lu}\\p{N}€“\"(])")]
    private static partial Regex SentenceEnd();

    [GeneratedRegex("\\s+")]
    private static partial Regex Space();
}

public sealed class ShortMessagesHandler : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var response = await base.SendAsync(request, cancellationToken);
        if (response.Content.Headers.ContentType?.MediaType != "text/html")
            return response;

        await response.Content.LoadIntoBufferAsync(cancellationToken);
        var problems = ShortMessages.Problems(await response.Content.ReadAsStringAsync(cancellationToken));
        Assert.True(problems.Count == 0,
            $"Too long a message on {request.RequestUri?.PathAndQuery}:\n{string.Join('\n', problems)}");
        return response;
    }
}
