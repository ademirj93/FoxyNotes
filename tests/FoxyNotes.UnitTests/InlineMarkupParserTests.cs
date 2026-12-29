using FoxyNotes.Domain.Documents;
using Xunit;

namespace FoxyNotes.UnitTests;

public sealed class InlineMarkupParserTests
{
    [Fact]
    public void Parse_Should_Recognize_All_Inline_Styles_And_Links()
    {
        string markup = "Olá **negrito**, *itálico*, <u>sublinhado</u>, ~~tachado~~, `codigo` e [Site](https://foxynotes.dev).";

        IReadOnlyList<TextRun> runs = InlineMarkupParser.Parse(markup);

        Assert.Contains(runs, r => r.Text == "negrito" && r.IsBold);
        Assert.Contains(runs, r => r.Text == "itálico" && r.IsItalic);
        Assert.Contains(runs, r => r.Text == "sublinhado" && r.IsUnderline);
        Assert.Contains(runs, r => r.Text == "tachado" && r.IsStrikethrough);
        Assert.Contains(runs, r => r.Text == "codigo" && r.IsCode);
        Assert.Contains(runs, r => r.Text == "Site" && r.LinkUrl == "https://foxynotes.dev");

        string serialized = InlineMarkupParser.Serialize(runs);
        IReadOnlyList<TextRun> reparsed = InlineMarkupParser.Parse(serialized);
        Assert.Equal(runs, reparsed);
    }

    [Fact]
    public void Parse_Should_Support_Combined_Styles()
    {
        IReadOnlyList<TextRun> runs = InlineMarkupParser.Parse("**<u>importante</u>**");

        TextRun run = Assert.Single(runs);
        Assert.Equal("importante", run.Text);
        Assert.True(run.IsBold);
        Assert.True(run.IsUnderline);
    }

    [Fact]
    public void Parse_Should_Reject_Unsafe_Javascript_Links()
    {
        IReadOnlyList<TextRun> runs = InlineMarkupParser.Parse("[clique](javascript:alert(1))");

        Assert.DoesNotContain(runs, r => !string.IsNullOrEmpty(r.LinkUrl));
    }

    [Fact]
    public void Parse_Should_Support_Colored_Highlights_Custom_Hex_And_Combined_Styles()
    {
        string markup =
            "<mark=amarelo>atenção</mark>, <mark=verde>ok</mark>, <mark=azul>info</mark>, " +
            "<mark=vermelho>alerta</mark>, <mark=roxo>**negrito**</mark>, <mark=laranja>`cmd`</mark>, " +
            "<mark=#10B981>custom</mark> e [<mark=rosa>Link</mark>](https://foxynotes.dev).";

        IReadOnlyList<TextRun> runs = InlineMarkupParser.Parse(markup);

        Assert.Contains(runs, r => r.Text == "atenção" && r.HighlightColor == "yellow");
        Assert.Contains(runs, r => r.Text == "ok" && r.HighlightColor == "green");
        Assert.Contains(runs, r => r.Text == "info" && r.HighlightColor == "blue");
        Assert.Contains(runs, r => r.Text == "alerta" && r.HighlightColor == "red");
        Assert.Contains(runs, r => r.Text == "negrito" && r.IsBold && r.HighlightColor == "purple");
        Assert.Contains(runs, r => r.Text == "cmd" && r.IsCode && r.HighlightColor == "orange");
        Assert.Contains(runs, r => r.Text == "custom" && r.HighlightColor == "#10b981");
        Assert.Contains(runs, r => r.Text == "Link" && r.LinkUrl == "https://foxynotes.dev" && r.HighlightColor == "pink");

        string serialized = InlineMarkupParser.Serialize(runs);
        IReadOnlyList<TextRun> reparsed = InlineMarkupParser.Parse(serialized);
        Assert.Equal(runs, reparsed);
    }

    [Fact]
    public void Parse_Highlight_Should_Accept_Portuguese_English_TagVariants_And_Reject_Invalid_Values()
    {
        IReadOnlyList<TextRun> runs = InlineMarkupParser.Parse(
            "<mark>padrão</mark> <mark color=\"cyan\">ciano</mark> <hl=red>aviso</hl> <mark=javascript:alert(1)>literal</mark>");

        Assert.Contains(runs, r => r.Text == "padrão" && r.HighlightColor == "yellow");
        Assert.Contains(runs, r => r.Text == "ciano" && r.HighlightColor == "cyan");
        Assert.Contains(runs, r => r.Text == "aviso" && r.HighlightColor == "red");
        Assert.Contains(runs, r => r.Text.Contains("<mark=javascript:alert(1)>", StringComparison.Ordinal) && r.HighlightColor is null);
    }

    [Fact]
    public void ApplyHighlightToRange_Should_Highlight_Recolor_Split_And_Remove_Cleanly()
    {
        // 1. Highlight selected substring in plain text
        (string h1, int s1, int e1) = InlineMarkupParser.ApplyHighlightToRange("Reunião importante amanhã", 8, 18, "yellow");
        Assert.Equal("Reunião <mark=amarelo>importante</mark> amanhã", h1);
        Assert.Equal("importante", h1[s1..e1]);

        // 2. Recolor same selected substring to green without double-wrapping
        (string h2, int s2, int e2) = InlineMarkupParser.ApplyHighlightToRange(h1, s1, e1, "green");
        Assert.Equal("Reunião <mark=verde>importante</mark> amanhã", h2);
        Assert.Equal("importante", h2[s2..e2]);

        // 3. Toggle off with same color or null removes highlight cleanly
        (string h3, int s3, int e3) = InlineMarkupParser.ApplyHighlightToRange(h2, s2, e2, "green");
        Assert.Equal("Reunião importante amanhã", h3);
        Assert.Equal("importante", h3[s3..e3]);

        // 4. Split partial inner selection into blue while preserving surrounding yellow
        string full = "<mark=amarelo>frase inteira marcada</mark>";
        int innerStart = full.IndexOf("inteira", StringComparison.Ordinal);
        (string h4, int s4, int e4) = InlineMarkupParser.ApplyHighlightToRange(full, innerStart, innerStart + "inteira".Length, "blue");
        Assert.Equal("<mark=amarelo>frase </mark><mark=azul>inteira</mark><mark=amarelo> marcada</mark>", h4);
        Assert.Equal("inteira", h4[s4..e4]);

        // 5. Remove highlight from partial inner selection cleanly
        (string h5, int s5, int e5) = InlineMarkupParser.ApplyHighlightToRange(h4, s4, e4, null);
        Assert.Equal("<mark=amarelo>frase </mark>inteira<mark=amarelo> marcada</mark>", h5);
        Assert.Equal("inteira", h5[s5..e5]);

        // 6. Cross-boundary selection preserves untouched prefix and remains balanced
        string overlapped = "Início <mark=amarelo>alfa beta</mark> gama fim";
        int cutStart = overlapped.IndexOf("beta", StringComparison.Ordinal);
        int cutEnd = overlapped.IndexOf("gama", StringComparison.Ordinal) + "gama".Length;
        (string h6, _, _) = InlineMarkupParser.ApplyHighlightToRange(overlapped, cutStart, cutEnd, "red");
        Assert.Equal("Início <mark=amarelo>alfa </mark><mark=vermelho>beta gama</mark> fim", h6);
    }

    [Fact]
    public void TextHighlightPalette_Should_Resolve_Accessible_Light_And_Dark_Colors()
    {
        Assert.True(TextHighlightPalette.Presets.Count >= 8);

        Assert.True(TextHighlightPalette.TryResolveColors("amarelo", isDarkTheme: false, out string lightBg, out string lightFg));
        Assert.Equal("#FEF08A", lightBg);
        Assert.Equal("#111827", lightFg);

        Assert.True(TextHighlightPalette.TryResolveColors("yellow", isDarkTheme: true, out string darkYellowBg, out string darkYellowFg));
        Assert.Equal("#78EAB308", darkYellowBg);
        Assert.Equal("#F9FAFB", darkYellowFg);

        Assert.True(TextHighlightPalette.TryResolveColors("azul", isDarkTheme: true, out string darkBlueBg, out string darkBlueFg));
        Assert.Equal("#882563EB", darkBlueBg);
        Assert.Equal("#F9FAFB", darkBlueFg);

        Assert.True(TextHighlightPalette.TryResolveColors("#A3E635", isDarkTheme: true, out string customBg, out string customFg));
        Assert.Equal("#a3e635", customBg);
        Assert.Equal("#111827", customFg);

        Assert.True(TextHighlightPalette.TryResolveEditableBackdropHex("#A3E635", isDarkTheme: true, out string darkBackdropCustom));
        Assert.Equal("#70a3e635", darkBackdropCustom);
    }

    [Fact]
    public void ToggleHighlightToRange_Should_Mark_And_Unmark_Even_When_Different_Color_Already_Applied()
    {
        // Plain text -> marks with yellow
        (string m1, int s1, int e1, bool applied1) = InlineMarkupParser.ToggleHighlightToRange(
            "Nota de estudo",
            8,
            14,
            "yellow");
        Assert.True(applied1);
        Assert.Equal("Nota de <mark=amarelo>estudo</mark>", m1);
        Assert.Equal("estudo", m1[s1..e1]);

        // Second click -> unmarks back cleanly
        (string m2, int s2, int e2, bool applied2) = InlineMarkupParser.ToggleHighlightToRange(
            m1,
            s1,
            e1,
            "yellow");
        Assert.False(applied2);
        Assert.Equal("Nota de estudo", m2);
        Assert.Equal("estudo", m2[s2..e2]);

        // Clicking color explicitly with unwrapIfSameColor: false keeps/recolors instead of toggling off
        (string m3, int s3, int e3) = InlineMarkupParser.ApplyHighlightToRange(
            "Nota de <mark=verde>estudo</mark>",
            20,
            26,
            "green",
            unwrapIfSameColor: false);
        Assert.Equal("Nota de <mark=verde>estudo</mark>", m3);
        Assert.Equal("estudo", m3[s3..e3]);

        // Main toggle button over a green-highlighted span unmarks regardless of active color being yellow
        (string m4, _, _, bool applied4) = InlineMarkupParser.ToggleHighlightToRange(m3, s3, e3, "yellow");
        Assert.False(applied4);
        Assert.Equal("Nota de estudo", m4);
    }

    [Fact]
    public void EditableSpans_Should_Strip_Internal_MarkTags_And_Track_Edits_And_Splits()
    {
        const string markup = "Olá <mark=amarelo>mundo</mark> e <mark=azul>**amigos**</mark>!";

        (string editable, IReadOnlyList<TextHighlightSpan> spans) = InlineMarkupParser.ExtractEditableAndHighlightSpans(markup);
        Assert.Equal("Olá mundo e **amigos**!", editable);
        Assert.Equal(2, spans.Count);
        Assert.Equal(new TextHighlightSpan(4, 5, "yellow"), spans[0]);
        Assert.Equal(new TextHighlightSpan(12, 10, "blue"), spans[1]);

        string recomposed = InlineMarkupParser.ComposeMarkupWithHighlightSpans(editable, spans);
        Assert.Equal(markup, recomposed);

        // Insert text before first span -> both spans shift cleanly
        string edited1 = "Bem-vindo, " + editable;
        IReadOnlyList<TextHighlightSpan> shifted = InlineMarkupParser.AdjustHighlightSpansForTextEdit(spans, editable, edited1);
        Assert.Equal(new TextHighlightSpan(15, 5, "yellow"), shifted[0]);
        Assert.Equal(new TextHighlightSpan(23, 10, "blue"), shifted[1]);

        // Split right inside first span ("mu|ndo")
        (string beforeSplit, string afterSplit) = InlineMarkupParser.SplitEditableAtIndex(editable, spans, 6);
        Assert.Equal("Olá <mark=amarelo>mu</mark>", beforeSplit);
        Assert.Equal("<mark=amarelo>ndo</mark> e <mark=azul>**amigos**</mark>!", afterSplit);

        // Toggle highlight on clean editable span range -> marks then unmarks
        (IReadOnlyList<TextHighlightSpan> toggledOn, bool applied) = InlineMarkupParser.ToggleHighlightOnSpans(
            [],
            "Texto limpo",
            6,
            11,
            "red");
        Assert.True(applied);
        Assert.Equal(new TextHighlightSpan(6, 5, "red"), Assert.Single(toggledOn));

        (IReadOnlyList<TextHighlightSpan> toggledOff, bool applied2) = InlineMarkupParser.ToggleHighlightOnSpans(
            toggledOn,
            "Texto limpo",
            6,
            11,
            "red");
        Assert.False(applied2);
        Assert.Empty(toggledOff);

        // Multi-line block with <mark=laranja> and <mark=amarelo>...\n</mark> strips all tags cleanly
        const string multilineMarkup =
            "Intro.\n\n<mark=laranja>[B-ROLL: Gameplay de Vice City — moto,\nhelicóptero]</mark>\n\nMeio.\n\n<mark=amarelo>[B-ROLL: CJ malhando\nem San Andreas]\n</mark>";
        (string multiEditable, IReadOnlyList<TextHighlightSpan> multiSpans) =
            InlineMarkupParser.ExtractEditableAndHighlightSpans(multilineMarkup);
        Assert.DoesNotContain("<mark", multiEditable, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("</mark", multiEditable, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(2, multiSpans.Count);
        Assert.Equal("orange", multiSpans[0].ColorKey);
        Assert.Equal("yellow", multiSpans[1].ColorKey);
        Assert.Equal("[B-ROLL: Gameplay de Vice City — moto,\nhelicóptero]", multiEditable.Substring(multiSpans[0].Start, multiSpans[0].Length));
        Assert.Equal("[B-ROLL: CJ malhando\nem San Andreas]\n", multiEditable.Substring(multiSpans[1].Start, multiSpans[1].Length));
    }
}
