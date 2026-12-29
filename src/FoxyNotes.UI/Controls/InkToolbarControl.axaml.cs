using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using FoxyNotes.Domain.Documents;

namespace FoxyNotes.UI.Controls;

public partial class InkToolbarControl : UserControl
{
    private InkSurfaceControl? _targetSurface;

    public InkToolbarControl()
    {
        InitializeComponent();
    }

    public void AttachSurface(InkSurfaceControl surface)
    {
        if (_targetSurface is not null)
        {
            _targetSurface.HistoryStateChanged -= SyncButtonStates;
            _targetSurface.StylusUsed -= SyncButtonStates;
            _targetSurface.PropertyChanged -= OnSurfacePropertyChanged;
        }

        _targetSurface = surface;
        _targetSurface.HistoryStateChanged += SyncButtonStates;
        _targetSurface.StylusUsed += SyncButtonStates;
        _targetSurface.PropertyChanged += OnSurfacePropertyChanged;

        SyncButtonStates();
    }

    private void OnSurfacePropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == InkSurfaceControl.IsPenOnlyModeProperty ||
            e.Property == InkSurfaceControl.IsEraserActiveProperty ||
            e.Property == InkSurfaceControl.ActiveToolProperty ||
            e.Property == InkSurfaceControl.ActiveColorHexProperty ||
            e.Property == InkSurfaceControl.StrokeWidthProperty)
        {
            SyncButtonStates();
        }
    }

    public void SyncButtonStates()
    {
        if (_targetSurface is null)
        {
            return;
        }

        bool isEraser = _targetSurface.IsEraserActive;
        InkToolKind tool = _targetSurface.ActiveTool;

        PenButton.Classes.Set("active", !isEraser && tool == InkToolKind.Pen);
        CalligraphyButton.Classes.Set("active", !isEraser && tool == InkToolKind.Calligraphy);
        HighlighterButton.Classes.Set("active", !isEraser && tool == InkToolKind.Highlighter);
        EraserButton.Classes.Set("active", isEraser);

        double width = _targetSurface.StrokeWidth;
        ThinButton.Classes.Set("active", width < 2.4);
        MediumButton.Classes.Set("active", width >= 2.4 && width < 4.5);
        ThickButton.Classes.Set("active", width >= 4.5);

        string activeColor = _targetSurface.ActiveColorHex;
        foreach (Control child in ColorSwatchesPanel.Children)
        {
            if (child is Button btn && btn.Tag is string hex)
            {
                btn.Classes.Set("active", string.Equals(hex, activeColor, StringComparison.OrdinalIgnoreCase));
            }
        }

        bool penOnly = _targetSurface.IsPenOnlyMode;
        PenOnlyButton.Classes.Set("active", penOnly);
        PenOnlyButton.Content = penOnly ? "Só Caneta (Palma off)" : "Caneta + Toque";

        UndoButton.IsEnabled = _targetSurface.CanUndo;
        RedoButton.IsEnabled = _targetSurface.CanRedo;
        ClearButton.IsEnabled = _targetSurface.HasPageStrokes;
    }

    private void OnSelectPenClick(object? sender, RoutedEventArgs e)
    {
        if (_targetSurface is null) return;
        _targetSurface.IsEraserActive = false;
        _targetSurface.ActiveTool = InkToolKind.Pen;
        if (string.Equals(_targetSurface.ActiveColorHex, "#F59E0B", StringComparison.OrdinalIgnoreCase))
        {
            _targetSurface.ActiveColorHex = "#1E293B";
        }
        SyncButtonStates();
    }

    private void OnSelectCalligraphyClick(object? sender, RoutedEventArgs e)
    {
        if (_targetSurface is null) return;
        _targetSurface.IsEraserActive = false;
        _targetSurface.ActiveTool = InkToolKind.Calligraphy;
        SyncButtonStates();
    }

    private void OnSelectHighlighterClick(object? sender, RoutedEventArgs e)
    {
        if (_targetSurface is null) return;
        _targetSurface.IsEraserActive = false;
        _targetSurface.ActiveTool = InkToolKind.Highlighter;
        if (string.Equals(_targetSurface.ActiveColorHex, "#1E293B", StringComparison.OrdinalIgnoreCase))
        {
            _targetSurface.ActiveColorHex = "#F59E0B";
        }
        SyncButtonStates();
    }

    private void OnSelectEraserClick(object? sender, RoutedEventArgs e)
    {
        if (_targetSurface is null) return;
        _targetSurface.IsEraserActive = !_targetSurface.IsEraserActive;
        SyncButtonStates();
    }

    private void OnColorSwatchClick(object? sender, RoutedEventArgs e)
    {
        if (_targetSurface is null || sender is not Button btn || btn.Tag is not string hex)
        {
            return;
        }

        _targetSurface.IsEraserActive = false;
        _targetSurface.ActiveColorHex = hex;
        SyncButtonStates();
    }

    private void OnSelectWidthClick(object? sender, RoutedEventArgs e)
    {
        if (_targetSurface is null || sender is not Button btn || btn.Tag is not string raw)
        {
            return;
        }

        if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double w))
        {
            _targetSurface.StrokeWidth = w;
            SyncButtonStates();
        }
    }

    private void OnTogglePenOnlyClick(object? sender, RoutedEventArgs e)
    {
        if (_targetSurface is null) return;
        _targetSurface.IsPenOnlyMode = !_targetSurface.IsPenOnlyMode;
        SyncButtonStates();
    }

    private void OnUndoClick(object? sender, RoutedEventArgs e) => _targetSurface?.Undo();
    private void OnRedoClick(object? sender, RoutedEventArgs e) => _targetSurface?.Redo();
    private void OnClearClick(object? sender, RoutedEventArgs e) => _targetSurface?.ClearCurrentPage();
}
