using System.Text;

namespace FoxyNotes.Domain.Documents;

/// <summary>
/// Deterministic bidirectional converter between structured <see cref="TextRun"/> spans and inline editor markup.
/// Supports bold (**text**), italic (*text*), underline (&lt;u&gt;text&lt;/u&gt;), strikethrough (~~text~~),
/// highlight (&lt;mark=cor&gt;text&lt;/mark&gt;), inline code (`code`), and markdown links ([label](https://url)).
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
        string result = style.IsCode ? $"`{text}`" : text;
        if (!style.IsCode)
        {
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
        }

        if (!string.IsNullOrWhiteSpace(style.HighlightColor))
        {
            string colorName = TextHighlightPalette.ToMarkupColorName(style.HighlightColor);
            result = $"<mark={colorName}>{result}</mark>";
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
                        LinkUrl: currentStyle.LinkUrl,
                        HighlightColor: currentStyle.HighlightColor));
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

            // Highlight: <mark=cor>text</mark>, <mark color="cor">text</mark>, <mark>text</mark>, <hl=cor>text</hl>
            if (source[i] == '<' &&
                TryFindHighlightSpan(
                    source,
                    i,
                    end,
                    out int hlInnerStart,
                    out int hlInnerEnd,
                    out int hlAfterClose,
                    out string? hlColor))
            {
                FlushPlain();
                ParseSegment(source, hlInnerStart, hlInnerEnd, currentStyle with { HighlightColor = hlColor }, output);
                i = hlAfterClose;
                continue;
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
                string.Equals(prev.LinkUrl, curr.LinkUrl, StringComparison.Ordinal) &&
                string.Equals(prev.HighlightColor, curr.HighlightColor, StringComparison.Ordinal))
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

    public static (string UpdatedMarkup, int NewSelectionStart, int NewSelectionEnd, bool AppliedHighlight) ToggleHighlightToRange(
        string? source,
        int selectionStart,
        int selectionEnd,
        string? activeColor,
        string placeholderText = "texto destacado")
    {
        string text = source ?? string.Empty;
        int start = Math.Clamp(Math.Min(selectionStart, selectionEnd), 0, text.Length);
        int end = Math.Clamp(Math.Max(selectionStart, selectionEnd), 0, text.Length);

        if (IsRangeHighlighted(text, start, end))
        {
            (string unmarked, int s, int e) = ApplyHighlightToRange(text, start, end, null, placeholderText, unwrapIfSameColor: true);
            return (unmarked, s, e, false);
        }

        string effectiveColor = TextHighlightPalette.NormalizeColor(activeColor) ?? TextHighlightPalette.DefaultColorKey;
        (string marked, int ms, int me) = ApplyHighlightToRange(text, start, end, effectiveColor, placeholderText, unwrapIfSameColor: false);
        return (marked, ms, me, true);
    }

    public static bool IsRangeHighlighted(string? source, int selectionStart, int selectionEnd)
    {
        string text = source ?? string.Empty;
        int start = Math.Clamp(Math.Min(selectionStart, selectionEnd), 0, text.Length);
        int end = Math.Clamp(Math.Max(selectionStart, selectionEnd), 0, text.Length);

        if (TryFindEnclosingHighlightSpan(text, start, end, out _))
        {
            return true;
        }

        if (end <= start)
        {
            return false;
        }

        IReadOnlyList<TextRun> runs = Parse(text[start..end]);
        bool hasNonWhitespace = false;
        foreach (TextRun run in runs)
        {
            if (string.IsNullOrWhiteSpace(run.Text))
            {
                continue;
            }

            hasNonWhitespace = true;
            if (string.IsNullOrWhiteSpace(run.HighlightColor))
            {
                return false;
            }
        }

        return hasNonWhitespace;
    }

    public static (string UpdatedMarkup, int NewSelectionStart, int NewSelectionEnd) ApplyHighlightToRange(
        string? source,
        int selectionStart,
        int selectionEnd,
        string? targetColor,
        string placeholderText = "texto destacado",
        bool unwrapIfSameColor = true)
    {
        string text = source ?? string.Empty;
        int start = Math.Clamp(Math.Min(selectionStart, selectionEnd), 0, text.Length);
        int end = Math.Clamp(Math.Max(selectionStart, selectionEnd), 0, text.Length);
        string? canonicalTarget = TextHighlightPalette.NormalizeColor(targetColor);

        if (end == start)
        {
            if (TryFindEnclosingHighlightSpan(text, start, end, out HighlightSpanMatch outerCaretSpan))
            {
                string inner = text[outerCaretSpan.InnerStart..outerCaretSpan.InnerEnd];
                if (canonicalTarget is null)
                {
                    string unwrapped = string.Concat(
                        text.AsSpan(0, outerCaretSpan.OpenStart),
                        inner,
                        text.AsSpan(outerCaretSpan.CloseEnd));
                    int delta = start - outerCaretSpan.InnerStart;
                    int newPos = Math.Clamp(outerCaretSpan.OpenStart + delta, 0, unwrapped.Length);
                    return (unwrapped, newPos, newPos);
                }

                string newToken = TextHighlightPalette.ToMarkupColorName(canonicalTarget);
                string openTag = $"<mark={newToken}>";
                string replacedMid = string.Concat(openTag, inner, "</mark>");
                string recolored = string.Concat(
                    text.AsSpan(0, outerCaretSpan.OpenStart),
                    replacedMid.AsSpan(),
                    text.AsSpan(outerCaretSpan.CloseEnd));
                int deltaInInner = start - outerCaretSpan.InnerStart;
                int newCaretPos = outerCaretSpan.OpenStart + openTag.Length + deltaInInner;
                return (recolored, newCaretPos, newCaretPos);
            }

            if (canonicalTarget is null)
            {
                return (text, start, start);
            }

            string colorToken = TextHighlightPalette.ToMarkupColorName(canonicalTarget);
            string open = $"<mark={colorToken}>";
            string inserted = $"{open}{placeholderText}</mark>";
            string updatedEmpty = string.Concat(text.AsSpan(0, start), inserted, text.AsSpan(start));
            int selStart = start + open.Length;
            int selEnd = selStart + placeholderText.Length;
            return (updatedEmpty, selStart, selEnd);
        }

        if (TryFindEnclosingHighlightSpan(text, start, end, out HighlightSpanMatch outer))
        {
            bool coversFullSpan =
                (start == outer.InnerStart && end == outer.InnerEnd) ||
                (start == outer.OpenStart && end == outer.CloseEnd);

            if (coversFullSpan)
            {
                string innerText = text[outer.InnerStart..outer.InnerEnd];
                if (canonicalTarget is null ||
                    (unwrapIfSameColor && string.Equals(canonicalTarget, outer.CanonicalColor, StringComparison.Ordinal)))
                {
                    string unwrapped = string.Concat(
                        text.AsSpan(0, outer.OpenStart),
                        innerText,
                        text.AsSpan(outer.CloseEnd));
                    return (unwrapped, outer.OpenStart, outer.OpenStart + innerText.Length);
                }

                string replacedToken = TextHighlightPalette.ToMarkupColorName(canonicalTarget);
                string openTag = $"<mark={replacedToken}>";
                string replacedMid = string.Concat(openTag, innerText, "</mark>");
                string recolored = string.Concat(
                    text.AsSpan(0, outer.OpenStart),
                    replacedMid.AsSpan(),
                    text.AsSpan(outer.CloseEnd));
                int innerNewStart = outer.OpenStart + openTag.Length;
                return (recolored, innerNewStart, innerNewStart + innerText.Length);
            }

            if (start >= outer.InnerStart && end <= outer.InnerEnd)
            {
                string prefixInner = text[outer.InnerStart..start];
                string selectedInner = StripHighlightTags(text[start..end]);
                string suffixInner = text[end..outer.InnerEnd];
                string oldToken = TextHighlightPalette.ToMarkupColorName(outer.CanonicalColor);

                var splitBuilder = new StringBuilder();
                if (prefixInner.Length > 0)
                {
                    splitBuilder.Append("<mark=").Append(oldToken).Append('>').Append(prefixInner).Append("</mark>");
                }

                int selectedResultStart;
                int selectedResultEnd;
                if (canonicalTarget is null ||
                    (unwrapIfSameColor && string.Equals(canonicalTarget, outer.CanonicalColor, StringComparison.Ordinal)))
                {
                    selectedResultStart = outer.OpenStart + splitBuilder.Length;
                    splitBuilder.Append(selectedInner);
                    selectedResultEnd = outer.OpenStart + splitBuilder.Length;
                }
                else
                {
                    string newToken = TextHighlightPalette.ToMarkupColorName(canonicalTarget);
                    splitBuilder.Append("<mark=").Append(newToken).Append('>');
                    selectedResultStart = outer.OpenStart + splitBuilder.Length;
                    splitBuilder.Append(selectedInner);
                    selectedResultEnd = outer.OpenStart + splitBuilder.Length;
                    splitBuilder.Append("</mark>");
                }

                if (suffixInner.Length > 0)
                {
                    splitBuilder.Append("<mark=").Append(oldToken).Append('>').Append(suffixInner).Append("</mark>");
                }

                string updatedSplit = string.Concat(
                    text.AsSpan(0, outer.OpenStart),
                    splitBuilder.ToString(),
                    text.AsSpan(outer.CloseEnd));
                return (updatedSplit, selectedResultStart, selectedResultEnd);
            }
        }

        string selectedRaw = text[start..end];
        List<HighlightSpanMatch> topSpans = CollectHighlightSpans(text);
        int replaceStart = SnapBoundaryOutOfTag(topSpans, start, isEnd: false);
        int replaceEnd = SnapBoundaryOutOfTag(topSpans, end, isEnd: true);
        if (replaceEnd < replaceStart)
        {
            replaceEnd = replaceStart;
        }

        int outerReplaceStart = replaceStart;
        int outerReplaceEnd = replaceEnd;
        string leadingPreserved = string.Empty;
        string trailingPreserved = string.Empty;

        foreach (HighlightSpanMatch span in topSpans)
        {
            // Left overlap: selection starts inside span and leaves past span's closing tag
            if (span.InnerStart < replaceStart && replaceStart < span.InnerEnd && replaceEnd >= span.CloseEnd)
            {
                string keptPrefix = text[span.InnerStart..replaceStart];
                if (keptPrefix.Length > 0)
                {
                    string keptToken = TextHighlightPalette.ToMarkupColorName(span.CanonicalColor);
                    leadingPreserved = $"<mark={keptToken}>{keptPrefix}</mark>";
                }

                outerReplaceStart = Math.Min(outerReplaceStart, span.OpenStart);
            }

            // Right overlap: selection starts before span and ends inside span
            if (replaceStart <= span.OpenStart && span.InnerStart < replaceEnd && replaceEnd < span.InnerEnd)
            {
                string keptSuffix = text[replaceEnd..span.InnerEnd];
                if (keptSuffix.Length > 0)
                {
                    string keptToken = TextHighlightPalette.ToMarkupColorName(span.CanonicalColor);
                    trailingPreserved = $"<mark={keptToken}>{keptSuffix}</mark>";
                }

                outerReplaceEnd = Math.Max(outerReplaceEnd, span.CloseEnd);
            }
        }

        selectedRaw = text[replaceStart..replaceEnd];
        string cleanedSelection = StripHighlightTags(selectedRaw);
        if (canonicalTarget is null)
        {
            string removedMid = string.Concat(leadingPreserved, cleanedSelection, trailingPreserved);
            string updatedRemoved = string.Concat(text.AsSpan(0, outerReplaceStart), removedMid, text.AsSpan(outerReplaceEnd));
            int selStart = outerReplaceStart + leadingPreserved.Length;
            return (updatedRemoved, selStart, selStart + cleanedSelection.Length);
        }

        string targetToken = TextHighlightPalette.ToMarkupColorName(canonicalTarget);
        string openNewTag = $"<mark={targetToken}>";
        string wrappedSelection = $"{openNewTag}{cleanedSelection}</mark>";
        string combinedMid = string.Concat(leadingPreserved, wrappedSelection, trailingPreserved);
        string updatedWrapped = string.Concat(text.AsSpan(0, outerReplaceStart), combinedMid, text.AsSpan(outerReplaceEnd));
        int wrappedStart = outerReplaceStart + leadingPreserved.Length + openNewTag.Length;
        return (updatedWrapped, wrappedStart, wrappedStart + cleanedSelection.Length);
    }

    private static int SnapBoundaryOutOfTag(IReadOnlyList<HighlightSpanMatch> spans, int pos, bool isEnd)
    {
        foreach (HighlightSpanMatch span in spans)
        {
            if (pos > span.OpenStart && pos < span.InnerStart)
            {
                return isEnd ? span.OpenStart : span.InnerStart;
            }

            if (pos > span.InnerEnd && pos < span.CloseEnd)
            {
                return isEnd ? span.InnerEnd : span.CloseEnd;
            }
        }

        return pos;
    }

    private static List<HighlightSpanMatch> CollectHighlightSpans(string text)
    {
        var result = new List<HighlightSpanMatch>();
        var stack = new Stack<(int OpenStart, int InnerStart, string Color, string TagName)>();
        int i = 0;

        while (i < text.Length)
        {
            if (text[i] == '<')
            {
                if (TryParseHighlightOpenTag(text, i, text.Length, out string tagName, out int closeBracket, out string? color) &&
                    color is not null)
                {
                    stack.Push((i, closeBracket + 1, color, tagName));
                    i = closeBracket + 1;
                    continue;
                }

                if (TryParseHighlightCloseTag(text, i, text.Length, out int closeEndBracket, out string closeTagName) &&
                    stack.Count > 0 &&
                    string.Equals(stack.Peek().TagName, closeTagName, StringComparison.OrdinalIgnoreCase))
                {
                    (int openStart, int innerStart, string colorKey, _) = stack.Pop();
                    int closeEnd = closeEndBracket + 1;
                    result.Add(new HighlightSpanMatch(openStart, innerStart, i, closeEnd, colorKey));
                    i = closeEnd;
                    continue;
                }
            }

            i++;
        }

        return result;
    }

    public static string StripHighlightTags(string? input)
    {
        if (string.IsNullOrEmpty(input))
        {
            return string.Empty;
        }

        var sb = new StringBuilder(input.Length);
        int i = 0;
        while (i < input.Length)
        {
            if (input[i] == '<')
            {
                if (TryParseHighlightOpenTag(input, i, input.Length, out _, out int tagClose, out _) ||
                    TryParseHighlightCloseTag(input, i, input.Length, out tagClose))
                {
                    i = tagClose + 1;
                    continue;
                }
            }

            sb.Append(input[i]);
            i++;
        }

        return sb.ToString();
    }

    public static (string EditableText, IReadOnlyList<TextHighlightSpan> Spans) ExtractEditableAndHighlightSpans(string? rawMarkup)
    {
        if (string.IsNullOrEmpty(rawMarkup))
        {
            return (string.Empty, []);
        }

        List<HighlightSpanMatch> spans = CollectHighlightSpans(rawMarkup);
        if (spans.Count == 0)
        {
            return (rawMarkup, []);
        }

        var sb = new StringBuilder(rawMarkup.Length);
        var resultSpans = new List<TextHighlightSpan>();
        var colorStack = new Stack<string>();

        int i = 0;
        while (i < rawMarkup.Length)
        {
            if (rawMarkup[i] == '<')
            {
                if (TryParseHighlightOpenTag(rawMarkup, i, rawMarkup.Length, out _, out int closeBracket, out string? color) &&
                    color is not null)
                {
                    colorStack.Push(color);
                    i = closeBracket + 1;
                    continue;
                }

                if (TryParseHighlightCloseTag(rawMarkup, i, rawMarkup.Length, out int closeEndBracket, out _) &&
                    colorStack.Count > 0)
                {
                    colorStack.Pop();
                    i = closeEndBracket + 1;
                    continue;
                }
            }

            int charEditableIndex = sb.Length;
            sb.Append(rawMarkup[i]);
            if (colorStack.Count > 0)
            {
                string activeColor = colorStack.Peek();
                if (resultSpans.Count > 0 &&
                    resultSpans[^1].Start + resultSpans[^1].Length == charEditableIndex &&
                    string.Equals(resultSpans[^1].ColorKey, activeColor, StringComparison.Ordinal))
                {
                    resultSpans[^1] = resultSpans[^1] with { Length = resultSpans[^1].Length + 1 };
                }
                else
                {
                    resultSpans.Add(new TextHighlightSpan(charEditableIndex, 1, activeColor));
                }
            }

            i++;
        }

        return (sb.ToString(), resultSpans);
    }

    public static string ComposeMarkupWithHighlightSpans(string? editableText, IReadOnlyList<TextHighlightSpan>? spans)
    {
        string text = editableText ?? string.Empty;
        if (text.Length == 0 || spans is null || spans.Count == 0)
        {
            return text;
        }

        IReadOnlyList<TextHighlightSpan> normalized = NormalizeHighlightSpans(spans, text.Length);
        if (normalized.Count == 0)
        {
            return text;
        }

        var sb = new StringBuilder(text.Length + normalized.Count * 24);
        int cursor = 0;
        foreach (TextHighlightSpan span in normalized)
        {
            if (span.Start > cursor)
            {
                sb.Append(text, cursor, span.Start - cursor);
            }

            string token = TextHighlightPalette.ToMarkupColorName(span.ColorKey);
            sb.Append("<mark=").Append(token).Append('>');
            sb.Append(text, span.Start, span.Length);
            sb.Append("</mark>");
            cursor = span.Start + span.Length;
        }

        if (cursor < text.Length)
        {
            sb.Append(text, cursor, text.Length - cursor);
        }

        return sb.ToString();
    }

    public static IReadOnlyList<TextHighlightSpan> NormalizeHighlightSpans(
        IReadOnlyList<TextHighlightSpan>? spans,
        int textLength)
    {
        if (spans is null || spans.Count == 0 || textLength <= 0)
        {
            return [];
        }

        var clamped = new List<TextHighlightSpan>(spans.Count);
        foreach (TextHighlightSpan s in spans)
        {
            string? color = TextHighlightPalette.NormalizeColor(s.ColorKey);
            if (color is null)
            {
                continue;
            }

            int start = Math.Clamp(s.Start, 0, textLength);
            int end = Math.Clamp(s.Start + s.Length, 0, textLength);
            if (end > start)
            {
                clamped.Add(new TextHighlightSpan(start, end - start, color));
            }
        }

        if (clamped.Count == 0)
        {
            return [];
        }

        clamped.Sort((a, b) => a.Start != b.Start ? a.Start.CompareTo(b.Start) : a.Length.CompareTo(b.Length));

        // Resolve overlaps cleanly (later span wins if partial overlap) and merge adjacent identical colors
        var nonOverlapping = new List<TextHighlightSpan>(clamped.Count);
        foreach (TextHighlightSpan incoming in clamped)
        {
            if (nonOverlapping.Count == 0)
            {
                nonOverlapping.Add(incoming);
                continue;
            }

            TextHighlightSpan prev = nonOverlapping[^1];
            int prevEnd = prev.Start + prev.Length;
            int incomingEnd = incoming.Start + incoming.Length;

            if (incoming.Start == prevEnd &&
                string.Equals(prev.ColorKey, incoming.ColorKey, StringComparison.Ordinal))
            {
                nonOverlapping[^1] = prev with { Length = prev.Length + incoming.Length };
                continue;
            }

            if (incoming.Start < prevEnd)
            {
                if (incoming.Start > prev.Start)
                {
                    nonOverlapping[^1] = prev with { Length = incoming.Start - prev.Start };
                }
                else
                {
                    nonOverlapping.RemoveAt(nonOverlapping.Count - 1);
                }

                nonOverlapping.Add(incoming);
                if (prevEnd > incomingEnd)
                {
                    nonOverlapping.Add(new TextHighlightSpan(incomingEnd, prevEnd - incomingEnd, prev.ColorKey));
                }
            }
            else
            {
                nonOverlapping.Add(incoming);
            }
        }

        return nonOverlapping;
    }

    public static IReadOnlyList<TextHighlightSpan> AdjustHighlightSpansForTextEdit(
        IReadOnlyList<TextHighlightSpan>? spans,
        string? oldText,
        string? newText)
    {
        if (spans is null || spans.Count == 0)
        {
            return [];
        }

        string prev = oldText ?? string.Empty;
        string next = newText ?? string.Empty;
        if (next.Length == 0)
        {
            return [];
        }

        if (string.Equals(prev, next, StringComparison.Ordinal))
        {
            return NormalizeHighlightSpans(spans, next.Length);
        }

        int minLen = Math.Min(prev.Length, next.Length);
        int prefix = 0;
        while (prefix < minLen && prev[prefix] == next[prefix])
        {
            prefix++;
        }

        int suffix = 0;
        while (suffix < (minLen - prefix) &&
               prev[prev.Length - 1 - suffix] == next[next.Length - 1 - suffix])
        {
            suffix++;
        }

        int editStart = prefix;
        int editOldEnd = prev.Length - suffix;
        int editNewEnd = next.Length - suffix;
        int delta = next.Length - prev.Length;

        var adjusted = new List<TextHighlightSpan>(spans.Count);
        foreach (TextHighlightSpan s in spans)
        {
            int sStart = s.Start;
            int sEnd = s.Start + s.Length;

            if (sEnd <= editStart)
            {
                adjusted.Add(s);
                continue;
            }

            if (sStart >= editOldEnd)
            {
                adjusted.Add(s with { Start = sStart + delta });
                continue;
            }

            // Span overlaps edited interval [editStart .. editOldEnd]
            if (editOldEnd > editStart && sStart >= editStart && sEnd <= editOldEnd)
            {
                // Entire highlighted span was deleted or typed over
                continue;
            }

            int newStart = sStart < editStart ? sStart : editStart;
            int newEnd;
            if (sEnd > editOldEnd)
            {
                newEnd = sEnd + delta;
            }
            else if (editOldEnd == editStart && sStart < editStart && editStart < sEnd)
            {
                // Pure insertion inside span
                newEnd = sEnd + delta;
            }
            else
            {
                newEnd = editNewEnd;
            }

            if (newEnd > newStart)
            {
                adjusted.Add(new TextHighlightSpan(newStart, newEnd - newStart, s.ColorKey));
            }
        }

        return NormalizeHighlightSpans(adjusted, next.Length);
    }

    public static bool IsEditableRangeHighlighted(
        IReadOnlyList<TextHighlightSpan>? spans,
        string? editableText,
        int selectionStart,
        int selectionEnd)
    {
        if (spans is null || spans.Count == 0 || string.IsNullOrEmpty(editableText))
        {
            return false;
        }

        int start = Math.Clamp(Math.Min(selectionStart, selectionEnd), 0, editableText.Length);
        int end = Math.Clamp(Math.Max(selectionStart, selectionEnd), 0, editableText.Length);

        if (start == end)
        {
            foreach (TextHighlightSpan s in spans)
            {
                if (start >= s.Start && start <= s.Start + s.Length && s.Length > 0)
                {
                    if (start > s.Start && start < s.Start + s.Length)
                    {
                        return true;
                    }

                    if ((start == s.Start || start == s.Start + s.Length) && start < editableText.Length && !char.IsWhiteSpace(editableText[start]))
                    {
                        return start == s.Start;
                    }
                }
            }

            return false;
        }

        for (int i = start; i < end; i++)
        {
            if (char.IsWhiteSpace(editableText[i]))
            {
                continue;
            }

            bool charCovered = false;
            foreach (TextHighlightSpan s in spans)
            {
                if (i >= s.Start && i < s.Start + s.Length)
                {
                    charCovered = true;
                    break;
                }
            }

            if (!charCovered)
            {
                return false;
            }
        }

        for (int i = start; i < end; i++)
        {
            if (!char.IsWhiteSpace(editableText[i]))
            {
                return true;
            }
        }

        return false;
    }

    public static IReadOnlyList<TextHighlightSpan> ApplyHighlightToSpans(
        IReadOnlyList<TextHighlightSpan>? spans,
        int textLength,
        int selectionStart,
        int selectionEnd,
        string? targetColor,
        bool unwrapIfSameColor = false)
    {
        int start = Math.Clamp(Math.Min(selectionStart, selectionEnd), 0, textLength);
        int end = Math.Clamp(Math.Max(selectionStart, selectionEnd), 0, textLength);
        if (end <= start)
        {
            return NormalizeHighlightSpans(spans, textLength);
        }

        string? canonical = TextHighlightPalette.NormalizeColor(targetColor);
        IReadOnlyList<TextHighlightSpan> current = NormalizeHighlightSpans(spans, textLength);

        bool allSameColor = canonical is not null && unwrapIfSameColor && IsRangeUniformColor(current, start, end, canonical);
        if (allSameColor)
        {
            canonical = null;
        }

        var result = new List<TextHighlightSpan>(current.Count + 2);
        foreach (TextHighlightSpan s in current)
        {
            int sStart = s.Start;
            int sEnd = s.Start + s.Length;
            if (sEnd <= start || sStart >= end)
            {
                result.Add(s);
                continue;
            }

            if (sStart < start)
            {
                result.Add(new TextHighlightSpan(sStart, start - sStart, s.ColorKey));
            }

            if (sEnd > end)
            {
                result.Add(new TextHighlightSpan(end, sEnd - end, s.ColorKey));
            }
        }

        if (canonical is not null)
        {
            result.Add(new TextHighlightSpan(start, end - start, canonical));
        }

        return NormalizeHighlightSpans(result, textLength);
    }

    public static (IReadOnlyList<TextHighlightSpan> UpdatedSpans, bool Applied) ToggleHighlightOnSpans(
        IReadOnlyList<TextHighlightSpan>? spans,
        string? editableText,
        int selectionStart,
        int selectionEnd,
        string? activeColor)
    {
        string text = editableText ?? string.Empty;
        int start = Math.Clamp(Math.Min(selectionStart, selectionEnd), 0, text.Length);
        int end = Math.Clamp(Math.Max(selectionStart, selectionEnd), 0, text.Length);

        if (start == end)
        {
            // If caret is strictly inside an existing span, unmark that whole span
            if (spans is not null)
            {
                foreach (TextHighlightSpan s in spans)
                {
                    if (start > s.Start && start < s.Start + s.Length)
                    {
                        IReadOnlyList<TextHighlightSpan> cleared = ApplyHighlightToSpans(
                            spans,
                            text.Length,
                            s.Start,
                            s.Start + s.Length,
                            null);
                        return (cleared, false);
                    }
                }
            }

            return (NormalizeHighlightSpans(spans, text.Length), false);
        }

        if (IsEditableRangeHighlighted(spans, text, start, end))
        {
            return (ApplyHighlightToSpans(spans, text.Length, start, end, null), false);
        }

        string effective = TextHighlightPalette.NormalizeColor(activeColor) ?? TextHighlightPalette.DefaultColorKey;
        return (ApplyHighlightToSpans(spans, text.Length, start, end, effective), true);
    }

    public static (string BeforeMarkup, string AfterMarkup) SplitEditableAtIndex(
        string? editableText,
        IReadOnlyList<TextHighlightSpan>? spans,
        int splitIndex)
    {
        string text = editableText ?? string.Empty;
        int idx = Math.Clamp(splitIndex, 0, text.Length);

        string beforeText = text[..idx];
        string afterText = text[idx..];

        if (spans is null || spans.Count == 0)
        {
            return (beforeText, afterText);
        }

        var beforeSpans = new List<TextHighlightSpan>();
        var afterSpans = new List<TextHighlightSpan>();

        foreach (TextHighlightSpan s in spans)
        {
            int sStart = s.Start;
            int sEnd = s.Start + s.Length;
            if (sEnd <= idx)
            {
                beforeSpans.Add(s);
            }
            else if (sStart >= idx)
            {
                afterSpans.Add(s with { Start = sStart - idx });
            }
            else
            {
                if (idx > sStart)
                {
                    beforeSpans.Add(new TextHighlightSpan(sStart, idx - sStart, s.ColorKey));
                }

                if (sEnd > idx)
                {
                    afterSpans.Add(new TextHighlightSpan(0, sEnd - idx, s.ColorKey));
                }
            }
        }

        return (
            ComposeMarkupWithHighlightSpans(beforeText, beforeSpans),
            ComposeMarkupWithHighlightSpans(afterText, afterSpans));
    }

    public static IReadOnlyList<TextHighlightSpan> AdjustHighlightSpansForInlineWrap(
        IReadOnlyList<TextHighlightSpan>? spans,
        int newTextLength,
        int wrapStart,
        int originalSelectionLength,
        int prefixLength,
        int suffixLength,
        bool isUnwrap)
    {
        if (spans is null || spans.Count == 0 || newTextLength <= 0)
        {
            return [];
        }

        int oldEnd = wrapStart + originalSelectionLength;
        int totalDelta = isUnwrap ? -(prefixLength + suffixLength) : (prefixLength + suffixLength);
        int innerShift = isUnwrap ? -prefixLength : prefixLength;

        var result = new List<TextHighlightSpan>(spans.Count);
        foreach (TextHighlightSpan s in spans)
        {
            int sStart = s.Start;
            int sEnd = s.Start + s.Length;

            if (sEnd <= wrapStart)
            {
                result.Add(s);
                continue;
            }

            if (sStart >= oldEnd)
            {
                result.Add(s with { Start = sStart + totalDelta });
                continue;
            }

            if (isUnwrap)
            {
                int innerContentStart = wrapStart + prefixLength;
                int innerContentEnd = oldEnd - suffixLength;
                int clippedStart = Math.Max(sStart, innerContentStart) - prefixLength;
                int clippedEnd = Math.Min(sEnd, innerContentEnd) - prefixLength;
                if (clippedEnd > clippedStart)
                {
                    result.Add(new TextHighlightSpan(clippedStart, clippedEnd - clippedStart, s.ColorKey));
                }
            }
            else
            {
                int newStart = sStart >= wrapStart ? sStart + prefixLength : sStart;
                int newEnd = sEnd > oldEnd ? sEnd + totalDelta : sEnd + innerShift;
                if (newEnd > newStart)
                {
                    result.Add(new TextHighlightSpan(newStart, newEnd - newStart, s.ColorKey));
                }
            }
        }

        return NormalizeHighlightSpans(result, newTextLength);
    }

    private static bool IsRangeUniformColor(
        IReadOnlyList<TextHighlightSpan> normalized,
        int start,
        int end,
        string canonicalColor)
    {
        int cursor = start;
        foreach (TextHighlightSpan s in normalized)
        {
            int sEnd = s.Start + s.Length;
            if (sEnd <= cursor)
            {
                continue;
            }

            if (s.Start > cursor || !string.Equals(s.ColorKey, canonicalColor, StringComparison.Ordinal))
            {
                return false;
            }

            cursor = Math.Min(end, sEnd);
            if (cursor >= end)
            {
                return true;
            }
        }

        return false;
    }

    private readonly record struct HighlightSpanMatch(
        int OpenStart,
        int InnerStart,
        int InnerEnd,
        int CloseEnd,
        string CanonicalColor);

    private static bool TryFindEnclosingHighlightSpan(
        string text,
        int rangeStart,
        int rangeEnd,
        out HighlightSpanMatch match)
    {
        match = default;
        var stack = new Stack<(int OpenStart, int InnerStart, string Color, string TagName)>();
        HighlightSpanMatch? bestMatch = null;

        int i = 0;
        while (i < text.Length)
        {
            if (text[i] == '<')
            {
                if (TryParseHighlightOpenTag(text, i, text.Length, out string tagName, out int closeBracket, out string? color) &&
                    color is not null)
                {
                    stack.Push((i, closeBracket + 1, color, tagName));
                    i = closeBracket + 1;
                    continue;
                }

                if (TryParseHighlightCloseTag(text, i, text.Length, out int closeEndBracket, out string closeTagName) &&
                    stack.Count > 0 &&
                    string.Equals(stack.Peek().TagName, closeTagName, StringComparison.OrdinalIgnoreCase))
                {
                    (int openStart, int innerStart, string colorKey, _) = stack.Pop();
                    int closeEnd = closeEndBracket + 1;

                    bool enclosesRange =
                        (innerStart <= rangeStart && rangeEnd <= i) ||
                        (openStart == rangeStart && closeEnd == rangeEnd);

                    if (enclosesRange)
                    {
                        var candidate = new HighlightSpanMatch(openStart, innerStart, i, closeEnd, colorKey);
                        if (bestMatch is null || candidate.OpenStart > bestMatch.Value.OpenStart)
                        {
                            bestMatch = candidate;
                        }
                    }

                    i = closeEnd;
                    continue;
                }
            }

            i++;
        }

        if (bestMatch is { } found)
        {
            match = found;
            return true;
        }

        return false;
    }

    private static bool TryFindHighlightSpan(
        string source,
        int openIndex,
        int end,
        out int innerStart,
        out int innerEnd,
        out int afterClose,
        out string? canonicalColor)
    {
        innerStart = -1;
        innerEnd = -1;
        afterClose = -1;
        canonicalColor = null;

        if (!TryParseHighlightOpenTag(source, openIndex, end, out string tagName, out int closeBracket, out string? parsedColor) ||
            parsedColor is null)
        {
            return false;
        }

        int depth = 1;
        int cursor = closeBracket + 1;
        while (cursor < end)
        {
            if (source[cursor] == '<')
            {
                if (TryParseHighlightOpenTag(source, cursor, end, out string nestedTag, out int nestedClose, out _) &&
                    string.Equals(nestedTag, tagName, StringComparison.OrdinalIgnoreCase))
                {
                    depth++;
                    cursor = nestedClose + 1;
                    continue;
                }

                if (TryParseHighlightCloseTag(source, cursor, end, out int endClose, out string closeTag) &&
                    string.Equals(closeTag, tagName, StringComparison.OrdinalIgnoreCase))
                {
                    depth--;
                    if (depth == 0)
                    {
                        innerStart = closeBracket + 1;
                        innerEnd = cursor;
                        afterClose = endClose + 1;
                        canonicalColor = parsedColor;
                        return innerEnd > innerStart;
                    }

                    cursor = endClose + 1;
                    continue;
                }
            }

            cursor++;
        }

        return false;
    }

    private static bool TryParseHighlightOpenTag(
        string source,
        int start,
        int end,
        out string tagName,
        out int closeBracketIndex,
        out string? canonicalColor)
    {
        tagName = string.Empty;
        closeBracketIndex = -1;
        canonicalColor = null;

        if (start < 0 || start >= end || source[start] != '<')
        {
            return false;
        }

        ReadOnlySpan<char> span = source.AsSpan(start, Math.Min(64, end - start));
        int matchedTagLen;
        if (span.Length >= 5 && span[..5].Equals("<mark", StringComparison.OrdinalIgnoreCase))
        {
            tagName = "mark";
            matchedTagLen = 5;
        }
        else if (span.Length >= 3 && span[..3].Equals("<hl", StringComparison.OrdinalIgnoreCase))
        {
            tagName = "hl";
            matchedTagLen = 3;
        }
        else
        {
            return false;
        }

        if (matchedTagLen >= span.Length)
        {
            return false;
        }

        char nextChar = span[matchedTagLen];
        if (nextChar != '>' && nextChar != '=' && !char.IsWhiteSpace(nextChar))
        {
            return false;
        }

        int relClose = span.IndexOf('>');
        if (relClose < 0)
        {
            return false;
        }

        closeBracketIndex = start + relClose;
        ReadOnlySpan<char> attrSpan = span[matchedTagLen..relClose].Trim();

        if (attrSpan.IsEmpty)
        {
            canonicalColor = TextHighlightPalette.DefaultColorKey;
            return true;
        }

        if (attrSpan[0] == '=')
        {
            string rawValue = attrSpan[1..].Trim().ToString().Trim('"', '\'');
            canonicalColor = TextHighlightPalette.NormalizeColor(rawValue);
            return canonicalColor is not null;
        }

        if (attrSpan.StartsWith("color", StringComparison.OrdinalIgnoreCase))
        {
            ReadOnlySpan<char> rest = attrSpan[5..].TrimStart();
            if (rest.Length > 0 && rest[0] == '=')
            {
                string rawValue = rest[1..].Trim().ToString().Trim('"', '\'');
                canonicalColor = TextHighlightPalette.NormalizeColor(rawValue);
                return canonicalColor is not null;
            }
        }

        return false;
    }

    private static bool TryParseHighlightCloseTag(
        string source,
        int start,
        int end,
        out int closeBracketIndex) =>
        TryParseHighlightCloseTag(source, start, end, out closeBracketIndex, out _);

    private static bool TryParseHighlightCloseTag(
        string source,
        int start,
        int end,
        out int closeBracketIndex,
        out string tagName)
    {
        closeBracketIndex = -1;
        tagName = string.Empty;

        int remaining = end - start;
        if (remaining >= 7 && source.AsSpan(start, 7).Equals("</mark>", StringComparison.OrdinalIgnoreCase))
        {
            tagName = "mark";
            closeBracketIndex = start + 6;
            return true;
        }

        if (remaining >= 5 && source.AsSpan(start, 5).Equals("</hl>", StringComparison.OrdinalIgnoreCase))
        {
            tagName = "hl";
            closeBracketIndex = start + 4;
            return true;
        }

        return false;
    }

    private sealed record TextRunStyle(
        bool IsBold = false,
        bool IsItalic = false,
        bool IsUnderline = false,
        bool IsStrikethrough = false,
        bool IsCode = false,
        string? LinkUrl = null,
        string? HighlightColor = null)
    {
        public TextRun ToRun(string text) =>
            new(text, IsBold, IsItalic, IsUnderline, IsStrikethrough, IsCode, LinkUrl, HighlightColor);
    }
}
