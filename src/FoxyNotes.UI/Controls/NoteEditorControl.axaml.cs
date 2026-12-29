using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FoxyNotes.Domain.Common;
using FoxyNotes.Domain.Documents;
using FoxyNotes.UI.ViewModels;

namespace FoxyNotes.UI.Controls;

public partial class NoteEditorControl : UserControl
{
    private const double OverflowButtonReservedWidth = 38.0;

    private sealed record SelectionSnapshot(
        TextBox? TextBox,
        NoteBlockViewModel Block,
        NoteBlockLineViewModel? Line,
        int Start,
        int End,
        string SelectedPreview,
        bool IsCodeBlock);

    private readonly Dictionary<Control, double> _toolbarNaturalWidths = [];
    private NoteEditorViewModel? _attachedViewModel;
    private TextBox? _lastFocusedBlockTextBox;
    private int _capturedSelectionStart;
    private int _capturedSelectionEnd;
    private bool _isSyncingTextBox;
    private int _overflowStartIndex;
    private bool _toolbarUpdateQueued;
    private IPointer? _dragSelectPointer;
    private TextBox? _dragSelectBox;
    private TextPresenter? _dragSelectPresenter;
    private int _dragSelectAnchorIndex;
    private Flyout? _highlightPaletteFlyout;
    private SelectionSnapshot? _pendingHighlightSnapshot;
    private SelectionSnapshot? _rememberedHighlightTarget;
    private TopLevel? _attachedTopLevel;
    private int _focusGeneration;
    private bool _preferViewModelUndo;

    private Flyout? OverflowFlyout => ToolbarOverflowButton is null
        ? null
        : FlyoutBase.GetAttachedFlyout(ToolbarOverflowButton) as Flyout;

    public NoteEditorControl()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Loaded += (_, _) => ScheduleToolbarOverflowUpdate();
        AttachedToVisualTree += OnAttachedToVisualTree;
        DetachedFromVisualTree += OnDetachedFromVisualTree;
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
            InputElement.PointerMovedEvent,
            OnBlocksAreaPointerMoved,
            RoutingStrategies.Bubble,
            handledEventsToo: true);
        BlocksItemsControl.AddHandler(
            InputElement.PointerReleasedEvent,
            OnBlocksAreaPointerReleased,
            RoutingStrategies.Bubble,
            handledEventsToo: true);
        BlocksItemsControl.AddHandler(
            InputElement.PointerCaptureLostEvent,
            OnBlocksAreaPointerCaptureLost,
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
            _attachedViewModel.HighlightFormatRequested -= OnHighlightFormatRequested;
            _attachedViewModel.TextInsertRequested -= OnTextInsertRequested;
            _attachedViewModel.RestoreEditorStateRequested -= OnRestoreEditorStateRequested;
            _attachedViewModel.PropertyChanged -= OnAttachedViewModelPropertyChanged;
            _attachedViewModel.GetSelectedTextSnapshot = null;
            _attachedViewModel.GetSelectionStateForUndo = null;
        }

        _rememberedHighlightTarget = null;
        _pendingHighlightSnapshot = null;
        _attachedViewModel = DataContext as NoteEditorViewModel;
        if (_attachedViewModel is not null)
        {
            _attachedViewModel.FocusBlockRequested += OnFocusBlockRequested;
            _attachedViewModel.FocusLineRequested += OnFocusLineRequested;
            _attachedViewModel.ShortcutAppliedRequested += OnShortcutAppliedRequested;
            _attachedViewModel.InlineFormatRequested += OnInlineFormatRequested;
            _attachedViewModel.HighlightFormatRequested += OnHighlightFormatRequested;
            _attachedViewModel.TextInsertRequested += OnTextInsertRequested;
            _attachedViewModel.RestoreEditorStateRequested += OnRestoreEditorStateRequested;
            _attachedViewModel.PropertyChanged += OnAttachedViewModelPropertyChanged;
            _attachedViewModel.GetSelectedTextSnapshot = GetActiveTextBoxSelectedText;
            _attachedViewModel.GetSelectionStateForUndo = CaptureSelectionStateForUndo;
        }

        UpdateHighlightIndicatorBar();
        ScheduleToolbarOverflowUpdate();
    }

    private void OnAttachedToVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
    {
        DetachTopLevelKeyHandler();
        _attachedTopLevel = TopLevel.GetTopLevel(this);
        _attachedTopLevel?.AddHandler(InputElement.KeyDownEvent, OnTopLevelKeyDownTunnel, RoutingStrategies.Tunnel);
    }

    private void OnDetachedFromVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
    {
        DetachTopLevelKeyHandler();
    }

    private void DetachTopLevelKeyHandler()
    {
        if (_attachedTopLevel is not null)
        {
            _attachedTopLevel.RemoveHandler(InputElement.KeyDownEvent, OnTopLevelKeyDownTunnel);
            _attachedTopLevel = null;
        }
    }

    private void OnTopLevelKeyDownTunnel(object? sender, KeyEventArgs e)
    {
        if (!IsEffectivelyVisible || _attachedViewModel is null || !_attachedViewModel.NoteId.HasValue || _attachedViewModel.IsDigitalNotebook)
        {
            return;
        }

        bool hasControlOrMeta = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        if (!hasControlOrMeta || e.KeyModifiers.HasFlag(KeyModifiers.Alt))
        {
            return;
        }

        bool isUndoKey = e.Key == Key.Z && !e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        bool isRedoKey = e.Key == Key.Y || (e.Key == Key.Z && e.KeyModifiers.HasFlag(KeyModifiers.Shift));
        if (!isUndoKey && !isRedoKey)
        {
            return;
        }

        Visual? focusedVisual = _attachedTopLevel?.FocusManager?.GetFocusedElement() as Visual;
        if (TopLevel.GetTopLevel(focusedVisual) is PopupRoot)
        {
            return;
        }

        if (focusedVisual is not null &&
            !ReferenceEquals(focusedVisual, _attachedTopLevel) &&
            !this.IsVisualAncestorOf(focusedVisual))
        {
            return;
        }

        TextBox? focusedBox = focusedVisual as TextBox ?? focusedVisual?.FindAncestorOfType<TextBox>(true);
        if (focusedBox is not null)
        {
            if (isUndoKey)
            {
                if (_preferViewModelUndo && _attachedViewModel.CanUndo)
                {
                    _attachedViewModel.UndoCommand.Execute(null);
                    e.Handled = true;
                    return;
                }

                if (focusedBox.CanUndo)
                {
                    focusedBox.Undo();
                    e.Handled = true;
                    return;
                }

                if (_attachedViewModel.CanUndo)
                {
                    _attachedViewModel.UndoCommand.Execute(null);
                    e.Handled = true;
                }

                return;
            }

            if (_preferViewModelUndo && _attachedViewModel.CanRedo)
            {
                _attachedViewModel.RedoCommand.Execute(null);
                e.Handled = true;
                return;
            }

            if (focusedBox.CanRedo)
            {
                focusedBox.Redo();
                e.Handled = true;
                return;
            }

            if (_attachedViewModel.CanRedo)
            {
                _attachedViewModel.RedoCommand.Execute(null);
                e.Handled = true;
            }

            return;
        }

        if (isUndoKey)
        {
            if (_attachedViewModel.CanUndo)
            {
                _attachedViewModel.UndoCommand.Execute(null);
                e.Handled = true;
            }
        }
        else if (_attachedViewModel.CanRedo)
        {
            _attachedViewModel.RedoCommand.Execute(null);
            e.Handled = true;
        }
    }

    private (int BlockIndex, int LineIndex, int SelStart, int SelEnd, bool IsEditing)? CaptureSelectionStateForUndo()
    {
        if (_attachedViewModel is null)
        {
            return null;
        }

        if (_rememberedHighlightTarget is { } remembered)
        {
            int remIdx = _attachedViewModel.Blocks.IndexOf(remembered.Block);
            int remLineIdx = remembered.Line is not null ? remembered.Block.Lines.IndexOf(remembered.Line) : -1;
            if (remIdx >= 0)
            {
                return (remIdx, remLineIdx, remembered.Start, remembered.End, false);
            }
        }

        NoteBlockViewModel? active = _attachedViewModel.ActiveBlock;
        int blockIdx = active is not null ? _attachedViewModel.Blocks.IndexOf(active) : -1;
        int lineIdx = active is { IsListContainer: true } && active.ActiveLine is not null
            ? active.Lines.IndexOf(active.ActiveLine)
            : -1;

        TextBox? tb = _lastFocusedBlockTextBox;
        if (tb is not null)
        {
            (NoteBlockViewModel? tbBlock, NoteBlockLineViewModel? tbLine) = ResolveDataContext(tb);
            if (tbBlock is not null && _attachedViewModel.Blocks.Contains(tbBlock))
            {
                blockIdx = _attachedViewModel.Blocks.IndexOf(tbBlock);
                lineIdx = tbLine is not null ? tbBlock.Lines.IndexOf(tbLine) : -1;
                string txt = tb.Text ?? string.Empty;
                int rawS = tb.IsFocused ? tb.SelectionStart : _capturedSelectionStart;
                int rawE = tb.IsFocused ? tb.SelectionEnd : _capturedSelectionEnd;
                int s = Math.Clamp(Math.Min(rawS, rawE), 0, txt.Length);
                int e = Math.Clamp(Math.Max(rawS, rawE), 0, txt.Length);
                return (blockIdx, lineIdx, s, e, tbBlock.IsEditing);
            }
        }

        return (blockIdx, lineIdx, 0, 0, active?.IsEditing == true);
    }

    private void OnRestoreEditorStateRequested(int blockIndex, int lineIndex, int selStart, int selEnd, bool restoreEditing)
    {
        _rememberedHighlightTarget = null;
        _pendingHighlightSnapshot = null;
        _highlightPaletteFlyout?.Hide();
        _focusGeneration++;
        _preferViewModelUndo = true;

        Dispatcher.UIThread.Post(() =>
        {
            if (_attachedViewModel is null || blockIndex < 0 || blockIndex >= _attachedViewModel.Blocks.Count)
            {
                return;
            }

            NoteBlockViewModel targetBlock = _attachedViewModel.Blocks[blockIndex];
            if (!restoreEditing || !targetBlock.IsTextEditable)
            {
                BlocksItemsControl?.Focus();
                return;
            }

            NoteBlockLineViewModel? targetLine = lineIndex >= 0 && lineIndex < targetBlock.Lines.Count
                ? targetBlock.Lines[lineIndex]
                : (targetBlock.IsListContainer ? targetBlock.Lines.FirstOrDefault() : null);

            TextBox? tb = targetLine is not null
                ? FindTextBoxForDataContext(targetLine)
                : FindTextBoxForBlock(targetBlock);

            if (tb is null || !tb.IsVisible)
            {
                return;
            }

            int len = tb.Text?.Length ?? 0;
            int s = Math.Clamp(selStart, 0, len);
            int e = Math.Clamp(selEnd, 0, len);

            _lastFocusedBlockTextBox = tb;
            tb.Focus();
            tb.SelectionStart = s;
            tb.SelectionEnd = e;
            _capturedSelectionStart = s;
            _capturedSelectionEnd = e;
        }, DispatcherPriority.Loaded);
    }

    private void OnAttachedViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(NoteEditorViewModel.ActiveHighlightColor)
            or nameof(NoteEditorViewModel.ActiveHighlightSwatchHex))
        {
            UpdateHighlightIndicatorBar();
        }
    }

    private void UpdateHighlightIndicatorBar()
    {
        if (ActiveHighlightColorBar is null)
        {
            return;
        }

        string swatchHex = _attachedViewModel?.ActiveHighlightSwatchHex ?? "#FACC15";
        if (Color.TryParse(swatchHex, out Color color))
        {
            ActiveHighlightColorBar.Background = new SolidColorBrush(color);
        }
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
        if (_attachedViewModel is null || _attachedViewModel.IsWhiteboardOnlyNote)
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
            sourceVisual.FindAncestorOfType<Button>(true) is not null ||
            sourceVisual.FindAncestorOfType<InkSurfaceControl>(true) is not null ||
            sourceVisual.FindAncestorOfType<InkCanvasBlockControl>(true) is not null ||
            sourceVisual.FindAncestorOfType<PdfAnnotationBlockControl>(true) is not null)
        {
            return;
        }

        (NoteBlockViewModel? blockVm, NoteBlockLineViewModel? lineVm) = ResolveDataContext(sourceVisual);
        if (blockVm is null || !blockVm.IsTextEditable)
        {
            return;
        }

        _rememberedHighlightTarget = null;
        _focusGeneration++;

        // If the TextBox for this block/line is already active and hit directly, preserve native
        // Avalonia TextBox pointer capture, caret placement, and click-drag selection.
        TextBox? existingTextBox = sourceVisual as TextBox ?? sourceVisual.FindAncestorOfType<TextBox>(true);
        if (existingTextBox is not null && existingTextBox.Classes.Contains("block-input"))
        {
            _lastFocusedBlockTextBox = existingTextBox;
            _attachedViewModel.SetActiveBlock(blockVm, lineVm);
            return;
        }

        // Release capture only if SelectableTextBlock (RichBlockTextPresenter) captured it before hiding.
        if (e.Pointer.Captured is RichBlockTextPresenter)
        {
            e.Pointer.Capture(null);
        }

        Panel? hostPanel = FindTextContainerPanel(sourceVisual);
        Point? pressPointInHost = hostPanel is not null ? e.GetPosition(hostPanel) : null;
        _attachedViewModel.SetActiveBlock(blockVm, lineVm);
        hostPanel?.UpdateLayout();

        TextBox? targetBox = FindTextBoxInHostPanel(hostPanel)
            ?? (lineVm is not null
                ? FindTextBoxForDataContext(lineVm)
                : FindTextBoxForBlock(blockVm));

        if (targetBox is null || !targetBox.IsVisible)
        {
            if (lineVm is not null)
            {
                FocusLineTextBox(lineVm, lineVm.EditableText?.Length ?? 0, preserveFocusedCaret: false);
            }
            else
            {
                FocusBlockTextBox(blockVm, blockVm.EditableText?.Length ?? 0, preserveFocusedCaret: false);
            }

            return;
        }

        targetBox.ApplyTemplate();
        targetBox.UpdateLayout();

        TextPresenter? presenter = targetBox.FindDescendantOfType<TextPresenter>();
        Point presenterClickPoint = default;
        if (presenter is not null)
        {
            presenterClickPoint = pressPointInHost.HasValue && hostPanel is not null
                ? (hostPanel.TranslatePoint(pressPointInHost.Value, presenter) ?? e.GetPosition(presenter))
                : e.GetPosition(presenter);
        }

        int anchorIndex = presenter is not null
            ? HitTestCharacterIndex(presenter, targetBox, presenterClickPoint)
            : (targetBox.Text?.Length ?? 0);

        _lastFocusedBlockTextBox = targetBox;
        targetBox.Focus();

        if (e.Pointer.Type == PointerType.Mouse)
        {
            if (e.ClickCount >= 3)
            {
                targetBox.SelectAll();
                _capturedSelectionStart = targetBox.SelectionStart;
                _capturedSelectionEnd = targetBox.SelectionEnd;
                e.Handled = true;
                return;
            }

            if (e.ClickCount == 2)
            {
                SelectWordAt(targetBox, anchorIndex);
                _capturedSelectionStart = targetBox.SelectionStart;
                _capturedSelectionEnd = targetBox.SelectionEnd;
                e.Handled = true;
                return;
            }

            targetBox.CaretIndex = anchorIndex;
            _capturedSelectionStart = anchorIndex;
            _capturedSelectionEnd = anchorIndex;

            if (presenter is not null)
            {
                _dragSelectPointer = e.Pointer;
                _dragSelectBox = targetBox;
                _dragSelectPresenter = presenter;
                _dragSelectAnchorIndex = anchorIndex;
                e.Pointer.Capture(BlocksItemsControl);
                e.Handled = true;
            }
        }
        else
        {
            targetBox.CaretIndex = anchorIndex;
            _capturedSelectionStart = anchorIndex;
            _capturedSelectionEnd = anchorIndex;
        }
    }

    private void OnBlocksAreaPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_dragSelectPointer != e.Pointer || _dragSelectBox is null || _dragSelectPresenter is null)
        {
            return;
        }

        if (!e.GetCurrentPoint(BlocksItemsControl).Properties.IsLeftButtonPressed)
        {
            EndPendingDragSelection(e.Pointer);
            return;
        }

        int current = HitTestCharacterIndex(_dragSelectPresenter, _dragSelectBox, e.GetPosition(_dragSelectPresenter));
        _dragSelectBox.SelectionStart = _dragSelectAnchorIndex;
        _dragSelectBox.SelectionEnd = current;
        _capturedSelectionStart = _dragSelectBox.SelectionStart;
        _capturedSelectionEnd = _dragSelectBox.SelectionEnd;
        e.Handled = true;
    }

    private void OnBlocksAreaPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_dragSelectPointer != e.Pointer)
        {
            return;
        }

        if (_dragSelectBox is not null && _dragSelectPresenter is not null)
        {
            int current = HitTestCharacterIndex(_dragSelectPresenter, _dragSelectBox, e.GetPosition(_dragSelectPresenter));
            if (current != _dragSelectAnchorIndex)
            {
                _dragSelectBox.SelectionStart = _dragSelectAnchorIndex;
                _dragSelectBox.SelectionEnd = current;
            }
            else
            {
                _dragSelectBox.CaretIndex = current;
            }

            _capturedSelectionStart = _dragSelectBox.SelectionStart;
            _capturedSelectionEnd = _dragSelectBox.SelectionEnd;
        }

        EndPendingDragSelection(e.Pointer);
        e.Handled = true;
    }

    private void OnBlocksAreaPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (_dragSelectPointer == e.Pointer)
        {
            EndPendingDragSelection(pointer: null);
        }
    }

    private void EndPendingDragSelection(IPointer? pointer)
    {
        if (pointer is not null && ReferenceEquals(pointer.Captured, BlocksItemsControl))
        {
            pointer.Capture(null);
        }

        _dragSelectPointer = null;
        _dragSelectBox = null;
        _dragSelectPresenter = null;
    }

    private static int HitTestCharacterIndex(TextPresenter presenter, TextBox targetBox, Point relativePoint)
    {
        int textLen = targetBox.Text?.Length ?? 0;
        if (textLen == 0)
        {
            return 0;
        }

        Avalonia.Media.TextFormatting.TextLayout? layout = presenter.TextLayout;
        if (layout is null)
        {
            presenter.UpdateLayout();
            layout = presenter.TextLayout;
        }

        if (layout is null)
        {
            return textLen;
        }

        TextHitTestResult hit = layout.HitTestPoint(relativePoint);
        int pos = hit.CharacterHit.FirstCharacterIndex + hit.CharacterHit.TrailingLength;
        return Math.Clamp(pos, 0, textLen);
    }

    private static void SelectWordAt(TextBox targetBox, int index)
    {
        string text = targetBox.Text ?? string.Empty;
        if (text.Length == 0)
        {
            return;
        }

        int pos = Math.Clamp(index, 0, text.Length - 1);
        if (char.IsWhiteSpace(text[pos]) && pos > 0 && !char.IsWhiteSpace(text[pos - 1]))
        {
            pos--;
        }

        bool targetWord = !char.IsWhiteSpace(text[pos]);
        int start = pos;
        while (start > 0 && (!char.IsWhiteSpace(text[start - 1])) == targetWord)
        {
            start--;
        }

        int end = pos + 1;
        while (end < text.Length && (!char.IsWhiteSpace(text[end])) == targetWord)
        {
            end++;
        }

        targetBox.SelectionStart = start;
        targetBox.SelectionEnd = end;
    }

    private static Panel? FindTextContainerPanel(Visual sourceVisual)
    {
        RichBlockTextPresenter? presenter = sourceVisual as RichBlockTextPresenter
            ?? sourceVisual.FindAncestorOfType<RichBlockTextPresenter>(true);
        if (presenter?.Parent is Panel p)
        {
            return p;
        }

        return sourceVisual as Panel ?? sourceVisual.FindAncestorOfType<Panel>(true);
    }

    private void OnTitleTextBoxGotFocus(object? sender, FocusChangedEventArgs e)
    {
        _focusGeneration++;
        _rememberedHighlightTarget = null;
        _attachedViewModel?.BeginTypingBaseline();
    }

    private void OnBlockTextBoxGotFocus(object? sender, FocusChangedEventArgs e)
    {
        if (sender is not TextBox tb)
        {
            return;
        }

        _focusGeneration++;
        _rememberedHighlightTarget = null;

        (NoteBlockViewModel? blockVm, NoteBlockLineViewModel? lineVm) = ResolveDataContext(tb);
        if (blockVm is not null)
        {
            _lastFocusedBlockTextBox = tb;
            _attachedViewModel?.SetActiveBlock(blockVm, lineVm);
            _attachedViewModel?.BeginTypingBaseline();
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
        if (blockVm is null)
        {
            return;
        }

        int scheduledGen = _focusGeneration;

        // Preserve active TextBox and its visual highlight when clicking outside the app
        // (window becomes inactive) or interacting with editor toolbars / popups.
        Dispatcher.UIThread.Post(() =>
        {
            if (_focusGeneration != scheduledGen || tb.IsFocused)
            {
                return;
            }

            TopLevel? topLevel = TopLevel.GetTopLevel(this);
            if (topLevel is Window window && !window.IsActive)
            {
                return;
            }

            IInputElement? focused = topLevel?.FocusManager?.GetFocusedElement();
            if (focused is null || IsToolbarOrPopupFocus(focused as Visual))
            {
                return;
            }

            _attachedViewModel?.EndEditingIfInactive(blockVm, lineVm);
        }, DispatcherPriority.Input);
    }

    private bool IsToolbarOrPopupFocus(Visual? focusedVisual)
    {
        if (focusedVisual is null)
        {
            return false;
        }

        if (ToolbarHostBorder is not null && ToolbarHostBorder.IsVisualAncestorOf(focusedVisual))
        {
            return true;
        }

        if (ToolbarOverflowItemsPanel is not null && ToolbarOverflowItemsPanel.IsVisualAncestorOf(focusedVisual))
        {
            return true;
        }

        return TopLevel.GetTopLevel(focusedVisual) is PopupRoot;
    }

    private void OnBlockTextBoxTextChanged(object? sender, TextChangedEventArgs e)
    {
        if (_isSyncingTextBox || sender is not TextBox tb)
        {
            return;
        }

        _rememberedHighlightTarget = null;
        _preferViewModelUndo = false;

        (NoteBlockViewModel? blockVm, NoteBlockLineViewModel? lineVm) = ResolveDataContext(tb);
        if (blockVm is null || blockVm.IsCode)
        {
            return;
        }

        string tbText = tb.Text ?? string.Empty;
        string vmText = lineVm is not null
            ? (lineVm.EditableText ?? string.Empty)
            : (blockVm.EditableText ?? string.Empty);

        // Ensure ViewModel receives latest editable text if IME / platform input updated TextBox prior to binding flush.
        if (!string.Equals(tbText, vmText, StringComparison.Ordinal))
        {
            if (lineVm is not null)
            {
                lineVm.EditableText = tbText;
                vmText = lineVm.EditableText ?? string.Empty;
            }
            else
            {
                blockVm.EditableText = tbText;
                vmText = blockVm.EditableText ?? string.Empty;
            }
        }

        // If shortcut cleared or rewrote ViewModel text, immediately clear/sync TextBox synchronously and on next input tick.
        if (!string.Equals(tb.Text ?? string.Empty, vmText, StringComparison.Ordinal))
        {
            SyncTextBoxText(tb, vmText);
            Dispatcher.UIThread.Post(() =>
            {
                string latestExpected = lineVm is not null
                    ? (lineVm.EditableText ?? string.Empty)
                    : (blockVm.EditableText ?? string.Empty);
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

        if (e.Key is Key.Left or Key.Right or Key.Home or Key.End or Key.PageUp or Key.PageDown)
        {
            _rememberedHighlightTarget = null;
        }

        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            _preferViewModelUndo = true;
            if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
            {
                int newCaret = _attachedViewModel.ApplySoftLineBreak(blockVm, lineVm, tb.SelectionStart, tb.SelectionEnd);
                if (newCaret >= 0)
                {
                    string updated = lineVm is not null
                        ? (lineVm.EditableText ?? string.Empty)
                        : (blockVm.EditableText ?? string.Empty);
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
                ? (block.ActiveLine.EditableText ?? string.Empty)
                : (block.EditableText ?? string.Empty);

            _preferViewModelUndo = true;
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
                string existingLine = activeLine.EditableText ?? string.Empty;
                string wrappedLine = string.IsNullOrEmpty(existingLine)
                    ? $"{request.Prefix}{request.PlaceholderText}{request.Suffix}"
                    : $"{request.Prefix}{existingLine}{request.Suffix}";
                IReadOnlyList<TextHighlightSpan> shiftedSpans = string.IsNullOrEmpty(existingLine)
                    ? activeLine.HighlightSpans
                    : InlineMarkupParser.AdjustHighlightSpansForInlineWrap(
                        activeLine.HighlightSpans,
                        wrappedLine.Length,
                        0,
                        existingLine.Length,
                        request.Prefix.Length,
                        request.Suffix.Length,
                        isUnwrap: false);
                ApplyEditableWithSpansUpdate(request.TargetBlock, activeLine, wrappedLine, shiftedSpans);
            }
            else
            {
                string existing = request.TargetBlock.EditableText ?? string.Empty;
                string wrapped = string.IsNullOrEmpty(existing)
                    ? $"{request.Prefix}{request.PlaceholderText}{request.Suffix}"
                    : $"{request.Prefix}{existing}{request.Suffix}";
                IReadOnlyList<TextHighlightSpan> shiftedSpans = string.IsNullOrEmpty(existing)
                    ? request.TargetBlock.HighlightSpans
                    : InlineMarkupParser.AdjustHighlightSpansForInlineWrap(
                        request.TargetBlock.HighlightSpans,
                        wrapped.Length,
                        0,
                        existing.Length,
                        request.Prefix.Length,
                        request.Suffix.Length,
                        isUnwrap: false);
                request.TargetBlock.SetEditableWithSpansWithoutShortcut(wrapped, shiftedSpans);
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
        bool isUnwrap = false;

        if (end > start)
        {
            string selected = text[start..end];
            if (selected.StartsWith(request.Prefix, StringComparison.Ordinal) &&
                selected.EndsWith(request.Suffix, StringComparison.Ordinal) &&
                selected.Length >= request.Prefix.Length + request.Suffix.Length)
            {
                isUnwrap = true;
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
        IReadOnlyList<TextHighlightSpan> currentSpans = activeLine is not null
            ? activeLine.HighlightSpans
            : request.TargetBlock.HighlightSpans;
        IReadOnlyList<TextHighlightSpan> nextSpans = InlineMarkupParser.AdjustHighlightSpansForInlineWrap(
            currentSpans,
            updated.Length,
            start,
            end - start,
            request.Prefix.Length,
            request.Suffix.Length,
            isUnwrap);

        if (_attachedViewModel is not null)
        {
            int blkIdx = _attachedViewModel.Blocks.IndexOf(request.TargetBlock);
            int lineIdx = activeLine is not null ? request.TargetBlock.Lines.IndexOf(activeLine) : -1;
            _attachedViewModel.RecordUndoSnapshot(blkIdx, lineIdx, start, end, true);
        }

        _preferViewModelUndo = true;
        ApplyEditableWithSpansUpdate(request.TargetBlock, activeLine, updated, nextSpans);
        SyncTextBoxText(tb, updated, newCaretEnd);

        Dispatcher.UIThread.Post(() =>
        {
            tb.Focus();
            tb.SelectionStart = newCaretStart;
            tb.SelectionEnd = newCaretEnd;
            _capturedSelectionStart = newCaretStart;
            _capturedSelectionEnd = newCaretEnd;
        }, DispatcherPriority.Loaded);
    }

    private void OnHighlightFormatRequested(HighlightFormatRequest request)
    {
        if (request.IsToggle)
        {
            SelectionSnapshot? snapshot = CaptureCurrentSelectionSnapshotForHighlight(request.TargetBlock);
            if (snapshot is not null)
            {
                ApplyHighlightToBlockRange(snapshot, request.ColorKey, request.PlaceholderText, isToggle: true);
            }

            return;
        }

        NoteBlockLineViewModel? activeLine = request.TargetBlock.IsListContainer
            ? (request.TargetBlock.ActiveLine ?? request.TargetBlock.Lines.FirstOrDefault())
            : null;

        TextBox? tb = activeLine is not null
            ? FindTextBoxForDataContext(activeLine)
            : FindTextBoxForBlock(request.TargetBlock);

        int start = 0;
        int end = 0;
        if (tb is not null)
        {
            string text = tb.Text ?? string.Empty;
            int rawStart = tb.IsFocused ? tb.SelectionStart : _capturedSelectionStart;
            int rawEnd = tb.IsFocused ? tb.SelectionEnd : _capturedSelectionEnd;
            start = Math.Clamp(Math.Min(rawStart, rawEnd), 0, text.Length);
            end = Math.Clamp(Math.Max(rawStart, rawEnd), 0, text.Length);
        }

        ApplyHighlightToBlockRange(
            new SelectionSnapshot(tb, request.TargetBlock, activeLine, start, end, string.Empty, request.TargetBlock.IsCode),
            request.ColorKey,
            request.PlaceholderText,
            isToggle: false);
    }

    private void OnHighlightToggleButtonClick(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        _highlightPaletteFlyout?.Hide();

        SelectionSnapshot? snapshot = CaptureCurrentSelectionSnapshotForHighlight();
        if (snapshot is null || _attachedViewModel is null)
        {
            return;
        }

        ApplyHighlightToBlockRange(snapshot, _attachedViewModel.ActiveHighlightColor, "texto destacado", isToggle: true);
    }

    private void OnHighlightColorArrowButtonClick(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        _pendingHighlightSnapshot = CaptureCurrentSelectionSnapshotForHighlight();
        Control anchor = HighlightSplitGroup?.IsVisible == true
            ? HighlightSplitGroup
            : (ToolbarOverflowButton ?? (Control)this);
        ShowHighlightPaletteFlyout(anchor);
    }

    private SelectionSnapshot? CaptureCurrentSelectionSnapshotForHighlight(NoteBlockViewModel? preferredBlock = null)
    {
        SelectionSnapshot? live = CaptureCurrentSelectionSnapshot();

        if (live is not null && live.End > live.Start && live.TextBox is not null && live.TextBox.IsVisible)
        {
            return live;
        }

        if (_rememberedHighlightTarget is { } remembered &&
            _attachedViewModel is not null &&
            _attachedViewModel.Blocks.Contains(remembered.Block) &&
            (preferredBlock is null || ReferenceEquals(remembered.Block, preferredBlock)))
        {
            string currentText = remembered.Line is not null
                ? (remembered.Line.EditableText ?? string.Empty)
                : (remembered.Block.EditableText ?? string.Empty);

            int clampedS = Math.Clamp(remembered.Start, 0, currentText.Length);
            int clampedE = Math.Clamp(remembered.End, 0, currentText.Length);
            if (clampedE > clampedS)
            {
                string plain = currentText[clampedS..clampedE].Replace('\r', ' ').Replace('\n', ' ').Trim();
                string preview = plain.Length > 34 ? string.Concat(plain.AsSpan(0, 33), "…") : plain;
                return remembered with { Start = clampedS, End = clampedE, SelectedPreview = preview };
            }
        }

        return live;
    }

    private SelectionSnapshot? CaptureCurrentSelectionSnapshot()
    {
        if (_attachedViewModel is null)
        {
            return null;
        }

        TextBox? tb = _lastFocusedBlockTextBox;
        NoteBlockViewModel? blockVm = null;
        NoteBlockLineViewModel? lineVm = null;

        if (tb is not null)
        {
            (blockVm, lineVm) = ResolveDataContext(tb);
            if (blockVm is null || !_attachedViewModel.Blocks.Contains(blockVm) || !blockVm.IsTextEditable)
            {
                tb = null;
                blockVm = null;
                lineVm = null;
            }
        }

        if (blockVm is null)
        {
            blockVm = _attachedViewModel.ActiveBlock is { IsTextEditable: true } active && _attachedViewModel.Blocks.Contains(active)
                ? active
                : _attachedViewModel.Blocks.FirstOrDefault(b => b.IsTextEditable);

            if (blockVm is null)
            {
                return null;
            }

            lineVm = blockVm.IsListContainer
                ? (blockVm.ActiveLine ?? blockVm.Lines.FirstOrDefault())
                : null;

            tb = lineVm is not null
                ? FindTextBoxForDataContext(lineVm)
                : FindTextBoxForBlock(blockVm);
        }

        string text = tb?.Text
            ?? (lineVm is not null ? lineVm.EditableText : blockVm.EditableText)
            ?? string.Empty;

        int rawStart = tb is not null && tb.IsFocused ? tb.SelectionStart : _capturedSelectionStart;
        int rawEnd = tb is not null && tb.IsFocused ? tb.SelectionEnd : _capturedSelectionEnd;
        int start = Math.Clamp(Math.Min(rawStart, rawEnd), 0, text.Length);
        int end = Math.Clamp(Math.Max(rawStart, rawEnd), 0, text.Length);

        if (tb is not null && tb.IsFocused)
        {
            _capturedSelectionStart = start;
            _capturedSelectionEnd = end;
        }

        string selectedPreview = string.Empty;
        if (end > start)
        {
            string plain = text[start..end].Replace('\r', ' ').Replace('\n', ' ').Trim();
            selectedPreview = plain.Length > 34 ? string.Concat(plain.AsSpan(0, 33), "…") : plain;
        }

        return new SelectionSnapshot(tb, blockVm, lineVm, start, end, selectedPreview, blockVm.IsCode);
    }

    internal void ShowHighlightPaletteFlyout(Control anchor)
    {
        if (_attachedViewModel is null)
        {
            return;
        }

        _pendingHighlightSnapshot ??= CaptureCurrentSelectionSnapshot();

        if (_highlightPaletteFlyout is null)
        {
            _highlightPaletteFlyout = new Flyout
            {
                Placement = PlacementMode.BottomEdgeAlignedLeft,
                ShowMode = FlyoutShowMode.Transient
            };
        }

        if (_highlightPaletteFlyout.IsOpen)
        {
            _highlightPaletteFlyout.Hide();
            return;
        }

        _highlightPaletteFlyout.Content = BuildHighlightPaletteContent(_pendingHighlightSnapshot);
        _highlightPaletteFlyout.ShowAt(anchor);
    }

    private Control BuildHighlightPaletteContent(SelectionSnapshot? snapshot)
    {
        string activeColor = TextHighlightPalette.NormalizeColor(_attachedViewModel?.ActiveHighlightColor)
            ?? TextHighlightPalette.DefaultColorKey;

        var titleText = new TextBlock
        {
            Text = "Marca-texto colorido",
            FontSize = 13,
            FontWeight = FontWeight.Bold
        };
        titleText[!TextBlock.ForegroundProperty] = ToolbarHostBorder[!TextBlock.ForegroundProperty];

        string subtitleString;
        if (snapshot is { IsCodeBlock: true })
        {
            subtitleString = "Blocos de código não suportam marcatexto.";
        }
        else if (snapshot is { SelectedPreview.Length: > 0 })
        {
            subtitleString = $"Texto selecionado: \"{snapshot.SelectedPreview}\"";
        }
        else
        {
            subtitleString = "Selecione um texto na nota ou escolha uma cor:";
        }

        var subtitleText = new TextBlock
        {
            Text = subtitleString,
            FontSize = 11.5,
            Opacity = 0.78,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 254
        };

        var swatchesWrap = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            MaxWidth = 264
        };

        bool controlsEnabled = snapshot is null || !snapshot.IsCodeBlock;

        foreach (TextHighlightPreset preset in TextHighlightPalette.Presets)
        {
            bool isSelected = string.Equals(activeColor, preset.Key, StringComparison.OrdinalIgnoreCase);

            var swatchCircle = new Border
            {
                Width = 18,
                Height = 18,
                CornerRadius = new CornerRadius(9),
                Background = Brush.Parse(preset.SwatchHex),
                BorderBrush = isSelected
                    ? ResolveThemeBrush("AccentPrimaryBrush", Brushes.RoyalBlue)
                    : ResolveThemeBrush("BorderSubtleBrush", Brushes.Gray),
                BorderThickness = new Thickness(isSelected ? 2 : 1),
                VerticalAlignment = VerticalAlignment.Center
            };

            if (isSelected)
            {
                swatchCircle.Child = new TextBlock
                {
                    Text = "✓",
                    FontSize = 10,
                    FontWeight = FontWeight.Bold,
                    Foreground = Brush.Parse(preset.Key == "yellow" ? "#111827" : "#FFFFFF"),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
            }

            var presetLabel = new TextBlock
            {
                Text = preset.DisplayName,
                FontSize = 11.5,
                FontWeight = isSelected ? FontWeight.SemiBold : FontWeight.Normal,
                VerticalAlignment = VerticalAlignment.Center
            };

            var itemPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                VerticalAlignment = VerticalAlignment.Center
            };
            itemPanel.Children.Add(swatchCircle);
            itemPanel.Children.Add(presetLabel);

            var swatchButton = new Button
            {
                Content = itemPanel,
                Focusable = false,
                IsEnabled = controlsEnabled,
                Padding = new Thickness(7, 5),
                Margin = new Thickness(0, 0, 5, 5),
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(1),
                BorderBrush = isSelected
                    ? ResolveThemeBrush("AccentPrimaryBrush", Brushes.RoyalBlue)
                    : ResolveThemeBrush("BorderSubtleBrush", Brushes.Gray),
                Background = isSelected
                    ? ResolveThemeBrush("AccentSoftBrush", Brushes.AliceBlue)
                    : ResolveThemeBrush("SurfaceSubtleBrush", Brushes.WhiteSmoke)
            };
            ToolTip.SetTip(swatchButton, $"Marcar texto em {preset.DisplayName.ToLowerInvariant()}");

            string chosenKey = preset.Key;
            swatchButton.Click += (_, _) => ApplyHighlightFromFlyout(chosenKey);
            swatchesWrap.Children.Add(swatchButton);
        }

        // Linha para "Outras cores" via Hex (#RRGGBB)
        var hexLabel = new TextBlock
        {
            Text = "Outra cor (Hex):",
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
            Opacity = 0.85
        };

        string initialHex = TextHighlightPalette.IsValidHexColor(activeColor)
            ? activeColor.ToUpperInvariant()
            : "#A3E635";

        var hexBox = new TextBox
        {
            Text = initialHex,
            PlaceholderText = "#RRGGBB",
            MaxLength = 7,
            Width = 88,
            FontSize = 11.5,
            Padding = new Thickness(7, 4),
            VerticalAlignment = VerticalAlignment.Center,
            IsEnabled = controlsEnabled
        };

        var hexErrorText = new TextBlock
        {
            Text = "Use formato #RRGGBB (ex: #A3E635)",
            FontSize = 10.5,
            Foreground = ResolveThemeBrush("DangerBrush", Brushes.Crimson),
            IsVisible = false
        };

        var applyHexButton = new Button
        {
            Content = "Aplicar",
            Focusable = false,
            IsEnabled = controlsEnabled,
            Padding = new Thickness(10, 4),
            FontSize = 11.5,
            CornerRadius = new CornerRadius(6)
        };
        applyHexButton.Click += (_, _) =>
        {
            string candidate = (hexBox.Text ?? string.Empty).Trim();
            if (!candidate.StartsWith('#') && candidate.Length == 6)
            {
                candidate = "#" + candidate;
            }

            if (TextHighlightPalette.NormalizeColor(candidate) is { } validColor)
            {
                hexErrorText.IsVisible = false;
                ApplyHighlightFromFlyout(validColor);
            }
            else
            {
                hexErrorText.IsVisible = true;
            }
        };

        var customColorRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center
        };
        customColorRow.Children.Add(hexLabel);
        customColorRow.Children.Add(hexBox);
        customColorRow.Children.Add(applyHexButton);

        var clearContent = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 7,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        clearContent.Children.Add(new IconGlyphControl
        {
            IconKey = "x-lg",
            IconType = IconType.BootstrapIcon,
            GlyphSize = 12,
            VerticalAlignment = VerticalAlignment.Center
        });
        clearContent.Children.Add(new TextBlock
        {
            Text = "Remover marca-texto da seleção",
            FontSize = 11.5,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        });

        var clearButton = new Button
        {
            Content = clearContent,
            Focusable = false,
            IsEnabled = controlsEnabled,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(10, 6),
            CornerRadius = new CornerRadius(7),
            Background = ResolveThemeBrush("SurfaceSubtleBrush", Brushes.WhiteSmoke),
            BorderBrush = ResolveThemeBrush("BorderSubtleBrush", Brushes.Gray),
            BorderThickness = new Thickness(1)
        };
        clearButton.Click += (_, _) => ApplyHighlightFromFlyout(null);

        var stack = new StackPanel { Spacing = 8 };
        stack.Children.Add(titleText);
        stack.Children.Add(subtitleText);
        stack.Children.Add(swatchesWrap);
        stack.Children.Add(new Border
        {
            Height = 1,
            Background = ResolveThemeBrush("BorderSubtleBrush", Brushes.Gray)
        });
        stack.Children.Add(customColorRow);
        stack.Children.Add(hexErrorText);
        stack.Children.Add(clearButton);

        return new Border
        {
            Background = ResolveThemeBrush("CardBackgroundBrush", Brushes.White),
            BorderBrush = ResolveThemeBrush("BorderSubtleBrush", Brushes.Gray),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12),
            Child = stack
        };
    }

    private void ApplyHighlightFromFlyout(string? colorKey)
    {
        SelectionSnapshot? snapshot = _pendingHighlightSnapshot ?? CaptureCurrentSelectionSnapshotForHighlight();
        _pendingHighlightSnapshot = null;
        _highlightPaletteFlyout?.Hide();

        if (_attachedViewModel is null)
        {
            return;
        }

        if (colorKey is not null && TextHighlightPalette.NormalizeColor(colorKey) is { } validColor)
        {
            _attachedViewModel.ActiveHighlightColor = validColor;
        }

        if (snapshot is null)
        {
            NoteBlockViewModel fallbackBlock = _attachedViewModel.ActiveBlock is { IsTextEditable: true } active
                ? active
                : (_attachedViewModel.Blocks.FirstOrDefault(b => b.IsTextEditable) ?? _attachedViewModel.Blocks[0]);

            snapshot = new SelectionSnapshot(
                null,
                fallbackBlock,
                fallbackBlock.IsListContainer ? fallbackBlock.ActiveLine ?? fallbackBlock.Lines.FirstOrDefault() : null,
                0,
                0,
                string.Empty,
                fallbackBlock.IsCode);
        }

        ApplyHighlightToBlockRange(snapshot, colorKey, "texto destacado", isToggle: false);
    }

    private void ApplyHighlightToBlockRange(
        SelectionSnapshot snapshot,
        string? colorKey,
        string placeholderText,
        bool isToggle = false)
    {
        if (snapshot.IsCodeBlock || _attachedViewModel is null)
        {
            return;
        }

        string editableText = snapshot.TextBox is { IsVisible: true } visibleBox
            ? (visibleBox.Text ?? string.Empty)
            : (snapshot.Line is not null ? (snapshot.Line.EditableText ?? string.Empty) : (snapshot.Block.EditableText ?? string.Empty));

        IReadOnlyList<TextHighlightSpan> existingSpans = snapshot.Line is not null
            ? snapshot.Line.HighlightSpans
            : snapshot.Block.HighlightSpans;

        int start = Math.Clamp(snapshot.Start, 0, editableText.Length);
        int end = Math.Clamp(snapshot.End, 0, editableText.Length);
        bool hadNonEmptySelection = end > start;
        bool wasPreviouslyHighlighted = InlineMarkupParser.IsEditableRangeHighlighted(existingSpans, editableText, start, end);

        int blkIdx = _attachedViewModel.Blocks.IndexOf(snapshot.Block);
        int lineIdx = snapshot.Line is not null ? snapshot.Block.Lines.IndexOf(snapshot.Line) : -1;
        _attachedViewModel.RecordUndoSnapshot(blkIdx, lineIdx, start, end, snapshot.Block.IsEditing);

        _preferViewModelUndo = true;

        string newEditable = editableText;
        IReadOnlyList<TextHighlightSpan> updatedSpans;
        int targetSpanStart = start;
        int targetSpanEnd = end;

        if (!hadNonEmptySelection && !wasPreviouslyHighlighted)
        {
            string? resolved = TextHighlightPalette.NormalizeColor(colorKey)
                ?? (isToggle ? _attachedViewModel.ActiveHighlightColor : null);
            if (resolved is null)
            {
                return;
            }

            newEditable = string.Concat(editableText.AsSpan(0, start), placeholderText, editableText.AsSpan(start));
            targetSpanStart = start;
            targetSpanEnd = start + placeholderText.Length;
            IReadOnlyList<TextHighlightSpan> shifted = InlineMarkupParser.AdjustHighlightSpansForTextEdit(
                existingSpans,
                editableText,
                newEditable);
            updatedSpans = InlineMarkupParser.ApplyHighlightToSpans(
                shifted,
                newEditable.Length,
                targetSpanStart,
                targetSpanEnd,
                resolved,
                unwrapIfSameColor: false);
        }
        else if (isToggle)
        {
            (updatedSpans, _) = InlineMarkupParser.ToggleHighlightOnSpans(
                existingSpans,
                editableText,
                start,
                end,
                colorKey);
        }
        else
        {
            updatedSpans = InlineMarkupParser.ApplyHighlightToSpans(
                existingSpans,
                editableText.Length,
                start,
                end,
                colorKey,
                unwrapIfSameColor: false);
        }

        ApplyEditableWithSpansUpdate(snapshot.Block, snapshot.Line, newEditable, updatedSpans);

        TextBox? tb = snapshot.TextBox is { IsVisible: true } activeBox
            ? activeBox
            : (snapshot.Line is not null ? FindTextBoxForDataContext(snapshot.Line) : FindTextBoxForBlock(snapshot.Block));

        if (!hadNonEmptySelection && !wasPreviouslyHighlighted)
        {
            _rememberedHighlightTarget = null;
            _attachedViewModel.SetActiveBlock(snapshot.Block, snapshot.Line);
            tb ??= snapshot.Line is not null
                ? FindTextBoxForDataContext(snapshot.Line)
                : FindTextBoxForBlock(snapshot.Block);

            if (tb is not null)
            {
                SyncTextBoxText(tb, newEditable, targetSpanEnd);
                TextBox targetBox = tb;
                Dispatcher.UIThread.Post(() =>
                {
                    _lastFocusedBlockTextBox = targetBox;
                    targetBox.Focus();
                    targetBox.SelectionStart = targetSpanStart;
                    targetBox.SelectionEnd = targetSpanEnd;
                    _capturedSelectionStart = targetSpanStart;
                    _capturedSelectionEnd = targetSpanEnd;
                }, DispatcherPriority.Loaded);
            }

            return;
        }

        // Collapse blue selection without leaving TextBox or altering text so the highlight color
        // renders cleanly in-place (with zero <mark> tags!) and user can keep editing or toggle again.
        if (targetSpanEnd == targetSpanStart)
        {
            // Caret unwrapped enclosing span -> remember where that span lived if identifiable, else clear
            _rememberedHighlightTarget = null;
        }
        else
        {
            string plainPreview = newEditable[targetSpanStart..targetSpanEnd].Replace('\r', ' ').Replace('\n', ' ').Trim();
            if (plainPreview.Length > 34)
            {
                plainPreview = string.Concat(plainPreview.AsSpan(0, 33), "…");
            }

            _rememberedHighlightTarget = new SelectionSnapshot(
                tb,
                snapshot.Block,
                snapshot.Line,
                targetSpanStart,
                targetSpanEnd,
                plainPreview,
                snapshot.IsCodeBlock);
        }

        _capturedSelectionStart = targetSpanEnd;
        _capturedSelectionEnd = targetSpanEnd;

        if (tb is not null && tb.IsVisible)
        {
            TextBox activeTb = tb;
            Dispatcher.UIThread.Post(() =>
            {
                _lastFocusedBlockTextBox = activeTb;
                activeTb.Focus();
                activeTb.CaretIndex = targetSpanEnd;
                activeTb.SelectionStart = targetSpanEnd;
                activeTb.SelectionEnd = targetSpanEnd;
            }, DispatcherPriority.Loaded);
        }
    }

    private IBrush ResolveThemeBrush(string resourceKey, IBrush fallback)
    {
        if (this.TryFindResource(resourceKey, ActualThemeVariant, out object? resource) &&
            resource is IBrush brush)
        {
            return brush;
        }

        return fallback;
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
                string existingLine = activeLine.EditableText ?? string.Empty;
                string updatedLine = existingLine + request.TextToInsert;
                ApplyEditableWithSpansUpdate(request.TargetBlock, activeLine, updatedLine, activeLine.HighlightSpans);
            }
            else
            {
                string existing = request.TargetBlock.EditableText ?? string.Empty;
                request.TargetBlock.SetEditableWithSpansWithoutShortcut(
                    existing + request.TextToInsert,
                    request.TargetBlock.HighlightSpans);
            }

            return;
        }

        string text = tb.Text ?? string.Empty;
        int rawStart = tb.IsFocused ? tb.SelectionStart : _capturedSelectionStart;
        int rawEnd = tb.IsFocused ? tb.SelectionEnd : _capturedSelectionEnd;
        int start = Math.Clamp(Math.Min(rawStart, rawEnd), 0, text.Length);
        int end = Math.Clamp(Math.Max(rawStart, rawEnd), 0, text.Length);

        string updated = string.Concat(text.AsSpan(0, start), request.TextToInsert, text.AsSpan(end));
        IReadOnlyList<TextHighlightSpan> currentSpans = activeLine is not null
            ? activeLine.HighlightSpans
            : request.TargetBlock.HighlightSpans;
        IReadOnlyList<TextHighlightSpan> adjustedSpans = InlineMarkupParser.AdjustHighlightSpansForTextEdit(
            currentSpans,
            text,
            updated);

        if (_attachedViewModel is not null)
        {
            int blkIdx = _attachedViewModel.Blocks.IndexOf(request.TargetBlock);
            int lineIdx = activeLine is not null ? request.TargetBlock.Lines.IndexOf(activeLine) : -1;
            _attachedViewModel.RecordUndoSnapshot(blkIdx, lineIdx, start, end, true);
        }

        _preferViewModelUndo = true;
        ApplyEditableWithSpansUpdate(request.TargetBlock, activeLine, updated, adjustedSpans);
        SyncTextBoxText(tb, updated, start + request.TextToInsert.Length);

        int caretAfter = start + request.TextToInsert.Length;
        Dispatcher.UIThread.Post(() =>
        {
            tb.Focus();
            tb.CaretIndex = caretAfter;
        }, DispatcherPriority.Loaded);
    }

    private static void ApplyEditableWithSpansUpdate(
        NoteBlockViewModel block,
        NoteBlockLineViewModel? line,
        string editable,
        IReadOnlyList<TextHighlightSpan> spans)
    {
        if (line is not null)
        {
            line.SetEditableWithSpans(editable, spans);
            if (ReferenceEquals(line, block.Lines.FirstOrDefault()))
            {
                block.SetEditableWithSpansWithoutShortcut(editable, spans);
            }
            else
            {
                block.NotifyContentModified();
            }
        }
        else
        {
            block.SetEditableWithSpansWithoutShortcut(editable, spans);
        }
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

    private static TextBox? FindTextBoxInHostPanel(Panel? hostPanel)
    {
        if (hostPanel is null)
        {
            return null;
        }

        return hostPanel.Children
            .OfType<TextBox>()
            .FirstOrDefault(tb => tb.Classes.Contains("block-input"));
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
                    bool isSepFallback = child is Border b && !ReferenceEquals(b, HighlightSplitGroup);
                    width = isSepFallback ? 13.0 : 30.0;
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

            bool isSeparator = child is Border borderChild && !ReferenceEquals(borderChild, HighlightSplitGroup);
            metrics.Add((width, isSeparator));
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
            if (children[i] is Button || ReferenceEquals(children[i], HighlightSplitGroup))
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

        _pendingHighlightSnapshot = CaptureCurrentSelectionSnapshotForHighlight();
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
            if (ReferenceEquals(child, HighlightSplitGroup))
            {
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
                AddHighlightOverflowMenuItems();
                continue;
            }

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

            IconGlyphControl? glyph = sourceButton.Content as IconGlyphControl
                ?? (sourceButton.Content as Visual)?.FindDescendantOfType<IconGlyphControl>(true);

            if (glyph is not null)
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

    private void AddHighlightOverflowMenuItems()
    {
        if (ToolbarOverflowItemsPanel is null)
        {
            return;
        }

        string swatchHex = _attachedViewModel?.ActiveHighlightSwatchHex ?? "#FACC15";
        string activeName = _attachedViewModel?.ActiveHighlightDisplayName ?? "Amarelo";

        var toggleGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            ColumnSpacing = 9
        };
        toggleGrid.Children.Add(new IconGlyphControl
        {
            IconKey = "highlighter",
            IconType = IconType.BootstrapIcon,
            GlyphSize = 14,
            Width = 16,
            Height = 16,
            VerticalAlignment = VerticalAlignment.Center
        });
        var toggleLabel = new TextBlock
        {
            Text = $"Marca-texto: Marcar/Desmarcar ({activeName})",
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis
        };
        Grid.SetColumn(toggleLabel, 1);
        toggleGrid.Children.Add(toggleLabel);

        var dot = new Border
        {
            Width = 12,
            Height = 12,
            CornerRadius = new CornerRadius(6),
            Background = Brush.Parse(swatchHex),
            BorderBrush = ResolveThemeBrush("BorderSubtleBrush", Brushes.Gray),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(dot, 2);
        toggleGrid.Children.Add(dot);

        var toggleItem = new Button
        {
            Content = toggleGrid,
            Focusable = false
        };
        toggleItem.Classes.Add("overflow-menu-item");
        toggleItem.Click += (_, _) =>
        {
            OverflowFlyout?.Hide();
            SelectionSnapshot? snap = _pendingHighlightSnapshot ?? CaptureCurrentSelectionSnapshotForHighlight();
            _pendingHighlightSnapshot = null;
            if (snap is not null && _attachedViewModel is not null)
            {
                ApplyHighlightToBlockRange(snap, _attachedViewModel.ActiveHighlightColor, "texto destacado", isToggle: true);
            }
        };
        ToolbarOverflowItemsPanel.Children.Add(toggleItem);

        var colorGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            ColumnSpacing = 9
        };
        colorGrid.Children.Add(new IconGlyphControl
        {
            IconKey = "palette",
            IconType = IconType.BootstrapIcon,
            GlyphSize = 14,
            Width = 16,
            Height = 16,
            VerticalAlignment = VerticalAlignment.Center
        });
        var colorLabel = new TextBlock
        {
            Text = "Marca-texto: Escolher cor...",
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis
        };
        Grid.SetColumn(colorLabel, 1);
        colorGrid.Children.Add(colorLabel);

        var colorItem = new Button
        {
            Content = colorGrid,
            Focusable = false
        };
        colorItem.Classes.Add("overflow-menu-item");
        colorItem.Click += (_, _) =>
        {
            OverflowFlyout?.Hide();
            Control anchor = ToolbarOverflowButton is { IsVisible: true } ? ToolbarOverflowButton : this;
            Dispatcher.UIThread.Post(() => ShowHighlightPaletteFlyout(anchor), DispatcherPriority.Input);
        };
        ToolbarOverflowItemsPanel.Children.Add(colorItem);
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
