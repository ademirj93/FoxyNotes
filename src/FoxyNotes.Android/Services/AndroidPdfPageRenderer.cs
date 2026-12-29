using Android.Graphics;
using Android.Graphics.Pdf;
using Android.OS;
using FoxyNotes.Application.Abstractions;

namespace FoxyNotes.Android.Services;

internal sealed class AndroidPdfPageRenderer : IPdfPageRenderer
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
            using var file = new Java.IO.File(filePath);
            using ParcelFileDescriptor? pfd = ParcelFileDescriptor.Open(file, ParcelFileMode.ReadOnly);
            if (pfd is null)
            {
                return 0;
            }

            using var renderer = new PdfRenderer(pfd);
            return renderer.PageCount;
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

        int safeWidth = Math.Clamp(targetWidthPixels, 400, 2000);

        return Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            using var file = new Java.IO.File(filePath);
            using ParcelFileDescriptor pfd = ParcelFileDescriptor.Open(file, ParcelFileMode.ReadOnly)
                ?? throw new IOException("Não foi possível abrir o arquivo PDF.");
            using var renderer = new PdfRenderer(pfd);

            int pageCount = renderer.PageCount;
            if (pageCount <= 0)
            {
                throw new InvalidDataException("O documento PDF não possui páginas.");
            }

            int clampedPage = Math.Clamp(pageIndex, 0, pageCount - 1);
            using PdfRenderer.Page page = renderer.OpenPage(clampedPage);

            double ptWidth = page.Width > 0 ? page.Width : 595;
            double ptHeight = page.Height > 0 ? page.Height : 842;
            int outHeight = Math.Clamp((int)Math.Round(safeWidth * (ptHeight / ptWidth)), 200, 2800);

            using Bitmap bitmap = Bitmap.CreateBitmap(safeWidth, outHeight, Bitmap.Config.Argb8888!)
                ?? throw new InvalidOperationException("Falha ao alocar bitmap para renderizar PDF.");

            using (var canvas = new Canvas(bitmap))
            {
                canvas.DrawColor(Color.White);
            }

            page.Render(bitmap, null, null, PdfRenderMode.ForDisplay);

            using var ms = new MemoryStream();
            bitmap.Compress(Bitmap.CompressFormat.Png!, 100, ms);

            return new PdfPageRenderResult(
                pageCount,
                clampedPage,
                ptWidth,
                ptHeight,
                ms.ToArray());
        }, ct);
    }
}
