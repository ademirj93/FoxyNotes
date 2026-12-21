using FoxyNotes.Domain.Documents;
using Xunit;

namespace FoxyNotes.UnitTests;

public sealed class NoteDocumentTests
{
    [Fact]
    public void FromPlainText_And_ToPlainText_Should_Preserve_Lines()
    {
        string input = "Linha 1\r\nLinha 2\nLinha 3";

        NoteDocument doc = NoteDocument.FromPlainText(input);

        Assert.Equal(3, doc.Blocks.Count);
        Assert.Equal("Linha 1\nLinha 2\nLinha 3", doc.ToPlainText());
    }

    [Fact]
    public void Json_RoundTrip_Should_Preserve_Rich_Blocks_And_Inline_Formatting()
    {
        Guid attachmentId = Guid.CreateVersion7();
        var original = new NoteDocument(
            NoteDocument.CurrentSchemaVersion,
            [
                NoteBlock.Heading(1, "Título Principal"),
                new NoteBlock(
                    Guid.CreateVersion7(),
                    NoteBlockType.Paragraph,
                    [
                        new TextRun("Texto normal, "),
                        new TextRun("negrito", IsBold: true),
                        new TextRun(" e "),
                        new TextRun("link", IsUnderline: true, LinkUrl: "https://example.com")
                    ]),
                NoteBlock.Checklist("Validar sincronização", isChecked: true),
                new NoteBlock(
                    Guid.CreateVersion7(),
                    NoteBlockType.Image,
                    [],
                    AttachmentId: attachmentId,
                    Caption: "Diagrama")
            ]);

        string json = original.ToJson();
        NoteDocument restored = NoteDocument.FromJson(json);

        Assert.Equal(original.SchemaVersion, restored.SchemaVersion);
        Assert.Equal(4, restored.Blocks.Count);
        Assert.Equal(NoteBlockType.Heading1, restored.Blocks[0].Type);
        Assert.True(restored.Blocks[1].Runs[1].IsBold);
        Assert.Equal("https://example.com", restored.Blocks[1].Runs[3].LinkUrl);
        Assert.True(restored.Blocks[2].IsChecked);
        Assert.Equal(attachmentId, restored.Blocks[3].AttachmentId);
        Assert.Equal("Diagrama", restored.Blocks[3].Caption);
    }

    [Fact]
    public void ToPreviewText_Should_Collapse_Newlines_And_Truncate()
    {
        NoteDocument doc = NoteDocument.FromPlainText("Primeira linha\n\nSegunda   linha\nTerceira");
        string preview = doc.ToPreviewText(25);

        Assert.True(preview.Length <= 25);
        Assert.EndsWith("…", preview, StringComparison.Ordinal);
        Assert.DoesNotContain('\n', preview);
    }
}
