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

    [Fact]
    public void Legacy_Verbose_Json_Should_Still_Deserialize_Cleanly()
    {
        Guid attachmentId = Guid.Parse("019d3e8f-2a10-7000-8000-000000000042");
        string legacyJson = $$"""
        {"schemaVersion":1,"blocks":[{"id":"019d3e8f-2a10-7000-8000-000000000001","type":"heading2","runs":[{"text":"Legado","isBold":false,"isItalic":false,"isUnderline":false,"isStrikethrough":false,"isCode":false}],"isChecked":false},{"id":"019d3e8f-2a10-7000-8000-000000000002","type":"checklist","runs":[{"text":"Item","isBold":true,"isItalic":true,"isUnderline":false,"isStrikethrough":false,"isCode":false}],"isChecked":true},{"id":"019d3e8f-2a10-7000-8000-000000000003","type":"attachment","runs":[],"isChecked":false,"attachmentId":"{{attachmentId}}","caption":"doc.pdf"}]}
        """;

        NoteDocument restored = NoteDocument.FromJson(legacyJson);

        Assert.Equal(3, restored.Blocks.Count);
        Assert.Equal(NoteBlockType.Heading2, restored.Blocks[0].Type);
        Assert.Equal("Legado", restored.Blocks[0].ExtractPlainText());
        Assert.True(restored.Blocks[1].IsChecked);
        Assert.True(restored.Blocks[1].Runs[0].IsBold);
        Assert.True(restored.Blocks[1].Runs[0].IsItalic);
        Assert.Equal(attachmentId, restored.Blocks[2].AttachmentId);
        Assert.Equal("doc.pdf", restored.Blocks[2].Caption);
    }

    [Fact]
    public void Compact_And_Brotli_Compression_Should_Dramatically_Reduce_Storage_Size_Losslessly()
    {
        // Short multi-line plain note should be ultra-compact JSON (< 50 bytes)
        NoteDocument shortDoc = NoteDocument.FromPlainText("Linha 1\nLinha 2\nLinha 3");
        string shortEncoded = shortDoc.ToJson();
        Assert.True(shortEncoded.Length < 45, $"Expected < 45 chars for 3 plain lines, got {shortEncoded.Length}: {shortEncoded}");
        Assert.Equal("Linha 1\nLinha 2\nLinha 3", NoteDocument.FromJson(shortEncoded).ToPlainText());

        // Realistic medium/large note should trigger Brotli compression and save > 60% over raw text alone
        var blocks = new List<NoteBlock>();
        for (int i = 0; i < 40; i++)
        {
            blocks.Add(NoteBlock.Checklist($"Tarefa recorrente #{i:00} — revisar arquitetura e sincronização em nuvem", isChecked: i % 2 == 0));
            blocks.Add(new NoteBlock(
                Guid.CreateVersion7(),
                NoteBlockType.Paragraph,
                [
                    new TextRun("Nota detalhada sobre "),
                    new TextRun("compressão Brotli", IsBold: true, IsCode: true),
                    new TextRun($" e otimização de armazenamento local #{i:00}.")
                ]));
        }

        var largeDoc = new NoteDocument(NoteDocument.CurrentSchemaVersion, blocks);
        string compressed = largeDoc.ToJson();
        Assert.StartsWith("br:", compressed, StringComparison.Ordinal);

        string plain = largeDoc.ToPlainText();
        Assert.True(compressed.Length < plain.Length * 0.45, $"Expected compressed length ({compressed.Length}) < 45% of plain text length ({plain.Length})");

        NoteDocument restored = NoteDocument.FromJson(compressed);
        Assert.Equal(largeDoc.Blocks.Count, restored.Blocks.Count);
        Assert.Equal(plain, restored.ToPlainText());
        Assert.True(restored.Blocks[0].IsChecked);
        Assert.False(restored.Blocks[2].IsChecked);
        Assert.True(restored.Blocks[1].Runs[1].IsBold);
        Assert.True(restored.Blocks[1].Runs[1].IsCode);
    }
}
