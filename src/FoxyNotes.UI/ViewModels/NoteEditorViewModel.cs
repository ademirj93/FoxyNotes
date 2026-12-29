using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FoxyNotes.Application.Abstractions;
using FoxyNotes.Application.Models;
using FoxyNotes.Application.Services;
using FoxyNotes.Domain.Common;
using FoxyNotes.Domain.Documents;
using FoxyNotes.Domain.Entities;
using FoxyNotes.UI.Services;
using Microsoft.Extensions.DependencyInjection;

namespace FoxyNotes.UI.ViewModels;

public sealed record InlineFormatRequest(
    NoteBlockViewModel TargetBlock,
    string Prefix,
    string Suffix,
    string PlaceholderText);

public sealed record HighlightFormatRequest(
    NoteBlockViewModel TargetBlock,
    string? ColorKey,
    string PlaceholderText,
    bool IsToggle = false);

public sealed record TextInsertRequest(
    NoteBlockViewModel TargetBlock,
    string TextToInsert);

public sealed record FileInputRequest(
    string FileName,
    Func<Task<Stream>> OpenStreamAsync);

public sealed record DigitalNotebookViewSlot(NoteEditorViewModel Editor);

public sealed partial class NoteEditorViewModel : ViewModelBase
{
    private const int MaxUndoHistory = 80;

    private sealed record EditorUndoSnapshot(
        string Title,
        string DocumentJson,
        int ActiveBlockIndex,
        int ActiveLineIndex,
        int SelectionStart,
        int SelectionEnd,
        bool RestoreEditing);

    private readonly IServiceScopeFactory? _scopeFactory;
    private readonly IFileLauncher? _fileLauncher;
    private readonly IPdfPageRenderer? _pdfRenderer;
    private readonly List<EditorUndoSnapshot> _undoStack = [];
    private readonly List<EditorUndoSnapshot> _redoStack = [];
    private readonly Dictionary<Guid, AttachmentDto> _knownAttachments = [];
    private EditorUndoSnapshot? _pendingTypingBaseline;
    private bool _isApplyingUndoRedo;
    private DigitalNotebookViewSlot? _digitalNotebookSlot;
    private NoteDocumentKind _documentKind = NoteDocumentKind.Standard;
    private bool _isLoading;

    public NoteEditorViewModel(
        IServiceScopeFactory? scopeFactory = null,
        IFileLauncher? fileLauncher = null,
        IPdfPageRenderer? pdfRenderer = null)
    {
        _scopeFactory = scopeFactory;
        _fileLauncher = fileLauncher;
        _pdfRenderer = pdfRenderer;
        Blocks.CollectionChanged += (_, _) => NotifyDigitalNotebookStateChanged();
    }

    public ObservableCollection<NoteBlockViewModel> Blocks { get; } = [];
    public ObservableCollection<NoteTagChipViewModel> Tags { get; } = [];

    [ObservableProperty]
    private Guid? _noteId;

    [ObservableProperty]
    private Guid _notebookId;

    [ObservableProperty]
    private string _title = string.Empty;

    [ObservableProperty]
    private string _iconKey = "📝";

    [ObservableProperty]
    private IconType _iconType = IconType.Emoji;

    [ObservableProperty]
    private string _notebookName = string.Empty;

    [ObservableProperty]
    private string _notebookColorHex = "#6366F1";

    [ObservableProperty]
    private DateTimeOffset _updatedAt;

    [ObservableProperty]
    private bool _isFavorite;

    [ObservableProperty]
    private bool _isArchived;

    [ObservableProperty]
    private bool _isPinned;

    [ObservableProperty]
    private string _autoSaveStatusText = "Pronto";

    [ObservableProperty]
    private string? _attachmentErrorMessage;

    [ObservableProperty]
    private NoteBlockViewModel? _activeBlock;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveHighlightSwatchHex))]
    [NotifyPropertyChangedFor(nameof(ActiveHighlightDisplayName))]
    private string _activeHighlightColor = TextHighlightPalette.DefaultColorKey;

    public string ActiveHighlightSwatchHex => TextHighlightPalette.GetSwatchHex(ActiveHighlightColor);
    public string ActiveHighlightDisplayName => TextHighlightPalette.GetDisplayName(ActiveHighlightColor);

    public bool HasAttachmentError => !string.IsNullOrWhiteSpace(AttachmentErrorMessage);
    public bool IsDigitalNotebook => _documentKind == NoteDocumentKind.DigitalNotebook;
    public bool IsWhiteboardOnlyNote => IsDigitalNotebook;
    public DigitalNotebookViewSlot? DigitalNotebookSlot =>
        IsDigitalNotebook ? (_digitalNotebookSlot ??= new DigitalNotebookViewSlot(this)) : null;
    public NoteBlockViewModel? PrimaryCanvasBlock =>
        IsDigitalNotebook && Blocks.Count > 0 ? Blocks[0] : null;

    public bool CanUndo => _undoStack.Count > 0;
    public bool CanRedo => _redoStack.Count > 0;

    public Func<Task<IconSelectionResult?>>? RequestPickNoteIconAsync { get; set; }
    public Func<Task<IconSelectionResult?>>? RequestPickEmojiForTextAsync { get; set; }
    public Func<string, Task<LinkDialogResult?>>? RequestLinkDialogAsync { get; set; }
    public Func<bool, Task<IReadOnlyList<FileInputRequest>>>? RequestPickFilesAsync { get; set; }
    public Func<Task<IReadOnlyList<FileInputRequest>>>? RequestPickPdfFilesAsync { get; set; }
    public Func<string?>? GetSelectedTextSnapshot { get; set; }
    public Func<(int BlockIndex, int LineIndex, int SelStart, int SelEnd, bool IsEditing)?>? GetSelectionStateForUndo { get; set; }

    public event Action? DocumentModified;
    public event Action<string, IconType>? NoteIconChanged;
    public event Action<Guid>? TagRemoveRequested;
    public event Action<NoteBlockViewModel, int>? FocusBlockRequested;
    public event Action<NoteBlockLineViewModel, int>? FocusLineRequested;
    public event Action<NoteBlockViewModel>? ShortcutAppliedRequested;
    public event Action<InlineFormatRequest>? InlineFormatRequested;
    public event Action<HighlightFormatRequest>? HighlightFormatRequested;
    public event Action<TextInsertRequest>? TextInsertRequested;
    public event Action<int, int, int, int, bool>? RestoreEditorStateRequested;

    partial void OnAttachmentErrorMessageChanged(string? value) =>
        OnPropertyChanged(nameof(HasAttachmentError));

    public void LoadNote(NoteDetailDto detail, IReadOnlyList<AttachmentDto>? attachments = null)
    {
        _isLoading = true;
        try
        {
            _undoStack.Clear();
            _redoStack.Clear();
            _pendingTypingBaseline = null;
            _knownAttachments.Clear();
            if (attachments is not null)
            {
                foreach (AttachmentDto dto in attachments)
                {
                    _knownAttachments[dto.Id] = dto;
                }
            }
            AttachmentErrorMessage = null;
            NoteId = detail.Id;
            NotebookId = detail.NotebookId;
            Title = detail.Title;
            IconKey = detail.IconKey;
            IconType = detail.IconType;
            NotebookName = detail.NotebookName;
            NotebookColorHex = detail.NotebookColorHex;
            UpdatedAt = detail.UpdatedAt;
            IsFavorite = detail.IsFavorite;
            IsArchived = detail.IsArchived;
            IsPinned = detail.IsPinned;
            AutoSaveStatusText = "Salvo automaticamente";

            Tags.Clear();
            foreach (TagSummaryDto tag in detail.Tags)
            {
                Tags.Add(new NoteTagChipViewModel(tag, RemoveTagCommand));
            }

            UnsubscribeAndDisposeBlocks();
            Blocks.Clear();

            _documentKind = detail.Document.Kind == NoteDocumentKind.DigitalNotebook ||
                            (detail.Document.Blocks.Count == 1 &&
                             detail.Document.Blocks[0].Type == NoteBlockType.InkCanvas &&
                             (detail.Document.Blocks[0].Ink?.CanvasHeight ?? 0) >= 700.0)
                ? NoteDocumentKind.DigitalNotebook
                : NoteDocumentKind.Standard;

            Dictionary<Guid, AttachmentDto> attachmentLookup = attachments?.ToDictionary(a => a.Id) ?? [];

            IReadOnlyList<NoteBlock> sourceBlocks = detail.Document.Blocks.Count > 0
                ? detail.Document.Blocks
                : _documentKind == NoteDocumentKind.DigitalNotebook
                    ? [NoteBlock.InkCanvas(InkCanvasData.CreateWhiteboardCanvas())]
                    : [NoteBlock.Paragraph()];

            foreach (NoteBlock block in sourceBlocks)
            {
                NoteBlockViewModel vm = CreateBlockViewModel(block);
                if (block.AttachmentId.HasValue && attachmentLookup.TryGetValue(block.AttachmentId.Value, out AttachmentDto? att))
                {
                    vm.AttachMetadata(att);
                }

                Blocks.Add(vm);
            }

            RecomputeListIndices();
            NotifyDigitalNotebookStateChanged();
            ActiveBlock = Blocks.FirstOrDefault(b => b.IsTextEditable);
            NotifyUndoRedoChanged();
        }
        finally
        {
            _isLoading = false;
        }
    }

    public void Clear()
    {
        _isLoading = true;
        try
        {
            _undoStack.Clear();
            _redoStack.Clear();
            _pendingTypingBaseline = null;
            _knownAttachments.Clear();
            UnsubscribeAndDisposeBlocks();
            Blocks.Clear();
            Tags.Clear();
            _documentKind = NoteDocumentKind.Standard;
            NotifyDigitalNotebookStateChanged();
            AttachmentErrorMessage = null;
            NoteId = null;
            ActiveBlock = null;
            Title = string.Empty;
            NotifyUndoRedoChanged();
        }
        finally
        {
            _isLoading = false;
        }
    }

    public NoteDocument BuildDocument()
    {
        if (Blocks.Count == 0)
        {
            return _documentKind == NoteDocumentKind.DigitalNotebook
                ? NoteDocument.Whiteboard()
                : NoteDocument.Empty();
        }

        List<NoteBlock> domainBlocks = Blocks.Select(b => b.ToDomainBlock()).ToList();
        return new NoteDocument(NoteDocument.CurrentSchemaVersion, domainBlocks, _documentKind);
    }

    private void NotifyDigitalNotebookStateChanged()
    {
        OnPropertyChanged(nameof(IsDigitalNotebook));
        OnPropertyChanged(nameof(IsWhiteboardOnlyNote));
        OnPropertyChanged(nameof(DigitalNotebookSlot));
        OnPropertyChanged(nameof(PrimaryCanvasBlock));
    }

    public Task AttachFilesAsync(IReadOnlyList<FileInputRequest> files, CancellationToken ct = default) =>
        AttachFilesInternalAsync(files, importPdfAsAnnotatable: false, ct);

    public Task ImportPdfFilesAsync(IReadOnlyList<FileInputRequest> files, CancellationToken ct = default) =>
        AttachFilesInternalAsync(files, importPdfAsAnnotatable: true, ct);

    private async Task AttachFilesInternalAsync(
        IReadOnlyList<FileInputRequest> files,
        bool importPdfAsAnnotatable,
        CancellationToken ct = default)
    {
        if (!NoteId.HasValue || _scopeFactory is null || files.Count == 0)
        {
            return;
        }

        AttachmentErrorMessage = null;
        bool addedAny = false;

        foreach (FileInputRequest file in files)
        {
            try
            {
                await using Stream stream = await file.OpenStreamAsync().ConfigureAwait(false);
                await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
                IAttachmentService attachmentService = scope.ServiceProvider.GetRequiredService<IAttachmentService>();
                AttachmentDto created = await attachmentService
                    .AddAttachmentAsync(NoteId.Value, file.FileName, stream, ct)
                    .ConfigureAwait(false);

                if (!addedAny)
                {
                    RecordUndoSnapshot();
                }

                _knownAttachments[created.Id] = created;
                bool isPdf = created.OriginalFileName.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase);
                NoteBlock domainBlock = created.Kind == AttachmentKind.Image
                    ? NoteBlock.Image(created.Id, created.OriginalFileName)
                    : importPdfAsAnnotatable && isPdf
                        ? NoteBlock.PdfDocument(created.Id, created.OriginalFileName)
                        : NoteBlock.Attachment(created.Id, created.OriginalFileName);

                NoteBlockViewModel blockVm = CreateBlockViewModel(domainBlock);
                blockVm.AttachMetadata(created);

                int insertIndex = ActiveBlock is not null ? Blocks.IndexOf(ActiveBlock) + 1 : Blocks.Count;
                insertIndex = Math.Clamp(insertIndex, 0, Blocks.Count);
                Blocks.Insert(insertIndex, blockVm);
                ActiveBlock = blockVm;
                addedAny = true;
            }
            catch (DomainException ex)
            {
                AttachmentErrorMessage = $"{file.FileName}: {ex.Message}";
            }
            catch (Exception)
            {
                AttachmentErrorMessage = $"Não foi possível anexar '{file.FileName}'.";
            }
        }

        if (addedAny)
        {
            // Keep a trailing paragraph after newly added media/file blocks so user can continue writing seamlessly
            if (Blocks.Count == 0 || !Blocks[^1].IsTextEditable)
            {
                Blocks.Add(CreateBlockViewModel(NoteBlock.Paragraph()));
            }

            RecomputeListIndices();
            RaiseModified();
        }
    }

    public void BeginTypingBaseline()
    {
        if (_isLoading || _isApplyingUndoRedo || !NoteId.HasValue)
        {
            return;
        }

        _pendingTypingBaseline ??= CaptureUndoSnapshot();
    }

    public void RecordUndoSnapshot(
        int? overrideBlockIndex = null,
        int? overrideLineIndex = null,
        int? overrideSelectionStart = null,
        int? overrideSelectionEnd = null,
        bool? overrideRestoreEditing = null)
    {
        if (_isLoading || _isApplyingUndoRedo || !NoteId.HasValue)
        {
            return;
        }

        FlushPendingTypingBaseline();

        EditorUndoSnapshot snapshot = CaptureUndoSnapshot(
            overrideBlockIndex,
            overrideLineIndex,
            overrideSelectionStart,
            overrideSelectionEnd,
            overrideRestoreEditing);

        PushUndoSnapshot(snapshot);
        _redoStack.Clear();
        NotifyUndoRedoChanged();
    }

    [RelayCommand(CanExecute = nameof(CanUndo))]
    private void Undo() => TryUndo();

    public bool TryUndo()
    {
        if (_isLoading || !NoteId.HasValue || _undoStack.Count == 0)
        {
            return false;
        }

        EditorUndoSnapshot current = CaptureUndoSnapshot();
        while (_undoStack.Count > 0)
        {
            EditorUndoSnapshot target = _undoStack[^1];
            _undoStack.RemoveAt(_undoStack.Count - 1);

            if (AreSnapshotsEquivalent(target, current))
            {
                continue;
            }

            _redoStack.Add(current);
            if (_redoStack.Count > MaxUndoHistory)
            {
                _redoStack.RemoveAt(0);
            }

            RestoreSnapshot(target);
            NotifyUndoRedoChanged();
            return true;
        }

        _pendingTypingBaseline = null;
        NotifyUndoRedoChanged();
        return false;
    }

    [RelayCommand(CanExecute = nameof(CanRedo))]
    private void Redo() => TryRedo();

    public bool TryRedo()
    {
        if (_isLoading || !NoteId.HasValue || _redoStack.Count == 0)
        {
            return false;
        }

        EditorUndoSnapshot current = CaptureUndoSnapshot();
        while (_redoStack.Count > 0)
        {
            EditorUndoSnapshot target = _redoStack[^1];
            _redoStack.RemoveAt(_redoStack.Count - 1);

            if (AreSnapshotsEquivalent(target, current))
            {
                continue;
            }

            PushUndoSnapshot(current);
            RestoreSnapshot(target);
            NotifyUndoRedoChanged();
            return true;
        }

        NotifyUndoRedoChanged();
        return false;
    }

    private void FlushPendingTypingBaseline()
    {
        if (_pendingTypingBaseline is { } baseline)
        {
            _pendingTypingBaseline = null;
            PushUndoSnapshot(baseline);
        }
    }

    private void PushUndoSnapshot(EditorUndoSnapshot snapshot)
    {
        if (_undoStack.Count > 0 && AreSnapshotsEquivalent(_undoStack[^1], snapshot))
        {
            return;
        }

        _undoStack.Add(snapshot);
        if (_undoStack.Count > MaxUndoHistory)
        {
            _undoStack.RemoveAt(0);
        }
    }

    private EditorUndoSnapshot CaptureUndoSnapshot(
        int? overrideBlockIndex = null,
        int? overrideLineIndex = null,
        int? overrideSelectionStart = null,
        int? overrideSelectionEnd = null,
        bool? overrideRestoreEditing = null)
    {
        (int BlockIndex, int LineIndex, int SelStart, int SelEnd, bool IsEditing)? uiState =
            GetSelectionStateForUndo?.Invoke();

        int blockIdx = overrideBlockIndex ?? uiState?.BlockIndex ?? (ActiveBlock is not null ? Blocks.IndexOf(ActiveBlock) : -1);
        int lineIdx = overrideLineIndex ?? uiState?.LineIndex ?? -1;
        if (lineIdx < 0 && blockIdx >= 0 && blockIdx < Blocks.Count && Blocks[blockIdx].IsListContainer)
        {
            NoteBlockViewModel blk = Blocks[blockIdx];
            lineIdx = blk.ActiveLine is not null ? blk.Lines.IndexOf(blk.ActiveLine) : 0;
        }

        int selStart = overrideSelectionStart ?? uiState?.SelStart ?? 0;
        int selEnd = overrideSelectionEnd ?? uiState?.SelEnd ?? selStart;
        bool restoreEditing = overrideRestoreEditing ?? uiState?.IsEditing ?? (ActiveBlock?.IsEditing == true);

        return new EditorUndoSnapshot(
            Title,
            BuildDocument().ToJson(),
            blockIdx,
            lineIdx,
            selStart,
            selEnd,
            restoreEditing);
    }

    private void RestoreSnapshot(EditorUndoSnapshot snapshot)
    {
        _isApplyingUndoRedo = true;
        try
        {
            _pendingTypingBaseline = null;
            Title = snapshot.Title;
            NoteDocument restoredDoc = NoteDocument.FromJson(snapshot.DocumentJson);
            _documentKind = restoredDoc.Kind;

            UnsubscribeAndDisposeBlocks();
            Blocks.Clear();

            IReadOnlyList<NoteBlock> sourceBlocks = restoredDoc.Blocks.Count > 0
                ? restoredDoc.Blocks
                : (_documentKind == NoteDocumentKind.DigitalNotebook
                    ? [NoteBlock.InkCanvas(InkCanvasData.CreateWhiteboardCanvas())]
                    : [NoteBlock.Paragraph()]);

            foreach (NoteBlock block in sourceBlocks)
            {
                NoteBlockViewModel vm = CreateBlockViewModel(block);
                if (block.AttachmentId.HasValue && _knownAttachments.TryGetValue(block.AttachmentId.Value, out AttachmentDto? att))
                {
                    vm.AttachMetadata(att);
                }

                Blocks.Add(vm);
            }

            RecomputeListIndices();
            NotifyDigitalNotebookStateChanged();

            int clampedBlockIdx = Blocks.Count > 0 && snapshot.ActiveBlockIndex >= 0
                ? Math.Clamp(snapshot.ActiveBlockIndex, 0, Blocks.Count - 1)
                : (Blocks.Count > 0 ? 0 : -1);

            int restoredLineIdx = -1;
            if (clampedBlockIdx >= 0 && Blocks[clampedBlockIdx].IsTextEditable)
            {
                NoteBlockViewModel targetBlock = Blocks[clampedBlockIdx];
                NoteBlockLineViewModel? targetLine = null;
                if (targetBlock.IsListContainer && targetBlock.Lines.Count > 0)
                {
                    restoredLineIdx = snapshot.ActiveLineIndex >= 0
                        ? Math.Clamp(snapshot.ActiveLineIndex, 0, targetBlock.Lines.Count - 1)
                        : 0;
                    targetLine = targetBlock.Lines[restoredLineIdx];
                }

                if (snapshot.RestoreEditing)
                {
                    SetActiveBlock(targetBlock, targetLine);
                }
                else
                {
                    ActiveBlock = targetBlock;
                    targetBlock.ActiveLine = targetLine ?? targetBlock.Lines.FirstOrDefault();
                    targetBlock.IsEditing = false;
                }
            }
            else
            {
                ActiveBlock = Blocks.FirstOrDefault(b => b.IsTextEditable);
            }

            AutoSaveStatusText = "Editando...";
            DocumentModified?.Invoke();
            RestoreEditorStateRequested?.Invoke(
                clampedBlockIdx,
                restoredLineIdx,
                snapshot.SelectionStart,
                snapshot.SelectionEnd,
                snapshot.RestoreEditing);
        }
        finally
        {
            _isApplyingUndoRedo = false;
        }
    }

    private static bool AreSnapshotsEquivalent(EditorUndoSnapshot a, EditorUndoSnapshot b) =>
        string.Equals(a.Title, b.Title, StringComparison.Ordinal) &&
        string.Equals(a.DocumentJson, b.DocumentJson, StringComparison.Ordinal);

    private void NotifyUndoRedoChanged()
    {
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
        UndoCommand.NotifyCanExecuteChanged();
        RedoCommand.NotifyCanExecuteChanged();
    }

    partial void OnTitleChanged(string value)
    {
        if (!_isLoading && !_isApplyingUndoRedo && NoteId.HasValue)
        {
            RaiseModified();
        }
    }

    public void SetActiveBlock(NoteBlockViewModel? block, NoteBlockLineViewModel? preferredLine = null)
    {
        if (ActiveBlock is not null && ActiveBlock != block)
        {
            ActiveBlock.IsEditing = false;
        }

        ActiveBlock = block;
        if (block is null || !block.IsTextEditable)
        {
            return;
        }

        if (block.IsListContainer && block.Lines.Count > 0)
        {
            NoteBlockLineViewModel targetLine = preferredLine is not null && block.Lines.Contains(preferredLine)
                ? preferredLine
                : (block.ActiveLine is not null && block.Lines.Contains(block.ActiveLine)
                    ? block.ActiveLine
                    : block.Lines[0]);

            foreach (NoteBlockLineViewModel l in block.Lines)
            {
                l.IsEditing = ReferenceEquals(l, targetLine);
            }

            block.ActiveLine = targetLine;
            block.IsEditing = true;
            return;
        }

        if (!block.IsEditing)
        {
            block.IsEditing = true;
        }
    }

    public void FocusFirstEditableBlock()
    {
        NoteBlockViewModel? first = Blocks.FirstOrDefault(b => b.IsTextEditable);
        if (first is null)
        {
            return;
        }

        SetActiveBlock(first);
        if (first.IsListContainer && first.ActiveLine is not null)
        {
            FocusLineRequested?.Invoke(first.ActiveLine, first.ActiveLine.EditableText?.Length ?? 0);
        }
        else
        {
            FocusBlockRequested?.Invoke(first, first.EditableText?.Length ?? 0);
        }
    }

    public void EndEditingIfInactive(NoteBlockViewModel block, NoteBlockLineViewModel? line = null)
    {
        if (line is not null)
        {
            if (!block.IsListContainer)
            {
                return;
            }

            line.IsEditing = false;
            if (!block.Lines.Any(l => l.IsEditing) && ActiveBlock == block)
            {
                block.IsEditing = false;
            }
            return;
        }

        if (block.IsListContainer)
        {
            return;
        }

        if (ActiveBlock == block)
        {
            block.IsEditing = false;
        }
    }

    public void SplitBlock(NoteBlockViewModel block, int caretIndex, NoteBlockLineViewModel? line = null)
    {
        int index = Blocks.IndexOf(block);
        if (index < 0)
        {
            return;
        }

        RecordUndoSnapshot();

        if (block.IsListContainer && block.Lines.Count > 1)
        {
            NoteBlockLineViewModel targetLine = line is not null && block.Lines.Contains(line)
                ? line
                : (block.ActiveLine is not null && block.Lines.Contains(block.ActiveLine)
                    ? block.ActiveLine
                    : block.Lines[^1]);

            int lineIndex = block.Lines.IndexOf(targetLine);
            string lineEditable = targetLine.EditableText ?? string.Empty;

            if (lineIndex == block.Lines.Count - 1 && string.IsNullOrEmpty(lineEditable))
            {
                block.Lines.RemoveAt(lineIndex);
                NoteBlockViewModel trailingParagraph = CreateBlockViewModel(NoteBlock.Paragraph());
                Blocks.Insert(index + 1, trailingParagraph);
                RecomputeListIndices();
                SetActiveBlock(trailingParagraph);
                FocusBlockRequested?.Invoke(trailingParagraph, 0);
                RaiseModified();
                return;
            }

            (string lineBefore, string lineAfter) = InlineMarkupParser.SplitEditableAtIndex(
                lineEditable,
                targetLine.HighlightSpans,
                caretIndex);
            targetLine.SetRawTextSilent(lineBefore);

            var movedItems = new List<NoteBlockItem>();
            for (int i = lineIndex + 1; i < block.Lines.Count; i++)
            {
                movedItems.Add(block.Lines[i].ToBlockItem());
            }

            while (block.Lines.Count > lineIndex + 1)
            {
                block.Lines.RemoveAt(block.Lines.Count - 1);
            }

            IReadOnlyList<NoteBlockItem>? extraItems = movedItems.Count > 0 ? movedItems : null;
            NoteBlockViewModel splitNextBlock = CreateBlockViewModel(new NoteBlock(
                Guid.CreateVersion7(),
                block.BlockType,
                InlineMarkupParser.Parse(lineAfter),
                IsChecked: false,
                ExtraItems: extraItems));

            Blocks.Insert(index + 1, splitNextBlock);
            RecomputeListIndices();
            SetActiveBlock(splitNextBlock, splitNextBlock.Lines.FirstOrDefault());
            if (splitNextBlock.Lines.Count > 0)
            {
                FocusLineRequested?.Invoke(splitNextBlock.Lines[0], 0);
            }
            else
            {
                FocusBlockRequested?.Invoke(splitNextBlock, 0);
            }
            RaiseModified();
            return;
        }

        string editable = block.EditableText ?? string.Empty;

        if (string.IsNullOrEmpty(editable) &&
            block.BlockType is NoteBlockType.BulletedList or NoteBlockType.NumberedList or NoteBlockType.Checklist or NoteBlockType.Quote)
        {
            block.BlockType = NoteBlockType.Paragraph;
            RecomputeListIndices();
            FocusBlockRequested?.Invoke(block, 0);
            return;
        }

        (string before, string after) = InlineMarkupParser.SplitEditableAtIndex(
            editable,
            block.HighlightSpans,
            caretIndex);

        block.SetRawTextWithoutShortcut(before);

        NoteBlockType nextType = block.BlockType switch
        {
            NoteBlockType.BulletedList => NoteBlockType.BulletedList,
            NoteBlockType.NumberedList => NoteBlockType.NumberedList,
            NoteBlockType.Checklist => NoteBlockType.Checklist,
            _ => NoteBlockType.Paragraph
        };

        NoteBlockViewModel nextBlock = CreateBlockViewModel(
            new NoteBlock(Guid.CreateVersion7(), nextType, InlineMarkupParser.Parse(after)));

        Blocks.Insert(index + 1, nextBlock);
        RecomputeListIndices();
        SetActiveBlock(nextBlock);
        if (nextBlock.IsListContainer && nextBlock.Lines.Count > 0)
        {
            FocusLineRequested?.Invoke(nextBlock.Lines[0], 0);
        }
        else
        {
            FocusBlockRequested?.Invoke(nextBlock, 0);
        }
        RaiseModified();
    }

    public int ApplySoftLineBreak(NoteBlockViewModel block, int selectionStart, int selectionEnd) =>
        ApplySoftLineBreak(block, block.ActiveLine, selectionStart, selectionEnd);

    public int ApplySoftLineBreak(
        NoteBlockViewModel block,
        NoteBlockLineViewModel? line,
        int selectionStart,
        int selectionEnd)
    {
        if (!block.IsTextEditable || block.IsCode || !Blocks.Contains(block))
        {
            return Math.Max(0, selectionStart);
        }

        RecordUndoSnapshot();

        if (block.IsListContainer && block.Lines.Count > 0)
        {
            NoteBlockLineViewModel targetLine = line is not null && block.Lines.Contains(line)
                ? line
                : (block.ActiveLine is not null && block.Lines.Contains(block.ActiveLine)
                    ? block.ActiveLine
                    : block.Lines[^1]);

            int lineIndex = block.Lines.IndexOf(targetLine);
            string lineEditable = targetLine.EditableText ?? string.Empty;
            int lineStart = Math.Clamp(Math.Min(selectionStart, selectionEnd), 0, lineEditable.Length);
            int lineEnd = Math.Clamp(Math.Max(selectionStart, selectionEnd), 0, lineEditable.Length);

            (string before, _) = InlineMarkupParser.SplitEditableAtIndex(
                lineEditable,
                targetLine.HighlightSpans,
                lineStart);
            (_, string after) = InlineMarkupParser.SplitEditableAtIndex(
                lineEditable,
                targetLine.HighlightSpans,
                lineEnd);

            targetLine.SetRawTextSilent(before);
            if (lineIndex == 0)
            {
                block.SetRawTextWithoutShortcut(before);
            }

            var newLine = new NoteBlockLineViewModel(
                Guid.CreateVersion7(),
                block,
                InlineMarkupParser.Parse(after),
                isChecked: false);

            block.Lines.Insert(lineIndex + 1, newLine);
            RecomputeListIndices();
            SetActiveBlock(block, newLine);
            FocusLineRequested?.Invoke(newLine, 0);
            RaiseModified();
            return -1;
        }

        string text = block.EditableText ?? string.Empty;
        int start = Math.Clamp(Math.Min(selectionStart, selectionEnd), 0, text.Length);
        int end = Math.Clamp(Math.Max(selectionStart, selectionEnd), 0, text.Length);

        string updatedEditable = string.Concat(text.AsSpan(0, start), "\n", text.AsSpan(end));
        IReadOnlyList<TextHighlightSpan> updatedSpans = InlineMarkupParser.AdjustHighlightSpansForTextEdit(
            block.HighlightSpans,
            text,
            updatedEditable);
        block.SetEditableWithSpansWithoutShortcut(updatedEditable, updatedSpans);
        SetActiveBlock(block);
        RaiseModified();
        return start + 1;
    }

    public void HandleLineBackspaceAtStart(NoteBlockViewModel block, NoteBlockLineViewModel line)
    {
        int lineIdx = block.Lines.IndexOf(line);
        if (lineIdx <= 0)
        {
            HandleBackspaceAtStart(block);
            return;
        }

        RecordUndoSnapshot();

        NoteBlockLineViewModel prevLine = block.Lines[lineIdx - 1];
        string prevRaw = prevLine.RawMarkupText ?? string.Empty;
        string currentRaw = line.RawMarkupText ?? string.Empty;
        int joinCaret = prevLine.EditableText?.Length ?? 0;

        if (!string.IsNullOrEmpty(currentRaw))
        {
            string joined = prevRaw + currentRaw;
            prevLine.SetRawTextSilent(joined);
            if (lineIdx - 1 == 0)
            {
                block.SetRawTextWithoutShortcut(joined);
            }
        }

        block.Lines.RemoveAt(lineIdx);
        RecomputeListIndices();
        SetActiveBlock(block, prevLine);
        FocusLineRequested?.Invoke(prevLine, joinCaret);
        RaiseModified();
    }

    public void MoveLineFocusRelative(NoteBlockViewModel block, NoteBlockLineViewModel line, int delta)
    {
        int lineIdx = block.Lines.IndexOf(line);
        int nextLineIdx = lineIdx + delta;
        if (nextLineIdx >= 0 && nextLineIdx < block.Lines.Count)
        {
            NoteBlockLineViewModel targetLine = block.Lines[nextLineIdx];
            SetActiveBlock(block, targetLine);
            FocusLineRequested?.Invoke(targetLine, delta < 0 ? (targetLine.EditableText?.Length ?? 0) : 0);
            return;
        }

        MoveFocusRelative(block, delta);
    }

    public void HandleBackspaceAtStart(NoteBlockViewModel block)
    {
        if (block.BlockType is NoteBlockType.Heading1 or NoteBlockType.Heading2 or NoteBlockType.Heading3
            or NoteBlockType.BulletedList or NoteBlockType.NumberedList or NoteBlockType.Checklist or NoteBlockType.Quote or NoteBlockType.Code)
        {
            RecordUndoSnapshot();
            block.BlockType = NoteBlockType.Paragraph;
            RecomputeListIndices();
            FocusBlockRequested?.Invoke(block, 0);
            return;
        }

        int index = Blocks.IndexOf(block);
        if (index <= 0)
        {
            return;
        }

        RecordUndoSnapshot();

        NoteBlockViewModel previous = Blocks[index - 1];
        if (!previous.IsTextEditable)
        {
            RemoveBlock(block, recordUndo: false);
            return;
        }

        string currentRaw = block.RawMarkupText ?? string.Empty;
        string prevRaw = previous.RawMarkupText ?? string.Empty;
        int targetCaret = previous.EditableText?.Length ?? 0;

        if (!string.IsNullOrEmpty(currentRaw))
        {
            previous.SetRawTextWithoutShortcut(prevRaw + currentRaw);
        }

        RemoveBlock(block, recordUndo: false);
        SetActiveBlock(previous);
        FocusBlockRequested?.Invoke(previous, targetCaret);
    }

    public void MoveFocusRelative(NoteBlockViewModel current, int delta)
    {
        int index = Blocks.IndexOf(current);
        int targetIndex = index + delta;
        while (targetIndex >= 0 && targetIndex < Blocks.Count && !Blocks[targetIndex].IsTextEditable)
        {
            targetIndex += delta;
        }

        if (targetIndex >= 0 && targetIndex < Blocks.Count)
        {
            NoteBlockViewModel target = Blocks[targetIndex];
            NoteBlockLineViewModel? preferred = target.IsListContainer && target.Lines.Count > 0
                ? (delta < 0 ? target.Lines[^1] : target.Lines[0])
                : null;
            FocusTargetBlock(target, atEnd: delta < 0, preferredLine: preferred);
        }
    }

    private void FocusTargetBlock(NoteBlockViewModel target, bool atEnd, NoteBlockLineViewModel? preferredLine = null)
    {
        SetActiveBlock(target, preferredLine);
        if (target.IsListContainer && target.ActiveLine is not null)
        {
            int caret = atEnd ? (target.ActiveLine.EditableText?.Length ?? 0) : 0;
            FocusLineRequested?.Invoke(target.ActiveLine, caret);
        }
        else
        {
            int caret = atEnd ? (target.EditableText?.Length ?? 0) : 0;
            FocusBlockRequested?.Invoke(target, caret);
        }
    }

    public void EnsureTrailingParagraphAndFocus()
    {
        if (Blocks.Count == 0 || !Blocks[^1].IsTextEditable || !string.IsNullOrEmpty(Blocks[^1].RawMarkupText))
        {
            NoteBlockViewModel added = CreateBlockViewModel(NoteBlock.Paragraph());
            Blocks.Add(added);
            RecomputeListIndices();
            FocusTargetBlock(added, atEnd: false);
            RaiseModified();
            return;
        }

        FocusTargetBlock(Blocks[^1], atEnd: true);
    }

    [RelayCommand]
    private void DismissAttachmentError() => AttachmentErrorMessage = null;

    [RelayCommand]
    private void RemoveTag(Guid tagId) => TagRemoveRequested?.Invoke(tagId);

    [RelayCommand]
    private async Task ChangeNoteIconAsync()
    {
        if (!NoteId.HasValue || RequestPickNoteIconAsync is null)
        {
            return;
        }

        IconSelectionResult? picked = await RequestPickNoteIconAsync();
        if (picked is null)
        {
            return;
        }

        IconKey = picked.IconKey;
        IconType = picked.IconType;
        NoteIconChanged?.Invoke(picked.IconKey, picked.IconType);
    }

    [RelayCommand]
    private async Task InsertImageAsync()
    {
        if (!NoteId.HasValue || RequestPickFilesAsync is null)
        {
            return;
        }

        IReadOnlyList<FileInputRequest> files = await RequestPickFilesAsync(true);
        await AttachFilesAsync(files);
    }

    [RelayCommand]
    private async Task AttachFileAsync()
    {
        if (!NoteId.HasValue || RequestPickFilesAsync is null)
        {
            return;
        }

        IReadOnlyList<FileInputRequest> files = await RequestPickFilesAsync(false);
        await AttachFilesAsync(files);
    }

    [RelayCommand]
    private void InsertInkCanvas()
    {
        if (!NoteId.HasValue)
        {
            return;
        }

        RecordUndoSnapshot();

        NoteBlockViewModel inkVm = CreateBlockViewModel(NoteBlock.InkCanvas());
        int insertIndex = ActiveBlock is not null ? Blocks.IndexOf(ActiveBlock) + 1 : Blocks.Count;
        insertIndex = Math.Clamp(insertIndex, 0, Blocks.Count);
        Blocks.Insert(insertIndex, inkVm);

        if (insertIndex + 1 >= Blocks.Count || !Blocks[insertIndex + 1].IsTextEditable)
        {
            Blocks.Insert(insertIndex + 1, CreateBlockViewModel(NoteBlock.Paragraph()));
        }

        ActiveBlock = inkVm;
        RecomputeListIndices();
        RaiseModified();
    }

    [RelayCommand]
    private async Task ImportPdfForAnnotationAsync()
    {
        if (!NoteId.HasValue)
        {
            return;
        }

        IReadOnlyList<FileInputRequest> files = RequestPickPdfFilesAsync is not null
            ? await RequestPickPdfFilesAsync()
            : RequestPickFilesAsync is not null
                ? (await RequestPickFilesAsync(false))
                    .Where(f => f.FileName.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
                    .ToList()
                : [];

        await ImportPdfFilesAsync(files);
    }

    [RelayCommand]
    private void ConvertAttachmentToPdfAnnotation(NoteBlockViewModel? block)
    {
        if (block is null || !block.IsPdfAttachmentCard)
        {
            return;
        }

        RecordUndoSnapshot();
        block.ConvertToPdfDocumentBlock();
        RaiseModified();
    }

    [RelayCommand]
    private async Task OpenAttachmentBlockAsync(NoteBlockViewModel block)
    {
        if (_fileLauncher is null || string.IsNullOrWhiteSpace(block.AttachmentLocalPath))
        {
            return;
        }

        bool opened = await _fileLauncher.OpenLocalFileAsync(block.AttachmentLocalPath);
        if (!opened)
        {
            AttachmentErrorMessage = $"Não foi possível abrir '{block.AttachmentFileName}'.";
        }
    }

    [RelayCommand]
    private async Task RemoveAttachmentBlockAsync(NoteBlockViewModel block)
    {
        RecordUndoSnapshot();
        if (block.AttachmentId.HasValue && _scopeFactory is not null)
        {
            await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
            IAttachmentService attachmentService = scope.ServiceProvider.GetRequiredService<IAttachmentService>();
            await attachmentService.RemoveAttachmentAsync(block.AttachmentId.Value);
        }

        RemoveBlock(block, recordUndo: false);
    }

    [RelayCommand]
    private void SetActiveBlockType(NoteBlockType blockType)
    {
        NoteBlockViewModel target = EnsureActiveBlock();
        RecordUndoSnapshot();

        if (blockType == NoteBlockType.Divider)
        {
            InsertDividerAfter(target);
            return;
        }

        target.BlockType = blockType;
        RecomputeListIndices();
        FocusTargetBlock(target, atEnd: true);
    }

    [RelayCommand]
    private void ToggleBold() => ApplyInline("**", "**", "negrito");

    [RelayCommand]
    private void ToggleItalic() => ApplyInline("*", "*", "itálico");

    [RelayCommand]
    private void ToggleUnderline() => ApplyInline("<u>", "</u>", "sublinhado");

    [RelayCommand]
    private void ToggleStrikethrough() => ApplyInline("~~", "~~", "tachado");

    [RelayCommand]
    private void ToggleHighlight()
    {
        NoteBlockViewModel target = EnsureActiveBlock();
        SetActiveBlock(target);

        if (target.IsCode)
        {
            return;
        }

        if (HighlightFormatRequested is not null)
        {
            HighlightFormatRequested.Invoke(new HighlightFormatRequest(target, ActiveHighlightColor, "texto destacado", IsToggle: true));
            return;
        }

        RecordUndoSnapshot();
        if (target.IsListContainer)
        {
            NoteBlockLineViewModel line = target.ActiveLine ?? target.Lines.First();
            string existingLine = line.RawMarkupText ?? string.Empty;
            (string updatedLine, _, _, _) = InlineMarkupParser.ToggleHighlightToRange(
                existingLine,
                0,
                existingLine.Length,
                ActiveHighlightColor,
                "texto destacado");
            ApplyLineTextDirect(target, line, updatedLine);
        }
        else
        {
            string existing = target.RawMarkupText ?? string.Empty;
            (string updated, _, _, _) = InlineMarkupParser.ToggleHighlightToRange(
                existing,
                0,
                existing.Length,
                ActiveHighlightColor,
                "texto destacado");
            target.SetRawTextWithoutShortcut(updated);
        }
    }

    [RelayCommand]
    private void ApplyHighlight(string? colorKey)
    {
        bool isClear = string.IsNullOrWhiteSpace(colorKey) ||
                       string.Equals(colorKey.Trim(), "none", StringComparison.OrdinalIgnoreCase) ||
                       string.Equals(colorKey.Trim(), "clear", StringComparison.OrdinalIgnoreCase);

        string? normalized = isClear ? null : TextHighlightPalette.NormalizeColor(colorKey);
        if (!isClear && normalized is null)
        {
            return;
        }

        if (normalized is not null)
        {
            ActiveHighlightColor = normalized;
        }

        NoteBlockViewModel target = EnsureActiveBlock();
        SetActiveBlock(target);

        if (target.IsCode)
        {
            return;
        }

        if (HighlightFormatRequested is not null)
        {
            HighlightFormatRequested.Invoke(new HighlightFormatRequest(target, normalized, "texto destacado", IsToggle: false));
            return;
        }

        RecordUndoSnapshot();
        // Fallback when ViewModel is exercised directly without NoteEditorControl attached
        if (target.IsListContainer)
        {
            NoteBlockLineViewModel line = target.ActiveLine ?? target.Lines.First();
            string existingLine = line.RawMarkupText ?? string.Empty;
            (string updatedLine, _, _) = InlineMarkupParser.ApplyHighlightToRange(
                existingLine,
                0,
                existingLine.Length,
                normalized,
                "texto destacado",
                unwrapIfSameColor: false);
            ApplyLineTextDirect(target, line, updatedLine);
        }
        else
        {
            string existing = target.RawMarkupText ?? string.Empty;
            (string updated, _, _) = InlineMarkupParser.ApplyHighlightToRange(
                existing,
                0,
                existing.Length,
                normalized,
                "texto destacado",
                unwrapIfSameColor: false);
            target.SetRawTextWithoutShortcut(updated);
        }
    }

    private static void ApplyLineTextDirect(NoteBlockViewModel target, NoteBlockLineViewModel line, string updatedLine)
    {
        line.SetRawTextSilent(updatedLine);
        if (ReferenceEquals(line, target.Lines.FirstOrDefault()))
        {
            target.SetRawTextWithoutShortcut(updatedLine);
        }
        else
        {
            target.NotifyContentModified();
        }
    }

    [RelayCommand]
    private void ToggleInlineCode() => ApplyInline("`", "`", "código");

    [RelayCommand]
    private async Task InsertLinkAsync()
    {
        if (RequestLinkDialogAsync is null)
        {
            return;
        }

        NoteBlockViewModel target = EnsureActiveBlock();
        string selected = GetSelectedTextSnapshot?.Invoke() ?? string.Empty;

        LinkDialogResult? result = await RequestLinkDialogAsync(selected);
        if (result is null)
        {
            return;
        }

        string markdownLink = $"[{result.Text}]({result.Url})";
        SetActiveBlock(target);
        if (TextInsertRequested is null)
        {
            RecordUndoSnapshot();
        }
        TextInsertRequested?.Invoke(new TextInsertRequest(target, markdownLink));
    }

    [RelayCommand]
    private async Task InsertEmojiAsync()
    {
        if (RequestPickEmojiForTextAsync is null)
        {
            return;
        }

        NoteBlockViewModel target = EnsureActiveBlock();
        IconSelectionResult? picked = await RequestPickEmojiForTextAsync();
        if (picked is null)
        {
            return;
        }

        SetActiveBlock(target);
        if (TextInsertRequested is null)
        {
            RecordUndoSnapshot();
        }
        TextInsertRequested?.Invoke(new TextInsertRequest(target, picked.IconKey));
    }

    [RelayCommand]
    private void AddBlockBelow()
    {
        RecordUndoSnapshot();
        NoteBlockViewModel added = CreateBlockViewModel(NoteBlock.Paragraph());
        int insertIndex = ActiveBlock is not null ? Blocks.IndexOf(ActiveBlock) + 1 : Blocks.Count;
        insertIndex = Math.Clamp(insertIndex, 0, Blocks.Count);

        Blocks.Insert(insertIndex, added);
        RecomputeListIndices();
        SetActiveBlock(added);
        FocusBlockRequested?.Invoke(added, 0);
        RaiseModified();
    }

    [RelayCommand]
    private void MoveActiveBlockUp()
    {
        if (ActiveBlock is null)
        {
            return;
        }

        int index = Blocks.IndexOf(ActiveBlock);
        if (index <= 0)
        {
            return;
        }

        RecordUndoSnapshot();
        Blocks.Move(index, index - 1);
        RecomputeListIndices();
        FocusBlockRequested?.Invoke(ActiveBlock, ActiveBlock.EditableText?.Length ?? 0);
        RaiseModified();
    }

    [RelayCommand]
    private void MoveActiveBlockDown()
    {
        if (ActiveBlock is null)
        {
            return;
        }

        int index = Blocks.IndexOf(ActiveBlock);
        if (index < 0 || index >= Blocks.Count - 1)
        {
            return;
        }

        RecordUndoSnapshot();
        Blocks.Move(index, index + 1);
        RecomputeListIndices();
        FocusBlockRequested?.Invoke(ActiveBlock, ActiveBlock.EditableText?.Length ?? 0);
        RaiseModified();
    }

    [RelayCommand]
    private void RemoveActiveBlock()
    {
        if (ActiveBlock is null)
        {
            return;
        }

        RemoveBlock(ActiveBlock);
    }

    [RelayCommand]
    private async Task DuplicateBlockAsync(NoteBlockViewModel? block)
    {
        if (block is null)
        {
            return;
        }

        int index = Blocks.IndexOf(block);
        if (index < 0)
        {
            return;
        }

        RecordUndoSnapshot();
        NoteBlock domainCopy = block.ToDomainBlock() with { Id = Guid.CreateVersion7() };

        if ((block.IsImage || block.IsAttachment || block.IsPdfDocument) &&
            block.AttachmentId.HasValue &&
            NoteId.HasValue &&
            _scopeFactory is not null &&
            !string.IsNullOrWhiteSpace(block.AttachmentLocalPath) &&
            File.Exists(block.AttachmentLocalPath))
        {
            await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
            IAttachmentService attachmentService = scope.ServiceProvider.GetRequiredService<IAttachmentService>();
            await using FileStream stream = File.OpenRead(block.AttachmentLocalPath);
            AttachmentDto clonedAttachment = await attachmentService.AddAttachmentAsync(
                NoteId.Value,
                string.IsNullOrWhiteSpace(block.AttachmentFileName) ? "anexo" : block.AttachmentFileName,
                stream);

            domainCopy = domainCopy with { AttachmentId = clonedAttachment.Id };
            NoteBlockViewModel clonedMediaVm = CreateBlockViewModel(domainCopy);
            clonedMediaVm.AttachMetadata(clonedAttachment);

            Blocks.Insert(index + 1, clonedMediaVm);
            RecomputeListIndices();
            RaiseModified();
            return;
        }

        NoteBlockViewModel copyVm = CreateBlockViewModel(domainCopy);
        Blocks.Insert(index + 1, copyVm);
        RecomputeListIndices();

        if (copyVm.IsTextEditable)
        {
            SetActiveBlock(copyVm);
            FocusBlockRequested?.Invoke(copyVm, copyVm.EditableText?.Length ?? 0);
        }

        RaiseModified();
    }

    [RelayCommand]
    private async Task DeleteBlockAsync(NoteBlockViewModel? block)
    {
        if (block is null)
        {
            return;
        }

        if (block.AttachmentId.HasValue &&
            !Blocks.Any(b => !ReferenceEquals(b, block) && b.AttachmentId == block.AttachmentId))
        {
            await RemoveAttachmentBlockAsync(block);
            return;
        }

        RemoveBlock(block);
    }

    private void ApplyInline(string prefix, string suffix, string placeholder)
    {
        NoteBlockViewModel target = EnsureActiveBlock();
        SetActiveBlock(target);
        if (InlineFormatRequested is null)
        {
            RecordUndoSnapshot();
        }
        InlineFormatRequested?.Invoke(new InlineFormatRequest(target, prefix, suffix, placeholder));
    }

    private NoteBlockViewModel EnsureActiveBlock()
    {
        if (ActiveBlock is not null && Blocks.Contains(ActiveBlock) && ActiveBlock.IsTextEditable)
        {
            return ActiveBlock;
        }

        NoteBlockViewModel? editable = Blocks.FirstOrDefault(b => b.IsTextEditable);
        if (editable is not null)
        {
            return editable;
        }

        NoteBlockViewModel created = CreateBlockViewModel(NoteBlock.Paragraph());
        Blocks.Add(created);
        RecomputeListIndices();
        return created;
    }

    private void InsertDividerAfter(NoteBlockViewModel target)
    {
        int index = Blocks.IndexOf(target);
        if (index < 0)
        {
            return;
        }

        NoteBlockViewModel divider = CreateBlockViewModel(NoteBlock.Divider());
        Blocks.Insert(index + 1, divider);

        if (index + 2 >= Blocks.Count || !Blocks[index + 2].IsTextEditable)
        {
            NoteBlockViewModel nextParagraph = CreateBlockViewModel(NoteBlock.Paragraph());
            Blocks.Insert(index + 2, nextParagraph);
            SetActiveBlock(nextParagraph);
            FocusBlockRequested?.Invoke(nextParagraph, 0);
        }

        RecomputeListIndices();
        RaiseModified();
    }

    private void RemoveBlock(NoteBlockViewModel block, bool recordUndo = true)
    {
        int index = Blocks.IndexOf(block);
        if (index < 0)
        {
            return;
        }

        if (recordUndo)
        {
            RecordUndoSnapshot();
        }

        if (Blocks.Count == 1)
        {
            block.Dispose();
            block.SetBlockTypeSilent(NoteBlockType.Paragraph);
            block.SetRawTextWithoutShortcut(string.Empty);
            RaiseModified();
            return;
        }

        UnsubscribeAndDisposeBlock(block);
        Blocks.RemoveAt(index);
        RecomputeListIndices();

        int nextFocus = Math.Clamp(index - 1, 0, Blocks.Count - 1);
        ActiveBlock = Blocks[nextFocus].IsTextEditable ? Blocks[nextFocus] : Blocks.FirstOrDefault(b => b.IsTextEditable);
        if (ActiveBlock is not null)
        {
            SetActiveBlock(ActiveBlock);
            FocusBlockRequested?.Invoke(ActiveBlock, ActiveBlock.EditableText?.Length ?? 0);
        }

        RaiseModified();
    }

    private NoteBlockViewModel CreateBlockViewModel(NoteBlock block)
    {
        var vm = new NoteBlockViewModel(
            block,
            OpenAttachmentBlockCommand,
            RemoveAttachmentBlockCommand,
            DuplicateBlockCommand,
            DeleteBlockCommand,
            ConvertAttachmentToPdfAnnotationCommand,
            _pdfRenderer);
        vm.ContentChanged += OnBlockContentChanged;
        vm.BeforeMutating += OnBlockBeforeMutating;
        vm.DividerShortcutTriggered += OnDividerShortcutTriggered;
        vm.ShortcutApplied += OnBlockShortcutApplied;
        return vm;
    }

    private void OnBlockBeforeMutating() => RecordUndoSnapshot();

    private void UnsubscribeAndDisposeBlocks()
    {
        foreach (NoteBlockViewModel block in Blocks)
        {
            UnsubscribeAndDisposeBlock(block);
        }
    }

    private void UnsubscribeAndDisposeBlock(NoteBlockViewModel block)
    {
        block.ContentChanged -= OnBlockContentChanged;
        block.BeforeMutating -= OnBlockBeforeMutating;
        block.DividerShortcutTriggered -= OnDividerShortcutTriggered;
        block.ShortcutApplied -= OnBlockShortcutApplied;
        block.Dispose();
    }

    private void OnBlockShortcutApplied(NoteBlockViewModel block)
    {
        RecomputeListIndices();
        if (!block.IsDivider)
        {
            ShortcutAppliedRequested?.Invoke(block);
        }
    }

    private void OnBlockContentChanged() => RaiseModified();

    private void OnDividerShortcutTriggered(NoteBlockViewModel dividerBlock)
    {
        int index = Blocks.IndexOf(dividerBlock);
        if (index >= 0)
        {
            NoteBlockViewModel next = CreateBlockViewModel(NoteBlock.Paragraph());
            Blocks.Insert(index + 1, next);
            RecomputeListIndices();
            SetActiveBlock(next);
            FocusBlockRequested?.Invoke(next, 0);
        }
    }

    private void RaiseModified()
    {
        if (!_isLoading && !_isApplyingUndoRedo && NoteId.HasValue)
        {
            if (_pendingTypingBaseline is { } baseline)
            {
                _pendingTypingBaseline = null;
                PushUndoSnapshot(baseline);
                _redoStack.Clear();
                NotifyUndoRedoChanged();
            }

            AutoSaveStatusText = "Editando...";
            DocumentModified?.Invoke();
        }
    }

    private void RecomputeListIndices()
    {
        OnPropertyChanged(nameof(IsWhiteboardOnlyNote));
        OnPropertyChanged(nameof(PrimaryCanvasBlock));
        int counter = 0;
        foreach (NoteBlockViewModel block in Blocks)
        {
            if (block.BlockType == NoteBlockType.NumberedList)
            {
                if (block.Lines.Count == 0)
                {
                    counter++;
                    block.ListIndex = counter;
                }
                else
                {
                    int firstIndex = counter + 1;
                    foreach (NoteBlockLineViewModel line in block.Lines)
                    {
                        counter++;
                        line.ListIndex = counter;
                    }
                    block.ListIndex = firstIndex;
                }
            }
            else
            {
                counter = 0;
            }
        }
    }
}
