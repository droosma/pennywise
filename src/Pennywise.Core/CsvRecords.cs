using System.Text;

namespace Pennywise.Core;

internal static class CsvRecords
{
    internal sealed record Record(int Line, IReadOnlyList<string> Fields, string? Problem);

    internal static IEnumerable<Record> Of(string text, char separator)
    {
        var position = 0;
        var line = 1;
        while (position < text.Length)
        {
            var (fields, problem, end, secondLine) = Next(text, position, separator);
            if (problem is not null && secondLine is not null)
                end = secondLine.Value;
            if (fields.Count > 0)
                yield return new Record(line, fields, problem);
            line += text.AsSpan(position, end - position).Count('\n');
            position = end;
        }
    }

    private static (IReadOnlyList<string> Fields, string? Problem, int End, int? SecondLine) Next(string text, int position, char separator)
    {
        var fields = new List<string>();
        var field = new StringBuilder();
        string? problem = null;
        int? secondLine = null;
        var quoted = false;
        var closed = false;
        var i = position;

        for (; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
                continue;

            if (quoted)
            {
                if (c == '"' && i + 1 < text.Length && text[i + 1] == '"')
                {
                    field.Append('"');
                    i++;
                }
                else if (c == '"')
                {
                    quoted = false;
                    closed = true;
                }
                else
                {
                    field.Append(c);
                    if (c == '\n')
                        secondLine ??= i + 1;
                }
            }
            else if (c == separator)
            {
                EndField();
            }
            else if (c == '\n')
            {
                i++;
                break;
            }
            else if (c == '"' && field.Length == 0 && !closed)
            {
                quoted = true;
            }
            else
            {
                if (closed)
                    problem = "There is text after a closing quotation mark.";
                field.Append(c);
            }
        }

        if (quoted)
            problem = "A quotation mark is not closed.";
        if (fields.Count > 0 || field.Length > 0 || closed || quoted)
            EndField();
        return (fields, problem, i, secondLine);

        void EndField()
        {
            fields.Add(field.ToString().Trim());
            field.Clear();
            closed = false;
        }
    }
}
