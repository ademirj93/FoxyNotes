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

    [Fact]
    public void InkCanvas_And_PdfAnnotations_Json_RoundTrip_Should_Preserve_Strokes_Pressure_And_Pages()
    {
        Guid pdfAttachmentId = Guid.CreateVersion7();

        var canvasData = new InkCanvasData(
            CanvasPaperStyle.Grid,
            920,
            640,
            [
                new InkStroke(
                    Guid.CreateVersion7(),
                    InkToolKind.Calligraphy,
                    "#2563EB",
                    3.5f,
                    [new InkPoint(12.5f, 40.25f, 0.25f), new InkPoint(110.75f, 88.5f, 0.92f)],
                    PageIndex: 0,
                    Opacity: 1.0f)
            ]);

        var pdfAnnotations = new InkCanvasData(
            CanvasPaperStyle.Blank,
            1.0,
            1.0,
            [
                new InkStroke(
                    Guid.CreateVersion7(),
                    InkToolKind.Highlighter,
                    "#F59E0B",
                    12.0f,
                    [new InkPoint(0.12345f, 0.25f, 0.6f), new InkPoint(0.65f, 0.26f, 0.6f)],
                    PageIndex: 0,
                    Opacity: 0.36f),
                new InkStroke(
                    Guid.CreateVersion7(),
                    InkToolKind.Pen,
                    "#DC2626",
                    2.5f,
                    [new InkPoint(0.4f, 0.5f, 0.45f), new InkPoint(0.8f, 0.7f, 0.85f)],
                    PageIndex: 2,
                    Opacity: 1.0f)
            ]);

        var original = new NoteDocument(
            NoteDocument.CurrentSchemaVersion,
            [
                NoteBlock.InkCanvas(canvasData, "Rascunho OneNote"),
                NoteBlock.PdfDocument(pdfAttachmentId, "Apostila.pdf", pdfAnnotations)
            ]);

        string encoded = original.ToJson();
        NoteDocument restored = NoteDocument.FromJson(encoded);

        Assert.Equal(2, restored.Blocks.Count);

        NoteBlock restoredCanvas = restored.Blocks[0];
        Assert.Equal(NoteBlockType.InkCanvas, restoredCanvas.Type);
        Assert.NotNull(restoredCanvas.Ink);
        Assert.Equal(CanvasPaperStyle.Grid, restoredCanvas.Ink!.PaperStyle);
        Assert.Equal(640, restoredCanvas.Ink.CanvasHeight);
        InkStroke s0 = Assert.Single(restoredCanvas.Ink.Strokes);
        Assert.Equal(InkToolKind.Calligraphy, s0.Tool);
        Assert.Equal("#2563EB", s0.ColorHex);
        Assert.Equal(0.92f, s0.Points[1].Pressure, precision: 3);

        NoteBlock restoredPdf = restored.Blocks[1];
        Assert.Equal(NoteBlockType.PdfDocument, restoredPdf.Type);
        Assert.Equal(pdfAttachmentId, restoredPdf.AttachmentId);
        Assert.Equal("Apostila.pdf", restoredPdf.Caption);
        Assert.NotNull(restoredPdf.Ink);
        Assert.Equal(2, restoredPdf.Ink!.Strokes.Count);
        Assert.Equal(InkToolKind.Highlighter, restoredPdf.Ink.Strokes[0].Tool);
        Assert.Equal(0.36f, restoredPdf.Ink.Strokes[0].Opacity, precision: 3);
        Assert.Equal(2, restoredPdf.Ink.Strokes[1].PageIndex);
        Assert.Equal(0.12345f, restoredPdf.Ink.Strokes[0].Points[0].X, precision: 4);
    }

    [Fact]
    public void DigitalNotebook_WithFloatingTextBoxes_Should_RoundTrip_Losslessly_And_BeSearchable()
    {
        var box1 = new InkTextBox(Guid.CreateVersion7(), 120.5, 240.2, 320.0, "Fórmula de Bhaskara\nx = (-b ± √Δ) / 2a", FontSize: 18.0, ColorHex: "#2563EB");
        var canvas = InkCanvasData.CreateWhiteboardCanvas(CanvasPaperStyle.Dotted) with
        {
            TextBoxes = [box1]
        };
        var doc = new NoteDocument(NoteDocument.CurrentSchemaVersion, [NoteBlock.InkCanvas(canvas)], NoteDocumentKind.DigitalNotebook);

        Assert.Contains("Bhaskara", doc.ToPlainText(), StringComparison.Ordinal);
        Assert.Contains("Bhaskara", doc.ToPreviewText(), StringComparison.Ordinal);

        string json = doc.ToJson();
        NoteDocument restored = NoteDocument.FromJson(json);

        Assert.Equal(NoteDocumentKind.DigitalNotebook, restored.Kind);
        NoteBlock restoredBlock = Assert.Single(restored.Blocks);
        Assert.NotNull(restoredBlock.Ink);
        Assert.Equal(CanvasPaperStyle.Dotted, restoredBlock.Ink!.PaperStyle);
        Assert.Equal(InkCanvasData.DefaultWhiteboardWidth, restoredBlock.Ink.CanvasWidth);
        InkTextBox restoredBox = Assert.Single(restoredBlock.Ink.TextBoxes!);
        Assert.Equal(120.5, restoredBox.X, precision: 1);
        Assert.Equal(240.2, restoredBox.Y, precision: 1);
        Assert.Equal(320.0, restoredBox.Width, precision: 1);
        Assert.Equal(18.0, restoredBox.FontSize, precision: 1);
        Assert.Equal("#2563EB", restoredBox.ColorHex);
        Assert.Contains("Bhaskara", restoredBox.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void HighlightColors_Should_RoundTrip_Through_Compact_Json_Brotli_And_Legacy_Json()
    {
        var singleHighlighted = new NoteDocument(
            NoteDocument.CurrentSchemaVersion,
            [
                new NoteBlock(
                    Guid.CreateVersion7(),
                    NoteBlockType.Paragraph,
                    [new TextRun("Parágrafo inteiro destacado", HighlightColor: "yellow")]),
                new NoteBlock(
                    Guid.CreateVersion7(),
                    NoteBlockType.Paragraph,
                    [
                        new TextRun("Parte "),
                        new TextRun("verde", IsBold: true, HighlightColor: "green"),
                        new TextRun(" e "),
                        new TextRun("azul", HighlightColor: "blue"),
                        new TextRun(" mais "),
                        new TextRun("vermelha", HighlightColor: "red")
                    ]),
                new NoteBlock(
                    Guid.CreateVersion7(),
                    NoteBlockType.Checklist,
                    [new TextRun("Item ", HighlightColor: "purple")],
                    IsChecked: false,
                    ExtraItems:
                    [
                        new NoteBlockItem(Guid.CreateVersion7(), [new TextRun("Subitem ciano", HighlightColor: "cyan")])
                    ])
            ]);

        string encoded = singleHighlighted.ToJson();
        NoteDocument restored = NoteDocument.FromJson(encoded);

        Assert.Equal(3, restored.Blocks.Count);
        Assert.Equal("yellow", restored.Blocks[0].Runs[0].HighlightColor);
        Assert.Equal("green", restored.Blocks[1].Runs[1].HighlightColor);
        Assert.True(restored.Blocks[1].Runs[1].IsBold);
        Assert.Equal("blue", restored.Blocks[1].Runs[3].HighlightColor);
        Assert.Equal("red", restored.Blocks[1].Runs[5].HighlightColor);
        Assert.Equal("purple", restored.Blocks[2].Runs[0].HighlightColor);
        Assert.Equal("cyan", restored.Blocks[2].ExtraItems![0].Runs[0].HighlightColor);
        Assert.Contains("Parágrafo inteiro destacado", restored.ToPlainText(), StringComparison.Ordinal);

        const string legacyJson = """
        {"schemaVersion":1,"blocks":[{"id":"019d3e8f-2a10-7000-8000-000000000010","type":"paragraph","runs":[{"text":"Legado marcado","isBold":false,"isItalic":false,"isUnderline":false,"isStrikethrough":false,"isCode":false,"highlightColor":"orange"}],"isChecked":false}]}
        """;
        NoteDocument fromLegacy = NoteDocument.FromJson(legacyJson);
        Assert.Equal("orange", fromLegacy.Blocks[0].Runs[0].HighlightColor);
    }
}
