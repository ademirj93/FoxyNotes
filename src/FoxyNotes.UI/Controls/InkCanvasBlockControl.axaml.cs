using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using FoxyNotes.Domain.Documents;
using FoxyNotes.UI.ViewModels;

namespace FoxyNotes.UI.Controls;

public partial class InkCanvasBlockControl : UserControl
{
    private NoteBlockViewModel? _blockVm;

    public InkCanvasBlockControl()
    {
        InitializeComponent();
        InkToolbar.AttachSurface(InkSurface);
        InkSurface.InkCommitted += OnInkCommitted;
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        _blockVm = DataContext as NoteBlockViewModel;
        SyncFromViewModel();
    }

    private void SyncFromViewModel()
    {
        if (_blockVm is null || !_blockVm.IsInkCanvas)
        {
            return;
        }

        InkCanvasData data = _blockVm.InkData ?? InkCanvasData.CreateDefaultCanvas();
        InkSurface.InkData = data;
        InkSurface.PaperStyle = data.PaperStyle;
        UpdateCanvasDisplayHeight(data);
        UpdatePaperStyleButtons(data.PaperStyle);
        InkToolbar.SyncButtonStates();
    }

    private void OnInkCommitted(InkCanvasData updated)
    {
        if (_blockVm is null)
        {
            return;
        }

        _blockVm.UpdateInkData(updated);
    }

    private void OnCanvasViewportSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (_blockVm?.InkData is { } data)
        {
            UpdateCanvasDisplayHeight(data);
        }
    }

    private void UpdateCanvasDisplayHeight(InkCanvasData data)
    {
        double logicalW = data.CanvasWidth > 0 ? data.CanvasWidth : InkCanvasData.DefaultCanvasWidth;
        double logicalH = data.CanvasHeight > 0 ? data.CanvasHeight : InkCanvasData.DefaultCanvasHeight;
        double actualW = CanvasViewportBorder.Bounds.Width;
        double height = actualW > 120
            ? actualW * (logicalH / logicalW)
            : logicalH;
        InkSurface.Height = Math.Clamp(height, 220, 1400);
    }

    private void UpdatePaperStyleButtons(CanvasPaperStyle activeStyle)
    {
        SetButtonHighlight(PaperRuledBtn, activeStyle == CanvasPaperStyle.Ruled);
        SetButtonHighlight(PaperGridBtn, activeStyle == CanvasPaperStyle.Grid);
        SetButtonHighlight(PaperDottedBtn, activeStyle == CanvasPaperStyle.Dotted);
        SetButtonHighlight(PaperBlankBtn, activeStyle == CanvasPaperStyle.Blank);
    }

    private static void SetButtonHighlight(Button btn, bool active)
    {
        btn.FontWeight = active ? FontWeight.Bold : FontWeight.Normal;
        btn.Opacity = active ? 1.0 : 0.72;
    }

    private void SetPaperStyle(CanvasPaperStyle style)
    {
        InkCanvasData current = _blockVm?.InkData ?? InkCanvasData.CreateDefaultCanvas(style);
        InkCanvasData updated = current with { PaperStyle = style };
        InkSurface.PaperStyle = style;
        InkSurface.InkData = updated;
        _blockVm?.UpdateInkData(updated);
        UpdatePaperStyleButtons(style);
    }

    private void AdjustHeight(double delta)
    {
        InkCanvasData current = _blockVm?.InkData ?? InkCanvasData.CreateDefaultCanvas();
        double nextHeight = Math.Clamp(current.CanvasHeight + delta, 260, 1800);
        if (Math.Abs(nextHeight - current.CanvasHeight) < 1)
        {
            return;
        }

        InkCanvasData updated = current with { CanvasHeight = nextHeight };
        InkSurface.InkData = updated;
        _blockVm?.UpdateInkData(updated);
        UpdateCanvasDisplayHeight(updated);
    }

    private void OnPaperRuledClick(object? sender, RoutedEventArgs e) => SetPaperStyle(CanvasPaperStyle.Ruled);
    private void OnPaperGridClick(object? sender, RoutedEventArgs e) => SetPaperStyle(CanvasPaperStyle.Grid);
    private void OnPaperDottedClick(object? sender, RoutedEventArgs e) => SetPaperStyle(CanvasPaperStyle.Dotted);
    private void OnPaperBlankClick(object? sender, RoutedEventArgs e) => SetPaperStyle(CanvasPaperStyle.Blank);
    private void OnExpandHeightClick(object? sender, RoutedEventArgs e) => AdjustHeight(220);
    private void OnShrinkHeightClick(object? sender, RoutedEventArgs e) => AdjustHeight(-180);
}
