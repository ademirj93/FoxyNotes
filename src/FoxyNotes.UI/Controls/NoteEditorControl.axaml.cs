using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FoxyNotes.UI.ViewModels;

namespace FoxyNotes.UI.Controls;

public partial class NoteEditorControl : UserControl
{
    private NoteEditorViewModel? _attachedViewModel;
    private TextBox? _lastFocusedBlockTextBox;
    private int _capturedSelectionStart;
    private int _capturedSelectionEnd;

    public NoteEditorControl()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);
        BlocksItemsControl.AddHandler(
            InputElement.PointerPressedEvent,
            OnBlocksAreaPointerPressed,
            RoutingStrategies.Bubble,
            handledEventsToo: true);
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_attachedViewModel is not null)
        {
            _attachedViewModel.FocusBlockRequested -= OnFocusBlockRequested;
            _attachedViewModel.InlineFormatRequested -= OnInlineFormatRequested;
            _attachedViewModel.TextInsertRequested -= OnTextInsertRequested;
            _attachedViewModel.GetSelectedTextSnapshot = null;
        }

        _attachedViewModel = DataContext as NoteEditorViewModel;
        if (_attachedViewModel is not null)
        {
            _attachedViewModel.FocusBlockRequested += OnFocusBlockRequested;
            _attachedViewModel.InlineFormatRequested += OnInlineFormatRequested;
            _attachedViewModel.TextInsertRequested += OnTextInsertRequested;
            _attachedViewModel.GetSelectedTextSnapshot = GetActiveTextBoxSelectedText;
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

        NoteBlockViewModel? blockVm = (sourceVisual as StyledElement)?.DataContext as NoteBlockViewModel
            ?? sourceVisual.GetVisualAncestors()
                .OfType<Control>()
                .Select(c => c.DataContext)
                .OfType<NoteBlockViewModel>()
                .FirstOrDefault();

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
            _attachedViewModel.SetActiveBlock(blockVm);
            return;
        }

        bool wasEditing = blockVm.IsEditing;
        _attachedViewModel.SetActiveBlock(blockVm);
        if (!wasEditing || _lastFocusedBlockTextBox?.DataContext != blockVm || !_lastFocusedBlockTextBox.IsFocused)
        {
            FocusBlockTextBox(blockVm, blockVm.RawMarkupText?.Length ?? 0, preserveFocusedCaret: false);
        }
    }

    private void OnBlockTextBoxGotFocus(object? sender, FocusChangedEventArgs e)
    {
        if (sender is TextBox tb && tb.DataContext is NoteBlockViewModel blockVm)
        {
            _lastFocusedBlockTextBox = tb;
            _attachedViewModel?.SetActiveBlock(blockVm);
        }
    }

    private void OnBlockTextBoxLostFocus(object? sender, RoutedEventArgs e)
    {
        if (sender is TextBox tb && tb.DataContext is NoteBlockViewModel blockVm)
        {
            _capturedSelectionStart = tb.SelectionStart;
            _capturedSelectionEnd = tb.SelectionEnd;
            _attachedViewModel?.EndEditingIfInactive(blockVm);
        }
    }

    private void OnBlockTextBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (_attachedViewModel is null || sender is not TextBox tb || tb.DataContext is not NoteBlockViewModel blockVm)
        {
            return;
        }

        if (blockVm.IsCode)
        {
            return;
        }

        if (e.Key == Key.Enter && !e.KeyModifiers.HasFlag(KeyModifiers.Shift))
        {
            e.Handled = true;
            _attachedViewModel.SplitBlock(blockVm, tb.CaretIndex);
            return;
        }

        if (e.Key == Key.Back && tb.CaretIndex == 0 && tb.SelectionStart == tb.SelectionEnd)
        {
            e.Handled = true;
            _attachedViewModel.HandleBackspaceAtStart(blockVm);
            return;
        }

        if (e.Key == Key.Up && tb.CaretIndex == 0)
        {
            e.Handled = true;
            _attachedViewModel.MoveFocusRelative(blockVm, -1);
            return;
        }

        if (e.Key == Key.Down && tb.CaretIndex >= (tb.Text?.Length ?? 0))
        {
            e.Handled = true;
            _attachedViewModel.MoveFocusRelative(blockVm, 1);
        }
    }

    private void OnFocusBlockRequested(NoteBlockViewModel targetBlock, int caretIndex) =>
        FocusBlockTextBox(targetBlock, caretIndex, preserveFocusedCaret: false);

    private void FocusBlockTextBox(NoteBlockViewModel targetBlock, int caretIndex, bool preserveFocusedCaret)
    {
        Dispatcher.UIThread.Post(() =>
        {
            TextBox? targetBox = FindTextBoxForBlock(targetBlock);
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
        }, DispatcherPriority.Loaded);
    }

    private void OnInlineFormatRequested(InlineFormatRequest request)
    {
        TextBox? tb = FindTextBoxForBlock(request.TargetBlock);
        if (tb is null)
        {
            string existing = request.TargetBlock.RawMarkupText ?? string.Empty;
            string wrapped = string.IsNullOrEmpty(existing)
                ? $"{request.Prefix}{request.PlaceholderText}{request.Suffix}"
                : $"{request.Prefix}{existing}{request.Suffix}";
            request.TargetBlock.SetRawTextWithoutShortcut(wrapped);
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
        request.TargetBlock.SetRawTextWithoutShortcut(updated);

        Dispatcher.UIThread.Post(() =>
        {
            tb.Focus();
            tb.SelectionStart = newCaretStart;
            tb.SelectionEnd = newCaretEnd;
        }, DispatcherPriority.Loaded);
    }

    private void OnTextInsertRequested(TextInsertRequest request)
    {
        TextBox? tb = FindTextBoxForBlock(request.TargetBlock);
        if (tb is null)
        {
            string existing = request.TargetBlock.RawMarkupText ?? string.Empty;
            request.TargetBlock.SetRawTextWithoutShortcut(existing + request.TextToInsert);
            return;
        }

        string text = tb.Text ?? string.Empty;
        int rawStart = tb.IsFocused ? tb.SelectionStart : _capturedSelectionStart;
        int rawEnd = tb.IsFocused ? tb.SelectionEnd : _capturedSelectionEnd;
        int start = Math.Clamp(Math.Min(rawStart, rawEnd), 0, text.Length);
        int end = Math.Clamp(Math.Max(rawStart, rawEnd), 0, text.Length);

        string updated = string.Concat(text.AsSpan(0, start), request.TextToInsert, text.AsSpan(end));
        request.TargetBlock.SetRawTextWithoutShortcut(updated);

        int caretAfter = start + request.TextToInsert.Length;
        Dispatcher.UIThread.Post(() =>
        {
            tb.Focus();
            tb.CaretIndex = caretAfter;
        }, DispatcherPriority.Loaded);
    }

    private TextBox? FindTextBoxForBlock(NoteBlockViewModel block)
    {
        foreach (Visual visual in BlocksItemsControl.GetVisualDescendants())
        {
            if (visual is TextBox tb && tb.DataContext == block && tb.Classes.Contains("block-input"))
            {
                return tb;
            }
        }

        return null;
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
