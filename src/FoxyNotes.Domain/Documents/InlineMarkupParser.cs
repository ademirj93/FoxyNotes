using System.Text;

namespace FoxyNotes.Domain.Documents;

/// <summary>
/// Deterministic bidirectional converter between structured <see cref="TextRun"/> spans and inline editor markup.
/// Supports bold (**text**), italic (*text*), underline (&lt;u&gt;text&lt;/u&gt;), strikethrough (~~text~~),
/// inline code (`code`), and markdown links ([label](https://url)).
/// </summary>
public static class InlineMarkupParser
{
    public static IReadOnlyList<TextRun> Parse(string? input)
    {
        if (string.IsNullOrEmpty(input))
        {
            return [new TextRun(string.Empty)];
        }

        var runs = new List<TextRun>();
        ParseSegment(input, 0, input.Length, new TextRunStyle(), runs);

        if (runs.Count == 0)
        {
            return [new TextRun(string.Empty)];
        }

        return MergeAdjacentRuns(runs);
    }

    public static string Serialize(IReadOnlyList<TextRun>? runs)
    {
        if (runs is null || runs.Count == 0)
        {
            return string.Empty;
        }

        var sb = new StringBuilder();
        foreach (TextRun run in runs)
        {
            if (string.IsNullOrEmpty(run.Text))
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(run.LinkUrl))
            {
                string inner = WrapStyle(run.Text, run with { LinkUrl = null });
                sb.Append('[').Append(inner).Append("](").Append(run.LinkUrl).Append(')');
            }
            else
            {
                sb.Append(WrapStyle(run.Text, run));
            }
        }

        return sb.ToString();
    }

    private static string WrapStyle(string text, TextRun style)
    {
        if (style.IsCode)
        {
            return $"`{text}`";
        }

        string result = text;
        if (style.IsStrikethrough)
        {
            result = $"~~{result}~~";
        }

        if (style.IsUnderline)
        {
            result = $"<u>{result}</u>";
        }

        if (style.IsItalic)
        {
            result = $"*{result}*";
        }

        if (style.IsBold)
        {
            result = $"**{result}**";
        }

        return result;
    }

    private static void ParseSegment(string source, int start, int end, TextRunStyle currentStyle, List<TextRun> output)
    {
        var plainBuffer = new StringBuilder();
        int i = start;

        void FlushPlain()
        {
            if (plainBuffer.Length > 0)
            {
                output.Add(currentStyle.ToRun(plainBuffer.ToString()));
                plainBuffer.Clear();
            }
        }

        while (i < end)
        {
            // Inline code: `code` (no nested styling inside inline code)
            if (source[i] == '`')
            {
                int close = source.IndexOf('`', i + 1, end - (i + 1));
                if (close > i + 1)
                {
                    FlushPlain();
                    output.Add(new TextRun(
                        source[(i + 1)..close],
                        IsBold: currentStyle.IsBold,
                        IsItalic: currentStyle.IsItalic,
                        IsUnderline: currentStyle.IsUnderline,
                        IsStrikethrough: currentStyle.IsStrikethrough,
                        IsCode: true,
                        LinkUrl: currentStyle.LinkUrl));
                    i = close + 1;
                    continue;
                }
            }

            // Link: [label](url)
            if (source[i] == '[')
            {
                if (TryFindLink(source, i, end, out int labelEnd, out int urlStart, out int urlEnd))
                {
                    string url = source[urlStart..urlEnd].Trim();
                    if (IsAllowedLinkUrl(url))
                    {
                        FlushPlain();
                        ParseSegment(source, i + 1, labelEnd, currentStyle with { LinkUrl = url }, output);
                        i = urlEnd + 1;
                        continue;
                    }
                }
            }

            // Bold: **text**
            if (i + 1 < end && source[i] == '*' && source[i + 1] == '*')
            {
                int close = IndexOfDelimiter(source, "**", i + 2, end);
                if (close > i + 2)
                {
                    FlushPlain();
                    ParseSegment(source, i + 2, close, currentStyle with { IsBold = true }, output);
                    i = close + 2;
                    continue;
                }
            }

            // Strikethrough: ~~text~~
            if (i + 1 < end && source[i] == '~' && source[i + 1] == '~')
            {
                int close = IndexOfDelimiter(source, "~~", i + 2, end);
                if (close > i + 2)
                {
                    FlushPlain();
                    ParseSegment(source, i + 2, close, currentStyle with { IsStrikethrough = true }, output);
                    i = close + 2;
                    continue;
                }
            }

            // Underline: <u>text</u>
            if (i + 3 <= end && source.AsSpan(i, 3).Equals("<u>", StringComparison.OrdinalIgnoreCase))
            {
                int close = IndexOfDelimiter(source, "</u>", i + 3, end, StringComparison.OrdinalIgnoreCase);
                if (close > i + 3)
                {
                    FlushPlain();
                    ParseSegment(source, i + 3, close, currentStyle with { IsUnderline = true }, output);
                    i = close + 4;
                    continue;
                }
            }

            // Italic: *text*
            if (source[i] == '*' && !(i + 1 < end && source[i + 1] == '*'))
            {
                int close = FindClosingSingleAsterisk(source, i + 1, end);
                if (close > i + 1)
                {
                    FlushPlain();
                    ParseSegment(source, i + 1, close, currentStyle with { IsItalic = true }, output);
                    i = close + 1;
                    continue;
                }
            }

            plainBuffer.Append(source[i]);
            i++;
        }

        FlushPlain();
    }

    private static int IndexOfDelimiter(
        string source,
        string delimiter,
        int start,
        int end,
        StringComparison comparison = StringComparison.Ordinal)
    {
        int found = source.IndexOf(delimiter, start, end - start, comparison);
        return found;
    }

    private static int FindClosingSingleAsterisk(string source, int start, int end)
    {
        for (int i = start; i < end; i++)
        {
            if (source[i] != '*')
            {
                continue;
            }

            if (i + 1 < end && source[i + 1] == '*')
            {
                // Skip '**' pairs while scanning for a matching single '*'
                i++;
                continue;
            }

            return i;
        }

        return -1;
    }

    private static bool TryFindLink(
        string source,
        int openBracketIndex,
        int end,
        out int labelEnd,
        out int urlStart,
        out int urlEnd)
    {
        labelEnd = -1;
        urlStart = -1;
        urlEnd = -1;

        int closeBracket = source.IndexOf(']', openBracketIndex + 1, end - (openBracketIndex + 1));
        if (closeBracket <= openBracketIndex + 1 || closeBracket + 1 >= end || source[closeBracket + 1] != '(')
        {
            return false;
        }

        int closeParen = source.IndexOf(')', closeBracket + 2, end - (closeBracket + 2));
        if (closeParen <= closeBracket + 2)
        {
            return false;
        }

        labelEnd = closeBracket;
        urlStart = closeBracket + 2;
        urlEnd = closeParen;
        return true;
    }

    private static bool IsAllowedLinkUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) &&
        (uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
         uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
         uri.Scheme.Equals("mailto", StringComparison.OrdinalIgnoreCase));

    private static IReadOnlyList<TextRun> MergeAdjacentRuns(List<TextRun> runs)
    {
        if (runs.Count <= 1)
        {
            return runs;
        }

        var merged = new List<TextRun>(runs.Count) { runs[0] };
        for (int i = 1; i < runs.Count; i++)
        {
            TextRun prev = merged[^1];
            TextRun curr = runs[i];
            if (prev.IsBold == curr.IsBold &&
                prev.IsItalic == curr.IsItalic &&
                prev.IsUnderline == curr.IsUnderline &&
                prev.IsStrikethrough == curr.IsStrikethrough &&
                prev.IsCode == curr.IsCode &&
                string.Equals(prev.LinkUrl, curr.LinkUrl, StringComparison.Ordinal))
            {
                merged[^1] = prev with { Text = prev.Text + curr.Text };
            }
            else
            {
                merged.Add(curr);
            }
        }

        return merged;
    }

    private sealed record TextRunStyle(
        bool IsBold = false,
        bool IsItalic = false,
        bool IsUnderline = false,
        bool IsStrikethrough = false,
        bool IsCode = false,
        string? LinkUrl = null)
    {
        public TextRun ToRun(string text) =>
            new(text, IsBold, IsItalic, IsUnderline, IsStrikethrough, IsCode, LinkUrl);
    }
}
