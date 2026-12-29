namespace FoxyNotes.Application.Abstractions;

public sealed record PdfPageRenderResult(
    int PageCount,
    int PageIndex,
    double PageWidthPoints,
    double PageHeightPoints,
    byte[] PngBytes);

public interface IPdfPageRenderer
{
    Task<int> GetPageCountAsync(string filePath, CancellationToken ct = default);

    Task<PdfPageRenderResult> RenderPageAsync(
        string filePath,
        int pageIndex,
        int targetWidthPixels = 1400,
        CancellationToken ct = default);
}
