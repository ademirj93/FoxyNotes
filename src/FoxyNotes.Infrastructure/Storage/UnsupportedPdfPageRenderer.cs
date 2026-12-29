using FoxyNotes.Application.Abstractions;

namespace FoxyNotes.Infrastructure.Storage;

internal sealed class UnsupportedPdfPageRenderer : IPdfPageRenderer
{
    public Task<int> GetPageCountAsync(string filePath, CancellationToken ct = default) =>
        Task.FromResult(0);

    public Task<PdfPageRenderResult> RenderPageAsync(
        string filePath,
        int pageIndex,
        int targetWidthPixels = 1400,
        CancellationToken ct = default) =>
        throw new NotSupportedException("Renderização de páginas PDF não está disponível neste ambiente.");
}
