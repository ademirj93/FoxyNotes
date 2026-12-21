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
}
