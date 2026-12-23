using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FoxyNotes.UI.ViewModels;

namespace FoxyNotes.UI.Controls;

public partial class NoteEditorControl : UserControl
{
    private const double OverflowButtonReservedWidth = 38.0;

    private readonly Dictionary<Control, double> _toolbarNaturalWidths = [];
    private NoteEditorViewModel? _attachedViewModel;
    private TextBox? _lastFocusedBlockTextBox;
    private int _capturedSelectionStart;
    private int _capturedSelectionEnd;
    private bool _isSyncingTextBox;
    private int _overflowStartIndex;
    private bool _toolbarUpdateQueued;

    private Flyout? OverflowFlyout => ToolbarOverflowButton is null
        ? null
        : FlyoutBase.GetAttachedFlyout(ToolbarOverflowButton) as Flyout;

    public NoteEditorControl()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Loaded += (_, _) => ScheduleToolbarOverflowUpdate();
        EffectiveViewportChanged += (_, _) => ScheduleToolbarOverflowUpdate();
        PropertyChanged += OnEditorControlPropertyChanged;
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);
        BlocksItemsControl.AddHandler(
            InputElement.PointerPressedEvent,
            OnBlocksAreaPointerPressed,
            RoutingStrategies.Bubble,
            handledEventsToo: true);
        BlocksItemsControl.AddHandler(
            InputElement.KeyDownEvent,
            OnBlocksAreaKeyDownTunnel,
            RoutingStrategies.Tunnel);
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_attachedViewModel is not null)
        {
            _attachedViewModel.FocusBlockRequested -= OnFocusBlockRequested;
            _attachedViewModel.FocusLineRequested -= OnFocusLineRequested;
            _attachedViewModel.ShortcutAppliedRequested -= OnShortcutAppliedRequested;
            _attachedViewModel.InlineFormatRequested -= OnInlineFormatRequested;
            _attachedViewModel.TextInsertRequested -= OnTextInsertRequested;
            _attachedViewModel.GetSelectedTextSnapshot = null;
        }

        _attachedViewModel = DataContext as NoteEditorViewModel;
        if (_attachedViewModel is not null)
        {
            _attachedViewModel.FocusBlockRequested += OnFocusBlockRequested;
            _attachedViewModel.FocusLineRequested += OnFocusLineRequested;
            _attachedViewModel.ShortcutAppliedRequested += OnShortcutAppliedRequested;
            _attachedViewModel.InlineFormatRequested += OnInlineFormatRequested;
            _attachedViewModel.TextInsertRequested += OnTextInsertRequested;
            _attachedViewModel.GetSelectedTextSnapshot = GetActiveTextBoxSelectedText;
        }

        ScheduleToolbarOverflowUpdate();
    }

    private string? GetActiveTextBoxSelectedText()
    {
        if (_lastFocusedBlockTextBox is null)
        {
            return null;
        }

        string text = _lastFocusedBlockTextBox.Text ?? string.Empty;
        int rawStart = _lastFocusedBlockTextBox.IsFocused ? _lastFocusedBlockTextBox.SelectionStart : _capturedSelectionStart;
        int rawEnd = _lastFocusedBlockTextBox.IsFocused ? _lastFocusedBlockTextBox.SelectionEnd : _capturedSelectionEnd;
        int start = Math.Min(rawStart, rawEnd);
        int end = Math.Max(rawStart, rawEnd);
        if (end > start && end <= text.Length)
        {
            return text[start..end];
        }

        return null;
    }

    private void OnCanvasPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_attachedViewModel is null)
        {
            return;
        }

        if (e.Source == sender || e.Source == TrailingCanvasSpacer)
        {
            _attachedViewModel.EnsureTrailingParagraphAndFocus();
        }
    }

    private void OnBlocksAreaPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_attachedViewModel is null || e.Source is not Visual sourceVisual)
        {
            return;
        }

        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }

        if (sourceVisual.FindAncestorOfType<HyperlinkButton>(true) is not null ||
            sourceVisual.FindAncestorOfType<CheckBox>(true) is not null ||
            sourceVisual.FindAncestorOfType<Button>(true) is not null)
        {
            return;
        }

        (NoteBlockViewModel? blockVm, NoteBlockLineViewModel? lineVm) = ResolveDataContext(sourceVisual);
        if (blockVm is null || !blockVm.IsTextEditable)
        {
            return;
        }

        // Release pointer capture if SelectableTextBlock (RichBlockTextPresenter) captured it right before hiding.
        if (e.Pointer.Captured is Visual captured &&
            (ReferenceEquals(captured, sourceVisual) || captured is RichBlockTextPresenter))
        {
            e.Pointer.Capture(null);
        }

        TextBox? existingTextBox = sourceVisual as TextBox ?? sourceVisual.FindAncestorOfType<TextBox>(true);
        if (existingTextBox is not null && existingTextBox.Classes.Contains("block-input"))
        {
            _lastFocusedBlockTextBox = existingTextBox;
            _attachedViewModel.SetActiveBlock(blockVm, lineVm);
            return;
        }

        bool wasEditing = lineVm?.IsEditing ?? blockVm.IsEditing;
        _attachedViewModel.SetActiveBlock(blockVm, lineVm);

        object expectedDataContext = (object?)lineVm ?? blockVm;
        if (!wasEditing || _lastFocusedBlockTextBox?.DataContext != expectedDataContext || !_lastFocusedBlockTextBox.IsFocused)
        {
            if (lineVm is not null)
            {
                FocusLineTextBox(lineVm, lineVm.RawMarkupText?.Length ?? 0, preserveFocusedCaret: false);
            }
            else
            {
                FocusBlockTextBox(blockVm, blockVm.RawMarkupText?.Length ?? 0, preserveFocusedCaret: false);
            }
        }
    }

    private void OnBlockTextBoxGotFocus(object? sender, FocusChangedEventArgs e)
    {
        if (sender is not TextBox tb)
        {
            return;
        }

        (NoteBlockViewModel? blockVm, NoteBlockLineViewModel? lineVm) = ResolveDataContext(tb);
        if (blockVm is not null)
        {
            _lastFocusedBlockTextBox = tb;
            _attachedViewModel?.SetActiveBlock(blockVm, lineVm);
        }
    }

    private void OnBlockTextBoxLostFocus(object? sender, RoutedEventArgs e)
    {
        if (sender is not TextBox tb)
        {
            return;
        }

        _capturedSelectionStart = tb.SelectionStart;
        _capturedSelectionEnd = tb.SelectionEnd;

        (NoteBlockViewModel? blockVm, NoteBlockLineViewModel? lineVm) = ResolveDataContext(tb);
        if (blockVm is not null)
        {
            _attachedViewModel?.EndEditingIfInactive(blockVm, lineVm);
        }
    }

    private void OnBlockTextBoxTextChanged(object? sender, TextChangedEventArgs e)
    {
        if (_isSyncingTextBox || sender is not TextBox tb)
        {
            return;
        }

        (NoteBlockViewModel? blockVm, NoteBlockLineViewModel? lineVm) = ResolveDataContext(tb);
        if (blockVm is null || blockVm.IsCode)
        {
            return;
        }

        string tbText = tb.Text ?? string.Empty;
        string vmText = lineVm is not null
            ? (lineVm.RawMarkupText ?? string.Empty)
            : (blockVm.RawMarkupText ?? string.Empty);

        // Ensure ViewModel receives latest text if IME / platform input updated TextBox prior to binding flush.
        if (!string.Equals(tbText, vmText, StringComparison.Ordinal))
        {
            if (lineVm is not null)
            {
                lineVm.RawMarkupText = tbText;
                vmText = lineVm.RawMarkupText ?? string.Empty;
            }
            else
            {
                blockVm.RawMarkupText = tbText;
                vmText = blockVm.RawMarkupText ?? string.Empty;
            }
        }

        // If shortcut cleared or rewrote ViewModel text, immediately clear/sync TextBox synchronously and on next input tick.
        if (!string.Equals(tb.Text ?? string.Empty, vmText, StringComparison.Ordinal))
        {
            SyncTextBoxText(tb, vmText);
            Dispatcher.UIThread.Post(() =>
            {
                string latestExpected = lineVm is not null
                    ? (lineVm.RawMarkupText ?? string.Empty)
                    : (blockVm.RawMarkupText ?? string.Empty);
                SyncTextBoxText(tb, latestExpected);
            }, DispatcherPriority.Input);
        }
    }

    private void OnBlocksAreaKeyDownTunnel(object? sender, KeyEventArgs e)
    {
        if (_attachedViewModel is null || e.Source is not Visual sourceVisual)
        {
            return;
        }

        TextBox? tb = sourceVisual as TextBox ?? sourceVisual.FindAncestorOfType<TextBox>(true);
        if (tb is null || !tb.Classes.Contains("block-input"))
        {
            return;
        }

        (NoteBlockViewModel? blockVm, NoteBlockLineViewModel? lineVm) = ResolveDataContext(tb);
        if (blockVm is null || blockVm.IsCode)
        {
            return;
        }

        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
            {
                int newCaret = _attachedViewModel.ApplySoftLineBreak(blockVm, lineVm, tb.SelectionStart, tb.SelectionEnd);
                if (newCaret >= 0)
                {
                    string updated = lineVm is not null
                        ? (lineVm.RawMarkupText ?? string.Empty)
                        : (blockVm.RawMarkupText ?? string.Empty);
                    SyncTextBoxText(tb, updated, newCaret);
                }
            }
            else
            {
                _attachedViewModel.SplitBlock(blockVm, tb.CaretIndex, lineVm);
            }

            return;
        }

        if (e.Key == Key.Back && tb.CaretIndex == 0 && tb.SelectionStart == tb.SelectionEnd)
        {
            e.Handled = true;
            if (lineVm is not null)
            {
                _attachedViewModel.HandleLineBackspaceAtStart(blockVm, lineVm);
            }
            else
            {
                _attachedViewModel.HandleBackspaceAtStart(blockVm);
            }

            return;
        }

        if (e.Key == Key.Up && tb.CaretIndex == 0)
        {
            e.Handled = true;
            if (lineVm is not null)
            {
                _attachedViewModel.MoveLineFocusRelative(blockVm, lineVm, -1);
            }
            else
            {
                _attachedViewModel.MoveFocusRelative(blockVm, -1);
            }

            return;
        }

        if (e.Key == Key.Down && tb.CaretIndex >= (tb.Text?.Length ?? 0))
        {
            e.Handled = true;
            if (lineVm is not null)
            {
                _attachedViewModel.MoveLineFocusRelative(blockVm, lineVm, 1);
            }
            else
            {
                _attachedViewModel.MoveFocusRelative(blockVm, 1);
            }
        }
    }

    private void OnShortcutAppliedRequested(NoteBlockViewModel block)
    {
        void ApplySyncAndFocus()
        {
            if (block.IsDivider)
            {
                return;
            }

            TextBox? targetBox = block.IsListContainer && block.ActiveLine is not null
                ? FindTextBoxForDataContext(block.ActiveLine)
                : FindTextBoxForBlock(block);

            if (targetBox is null || !targetBox.IsVisible)
            {
                return;
            }

            string expected = block.IsListContainer && block.ActiveLine is not null
                ? (block.ActiveLine.RawMarkupText ?? string.Empty)
                : (block.RawMarkupText ?? string.Empty);

            SyncTextBoxText(targetBox, expected, expected.Length);

            _lastFocusedBlockTextBox = targetBox;
            if (!targetBox.IsFocused)
            {
                targetBox.Focus();
            }
        }

        Dispatcher.UIThread.Post(ApplySyncAndFocus, DispatcherPriority.Input);
        Dispatcher.UIThread.Post(ApplySyncAndFocus, DispatcherPriority.Loaded);
    }

    private void OnFocusBlockRequested(NoteBlockViewModel targetBlock, int caretIndex) =>
        FocusBlockTextBox(targetBlock, caretIndex, preserveFocusedCaret: false);

    private void OnFocusLineRequested(NoteBlockLineViewModel targetLine, int caretIndex) =>
        FocusLineTextBox(targetLine, caretIndex, preserveFocusedCaret: false);

    private void FocusBlockTextBox(NoteBlockViewModel targetBlock, int caretIndex, bool preserveFocusedCaret)
    {
        Dispatcher.UIThread.Post(() =>
        {
            TextBox? targetBox = targetBlock.IsListContainer && targetBlock.ActiveLine is not null
                ? FindTextBoxForDataContext(targetBlock.ActiveLine)
                : FindTextBoxForBlock(targetBlock);

            FocusAndPositionCaret(targetBox, caretIndex, preserveFocusedCaret);
        }, DispatcherPriority.Loaded);
    }

    private void FocusLineTextBox(NoteBlockLineViewModel targetLine, int caretIndex, bool preserveFocusedCaret)
    {
        Dispatcher.UIThread.Post(() =>
        {
            TextBox? targetBox = FindTextBoxForDataContext(targetLine);
            FocusAndPositionCaret(targetBox, caretIndex, preserveFocusedCaret);
        }, DispatcherPriority.Loaded);
    }

    private void FocusAndPositionCaret(TextBox? targetBox, int caretIndex, bool preserveFocusedCaret)
    {
        if (targetBox is null || !targetBox.IsVisible)
        {
            return;
        }

        _lastFocusedBlockTextBox = targetBox;
        bool alreadyFocused = targetBox.IsFocused;
        if (!alreadyFocused)
        {
            targetBox.Focus();
        }

        if (!preserveFocusedCaret || !alreadyFocused)
        {
            int len = targetBox.Text?.Length ?? 0;
            targetBox.CaretIndex = Math.Clamp(caretIndex, 0, len);
        }
    }

    private void SyncTextBoxText(TextBox tb, string expected, int? caretOverride = null)
    {
        _isSyncingTextBox = true;
        try
        {
            if (!string.Equals(tb.Text ?? string.Empty, expected, StringComparison.Ordinal))
            {
                if (string.IsNullOrEmpty(expected))
                {
                    tb.Clear();
                }
                else
                {
                    tb.SetCurrentValue(TextBox.TextProperty, expected);
                }
            }

            int targetCaret = caretOverride.HasValue
                ? Math.Clamp(caretOverride.Value, 0, expected.Length)
                : expected.Length;
            tb.CaretIndex = targetCaret;
        }
        finally
        {
            _isSyncingTextBox = false;
        }
    }

    private void OnInlineFormatRequested(InlineFormatRequest request)
    {
        NoteBlockLineViewModel? activeLine = request.TargetBlock.IsListContainer
            ? (request.TargetBlock.ActiveLine ?? request.TargetBlock.Lines.FirstOrDefault())
            : null;

        TextBox? tb = activeLine is not null
            ? FindTextBoxForDataContext(activeLine)
            : FindTextBoxForBlock(request.TargetBlock);

        if (tb is null)
        {
            if (activeLine is not null)
            {
                string existingLine = activeLine.RawMarkupText ?? string.Empty;
                string wrappedLine = string.IsNullOrEmpty(existingLine)
                    ? $"{request.Prefix}{request.PlaceholderText}{request.Suffix}"
                    : $"{request.Prefix}{existingLine}{request.Suffix}";
                activeLine.SetRawTextSilent(wrappedLine);
                if (ReferenceEquals(activeLine, request.TargetBlock.Lines.FirstOrDefault()))
                {
                    request.TargetBlock.SetRawTextWithoutShortcut(wrappedLine);
                }
                else
                {
                    request.TargetBlock.NotifyContentModified();
                }
            }
            else
            {
                string existing = request.TargetBlock.RawMarkupText ?? string.Empty;
                string wrapped = string.IsNullOrEmpty(existing)
                    ? $"{request.Prefix}{request.PlaceholderText}{request.Suffix}"
                    : $"{request.Prefix}{existing}{request.Suffix}";
                request.TargetBlock.SetRawTextWithoutShortcut(wrapped);
            }

            return;
        }

        string text = tb.Text ?? string.Empty;
        int rawStart = tb.IsFocused ? tb.SelectionStart : _capturedSelectionStart;
        int rawEnd = tb.IsFocused ? tb.SelectionEnd : _capturedSelectionEnd;
        int start = Math.Clamp(Math.Min(rawStart, rawEnd), 0, text.Length);
        int end = Math.Clamp(Math.Max(rawStart, rawEnd), 0, text.Length);

        string replacement;
        int newCaretStart;
        int newCaretEnd;

        if (end > start)
        {
            string selected = text[start..end];
            if (selected.StartsWith(request.Prefix, StringComparison.Ordinal) &&
                selected.EndsWith(request.Suffix, StringComparison.Ordinal) &&
                selected.Length >= request.Prefix.Length + request.Suffix.Length)
            {
                replacement = selected[request.Prefix.Length..^request.Suffix.Length];
                newCaretStart = start;
                newCaretEnd = start + replacement.Length;
            }
            else
            {
                replacement = $"{request.Prefix}{selected}{request.Suffix}";
                newCaretStart = start + request.Prefix.Length;
                newCaretEnd = newCaretStart + selected.Length;
            }
        }
        else
        {
            replacement = $"{request.Prefix}{request.PlaceholderText}{request.Suffix}";
            newCaretStart = start + request.Prefix.Length;
            newCaretEnd = newCaretStart + request.PlaceholderText.Length;
        }

        string updated = string.Concat(text.AsSpan(0, start), replacement, text.AsSpan(end));
        ApplyRawTextUpdate(request.TargetBlock, activeLine, updated);

        Dispatcher.UIThread.Post(() =>
        {
            tb.Focus();
            tb.SelectionStart = newCaretStart;
            tb.SelectionEnd = newCaretEnd;
        }, DispatcherPriority.Loaded);
    }

    private void OnTextInsertRequested(TextInsertRequest request)
    {
        NoteBlockLineViewModel? activeLine = request.TargetBlock.IsListContainer
            ? (request.TargetBlock.ActiveLine ?? request.TargetBlock.Lines.FirstOrDefault())
            : null;

        TextBox? tb = activeLine is not null
            ? FindTextBoxForDataContext(activeLine)
            : FindTextBoxForBlock(request.TargetBlock);

        if (tb is null)
        {
            if (activeLine is not null)
            {
                string updatedLine = (activeLine.RawMarkupText ?? string.Empty) + request.TextToInsert;
                ApplyRawTextUpdate(request.TargetBlock, activeLine, updatedLine);
            }
            else
            {
                string existing = request.TargetBlock.RawMarkupText ?? string.Empty;
                request.TargetBlock.SetRawTextWithoutShortcut(existing + request.TextToInsert);
            }

            return;
        }

        string text = tb.Text ?? string.Empty;
        int rawStart = tb.IsFocused ? tb.SelectionStart : _capturedSelectionStart;
        int rawEnd = tb.IsFocused ? tb.SelectionEnd : _capturedSelectionEnd;
        int start = Math.Clamp(Math.Min(rawStart, rawEnd), 0, text.Length);
        int end = Math.Clamp(Math.Max(rawStart, rawEnd), 0, text.Length);

        string updated = string.Concat(text.AsSpan(0, start), request.TextToInsert, text.AsSpan(end));
        ApplyRawTextUpdate(request.TargetBlock, activeLine, updated);

        int caretAfter = start + request.TextToInsert.Length;
        Dispatcher.UIThread.Post(() =>
        {
            tb.Focus();
            tb.CaretIndex = caretAfter;
        }, DispatcherPriority.Loaded);
    }

    private static void ApplyRawTextUpdate(NoteBlockViewModel block, NoteBlockLineViewModel? line, string updated)
    {
        if (line is not null)
        {
            line.SetRawTextSilent(updated);
            if (ReferenceEquals(line, block.Lines.FirstOrDefault()))
            {
                block.SetRawTextWithoutShortcut(updated);
            }
            else
            {
                block.NotifyContentModified();
            }
        }
        else
        {
            block.SetRawTextWithoutShortcut(updated);
        }
    }

    private static (NoteBlockViewModel? Block, NoteBlockLineViewModel? Line) ResolveDataContext(Visual visual)
    {
        NoteBlockLineViewModel? lineVm = (visual as StyledElement)?.DataContext as NoteBlockLineViewModel
            ?? visual.GetVisualAncestors()
                .OfType<Control>()
                .Select(c => c.DataContext)
                .OfType<NoteBlockLineViewModel>()
                .FirstOrDefault();

        if (lineVm is not null)
        {
            return (lineVm.ParentBlock, lineVm);
        }

        NoteBlockViewModel? blockVm = (visual as StyledElement)?.DataContext as NoteBlockViewModel
            ?? visual.GetVisualAncestors()
                .OfType<Control>()
                .Select(c => c.DataContext)
                .OfType<NoteBlockViewModel>()
                .FirstOrDefault();

        return (blockVm, null);
    }

    private TextBox? FindTextBoxForBlock(NoteBlockViewModel block) =>
        FindTextBoxForDataContext(block);

    private TextBox? FindTextBoxForDataContext(object dataContext)
    {
        TextBox? fallback = null;
        foreach (Visual visual in BlocksItemsControl.GetVisualDescendants())
        {
            if (visual is TextBox tb && tb.DataContext == dataContext && tb.Classes.Contains("block-input"))
            {
                if (tb.IsVisible && tb.IsEffectivelyVisible)
                {
                    return tb;
                }

                fallback ??= tb;
            }
        }

        return fallback;
    }

    private void OnEditorControlPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == IsVisibleProperty && e.GetNewValue<bool>())
        {
            ScheduleToolbarOverflowUpdate();
        }
    }

    private void OnToolbarHostSizeChanged(object? sender, SizeChangedEventArgs e) =>
        UpdateToolbarOverflow();

    private void OnToolbarContainerSizeChanged(object? sender, SizeChangedEventArgs e) =>
        UpdateToolbarOverflow();

    private void ScheduleToolbarOverflowUpdate()
    {
        if (_toolbarUpdateQueued)
        {
            return;
        }

        _toolbarUpdateQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _toolbarUpdateQueued = false;
            UpdateToolbarOverflow();
        }, DispatcherPriority.Loaded);
    }

    internal void UpdateToolbarOverflow(double? overrideWidth = null)
    {
        if (ToolbarHostBorder is null || ToolbarContainerGrid is null || ToolbarPrimaryPanel is null || ToolbarOverflowButton is null)
        {
            return;
        }

        double hostInnerWidth = ToolbarHostBorder.Bounds.Width - ToolbarHostBorder.Padding.Left - ToolbarHostBorder.Padding.Right;
        double availableWidth = overrideWidth ??
            (hostInnerWidth > 0 ? hostInnerWidth : ToolbarContainerGrid.Bounds.Width);

        if (availableWidth <= 0)
        {
            return;
        }

        IList<Control> children = ToolbarPrimaryPanel.Children;
        if (children.Count == 0)
        {
            ToolbarOverflowButton.IsVisible = false;
            return;
        }

        var metrics = new List<(double Width, bool IsSeparator)>(children.Count);
        foreach (Control child in children)
        {
            if (!_toolbarNaturalWidths.TryGetValue(child, out double width) || width <= 0)
            {
                bool wasVisible = child.IsVisible;
                if (!wasVisible)
                {
                    child.IsVisible = true;
                }

                child.ApplyTemplate();
                child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                width = Math.Ceiling(child.DesiredSize.Width);
                if (width <= 0)
                {
                    width = child is Border ? 13.0 : 30.0;
                }
                else
                {
                    _toolbarNaturalWidths[child] = width;
                }

                if (!wasVisible)
                {
                    child.IsVisible = false;
                }
            }

            metrics.Add((width, child is Border));
        }

        double spacing = ToolbarPrimaryPanel.Spacing;
        int visibleCount = ComputeVisibleToolbarCount(metrics, availableWidth, spacing, OverflowButtonReservedWidth);

        for (int i = 0; i < children.Count; i++)
        {
            children[i].IsVisible = i < visibleCount;
        }

        _overflowStartIndex = visibleCount;
        bool hasOverflow = false;
        for (int i = visibleCount; i < children.Count; i++)
        {
            if (children[i] is Button)
            {
                hasOverflow = true;
                break;
            }
        }

        ToolbarOverflowButton.IsVisible = hasOverflow;
        if (!hasOverflow && OverflowFlyout?.IsOpen == true)
        {
            OverflowFlyout.Hide();
        }
        else if (hasOverflow)
        {
            RebuildToolbarOverflowMenu();
        }
    }

    internal static int ComputeVisibleToolbarCount(
        IReadOnlyList<(double Width, bool IsSeparator)> items,
        double availableWidth,
        double itemSpacing,
        double overflowButtonReservedWidth) =>
        ResponsiveOverflowLayout.ComputeVisibleCount(
            items,
            availableWidth,
            itemSpacing,
            overflowButtonReservedWidth);

    private void OnToolbarOverflowButtonClick(object? sender, RoutedEventArgs e)
    {
        if (ToolbarOverflowButton is null || OverflowFlyout is null)
        {
            return;
        }

        e.Handled = true;

        if (OverflowFlyout.IsOpen)
        {
            OverflowFlyout.Hide();
            return;
        }

        RebuildToolbarOverflowMenu();
        if (ToolbarOverflowItemsPanel?.Children.Count > 0)
        {
            OverflowFlyout.ShowAt(ToolbarOverflowButton);
        }
    }

    internal void RebuildToolbarOverflowMenu()
    {
        if (ToolbarPrimaryPanel is null || ToolbarOverflowItemsPanel is null)
        {
            return;
        }

        ToolbarOverflowItemsPanel.Children.Clear();

        IList<Control> children = ToolbarPrimaryPanel.Children;
        bool pendingSeparator = false;

        for (int i = Math.Max(0, _overflowStartIndex); i < children.Count; i++)
        {
            Control child = children[i];
            if (child is Border)
            {
                pendingSeparator = true;
                continue;
            }

            if (child is not Button sourceButton)
            {
                continue;
            }

            if (pendingSeparator && ToolbarOverflowItemsPanel.Children.Count > 0)
            {
                ToolbarOverflowItemsPanel.Children.Add(new Border
                {
                    Height = 1,
                    Margin = new Thickness(6, 3),
                    [!Border.BackgroundProperty] = ToolbarHostBorder[!Border.BorderBrushProperty]
                });
            }

            pendingSeparator = false;

            string label = ToolTip.GetTip(sourceButton)?.ToString() ?? "Formatação";
            var contentGrid = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("Auto,*"),
                ColumnSpacing = 9
            };

            if (sourceButton.Content is IconGlyphControl glyph)
            {
                var iconCopy = new IconGlyphControl
                {
                    IconKey = glyph.IconKey,
                    IconType = glyph.IconType,
                    GlyphSize = 14,
                    Width = 16,
                    Height = 16,
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(iconCopy, 0);
                contentGrid.Children.Add(iconCopy);
            }

            var labelText = new TextBlock
            {
                Text = label,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis
            };
            Grid.SetColumn(labelText, 1);
            contentGrid.Children.Add(labelText);

            var menuItemButton = new Button
            {
                Content = contentGrid,
                Focusable = false,
                DataContext = sourceButton.DataContext
            };
            menuItemButton.Classes.Add("overflow-menu-item");
            menuItemButton.Click += (_, _) =>
            {
                OverflowFlyout?.Hide();
                if (sourceButton.Command is System.Windows.Input.ICommand command &&
                    command.CanExecute(sourceButton.CommandParameter))
                {
                    command.Execute(sourceButton.CommandParameter);
                }
            };

            ToolbarOverflowItemsPanel.Children.Add(menuItemButton);
        }
    }

    private static void OnDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = e.DataTransfer.Contains(DataFormat.File)
            ? DragDropEffects.Copy
            : DragDropEffects.None;
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        if (_attachedViewModel is null)
        {
            return;
        }

        IReadOnlyList<IStorageItem>? items = e.DataTransfer.TryGetFiles();
        if (items is null || items.Count == 0)
        {
            return;
        }

        List<FileInputRequest> requests = items
            .OfType<IStorageFile>()
            .Select(file => new FileInputRequest(file.Name, file.OpenReadAsync))
            .ToList();

        if (requests.Count > 0)
        {
            await _attachedViewModel.AttachFilesAsync(requests);
        }
    }
}
