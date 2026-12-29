using System.Drawing;
using System.Runtime.Versioning;
using FoxyNotes.Application.Abstractions;
using PDFtoImage;
using SkiaSharp;

namespace FoxyNotes.Desktop.Services;

internal sealed class PdfiumPageRenderer : IPdfPageRenderer
{
    public Task<int> GetPageCountAsync(string filePath, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return Task.FromResult(0);
        }

        return Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            if (OperatingSystem.IsWindows()) return ReadPageCount(filePath);
            if (OperatingSystem.IsLinux()) return ReadPageCount(filePath);
            return 0;
        }, ct);
    }

    public Task<PdfPageRenderResult> RenderPageAsync(
        string filePath,
        int pageIndex,
        int targetWidthPixels = 1400,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            throw new FileNotFoundException("Arquivo PDF não encontrado localmente.", filePath);
        }

        int safeWidth = Math.Clamp(targetWidthPixels, 400, 2200);

        return Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            if (OperatingSystem.IsWindows()) return RenderPageCore(filePath, pageIndex, safeWidth);
            if (OperatingSystem.IsLinux()) return RenderPageCore(filePath, pageIndex, safeWidth);
            throw new PlatformNotSupportedException("Renderização PDF via PDFium suportada apenas em Windows e Linux.");
        }, ct);
    }

    [SupportedOSPlatform("windows")]
    [SupportedOSPlatform("linux")]
    private static int ReadPageCount(string filePath)
    {
        using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Conversion.GetPageCount(stream, leaveOpen: true);
    }

    [SupportedOSPlatform("windows")]
    [SupportedOSPlatform("linux")]
    private static PdfPageRenderResult RenderPageCore(string filePath, int pageIndex, int safeWidth)
    {
        using var pdfStream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        IList<SizeF> pageSizes = Conversion.GetPageSizes(pdfStream, leaveOpen: true);
        if (pageSizes.Count == 0)
        {
            throw new InvalidDataException("O documento PDF não possui páginas renderizáveis.");
        }

        int clampedPage = Math.Clamp(pageIndex, 0, pageSizes.Count - 1);
        SizeF pageSize = pageSizes[clampedPage];

        pdfStream.Position = 0;
        using var outStream = new MemoryStream();
        var options = new RenderOptions
        {
            Width = safeWidth,
            WithAspectRatio = true,
            WithAnnotations = true,
            WithFormFill = true,
            BackgroundColor = SKColors.White
        };

        Conversion.SavePng(
            outStream,
            pdfStream,
            page: (Index)clampedPage,
            leaveOpen: true,
            options: options);

        return new PdfPageRenderResult(
            pageSizes.Count,
            clampedPage,
            pageSize.Width > 0 ? pageSize.Width : 595,
            pageSize.Height > 0 ? pageSize.Height : 842,
            outStream.ToArray());
    }
}
