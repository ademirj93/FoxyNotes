using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using FoxyNotes.Domain.Documents;
using FoxyNotes.UI.ViewModels;

namespace FoxyNotes.UI.Controls;

public partial class DigitalNotebookControl : UserControl
{
    private const double MinZoom = 0.5;
    private const double MaxZoom = 2.0;
    private const double ZoomStep = 0.15;
    private const double ExpandHeightIncrement = 420.0;
    private const double AutoExpandThreshold = 140.0;

    private readonly ScaleTransform _zoomScale = new(1.0, 1.0);
    private NoteEditorViewModel? _editorVm;
    private Guid? _loadedNoteId;
    private Guid? _loadedBlockId;
    private double _zoomFactor = 1.0;
    private bool _isPlaceTextMode;
    private bool _isInternalSync;
    private List<InkTextBox> _textBoxes = [];

    public DigitalNotebookControl()
    {
        InitializeComponent();
        SheetZoomTransform.LayoutTransform = _zoomScale;
        InkToolbar.AttachSurface(NotebookInkSurface);
        NotebookInkSurface.InkCommitted += OnInkCommitted;
        DataContextChanged += OnDataContextChanged;
        Loaded += (_, _) => SyncFromEditor(resetViewport: false);
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_editorVm is not null)
        {
            _editorVm.PropertyChanged -= OnEditorPropertyChanged;
        }

        _editorVm = DataContext as NoteEditorViewModel;
        if (_editorVm is not null)
        {
            _editorVm.PropertyChanged += OnEditorPropertyChanged;
        }

        SyncFromEditor(resetViewport: true);
    }

    private void OnEditorPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(NoteEditorViewModel.NoteId)
            or nameof(NoteEditorViewModel.PrimaryCanvasBlock)
            or nameof(NoteEditorViewModel.IsDigitalNotebook))
        {
            SyncFromEditor(resetViewport: e.PropertyName == nameof(NoteEditorViewModel.NoteId));
        }
    }

    private void SyncFromEditor(bool resetViewport)
    {
        if (_isInternalSync || _editorVm is null || !_editorVm.IsDigitalNotebook)
        {
            return;
        }

        NoteBlockViewModel? canvasBlock = _editorVm.PrimaryCanvasBlock;
        if (canvasBlock is null)
        {
            return;
        }

        bool noteChanged = _loadedNoteId != _editorVm.NoteId || _loadedBlockId != canvasBlock.Id;
        _loadedNoteId = _editorVm.NoteId;
        _loadedBlockId = canvasBlock.Id;

        InkCanvasData data = canvasBlock.InkData ?? InkCanvasData.CreateWhiteboardCanvas();
        if (data.CanvasWidth < InkCanvasData.DefaultWhiteboardWidth)
        {
            data = data with
            {
                CanvasWidth = InkCanvasData.DefaultWhiteboardWidth,
                CanvasHeight = Math.Max(data.CanvasHeight, InkCanvasData.DefaultWhiteboardHeight)
            };
        }

        _textBoxes = data.TextBoxes?.ToList() ?? [];

        NotebookInkSurface.InkData = data;
        NotebookInkSurface.PaperStyle = data.PaperStyle;
        SheetSurfacePanel.Width = data.CanvasWidth;
        SheetSurfacePanel.Height = data.CanvasHeight;

        UpdatePaperStyleButtons(data.PaperStyle);
        InkToolbar.SyncButtonStates();
        RebuildTextBoxVisuals(focusId: null);

        if (noteChanged || resetViewport)
        {
            SetPlaceTextMode(false);
            ApplyZoom(1.0);
            NotebookScroll.Offset = new Vector(0, 0);
        }
    }

    private void OnInkCommitted(InkCanvasData updated)
    {
        if (_editorVm?.PrimaryCanvasBlock is not { } canvasBlock)
        {
            return;
        }

        InkCanvasData withBoxes = updated with { TextBoxes = _textBoxes.ToList() };

        // Auto-expand sheet downwards seamlessly when drawing near the bottom margin
        double maxStrokeY = withBoxes.Strokes
            .SelectMany(s => s.Points)
            .Select(p => (double)p.Y)
            .DefaultIfEmpty(0)
            .Max();

        if (maxStrokeY >= withBoxes.CanvasHeight - AutoExpandThreshold && withBoxes.CanvasHeight < 8000)
        {
            double nextHeight = withBoxes.CanvasHeight + ExpandHeightIncrement;
            withBoxes = withBoxes with { CanvasHeight = nextHeight };
            SheetSurfacePanel.Height = nextHeight;
            NotebookInkSurface.InkData = withBoxes;
        }

        _isInternalSync = true;
        try
        {
            canvasBlock.UpdateInkData(withBoxes);
        }
        finally
        {
            _isInternalSync = false;
        }
    }

    private void CommitFullCanvasData(InkCanvasData updated)
    {
        NotebookInkSurface.InkData = updated;
        NotebookInkSurface.PaperStyle = updated.PaperStyle;
        SheetSurfacePanel.Width = updated.CanvasWidth;
        SheetSurfacePanel.Height = updated.CanvasHeight;
        UpdatePaperStyleButtons(updated.PaperStyle);

        if (_editorVm?.PrimaryCanvasBlock is not { } canvasBlock)
        {
            return;
        }

        _isInternalSync = true;
        try
        {
            canvasBlock.UpdateInkData(updated);
        }
        finally
        {
            _isInternalSync = false;
        }
    }

    private void OnAddTextBoxClick(object? sender, RoutedEventArgs e)
    {
        SetPlaceTextMode(false);

        double scrollX = NotebookScroll.Offset.X / Math.Max(0.2, _zoomFactor);
        double scrollY = NotebookScroll.Offset.Y / Math.Max(0.2, _zoomFactor);
        double offsetJitter = (_textBoxes.Count % 5) * 28.0;

        double spawnX = Math.Clamp(scrollX + 70.0 + offsetJitter, 24.0, Math.Max(24.0, SheetSurfacePanel.Width - 320.0));
        double spawnY = Math.Clamp(scrollY + 70.0 + offsetJitter, 24.0, Math.Max(24.0, SheetSurfacePanel.Height - 160.0));
        CreateAndFocusTextBox(spawnX, spawnY);
    }

    private void OnTogglePlaceTextModeClick(object? sender, RoutedEventArgs e)
    {
        SetPlaceTextMode(!_isPlaceTextMode);
    }

    private void SetPlaceTextMode(bool enabled)
    {
        _isPlaceTextMode = enabled;
        NotebookInkSurface.IsHitTestVisible = !enabled;
        SheetSurfacePanel.Background = enabled ? Brushes.Transparent : null;
        SheetSurfacePanel.Cursor = enabled ? new Cursor(StandardCursorType.Ibeam) : Cursor.Default;

        if (enabled)
        {
            if (!PlaceTextModeButton.Classes.Contains("active"))
            {
                PlaceTextModeButton.Classes.Add("active");
            }
        }
        else
        {
            PlaceTextModeButton.Classes.Remove("active");
        }
    }

    private void OnSheetSurfacePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!_isPlaceTextMode || !e.GetCurrentPoint(SheetSurfacePanel).Properties.IsLeftButtonPressed)
        {
            return;
        }

        Point pos = e.GetPosition(SheetSurfacePanel);
        SetPlaceTextMode(false);

        double spawnX = Math.Clamp(pos.X, 16.0, Math.Max(16.0, SheetSurfacePanel.Width - 280.0));
        double spawnY = Math.Clamp(pos.Y, 16.0, Math.Max(16.0, SheetSurfacePanel.Height - 120.0));
        CreateAndFocusTextBox(spawnX, spawnY);
        e.Handled = true;
    }

    private void CreateAndFocusTextBox(double x, double y)
    {
        var newBox = new InkTextBox(
            Guid.CreateVersion7(),
            Math.Round(x, 1),
            Math.Round(y, 1),
            Width: 280.0,
            Text: string.Empty,
            FontSize: 16.0,
            ColorHex: NotebookInkSurface.ActiveColorHex);

        _textBoxes.Add(newBox);
        PersistTextBoxesOnly();
        RebuildTextBoxVisuals(focusId: newBox.Id);
    }

    private void PersistTextBoxesOnly()
    {
        InkCanvasData baseData = _editorVm?.PrimaryCanvasBlock?.InkData
            ?? NotebookInkSurface.InkData
            ?? InkCanvasData.CreateWhiteboardCanvas();

        CommitFullCanvasData(baseData with { TextBoxes = _textBoxes.ToList() });
    }

    private void RebuildTextBoxVisuals(Guid? focusId)
    {
        TextBoxesCanvas.Children.Clear();
        foreach (InkTextBox box in _textBoxes)
        {
            Control card = BuildFloatingTextBoxControl(box, focusImmediately: focusId == box.Id);
            TextBoxesCanvas.Children.Add(card);
        }
    }

    private Control BuildFloatingTextBoxControl(InkTextBox box, bool focusImmediately)
    {
        var container = new Border
        {
            Width = Math.Clamp(box.Width, 150.0, 900.0)
        };
        container.Classes.Add("floating-text-card");
        Canvas.SetLeft(container, box.X);
        Canvas.SetTop(container, box.Y);

        var textInput = new TextBox
        {
            Text = box.Text,
            FontSize = Math.Clamp(box.FontSize, 11.0, 38.0),
            PlaceholderText = "Digite uma nota ou fórmula..."
        };
        textInput.Classes.Add("floating-text-input");

        var gripText = new TextBlock
        {
            Text = "⋮⋮ Mover",
            FontSize = 10.5,
            VerticalAlignment = VerticalAlignment.Center,
            Opacity = 0.72
        };

        Button smallFontBtn = MakeMicroButton("A-", "Diminuir fonte");
        Button bigFontBtn = MakeMicroButton("A+", "Aumentar fonte");
        Button widerBtn = MakeMicroButton("↔", "Ampliar largura");
        Button deleteBtn = MakeMicroButton("×", "Excluir caixa de texto");
        deleteBtn.Foreground = Brushes.IndianRed;

        var actionsPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 2
        };
        actionsPanel.Children.Add(smallFontBtn);
        actionsPanel.Children.Add(bigFontBtn);
        actionsPanel.Children.Add(widerBtn);
        actionsPanel.Children.Add(deleteBtn);

        var gripGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto")
        };
        Grid.SetColumn(gripText, 0);
        Grid.SetColumn(actionsPanel, 1);
        gripGrid.Children.Add(gripText);
        gripGrid.Children.Add(actionsPanel);

        var gripBar = new Border
        {
            Child = gripGrid,
            Cursor = new Cursor(StandardCursorType.SizeAll)
        };
        gripBar.Classes.Add("floating-text-grip");

        // Drag state for repositioning anywhere on the OneNote canvas
        bool isDragging = false;
        Point dragStartCanvasPos = default;
        double startX = box.X;
        double startY = box.Y;

        gripBar.PointerPressed += (_, ev) =>
        {
            if (ev.Source is Button)
            {
                return;
            }

            if (ev.GetCurrentPoint(TextBoxesCanvas).Properties.IsLeftButtonPressed)
            {
                isDragging = true;
                dragStartCanvasPos = ev.GetPosition(TextBoxesCanvas);
                InkTextBox? latest = _textBoxes.FirstOrDefault(b => b.Id == box.Id);
                startX = latest?.X ?? Canvas.GetLeft(container);
                startY = latest?.Y ?? Canvas.GetTop(container);
                ev.Pointer.Capture(gripBar);
                ev.Handled = true;
            }
        };

        gripBar.PointerMoved += (_, ev) =>
        {
            if (!isDragging)
            {
                return;
            }

            Point curr = ev.GetPosition(TextBoxesCanvas);
            double nextX = Math.Clamp(startX + (curr.X - dragStartCanvasPos.X), 8.0, Math.Max(8.0, SheetSurfacePanel.Width - container.Width - 8.0));
            double nextY = Math.Clamp(startY + (curr.Y - dragStartCanvasPos.Y), 8.0, Math.Max(8.0, SheetSurfacePanel.Height - 60.0));
            Canvas.SetLeft(container, nextX);
            Canvas.SetTop(container, nextY);
            ev.Handled = true;
        };

        gripBar.PointerReleased += (_, ev) =>
        {
            if (!isDragging)
            {
                return;
            }

            isDragging = false;
            if (ev.Pointer.Captured == gripBar)
            {
                ev.Pointer.Capture(null);
            }

            double finalX = Math.Round(Canvas.GetLeft(container), 1);
            double finalY = Math.Round(Canvas.GetTop(container), 1);
            UpdateBoxInList(box.Id, b => b with { X = finalX, Y = finalY });
            ev.Handled = true;
        };

        textInput.TextChanged += (_, _) =>
        {
            string updatedText = textInput.Text ?? string.Empty;
            UpdateBoxInList(box.Id, b => b with { Text = updatedText });
        };

        smallFontBtn.Click += (_, _) =>
        {
            double nextSize = Math.Max(11.0, textInput.FontSize - 2.0);
            textInput.FontSize = nextSize;
            UpdateBoxInList(box.Id, b => b with { FontSize = nextSize });
        };

        bigFontBtn.Click += (_, _) =>
        {
            double nextSize = Math.Min(38.0, textInput.FontSize + 2.0);
            textInput.FontSize = nextSize;
            UpdateBoxInList(box.Id, b => b with { FontSize = nextSize });
        };

        widerBtn.Click += (_, _) =>
        {
            double nextW = container.Width >= 520.0 ? 240.0 : container.Width + 100.0;
            container.Width = nextW;
            UpdateBoxInList(box.Id, b => b with { Width = nextW });
        };

        deleteBtn.Click += (_, _) =>
        {
            int removed = _textBoxes.RemoveAll(b => b.Id == box.Id);
            if (removed > 0)
            {
                TextBoxesCanvas.Children.Remove(container);
                PersistTextBoxesOnly();
            }
        };

        var layout = new StackPanel();
        layout.Children.Add(gripBar);
        layout.Children.Add(textInput);
        container.Child = layout;

        if (focusImmediately)
        {
            textInput.AttachedToVisualTree += (_, _) => textInput.Focus();
        }

        return container;
    }

    private void UpdateBoxInList(Guid boxId, Func<InkTextBox, InkTextBox> updater)
    {
        int idx = _textBoxes.FindIndex(b => b.Id == boxId);
        if (idx < 0)
        {
            return;
        }

        _textBoxes[idx] = updater(_textBoxes[idx]);
        PersistTextBoxesOnly();
    }

    private static Button MakeMicroButton(string content, string tooltip)
    {
        var btn = new Button
        {
            Content = content,
            FontSize = 10.5,
            Padding = new Thickness(5, 1),
            MinWidth = 22,
            MinHeight = 20,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Focusable = false
        };
        ToolTip.SetTip(btn, tooltip);
        return btn;
    }

    private void SetPaperStyle(CanvasPaperStyle style)
    {
        InkCanvasData baseData = _editorVm?.PrimaryCanvasBlock?.InkData
            ?? NotebookInkSurface.InkData
            ?? InkCanvasData.CreateWhiteboardCanvas(style);

        CommitFullCanvasData(baseData with
        {
            PaperStyle = style,
            TextBoxes = _textBoxes.ToList()
        });
    }

    private void UpdatePaperStyleButtons(CanvasPaperStyle activeStyle)
    {
        SetActiveStyleClass(PaperRuledBtn, activeStyle == CanvasPaperStyle.Ruled);
        SetActiveStyleClass(PaperGridBtn, activeStyle == CanvasPaperStyle.Grid);
        SetActiveStyleClass(PaperDottedBtn, activeStyle == CanvasPaperStyle.Dotted);
        SetActiveStyleClass(PaperBlankBtn, activeStyle == CanvasPaperStyle.Blank);
    }

    private static void SetActiveStyleClass(Button button, bool isActive)
    {
        if (isActive)
        {
            if (!button.Classes.Contains("active"))
            {
                button.Classes.Add("active");
            }
        }
        else
        {
            button.Classes.Remove("active");
        }
    }

    private void ApplyZoom(double zoom)
    {
        _zoomFactor = Math.Clamp(zoom, MinZoom, MaxZoom);
        _zoomScale.ScaleX = _zoomFactor;
        _zoomScale.ScaleY = _zoomFactor;
        ZoomResetBtn.Content = $"{Math.Round(_zoomFactor * 100):F0}%";
    }

    private void OnPaperRuledClick(object? sender, RoutedEventArgs e) => SetPaperStyle(CanvasPaperStyle.Ruled);
    private void OnPaperGridClick(object? sender, RoutedEventArgs e) => SetPaperStyle(CanvasPaperStyle.Grid);
    private void OnPaperDottedClick(object? sender, RoutedEventArgs e) => SetPaperStyle(CanvasPaperStyle.Dotted);
    private void OnPaperBlankClick(object? sender, RoutedEventArgs e) => SetPaperStyle(CanvasPaperStyle.Blank);

    private void OnZoomOutClick(object? sender, RoutedEventArgs e) => ApplyZoom(_zoomFactor - ZoomStep);
    private void OnZoomResetClick(object? sender, RoutedEventArgs e) => ApplyZoom(1.0);
    private void OnZoomInClick(object? sender, RoutedEventArgs e) => ApplyZoom(_zoomFactor + ZoomStep);

    private void OnExpandSheetClick(object? sender, RoutedEventArgs e)
    {
        InkCanvasData baseData = _editorVm?.PrimaryCanvasBlock?.InkData
            ?? NotebookInkSurface.InkData
            ?? InkCanvasData.CreateWhiteboardCanvas();

        double nextHeight = Math.Min(8000.0, baseData.CanvasHeight + ExpandHeightIncrement);
        CommitFullCanvasData(baseData with
        {
            CanvasHeight = nextHeight,
            TextBoxes = _textBoxes.ToList()
        });
    }
}
