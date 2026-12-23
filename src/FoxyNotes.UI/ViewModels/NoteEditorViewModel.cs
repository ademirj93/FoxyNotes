using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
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

public sealed record TextInsertRequest(
    NoteBlockViewModel TargetBlock,
    string TextToInsert);

public sealed record FileInputRequest(
    string FileName,
    Func<Task<Stream>> OpenStreamAsync);

public sealed partial class NoteEditorViewModel : ViewModelBase
{
    private readonly IServiceScopeFactory? _scopeFactory;
    private readonly IFileLauncher? _fileLauncher;
    private bool _isLoading;

    public NoteEditorViewModel(IServiceScopeFactory? scopeFactory = null, IFileLauncher? fileLauncher = null)
    {
        _scopeFactory = scopeFactory;
        _fileLauncher = fileLauncher;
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

    public bool HasAttachmentError => !string.IsNullOrWhiteSpace(AttachmentErrorMessage);

    public Func<Task<IconSelectionResult?>>? RequestPickNoteIconAsync { get; set; }
    public Func<Task<IconSelectionResult?>>? RequestPickEmojiForTextAsync { get; set; }
    public Func<string, Task<LinkDialogResult?>>? RequestLinkDialogAsync { get; set; }
    public Func<bool, Task<IReadOnlyList<FileInputRequest>>>? RequestPickFilesAsync { get; set; }
    public Func<string?>? GetSelectedTextSnapshot { get; set; }

    public event Action? DocumentModified;
    public event Action<string, IconType>? NoteIconChanged;
    public event Action<Guid>? TagRemoveRequested;
    public event Action<NoteBlockViewModel, int>? FocusBlockRequested;
    public event Action<NoteBlockLineViewModel, int>? FocusLineRequested;
    public event Action<NoteBlockViewModel>? ShortcutAppliedRequested;
    public event Action<InlineFormatRequest>? InlineFormatRequested;
    public event Action<TextInsertRequest>? TextInsertRequested;

    partial void OnAttachmentErrorMessageChanged(string? value) =>
        OnPropertyChanged(nameof(HasAttachmentError));

    public void LoadNote(NoteDetailDto detail, IReadOnlyList<AttachmentDto>? attachments = null)
    {
        _isLoading = true;
        try
        {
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

            Dictionary<Guid, AttachmentDto> attachmentLookup = attachments?.ToDictionary(a => a.Id) ?? [];

            IReadOnlyList<NoteBlock> sourceBlocks = detail.Document.Blocks.Count > 0
                ? detail.Document.Blocks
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
            ActiveBlock = Blocks.FirstOrDefault(b => b.IsTextEditable);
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
            UnsubscribeAndDisposeBlocks();
            Blocks.Clear();
            Tags.Clear();
            AttachmentErrorMessage = null;
            NoteId = null;
            ActiveBlock = null;
            Title = string.Empty;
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
            return NoteDocument.Empty();
        }

        List<NoteBlock> domainBlocks = Blocks.Select(b => b.ToDomainBlock()).ToList();
        return new NoteDocument(NoteDocument.CurrentSchemaVersion, domainBlocks);
    }

    public async Task AttachFilesAsync(IReadOnlyList<FileInputRequest> files, CancellationToken ct = default)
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

                NoteBlock domainBlock = created.Kind == AttachmentKind.Image
                    ? NoteBlock.Image(created.Id, created.OriginalFileName)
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

    partial void OnTitleChanged(string value)
    {
        if (!_isLoading && NoteId.HasValue)
        {
            AutoSaveStatusText = "Editando...";
            DocumentModified?.Invoke();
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
            FocusLineRequested?.Invoke(first.ActiveLine, first.ActiveLine.RawMarkupText?.Length ?? 0);
        }
        else
        {
            FocusBlockRequested?.Invoke(first, first.RawMarkupText?.Length ?? 0);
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

        if (block.IsListContainer && block.Lines.Count > 1)
        {
            NoteBlockLineViewModel targetLine = line is not null && block.Lines.Contains(line)
                ? line
                : (block.ActiveLine is not null && block.Lines.Contains(block.ActiveLine)
                    ? block.ActiveLine
                    : block.Lines[^1]);

            int lineIndex = block.Lines.IndexOf(targetLine);
            string lineText = targetLine.RawMarkupText ?? string.Empty;
            int clampedLineCaret = Math.Clamp(caretIndex, 0, lineText.Length);

            if (lineIndex == block.Lines.Count - 1 && string.IsNullOrEmpty(lineText))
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

            string lineBefore = lineText[..clampedLineCaret];
            string lineAfter = lineText[clampedLineCaret..];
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

        string text = block.RawMarkupText ?? string.Empty;
        int clamped = Math.Clamp(caretIndex, 0, text.Length);

        if (string.IsNullOrEmpty(text) &&
            block.BlockType is NoteBlockType.BulletedList or NoteBlockType.NumberedList or NoteBlockType.Checklist or NoteBlockType.Quote)
        {
            block.BlockType = NoteBlockType.Paragraph;
            RecomputeListIndices();
            FocusBlockRequested?.Invoke(block, 0);
            return;
        }

        string before = text[..clamped];
        string after = text[clamped..];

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

        if (block.IsListContainer && block.Lines.Count > 0)
        {
            NoteBlockLineViewModel targetLine = line is not null && block.Lines.Contains(line)
                ? line
                : (block.ActiveLine is not null && block.Lines.Contains(block.ActiveLine)
                    ? block.ActiveLine
                    : block.Lines[^1]);

            int lineIndex = block.Lines.IndexOf(targetLine);
            string lineText = targetLine.RawMarkupText ?? string.Empty;
            int lineStart = Math.Clamp(Math.Min(selectionStart, selectionEnd), 0, lineText.Length);
            int lineEnd = Math.Clamp(Math.Max(selectionStart, selectionEnd), 0, lineText.Length);

            string before = lineText[..lineStart];
            string after = lineText[lineEnd..];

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

        string text = block.RawMarkupText ?? string.Empty;
        int start = Math.Clamp(Math.Min(selectionStart, selectionEnd), 0, text.Length);
        int end = Math.Clamp(Math.Max(selectionStart, selectionEnd), 0, text.Length);

        string updated = string.Concat(text.AsSpan(0, start), "\n", text.AsSpan(end));
        block.SetRawTextWithoutShortcut(updated);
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

        NoteBlockLineViewModel prevLine = block.Lines[lineIdx - 1];
        string prevText = prevLine.RawMarkupText ?? string.Empty;
        string currentText = line.RawMarkupText ?? string.Empty;
        int joinCaret = prevText.Length;

        if (!string.IsNullOrEmpty(currentText))
        {
            string joined = prevText + currentText;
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
            FocusLineRequested?.Invoke(targetLine, delta < 0 ? (targetLine.RawMarkupText?.Length ?? 0) : 0);
            return;
        }

        MoveFocusRelative(block, delta);
    }

    public void HandleBackspaceAtStart(NoteBlockViewModel block)
    {
        if (block.BlockType is NoteBlockType.Heading1 or NoteBlockType.Heading2 or NoteBlockType.Heading3
            or NoteBlockType.BulletedList or NoteBlockType.NumberedList or NoteBlockType.Checklist or NoteBlockType.Quote or NoteBlockType.Code)
        {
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

        NoteBlockViewModel previous = Blocks[index - 1];
        if (!previous.IsTextEditable)
        {
            RemoveBlock(block);
            return;
        }

        string currentText = block.RawMarkupText ?? string.Empty;
        string prevText = previous.RawMarkupText ?? string.Empty;
        int targetCaret = prevText.Length;

        if (!string.IsNullOrEmpty(currentText))
        {
            previous.SetRawTextWithoutShortcut(prevText + currentText);
        }

        RemoveBlock(block);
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
            int caret = atEnd ? (target.ActiveLine.RawMarkupText?.Length ?? 0) : 0;
            FocusLineRequested?.Invoke(target.ActiveLine, caret);
        }
        else
        {
            int caret = atEnd ? (target.RawMarkupText?.Length ?? 0) : 0;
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
        if (block.AttachmentId.HasValue && _scopeFactory is not null)
        {
            await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
            IAttachmentService attachmentService = scope.ServiceProvider.GetRequiredService<IAttachmentService>();
            await attachmentService.RemoveAttachmentAsync(block.AttachmentId.Value);
        }

        RemoveBlock(block);
    }

    [RelayCommand]
    private void SetActiveBlockType(NoteBlockType blockType)
    {
        NoteBlockViewModel target = EnsureActiveBlock();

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
        TextInsertRequested?.Invoke(new TextInsertRequest(target, picked.IconKey));
    }

    [RelayCommand]
    private void AddBlockBelow()
    {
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

        Blocks.Move(index, index - 1);
        RecomputeListIndices();
        FocusBlockRequested?.Invoke(ActiveBlock, ActiveBlock.RawMarkupText?.Length ?? 0);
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

        Blocks.Move(index, index + 1);
        RecomputeListIndices();
        FocusBlockRequested?.Invoke(ActiveBlock, ActiveBlock.RawMarkupText?.Length ?? 0);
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

        NoteBlock domainCopy = block.ToDomainBlock() with { Id = Guid.CreateVersion7() };

        if ((block.IsImage || block.IsAttachment) &&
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
            FocusBlockRequested?.Invoke(copyVm, copyVm.RawMarkupText?.Length ?? 0);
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

    private void RemoveBlock(NoteBlockViewModel block)
    {
        int index = Blocks.IndexOf(block);
        if (index < 0)
        {
            return;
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
            FocusBlockRequested?.Invoke(ActiveBlock, ActiveBlock.RawMarkupText?.Length ?? 0);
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
            DeleteBlockCommand);
        vm.ContentChanged += OnBlockContentChanged;
        vm.DividerShortcutTriggered += OnDividerShortcutTriggered;
        vm.ShortcutApplied += OnBlockShortcutApplied;
        return vm;
    }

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
        if (!_isLoading && NoteId.HasValue)
        {
            AutoSaveStatusText = "Editando...";
            DocumentModified?.Invoke();
        }
    }

    private void RecomputeListIndices()
    {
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
