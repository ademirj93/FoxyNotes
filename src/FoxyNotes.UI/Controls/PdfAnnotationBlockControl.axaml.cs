using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using FoxyNotes.Application.Abstractions;
using FoxyNotes.Domain.Documents;
using FoxyNotes.UI.ViewModels;

namespace FoxyNotes.UI.Controls;

public partial class PdfAnnotationBlockControl : UserControl
{
    private const int MaxCachedPageBitmaps = 2;

    private readonly Dictionary<int, (Bitmap Bitmap, double PtW, double PtH)> _pageCache = [];
    private readonly LinkedList<int> _cacheOrder = [];

    private NoteBlockViewModel? _blockVm;
    private string? _loadedFilePath;
    private CancellationTokenSource? _renderCts;
    private int _currentPageIndex;
    private int _pageCount = 1;
    private double _zoomFactor = 1.0;
    private double _currentPagePtsW = 595.0;
    private double _currentPagePtsH = 842.0;

    public PdfAnnotationBlockControl()
    {
        InitializeComponent();
        InkToolbar.AttachSurface(PdfInkSurface);
        PdfInkSurface.InkCommitted += OnInkCommitted;
        DataContextChanged += OnDataContextChanged;
        DetachedFromVisualTree += (_, _) => ClearBitmapCache();
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_blockVm is not null)
        {
            _blockVm.PropertyChanged -= OnBlockPropertyChanged;
        }

        _blockVm = DataContext as NoteBlockViewModel;
        if (_blockVm is not null)
        {
            _blockVm.PropertyChanged += OnBlockPropertyChanged;
        }

        _currentPageIndex = 0;
        _zoomFactor = 1.0;
        ZoomResetBtn.Content = "100%";

        if (_blockVm is null || !_blockVm.IsPdfDocument)
        {
            ClearBitmapCache();
            _loadedFilePath = null;
            PdfPageImage.Source = null;
            return;
        }

        if (!string.Equals(_loadedFilePath, _blockVm.AttachmentLocalPath, StringComparison.Ordinal))
        {
            ClearBitmapCache();
            _loadedFilePath = _blockVm.AttachmentLocalPath;
        }

        SyncInkForCurrentPage();
        _ = LoadCurrentPageAsync();
    }

    private void OnBlockPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (_blockVm is null || !_blockVm.IsPdfDocument)
        {
            return;
        }

        if (e.PropertyName == nameof(NoteBlockViewModel.IsPdfDocument))
        {
            _loadedFilePath = _blockVm.AttachmentLocalPath;
            SyncInkForCurrentPage();
            _ = LoadCurrentPageAsync();
            return;
        }

        if (e.PropertyName == nameof(NoteBlockViewModel.AttachmentLocalPath) &&
            !string.Equals(_loadedFilePath, _blockVm.AttachmentLocalPath, StringComparison.Ordinal))
        {
            ClearBitmapCache();
            _loadedFilePath = _blockVm.AttachmentLocalPath;
            _ = LoadCurrentPageAsync();
        }
    }

    private void OnInkCommitted(InkCanvasData updated)
    {
        _blockVm?.UpdateInkData(updated);
    }

    private void SyncInkForCurrentPage()
    {
        if (_blockVm is null)
        {
            return;
        }

        InkCanvasData data = _blockVm.InkData ?? InkCanvasData.CreateForPdf();
        PdfInkSurface.PageIndex = _currentPageIndex;
        PdfInkSurface.InkData = data;
        InkToolbar.SyncButtonStates();
    }

    private async Task LoadCurrentPageAsync()
    {
        _renderCts?.Cancel();
        _renderCts?.Dispose();
        _renderCts = new CancellationTokenSource();
        CancellationToken ct = _renderCts.Token;

        if (_blockVm is null || string.IsNullOrWhiteSpace(_blockVm.AttachmentLocalPath) || !File.Exists(_blockVm.AttachmentLocalPath))
        {
            PdfPageImage.Source = null;
            ShowStatus($"PDF indisponível localmente: {_blockVm?.AttachmentFileName ?? "sem arquivo"}");
            UpdatePageSizeLayout();
            UpdateNavigationButtons();
            return;
        }

        if (_pageCache.TryGetValue(_currentPageIndex, out (Bitmap Bitmap, double PtW, double PtH) cached))
        {
            HideStatus();
            _currentPagePtsW = cached.PtW;
            _currentPagePtsH = cached.PtH;
            PdfPageImage.Source = cached.Bitmap;
            UpdatePageSizeLayout();
            UpdateNavigationButtons();
            return;
        }

        ShowStatus("Carregando página do PDF...");
        UpdatePageSizeLayout();

        try
        {
            int targetWidth = (int)Math.Clamp(Math.Round(1350 * Math.Max(1.0, _zoomFactor)), 900, 2100);
            PdfPageRenderResult? result = await _blockVm
                .RenderPdfPageAsync(_currentPageIndex, targetWidth, ct)
                .ConfigureAwait(false);

            if (ct.IsCancellationRequested || result is null)
            {
                return;
            }

            using var ms = new MemoryStream(result.PngBytes, writable: false);
            var bitmap = new Bitmap(ms);

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (ct.IsCancellationRequested)
                {
                    bitmap.Dispose();
                    return;
                }

                _pageCount = Math.Max(1, result.PageCount);
                _currentPageIndex = result.PageIndex;
                _currentPagePtsW = result.PageWidthPoints > 0 ? result.PageWidthPoints : 595;
                _currentPagePtsH = result.PageHeightPoints > 0 ? result.PageHeightPoints : 842;

                CacheBitmap(_currentPageIndex, bitmap, _currentPagePtsW, _currentPagePtsH);
                PdfPageImage.Source = bitmap;
                HideStatus();
                SyncInkForCurrentPage();
                UpdatePageSizeLayout();
                UpdateNavigationButtons();
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                ShowStatus($"Não foi possível renderizar o PDF: {ex.Message}");
                UpdateNavigationButtons();
            });
        }
    }

    private void CacheBitmap(int pageIndex, Bitmap bitmap, double ptW, double ptH)
    {
        if (_pageCache.TryGetValue(pageIndex, out (Bitmap Bitmap, double PtW, double PtH) old))
        {
            _cacheOrder.Remove(pageIndex);
            old.Bitmap.Dispose();
            _pageCache.Remove(pageIndex);
        }

        _pageCache[pageIndex] = (bitmap, ptW, ptH);
        _cacheOrder.AddLast(pageIndex);

        while (_cacheOrder.Count > MaxCachedPageBitmaps)
        {
            int oldestKey = _cacheOrder.First!.Value;
            _cacheOrder.RemoveFirst();
            if (_pageCache.TryGetValue(oldestKey, out (Bitmap Bitmap, double PtW, double PtH) victim))
            {
                if (ReferenceEquals(PdfPageImage.Source, victim.Bitmap))
                {
                    PdfPageImage.Source = null;
                }

                victim.Bitmap.Dispose();
                _pageCache.Remove(oldestKey);
            }
        }
    }

    private void ClearBitmapCache()
    {
        _renderCts?.Cancel();
        _renderCts?.Dispose();
        _renderCts = null;

        if (PdfPageImage is not null)
        {
            PdfPageImage.Source = null;
        }

        foreach ((Bitmap bmp, _, _) in _pageCache.Values)
        {
            bmp.Dispose();
        }

        _pageCache.Clear();
        _cacheOrder.Clear();
    }

    private void OnViewportSizeChanged(object? sender, SizeChangedEventArgs e) =>
        UpdatePageSizeLayout();

    private void UpdatePageSizeLayout()
    {
        if (PageContainerBorder is null || PdfViewportScroll is null)
        {
            return;
        }

        double availableW = PdfViewportScroll.Bounds.Width > 40
            ? PdfViewportScroll.Bounds.Width - 28
            : 720.0;
        double baseWidth = Math.Clamp(availableW, 240.0, 780.0);
        double renderWidth = Math.Round(baseWidth * _zoomFactor);
        double aspect = _currentPagePtsH / Math.Max(1.0, _currentPagePtsW);
        double renderHeight = Math.Round(renderWidth * aspect);

        PageContainerBorder.Width = renderWidth;
        PageContainerBorder.Height = Math.Max(220.0, renderHeight);
    }

    private void UpdateNavigationButtons()
    {
        PageCounterText.Text = $"Pág. {_currentPageIndex + 1} / {Math.Max(1, _pageCount)}";
        PrevPageBtn.IsEnabled = _currentPageIndex > 0;
        NextPageBtn.IsEnabled = _currentPageIndex < _pageCount - 1;
        ZoomResetBtn.Content = $"{Math.Round(_zoomFactor * 100)}%";
    }

    private void ShowStatus(string message)
    {
        PdfStatusText.Text = message;
        PdfStatusOverlay.IsVisible = true;
    }

    private void HideStatus() =>
        PdfStatusOverlay.IsVisible = false;

    private void OnPrevPageClick(object? sender, RoutedEventArgs e)
    {
        if (_currentPageIndex <= 0)
        {
            return;
        }

        _currentPageIndex--;
        SyncInkForCurrentPage();
        _ = LoadCurrentPageAsync();
    }

    private void OnNextPageClick(object? sender, RoutedEventArgs e)
    {
        if (_currentPageIndex >= _pageCount - 1)
        {
            return;
        }

        _currentPageIndex++;
        SyncInkForCurrentPage();
        _ = LoadCurrentPageAsync();
    }

    private void OnZoomOutClick(object? sender, RoutedEventArgs e)
    {
        _zoomFactor = Math.Max(0.75, Math.Round(_zoomFactor - 0.25, 2));
        UpdatePageSizeLayout();
        UpdateNavigationButtons();
    }

    private void OnZoomInClick(object? sender, RoutedEventArgs e)
    {
        _zoomFactor = Math.Min(2.25, Math.Round(_zoomFactor + 0.25, 2));
        UpdatePageSizeLayout();
        UpdateNavigationButtons();
        if (_zoomFactor >= 1.5)
        {
            // Evict cached page so higher zoom renders at crisp high DPI
            if (_pageCache.Remove(_currentPageIndex, out (Bitmap Bitmap, double PtW, double PtH) old))
            {
                _cacheOrder.Remove(_currentPageIndex);
                if (ReferenceEquals(PdfPageImage.Source, old.Bitmap))
                {
                    PdfPageImage.Source = null;
                }
                old.Bitmap.Dispose();
            }
            _ = LoadCurrentPageAsync();
        }
    }

    private void OnZoomResetClick(object? sender, RoutedEventArgs e)
    {
        _zoomFactor = 1.0;
        UpdatePageSizeLayout();
        UpdateNavigationButtons();
    }
}
