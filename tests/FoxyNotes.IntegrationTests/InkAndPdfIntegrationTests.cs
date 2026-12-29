using System.Drawing;
using System.Globalization;
using System.Text;
using FoxyNotes.Application;
using FoxyNotes.Application.Abstractions;
using FoxyNotes.Application.Models;
using FoxyNotes.Application.Services;
using FoxyNotes.Domain.Common;
using FoxyNotes.Domain.Documents;
using FoxyNotes.Infrastructure;
using FoxyNotes.Infrastructure.Storage;
using FoxyNotes.UI;
using FoxyNotes.UI.ViewModels;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PDFtoImage;
using SkiaSharp;
using Xunit;

namespace FoxyNotes.IntegrationTests;

public sealed class InkAndPdfIntegrationTests : IAsyncLifetime
{
    private readonly string _tempRoot;
    private ServiceProvider? _serviceProvider;

    public InkAndPdfIntegrationTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"FoxyInkPdfTest_{Guid.NewGuid():N}");
    }

    public async Task InitializeAsync()
    {
        var services = new ServiceCollection();
        services.AddLogging(b => b.SetMinimumLevel(LogLevel.Warning));
        services.AddApplication();
        services.AddInfrastructure(new LocalStorageOptions { CustomRootDirectory = _tempRoot });
        services.AddSingleton<IPdfPageRenderer, TestPdfiumRenderer>();
        services.AddUI();

        _serviceProvider = services.BuildServiceProvider();
        await _serviceProvider.GetRequiredService<IAppInitializer>().InitializeAsync();
    }

    public Task DisposeAsync()
    {
        _serviceProvider?.Dispose();
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }

        return Task.CompletedTask;
    }

    [Fact]
    public async Task ImportPdf_RenderPages_Annotate_Duplicate_And_Persist_Should_Work_EndToEnd()
    {
        byte[] twoPagePdf = BuildMinimalTwoPagePdfBytes();

        await using AsyncServiceScope scope = _serviceProvider!.CreateAsyncScope();
        INoteService noteService = scope.ServiceProvider.GetRequiredService<INoteService>();
        NoteDetailDto note = await noteService.CreateNoteAsync(null, "Caderno com PDF", NoteDocument.Empty());

        NoteEditorViewModel editor = scope.ServiceProvider.GetRequiredService<NoteEditorViewModel>();
        editor.LoadNote(note);

        // 1. Backslash shortcut \lousa creates an OneNote-style InkCanvas block
        NoteBlockViewModel firstPara = Assert.Single(editor.Blocks);
        firstPara.RawMarkupText = "\\lousa ";
        Assert.Equal(NoteBlockType.InkCanvas, firstPara.BlockType);
        Assert.True(firstPara.IsInkCanvas);
        Assert.NotNull(firstPara.InkData);

        firstPara.UpdateInkData(firstPara.InkData! with
        {
            PaperStyle = CanvasPaperStyle.Ruled,
            Strokes =
            [
                new InkStroke(
                    Guid.CreateVersion7(),
                    InkToolKind.Pen,
                    "#2563EB",
                    3.0f,
                    [new InkPoint(20f, 35f, 0.3f), new InkPoint(180f, 95f, 0.9f)])
            ]
        });

        // 2. Import 2-page PDF as interactive annotation block
        await editor.ImportPdfFilesAsync(
        [
            new FileInputRequest("Aula01.pdf", () => Task.FromResult<Stream>(new MemoryStream(twoPagePdf, writable: false)))
        ]);

        NoteBlockViewModel? pdfBlock = editor.Blocks.FirstOrDefault(b => b.IsPdfDocument);
        Assert.NotNull(pdfBlock);
        Assert.Equal("Aula01.pdf", pdfBlock!.AttachmentFileName);
        Assert.True(File.Exists(pdfBlock.AttachmentLocalPath));

        // 3. Render both pages cleanly with PDFium
        PdfPageRenderResult? page0 = await pdfBlock.RenderPdfPageAsync(0, 900);
        PdfPageRenderResult? page1 = await pdfBlock.RenderPdfPageAsync(1, 900);
        Assert.NotNull(page0);
        Assert.NotNull(page1);
        Assert.Equal(2, page0!.PageCount);
        Assert.Equal(0, page0.PageIndex);
        Assert.Equal(1, page1!.PageIndex);
        // Valid PNG signature (\x89PNG\r\n\x1a\n)
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, page0.PngBytes[..4]);
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, page1.PngBytes[..4]);

        // 4. Add normalized annotations to page 0 and page 1
        pdfBlock.UpdateInkData(new InkCanvasData(
            CanvasPaperStyle.Blank,
            1.0,
            1.0,
            [
                new InkStroke(Guid.CreateVersion7(), InkToolKind.Highlighter, "#F59E0B", 10f, [new InkPoint(0.1f, 0.2f, 0.6f), new InkPoint(0.7f, 0.2f, 0.6f)], PageIndex: 0, Opacity: 0.36f),
                new InkStroke(Guid.CreateVersion7(), InkToolKind.Pen, "#DC2626", 2.5f, [new InkPoint(0.3f, 0.4f, 0.8f), new InkPoint(0.6f, 0.6f, 0.9f)], PageIndex: 1, Opacity: 1.0f)
            ]));

        // 5. Save to SQLite and reload in a fresh editor instance
        await noteService.UpdateNoteContentAsync(note.Id, editor.Title, editor.BuildDocument());
        NoteDetailDto? reloaded = await noteService.GetNoteByIdAsync(note.Id);
        IReadOnlyList<AttachmentDto> attachments = await scope.ServiceProvider.GetRequiredService<IAttachmentService>().GetAttachmentsForNoteAsync(note.Id);

        Assert.NotNull(reloaded);
        NoteEditorViewModel reloadedEditor = scope.ServiceProvider.GetRequiredService<NoteEditorViewModel>();
        reloadedEditor.LoadNote(reloaded!, attachments);

        NoteBlockViewModel restoredCanvas = reloadedEditor.Blocks.First(b => b.IsInkCanvas);
        Assert.Single(restoredCanvas.InkData!.Strokes);

        NoteBlockViewModel restoredPdf = reloadedEditor.Blocks.First(b => b.IsPdfDocument);
        Assert.Equal(2, restoredPdf.InkData!.Strokes.Count);
        Assert.Equal(1, restoredPdf.InkData.Strokes[1].PageIndex);

        // 6. Duplicate PDF block creates an independent attachment copy with all annotations intact
        await ((CommunityToolkit.Mvvm.Input.IAsyncRelayCommand<NoteBlockViewModel?>)restoredPdf.DuplicateBlockCommand!).ExecuteAsync(restoredPdf);
        List<NoteBlockViewModel> pdfBlocks = reloadedEditor.Blocks.Where(b => b.IsPdfDocument).ToList();
        Assert.Equal(2, pdfBlocks.Count);
        Assert.NotEqual(pdfBlocks[0].AttachmentId, pdfBlocks[1].AttachmentId);
        Assert.Equal(2, pdfBlocks[1].InkData!.Strokes.Count);
    }

    [Fact]
    public async Task ExistingPdfAttachment_Can_Be_Upgraded_To_InteractivePdfAnnotationBlock()
    {
        byte[] twoPagePdf = BuildMinimalTwoPagePdfBytes();
        await using AsyncServiceScope scope = _serviceProvider!.CreateAsyncScope();
        INoteService noteService = scope.ServiceProvider.GetRequiredService<INoteService>();
        NoteDetailDto note = await noteService.CreateNoteAsync(null, "Converter Anexo PDF", NoteDocument.Empty());

        NoteEditorViewModel editor = scope.ServiceProvider.GetRequiredService<NoteEditorViewModel>();
        editor.LoadNote(note);

        await editor.AttachFilesAsync(
        [
            new FileInputRequest("Contrato.pdf", () => Task.FromResult<Stream>(new MemoryStream(twoPagePdf, writable: false)))
        ]);

        NoteBlockViewModel attBlock = editor.Blocks.First(b => b.IsAttachment);
        Assert.True(attBlock.IsPdfAttachmentCard);

        editor.ConvertAttachmentToPdfAnnotationCommand.Execute(attBlock);
        Assert.True(attBlock.IsPdfDocument);
        Assert.NotNull(attBlock.InkData);
    }

    [Fact]
    public async Task WhiteboardNote_Should_CreateSpaciousInkDocument_WithWhiteboardPreview_And_PersistStrokes()
    {
        using IServiceScope scope = _serviceProvider!.CreateScope();
        INoteService noteService = scope.ServiceProvider.GetRequiredService<INoteService>();

        NoteDetailDto created = await noteService.CreateNoteAsync(
            null,
            "Lousa de Cálculo",
            NoteDocument.Whiteboard(CanvasPaperStyle.Grid),
            iconKey: "pen",
            iconType: IconType.BootstrapIcon);

        Assert.Equal("pen", created.IconKey);
        Assert.Equal(IconType.BootstrapIcon, created.IconType);
        Assert.Equal(NoteDocumentKind.DigitalNotebook, created.Document.Kind);
        Assert.Equal("Caderno digital", created.Document.ToPreviewText());

        NoteEditorViewModel editor = scope.ServiceProvider.GetRequiredService<NoteEditorViewModel>();
        editor.LoadNote(created);

        Assert.True(editor.IsDigitalNotebook);
        Assert.True(editor.IsWhiteboardOnlyNote);
        Assert.NotNull(editor.DigitalNotebookSlot);
        Assert.NotNull(editor.PrimaryCanvasBlock);
        Assert.Single(editor.Blocks);
        Assert.True(editor.Blocks[0].IsInkCanvas);
        Assert.Equal(CanvasPaperStyle.Grid, editor.Blocks[0].InkData!.PaperStyle);
        Assert.Equal(InkCanvasData.DefaultWhiteboardWidth, editor.Blocks[0].InkData!.CanvasWidth);
        Assert.Equal(InkCanvasData.DefaultWhiteboardHeight, editor.Blocks[0].InkData!.CanvasHeight);

        InkStroke stroke = new(
            Guid.CreateVersion7(),
            InkToolKind.Pen,
            "#2563EB",
            3.2f,
            [new InkPoint(15f, 25f, 0.7f), new InkPoint(85f, 65f, 0.9f)]);
        editor.Blocks[0].UpdateInkData(editor.Blocks[0].InkData! with { Strokes = [stroke] });

        NoteDetailDto updated = await noteService.UpdateNoteContentAsync(created.Id, created.Title, editor.BuildDocument());
        Assert.Equal(NoteDocumentKind.DigitalNotebook, updated.Document.Kind);
        Assert.Equal("Caderno digital (1 traço(s))", updated.Document.ToPreviewText());
        Assert.Single(updated.Document.Blocks);
        Assert.Single(updated.Document.Blocks[0].Ink!.Strokes);

        // Also verify optional floating OneNote-style TextBox persists cleanly inside the Digital Notebook
        var textBox = new InkTextBox(Guid.CreateVersion7(), 140, 210, 280, "Anotação em caixa de texto");
        editor.PrimaryCanvasBlock!.UpdateInkData(editor.PrimaryCanvasBlock.InkData! with { TextBoxes = [textBox] });
        NoteDetailDto withBox = await noteService.UpdateNoteContentAsync(created.Id, created.Title, editor.BuildDocument());
        Assert.Contains("caixa de texto", withBox.Document.ToPreviewText(), StringComparison.Ordinal);
        Assert.Single(withBox.Document.Blocks[0].Ink!.TextBoxes!);
    }

    private static byte[] BuildMinimalTwoPagePdfBytes()
    {
        var objects = new List<string>
        {
            "1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n",
            "2 0 obj\n<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 >>\nendobj\n",
            "3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Contents 5 0 R >>\nendobj\n",
            "4 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Contents 6 0 R >>\nendobj\n",
            "5 0 obj\n<< /Length 44 >>\nstream\n0.1 0.3 0.8 rg 50 700 200 40 re f\nendstream\nendobj\n",
            "6 0 obj\n<< /Length 44 >>\nstream\n0.8 0.2 0.2 rg 80 620 220 50 re f\nendstream\nendobj\n"
        };

        var sb = new StringBuilder();
        sb.Append("%PDF-1.4\n");
        var offsets = new List<int> { 0 };
        foreach (string obj in objects)
        {
            offsets.Add(Encoding.ASCII.GetByteCount(sb.ToString()));
            sb.Append(obj);
        }

        int xrefOffset = Encoding.ASCII.GetByteCount(sb.ToString());
        sb.Append(CultureInfo.InvariantCulture, $"xref\n0 {objects.Count + 1}\n");
        sb.Append("0000000000 65535 f \n");
        for (int i = 1; i < offsets.Count; i++)
        {
            sb.Append(CultureInfo.InvariantCulture, $"{offsets[i]:0000000000} 00000 n \n");
        }

        sb.Append(CultureInfo.InvariantCulture, $"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\nstartxref\n{xrefOffset}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(sb.ToString());
    }

    private sealed class TestPdfiumRenderer : IPdfPageRenderer
    {
        public Task<int> GetPageCountAsync(string filePath, CancellationToken ct = default)
        {
            if (OperatingSystem.IsWindows()) return Task.FromResult(GetCountCore(filePath));
            if (OperatingSystem.IsLinux()) return Task.FromResult(GetCountCore(filePath));
            return Task.FromResult(0);
        }

        public Task<PdfPageRenderResult> RenderPageAsync(
            string filePath,
            int pageIndex,
            int targetWidthPixels = 1400,
            CancellationToken ct = default)
        {
            if (OperatingSystem.IsWindows()) return Task.FromResult(RenderCore(filePath, pageIndex, targetWidthPixels));
            if (OperatingSystem.IsLinux()) return Task.FromResult(RenderCore(filePath, pageIndex, targetWidthPixels));
            throw new PlatformNotSupportedException();
        }

        [System.Runtime.Versioning.SupportedOSPlatform("windows")]
        [System.Runtime.Versioning.SupportedOSPlatform("linux")]
        private static int GetCountCore(string filePath)
        {
            using var stream = File.OpenRead(filePath);
            return Conversion.GetPageCount(stream, leaveOpen: true);
        }

        [System.Runtime.Versioning.SupportedOSPlatform("windows")]
        [System.Runtime.Versioning.SupportedOSPlatform("linux")]
        private static PdfPageRenderResult RenderCore(string filePath, int pageIndex, int targetWidthPixels)
        {
            using var pdfStream = File.OpenRead(filePath);
            IList<SizeF> sizes = Conversion.GetPageSizes(pdfStream, leaveOpen: true);
            int clamped = Math.Clamp(pageIndex, 0, sizes.Count - 1);
            pdfStream.Position = 0;

            using var outStream = new MemoryStream();
            Conversion.SavePng(
                outStream,
                pdfStream,
                page: (Index)clamped,
                leaveOpen: true,
                options: new RenderOptions
                {
                    Width = targetWidthPixels,
                    WithAspectRatio = true,
                    BackgroundColor = SKColors.White
                });

            return new PdfPageRenderResult(
                sizes.Count,
                clamped,
                sizes[clamped].Width,
                sizes[clamped].Height,
                outStream.ToArray());
        }
    }
}
