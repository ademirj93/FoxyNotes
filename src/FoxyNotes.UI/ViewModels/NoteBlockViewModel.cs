using System.Collections.ObjectModel;
using System.Windows.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using FoxyNotes.Application.Abstractions;
using FoxyNotes.Application.Models;
using FoxyNotes.Domain.Documents;

namespace FoxyNotes.UI.ViewModels;

public sealed record InkCanvasBlockSlot(NoteBlockViewModel Block);

public sealed record PdfAnnotationBlockSlot(NoteBlockViewModel Block);

public sealed partial class NoteBlockLineViewModel : ViewModelBase
{
    private bool _suppressNotifications;
    private bool _syncingEditable;
    private bool _runsDirty;
    private string _lastEditableText;

    public NoteBlockLineViewModel(
        Guid id,
        NoteBlockViewModel parentBlock,
        IReadOnlyList<TextRun> runs,
        bool isChecked = false)
    {
        Id = id;
        ParentBlock = parentBlock;
        _isChecked = isChecked;
        _runs = runs.Count > 0 ? runs : [new TextRun(string.Empty)];
        _rawMarkupText = InlineMarkupParser.Serialize(_runs);
        (_editableText, _highlightSpans) = parentBlock.IsCode
            ? (_rawMarkupText, (IReadOnlyList<TextHighlightSpan>)[])
            : InlineMarkupParser.ExtractEditableAndHighlightSpans(_rawMarkupText);
        _lastEditableText = _editableText;
    }

    public Guid Id { get; }
    public NoteBlockViewModel ParentBlock { get; }

    [ObservableProperty]
    private string _rawMarkupText;

    [ObservableProperty]
    private string _editableText;

    [ObservableProperty]
    private IReadOnlyList<TextHighlightSpan> _highlightSpans;

    [ObservableProperty]
    private IReadOnlyList<TextRun> _runs;

    [ObservableProperty]
    private bool _isChecked;

    [ObservableProperty]
    private int _listIndex = 1;

    [ObservableProperty]
    private bool _isEditing;

    public bool IsChecklist => ParentBlock.IsChecklist;
    public bool IsBulleted => ParentBlock.IsBulleted;
    public bool IsNumbered => ParentBlock.IsNumbered;
    public double BlockFontSize => ParentBlock.BlockFontSize;
    public FontWeight BlockFontWeight => ParentBlock.BlockFontWeight;
    public string BlockFontFamily => ParentBlock.BlockFontFamily;
    public string BlockPlaceholder => ParentBlock.BlockPlaceholder;
    public string ListNumberLabel => $"{ListIndex}.";

    public void NotifyParentStylePropertiesChanged()
    {
        OnPropertyChanged(nameof(IsChecklist));
        OnPropertyChanged(nameof(IsBulleted));
        OnPropertyChanged(nameof(IsNumbered));
        OnPropertyChanged(nameof(BlockFontSize));
        OnPropertyChanged(nameof(BlockFontWeight));
        OnPropertyChanged(nameof(BlockFontFamily));
        OnPropertyChanged(nameof(BlockPlaceholder));
    }

    public void SetRawTextSilent(string value)
    {
        _suppressNotifications = true;
        _syncingEditable = true;
        try
        {
            RawMarkupText = value;
            SyncEditableFromRawInternal(value);
            if (!IsEditing)
            {
                Runs = InlineMarkupParser.Parse(value);
                _runsDirty = false;
            }
            else
            {
                _runsDirty = true;
            }
        }
        finally
        {
            _syncingEditable = false;
            _suppressNotifications = false;
        }
    }

    public void SetEditableWithSpans(
        string editable,
        IReadOnlyList<TextHighlightSpan> spans,
        bool suppressNotifications = false)
    {
        _syncingEditable = true;
        bool prevSuppress = _suppressNotifications;
        if (suppressNotifications)
        {
            _suppressNotifications = true;
        }

        try
        {
            IReadOnlyList<TextHighlightSpan> normalized = ParentBlock.IsCode
                ? []
                : InlineMarkupParser.NormalizeHighlightSpans(spans, editable.Length);
            _lastEditableText = editable;
            EditableText = editable;
            HighlightSpans = normalized;
            string composed = ParentBlock.IsCode
                ? editable
                : InlineMarkupParser.ComposeMarkupWithHighlightSpans(editable, normalized);
            RawMarkupText = composed;
            if (!IsEditing)
            {
                Runs = InlineMarkupParser.Parse(composed);
                _runsDirty = false;
            }
            else
            {
                _runsDirty = true;
            }
        }
        finally
        {
            _suppressNotifications = prevSuppress;
            _syncingEditable = false;
        }
    }

    private void SyncEditableFromRawInternal(string value)
    {
        (string editable, IReadOnlyList<TextHighlightSpan> spans) = ParentBlock.IsCode
            ? (value ?? string.Empty, (IReadOnlyList<TextHighlightSpan>)[])
            : InlineMarkupParser.ExtractEditableAndHighlightSpans(value);
        _lastEditableText = editable;
        EditableText = editable;
        HighlightSpans = spans;
    }

    public void SetCheckedSilent(bool isChecked)
    {
        _suppressNotifications = true;
        try
        {
            IsChecked = isChecked;
        }
        finally
        {
            _suppressNotifications = false;
        }
    }

    public void SyncRunsIfDirty()
    {
        if (!_runsDirty)
        {
            return;
        }

        Runs = InlineMarkupParser.Parse(RawMarkupText ?? string.Empty);
        _runsDirty = false;
    }

    public NoteBlockItem ToBlockItem()
    {
        SyncRunsIfDirty();
        return new NoteBlockItem(Id, Runs, IsChecked);
    }

    partial void OnListIndexChanged(int value) => OnPropertyChanged(nameof(ListNumberLabel));

    partial void OnIsCheckedChanged(bool value)
    {
        if (_suppressNotifications)
        {
            return;
        }

        ParentBlock.OnSubLineCheckedChanged(this, value);
    }

    internal static bool ContainsHighlightMarkupTag(string? text) =>
        !string.IsNullOrEmpty(text) &&
        (text.Contains("<mark", StringComparison.OrdinalIgnoreCase) ||
         text.Contains("<hl", StringComparison.OrdinalIgnoreCase));

    partial void OnIsEditingChanged(bool value)
    {
        if (!value)
        {
            SyncRunsIfDirty();
            if (!ParentBlock.IsCode && ContainsHighlightMarkupTag(EditableText))
            {
                _syncingEditable = true;
                try
                {
                    SyncEditableFromRawInternal(RawMarkupText ?? string.Empty);
                }
                finally
                {
                    _syncingEditable = false;
                }
            }
        }
    }

    partial void OnEditableTextChanged(string value)
    {
        if (_syncingEditable)
        {
            return;
        }

        string safeValue = value ?? string.Empty;
        string prev = _lastEditableText;
        _lastEditableText = safeValue;

        IReadOnlyList<TextHighlightSpan> adjusted = ParentBlock.IsCode
            ? []
            : InlineMarkupParser.AdjustHighlightSpansForTextEdit(HighlightSpans, prev, safeValue);

        string composed = ParentBlock.IsCode
            ? safeValue
            : InlineMarkupParser.ComposeMarkupWithHighlightSpans(safeValue, adjusted);

        _syncingEditable = true;
        try
        {
            HighlightSpans = adjusted;
            RawMarkupText = composed;
        }
        finally
        {
            _syncingEditable = false;
        }
    }

    partial void OnRawMarkupTextChanged(string value)
    {
        if (!_syncingEditable)
        {
            _syncingEditable = true;
            try
            {
                SyncEditableFromRawInternal(value);
            }
            finally
            {
                _syncingEditable = false;
            }
        }

        if (IsEditing)
        {
            _runsDirty = true;
        }
        else
        {
            Runs = InlineMarkupParser.Parse(value);
            _runsDirty = false;
        }

        if (!_suppressNotifications)
        {
            ParentBlock.OnSubLineTextChanged(this, value);
        }
    }
}

public sealed partial class NoteBlockViewModel : ViewModelBase, IDisposable
{
    private readonly IPdfPageRenderer? _pdfRenderer;
    private bool _suppressShortcuts;
    private bool _suppressNotifications;
    private bool _syncingLineZero;
    private bool _syncingEditable;
    private bool _runsDirty;
    private string _lastEditableText;

    public NoteBlockViewModel(
        NoteBlock block,
        ICommand? openAttachmentCommand = null,
        ICommand? removeAttachmentBlockCommand = null,
        ICommand? duplicateBlockCommand = null,
        ICommand? deleteBlockCommand = null,
        ICommand? convertToPdfAnnotationCommand = null,
        IPdfPageRenderer? pdfRenderer = null)
    {
        _pdfRenderer = pdfRenderer;
        Id = block.Id;
        _blockType = block.Type;
        _isChecked = block.IsChecked;
        _language = block.Language;
        _attachmentId = block.AttachmentId;
        _caption = block.Caption;
        _inkData = block.Ink ?? (block.Type switch
        {
            NoteBlockType.InkCanvas => InkCanvasData.CreateDefaultCanvas(),
            NoteBlockType.PdfDocument => InkCanvasData.CreateForPdf(),
            _ => null
        });
        _runs = block.Runs.Count > 0 ? block.Runs : [new TextRun(string.Empty)];
        _rawMarkupText = InlineMarkupParser.Serialize(_runs);
        (_editableText, _highlightSpans) = block.Type == NoteBlockType.Code
            ? (_rawMarkupText, (IReadOnlyList<TextHighlightSpan>)[])
            : InlineMarkupParser.ExtractEditableAndHighlightSpans(_rawMarkupText);
        _lastEditableText = _editableText;
        OpenAttachmentCommand = openAttachmentCommand;
        RemoveAttachmentBlockCommand = removeAttachmentBlockCommand;
        DuplicateBlockCommand = duplicateBlockCommand;
        DeleteBlockCommand = deleteBlockCommand;
        ConvertToPdfAnnotationCommand = convertToPdfAnnotationCommand;

        var primaryLine = new NoteBlockLineViewModel(block.Id, this, _runs, _isChecked);
        Lines.Add(primaryLine);
        ActiveLine = primaryLine;

        if (block.ExtraItems is { Count: > 0 })
        {
            foreach (NoteBlockItem extra in block.ExtraItems)
            {
                Lines.Add(new NoteBlockLineViewModel(extra.Id, this, extra.Runs, extra.IsChecked));
            }
        }
    }

    public Guid Id { get; }
    public ICommand? OpenAttachmentCommand { get; }
    public ICommand? RemoveAttachmentBlockCommand { get; }
    public ICommand? DuplicateBlockCommand { get; }
    public ICommand? DeleteBlockCommand { get; }
    public ICommand? ConvertToPdfAnnotationCommand { get; }

    public ObservableCollection<NoteBlockLineViewModel> Lines { get; } = [];
    public NoteBlockLineViewModel? ActiveLine { get; set; }

    [ObservableProperty]
    private NoteBlockType _blockType;

    [ObservableProperty]
    private string _rawMarkupText;

    [ObservableProperty]
    private string _editableText;

    [ObservableProperty]
    private IReadOnlyList<TextHighlightSpan> _highlightSpans;

    [ObservableProperty]
    private IReadOnlyList<TextRun> _runs;

    [ObservableProperty]
    private bool _isChecked;

    [ObservableProperty]
    private string? _language;

    [ObservableProperty]
    private Guid? _attachmentId;

    [ObservableProperty]
    private string? _caption;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPdfAttachmentCard))]
    private string _attachmentFileName = string.Empty;

    [ObservableProperty]
    private long _attachmentSizeBytes;

    [ObservableProperty]
    private string _attachmentLocalPath = string.Empty;

    [ObservableProperty]
    private Bitmap? _imagePreview;

    [ObservableProperty]
    private InkCanvasData? _inkData;

    [ObservableProperty]
    private int _listIndex = 1;

    [ObservableProperty]
    private bool _isEditing;

    public bool IsDivider => BlockType == NoteBlockType.Divider;
    public bool IsImage => BlockType == NoteBlockType.Image;
    private InkCanvasBlockSlot? _inkSlot;
    private PdfAnnotationBlockSlot? _pdfSlot;

    public bool IsAttachment => BlockType == NoteBlockType.Attachment;
    public bool IsInkCanvas => BlockType == NoteBlockType.InkCanvas;
    public bool IsPdfDocument => BlockType == NoteBlockType.PdfDocument;
    public InkCanvasBlockSlot? InkSlot => IsInkCanvas ? (_inkSlot ??= new InkCanvasBlockSlot(this)) : null;
    public PdfAnnotationBlockSlot? PdfSlot => IsPdfDocument ? (_pdfSlot ??= new PdfAnnotationBlockSlot(this)) : null;
    public bool IsPdfAttachmentCard => IsAttachment && AttachmentFileName.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase);
    public bool IsCode => BlockType == NoteBlockType.Code;
    public bool IsTextEditable => BlockType is not NoteBlockType.Divider and not NoteBlockType.Image and not NoteBlockType.Attachment and not NoteBlockType.InkCanvas and not NoteBlockType.PdfDocument;
    public bool IsStandardTextBlock => IsTextEditable && !IsCode;
    public bool IsChecklist => BlockType == NoteBlockType.Checklist;
    public bool IsBulleted => BlockType == NoteBlockType.BulletedList;
    public bool IsNumbered => BlockType == NoteBlockType.NumberedList;
    public bool IsListContainer => IsChecklist || IsBulleted || IsNumbered;
    public bool IsNonListTextBlock => IsStandardTextBlock && !IsListContainer;
    public bool IsQuote => BlockType == NoteBlockType.Quote;
    public bool HasImagePreview => ImagePreview is not null;

    public string ListNumberLabel => $"{ListIndex}.";

    public double BlockFontSize => BlockType switch
    {
        NoteBlockType.Heading1 => 26,
        NoteBlockType.Heading2 => 21,
        NoteBlockType.Heading3 => 17.5,
        NoteBlockType.Code => 13.5,
        _ => 15
    };

    public FontWeight BlockFontWeight => BlockType is NoteBlockType.Heading1 or NoteBlockType.Heading2 or NoteBlockType.Heading3
        ? FontWeight.Bold
        : FontWeight.Normal;

    public string BlockFontFamily => BlockType == NoteBlockType.Code
        ? "Cascadia Mono, Consolas, Menlo, monospace"
        : "Inter, Segoe UI, sans-serif";

    public string BlockPlaceholder => BlockType switch
    {
        NoteBlockType.Heading1 => "Título 1",
        NoteBlockType.Heading2 => "Título 2",
        NoteBlockType.Heading3 => "Título 3",
        NoteBlockType.BulletedList => "Item da lista...",
        NoteBlockType.NumberedList => "Item numerado...",
        NoteBlockType.Checklist => "Item da checklist...",
        NoteBlockType.Quote => "Citação...",
        NoteBlockType.Code => "Escreva ou cole seu código...",
        _ => "Escreva algo ou use \\#, \\##, \\-, \\1., \\[], \\> ..."
    };

    public event Action? ContentChanged;
    public event Action? BeforeMutating;
    public event Action<NoteBlockViewModel>? DividerShortcutTriggered;
    public event Action<NoteBlockViewModel>? ShortcutApplied;

    public void AttachMetadata(AttachmentDto dto)
    {
        AttachmentId = dto.Id;
        AttachmentFileName = dto.OriginalFileName;
        AttachmentSizeBytes = dto.SizeBytes;
        AttachmentLocalPath = dto.LocalFilePath;

        if (BlockType == NoteBlockType.Image && File.Exists(dto.LocalFilePath))
        {
            try
            {
                ImagePreview?.Dispose();
                using FileStream stream = File.OpenRead(dto.LocalFilePath);
                ImagePreview = Bitmap.DecodeToWidth(stream, 760);
                OnPropertyChanged(nameof(HasImagePreview));
            }
            catch
            {
                ImagePreview = null;
                OnPropertyChanged(nameof(HasImagePreview));
            }
        }
    }

    public void Dispose()
    {
        ImagePreview?.Dispose();
        ImagePreview = null;
    }

    internal void OnSubLineTextChanged(NoteBlockLineViewModel line, string value)
    {
        if (_syncingLineZero)
        {
            return;
        }

        if (Lines.Count == 1 &&
            ReferenceEquals(line, Lines[0]) &&
            !_suppressShortcuts &&
            BlockType != NoteBlockType.Code &&
            TryApplyMarkdownPrefixShortcut(value))
        {
            return;
        }

        if (Lines.Count > 0 && ReferenceEquals(line, Lines[0]))
        {
            _syncingLineZero = true;
            try
            {
                SetRawTextWithoutShortcut(value);
                if (!line.IsEditing)
                {
                    Runs = line.Runs;
                    _runsDirty = false;
                }
            }
            finally
            {
                _syncingLineZero = false;
            }
        }
        else if (!_suppressNotifications)
        {
            ContentChanged?.Invoke();
        }
    }

    internal void OnSubLineCheckedChanged(NoteBlockLineViewModel line, bool isChecked)
    {
        if (_syncingLineZero)
        {
            return;
        }

        BeforeMutating?.Invoke();

        if (Lines.Count > 0 && ReferenceEquals(line, Lines[0]))
        {
            _syncingLineZero = true;
            try
            {
                IsChecked = isChecked;
            }
            finally
            {
                _syncingLineZero = false;
            }
        }
        else if (!_suppressNotifications)
        {
            ContentChanged?.Invoke();
        }
    }

    internal void NotifyContentModified()
    {
        if (!_suppressNotifications)
        {
            ContentChanged?.Invoke();
        }
    }

    partial void OnListIndexChanged(int value)
    {
        OnPropertyChanged(nameof(ListNumberLabel));
        if (Lines.Count > 0 && Lines[0].ListIndex != value)
        {
            Lines[0].ListIndex = value;
        }
    }

    partial void OnImagePreviewChanged(Bitmap? value) => OnPropertyChanged(nameof(HasImagePreview));

    partial void OnCaptionChanged(string? value)
    {
        if (!_suppressNotifications)
        {
            ContentChanged?.Invoke();
        }
    }

    partial void OnBlockTypeChanged(NoteBlockType oldValue, NoteBlockType newValue)
    {
        if (newValue == NoteBlockType.InkCanvas && InkData is null)
        {
            InkData = InkCanvasData.CreateDefaultCanvas();
        }
        else if (newValue == NoteBlockType.PdfDocument && InkData is null)
        {
            InkData = InkCanvasData.CreateForPdf();
        }

        OnPropertyChanged(nameof(IsDivider));
        OnPropertyChanged(nameof(IsImage));
        OnPropertyChanged(nameof(IsAttachment));
        OnPropertyChanged(nameof(IsInkCanvas));
        OnPropertyChanged(nameof(IsPdfDocument));
        OnPropertyChanged(nameof(InkSlot));
        OnPropertyChanged(nameof(PdfSlot));
        OnPropertyChanged(nameof(IsPdfAttachmentCard));
        OnPropertyChanged(nameof(IsTextEditable));
        OnPropertyChanged(nameof(IsStandardTextBlock));
        OnPropertyChanged(nameof(IsChecklist));
        OnPropertyChanged(nameof(IsBulleted));
        OnPropertyChanged(nameof(IsNumbered));
        OnPropertyChanged(nameof(IsListContainer));
        OnPropertyChanged(nameof(IsNonListTextBlock));
        OnPropertyChanged(nameof(IsQuote));
        OnPropertyChanged(nameof(BlockFontSize));
        OnPropertyChanged(nameof(BlockFontWeight));
        OnPropertyChanged(nameof(BlockFontFamily));
        OnPropertyChanged(nameof(BlockPlaceholder));

        bool wasList = IsListContainerType(oldValue);
        bool isNowList = IsListContainerType(newValue);

        if (!wasList && isNowList)
        {
            ExpandMultilineTextIntoLinesIfNeeded();
        }
        else if (wasList && !isNowList)
        {
            CollapseLinesIntoSingleTextIfNeeded();
        }

        foreach (NoteBlockLineViewModel line in Lines)
        {
            line.NotifyParentStylePropertiesChanged();
        }

        if (!_suppressNotifications)
        {
            ContentChanged?.Invoke();
        }
    }

    partial void OnIsCheckedChanged(bool value)
    {
        if (!_suppressNotifications)
        {
            BeforeMutating?.Invoke();
        }

        if (!_syncingLineZero && Lines.Count > 0)
        {
            _syncingLineZero = true;
            try
            {
                Lines[0].SetCheckedSilent(value);
            }
            finally
            {
                _syncingLineZero = false;
            }
        }

        if (!_suppressNotifications)
        {
            ContentChanged?.Invoke();
        }
    }

    partial void OnLanguageChanged(string? value)
    {
        if (!_suppressNotifications)
        {
            ContentChanged?.Invoke();
        }
    }

    partial void OnIsEditingChanged(bool value)
    {
        if (!value)
        {
            SyncRunsIfDirty();
            if (BlockType != NoteBlockType.Code && NoteBlockLineViewModel.ContainsHighlightMarkupTag(EditableText))
            {
                _syncingEditable = true;
                try
                {
                    SyncEditableFromRawInternal(RawMarkupText ?? string.Empty);
                }
                finally
                {
                    _syncingEditable = false;
                }
            }

            foreach (NoteBlockLineViewModel line in Lines)
            {
                line.IsEditing = false;
            }
        }
        else if (IsListContainer && Lines.Count > 0 && !Lines.Any(l => l.IsEditing))
        {
            NoteBlockLineViewModel target = ActiveLine is not null && Lines.Contains(ActiveLine)
                ? ActiveLine
                : Lines[0];
            ActiveLine = target;
            target.IsEditing = true;
        }
    }

    partial void OnEditableTextChanged(string value)
    {
        if (_syncingEditable)
        {
            return;
        }

        string safeValue = value ?? string.Empty;
        string prev = _lastEditableText;
        _lastEditableText = safeValue;

        IReadOnlyList<TextHighlightSpan> adjusted = BlockType == NoteBlockType.Code
            ? []
            : InlineMarkupParser.AdjustHighlightSpansForTextEdit(HighlightSpans, prev, safeValue);

        string composed = BlockType == NoteBlockType.Code
            ? safeValue
            : InlineMarkupParser.ComposeMarkupWithHighlightSpans(safeValue, adjusted);

        _syncingEditable = true;
        try
        {
            HighlightSpans = adjusted;
            RawMarkupText = composed;
        }
        finally
        {
            _syncingEditable = false;
        }
    }

    partial void OnRawMarkupTextChanged(string value)
    {
        if (!_suppressShortcuts && BlockType != NoteBlockType.Code && TryApplyMarkdownPrefixShortcut(value))
        {
            return;
        }

        if (!_syncingEditable)
        {
            _syncingEditable = true;
            try
            {
                SyncEditableFromRawInternal(value);
            }
            finally
            {
                _syncingEditable = false;
            }
        }

        if (IsEditing)
        {
            _runsDirty = true;
        }
        else
        {
            Runs = InlineMarkupParser.Parse(value);
            _runsDirty = false;
        }

        if (!_syncingLineZero && Lines.Count > 0)
        {
            _syncingLineZero = true;
            try
            {
                Lines[0].SetRawTextSilent(value);
            }
            finally
            {
                _syncingLineZero = false;
            }
        }

        if (!_suppressNotifications)
        {
            ContentChanged?.Invoke();
        }
    }

    public void SetEditableWithSpansWithoutShortcut(string editable, IReadOnlyList<TextHighlightSpan> spans)
    {
        _suppressShortcuts = true;
        _syncingEditable = true;
        try
        {
            IReadOnlyList<TextHighlightSpan> normalized = BlockType == NoteBlockType.Code
                ? []
                : InlineMarkupParser.NormalizeHighlightSpans(spans, editable.Length);
            _lastEditableText = editable;
            EditableText = editable;
            HighlightSpans = normalized;
            RawMarkupText = BlockType == NoteBlockType.Code
                ? editable
                : InlineMarkupParser.ComposeMarkupWithHighlightSpans(editable, normalized);
            if (IsEditing)
            {
                _runsDirty = true;
            }
            else
            {
                Runs = InlineMarkupParser.Parse(RawMarkupText);
                _runsDirty = false;
            }

            if (!_syncingLineZero && Lines.Count > 0)
            {
                _syncingLineZero = true;
                try
                {
                    Lines[0].SetEditableWithSpans(editable, normalized, suppressNotifications: true);
                }
                finally
                {
                    _syncingLineZero = false;
                }
            }

            if (!_suppressNotifications)
            {
                ContentChanged?.Invoke();
            }
        }
        finally
        {
            _syncingEditable = false;
            _suppressShortcuts = false;
        }
    }

    private void SyncEditableFromRawInternal(string value)
    {
        (string editable, IReadOnlyList<TextHighlightSpan> spans) = BlockType == NoteBlockType.Code
            ? (value ?? string.Empty, (IReadOnlyList<TextHighlightSpan>)[])
            : InlineMarkupParser.ExtractEditableAndHighlightSpans(value);
        _lastEditableText = editable;
        EditableText = editable;
        HighlightSpans = spans;
    }

    public void SyncRunsIfDirty()
    {
        if (!_runsDirty)
        {
            return;
        }

        Runs = InlineMarkupParser.Parse(RawMarkupText ?? string.Empty);
        _runsDirty = false;
    }

    public void SetRawTextWithoutShortcut(string value)
    {
        _suppressShortcuts = true;
        try
        {
            RawMarkupText = value;
        }
        finally
        {
            _suppressShortcuts = false;
        }
    }

    public void SetBlockTypeSilent(NoteBlockType type)
    {
        _suppressNotifications = true;
        try
        {
            BlockType = type;
        }
        finally
        {
            _suppressNotifications = false;
        }
    }

    public NoteBlock ToDomainBlock()
    {
        SyncRunsIfDirty();

        if (BlockType == NoteBlockType.Divider)
        {
            return new NoteBlock(Id, NoteBlockType.Divider, []);
        }

        if (BlockType == NoteBlockType.Image)
        {
            return new NoteBlock(Id, NoteBlockType.Image, [], AttachmentId: AttachmentId, Caption: Caption);
        }

        if (BlockType == NoteBlockType.Attachment)
        {
            return new NoteBlock(Id, NoteBlockType.Attachment, [], AttachmentId: AttachmentId, Caption: Caption ?? AttachmentFileName);
        }

        if (BlockType == NoteBlockType.InkCanvas)
        {
            return new NoteBlock(Id, NoteBlockType.InkCanvas, [], Caption: Caption, Ink: InkData ?? InkCanvasData.CreateDefaultCanvas());
        }

        if (BlockType == NoteBlockType.PdfDocument)
        {
            return new NoteBlock(Id, NoteBlockType.PdfDocument, [], AttachmentId: AttachmentId, Caption: Caption ?? AttachmentFileName, Ink: InkData ?? InkCanvasData.CreateForPdf());
        }

        if (IsListContainer && Lines.Count > 0)
        {
            Lines[0].SyncRunsIfDirty();
            IReadOnlyList<TextRun> firstRuns = Lines[0].Runs;
            bool firstChecked = Lines[0].IsChecked;
            IReadOnlyList<NoteBlockItem>? extraItems = Lines.Count > 1
                ? Lines.Skip(1).Select(l => l.ToBlockItem()).ToList()
                : null;

            return new NoteBlock(Id, BlockType, firstRuns, IsChecked: firstChecked, Language: Language, ExtraItems: extraItems);
        }

        return new NoteBlock(Id, BlockType, Runs, IsChecked: IsChecked, Language: Language);
    }

    public void UpdateInkData(InkCanvasData data)
    {
        if (ReferenceEquals(InkData, data))
        {
            return;
        }

        InkData = data;
        if (!_suppressNotifications)
        {
            ContentChanged?.Invoke();
        }
    }

    public async Task<PdfPageRenderResult?> RenderPdfPageAsync(
        int pageIndex,
        int targetWidthPixels,
        CancellationToken ct = default)
    {
        if (_pdfRenderer is null || string.IsNullOrWhiteSpace(AttachmentLocalPath) || !File.Exists(AttachmentLocalPath))
        {
            return null;
        }

        return await _pdfRenderer.RenderPageAsync(AttachmentLocalPath, pageIndex, targetWidthPixels, ct).ConfigureAwait(false);
    }

    public void ConvertToPdfDocumentBlock()
    {
        if (BlockType != NoteBlockType.Attachment || !AttachmentId.HasValue)
        {
            return;
        }

        InkData ??= InkCanvasData.CreateForPdf();
        BlockType = NoteBlockType.PdfDocument;
    }

    private void ExpandMultilineTextIntoLinesIfNeeded()
    {
        if (Lines.Count != 1)
        {
            return;
        }

        string current = RawMarkupText ?? string.Empty;
        if (!current.Contains('\n', StringComparison.Ordinal))
        {
            return;
        }

        string[] parts = current.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        _syncingLineZero = true;
        try
        {
            Lines[0].SetRawTextSilent(parts[0]);
            RawMarkupText = parts[0];
            Runs = InlineMarkupParser.Parse(parts[0]);
            _runsDirty = false;
            for (int i = 1; i < parts.Length; i++)
            {
                Lines.Add(new NoteBlockLineViewModel(
                    Guid.CreateVersion7(),
                    this,
                    InlineMarkupParser.Parse(parts[i]),
                    isChecked: false));
            }
        }
        finally
        {
            _syncingLineZero = false;
        }
    }

    private void CollapseLinesIntoSingleTextIfNeeded()
    {
        if (Lines.Count <= 1)
        {
            return;
        }

        string combined = string.Join("\n", Lines.Select(l => l.RawMarkupText ?? string.Empty));
        _syncingLineZero = true;
        try
        {
            while (Lines.Count > 1)
            {
                Lines.RemoveAt(Lines.Count - 1);
            }

            Lines[0].SetRawTextSilent(combined);
            SetRawTextWithoutShortcut(combined);
            Runs = InlineMarkupParser.Parse(combined);
            _runsDirty = false;
            ActiveLine = Lines[0];
        }
        finally
        {
            _syncingLineZero = false;
        }
    }

    private static bool IsListContainerType(NoteBlockType type) =>
        type is NoteBlockType.Checklist or NoteBlockType.BulletedList or NoteBlockType.NumberedList;

    private bool TryApplyMarkdownPrefixShortcut(string value)
    {
        if (!TryMatchBlockShortcut(
                value,
                out NoteBlockType targetType,
                out bool checkedState,
                out string remainingText))
        {
            return false;
        }

        BeforeMutating?.Invoke();

        _suppressShortcuts = true;
        _suppressNotifications = true;
        _syncingLineZero = true;
        try
        {
            BlockType = targetType;
            IsChecked = checkedState;
            RawMarkupText = remainingText;
            SyncEditableFromRawInternal(remainingText);
            Runs = targetType == NoteBlockType.Divider
                ? []
                : InlineMarkupParser.Parse(remainingText);
            _runsDirty = false;

            if (Lines.Count > 0)
            {
                Lines[0].SetCheckedSilent(checkedState);
                Lines[0].SetRawTextSilent(remainingText);
                if (IsEditing && IsListContainerType(targetType))
                {
                    Lines[0].IsEditing = true;
                    ActiveLine = Lines[0];
                }
            }
        }
        finally
        {
            _suppressShortcuts = false;
            _suppressNotifications = false;
            _syncingLineZero = false;
        }

        if (targetType == NoteBlockType.Divider)
        {
            DividerShortcutTriggered?.Invoke(this);
        }

        ShortcutApplied?.Invoke(this);
        ContentChanged?.Invoke();
        return true;
    }

    private static bool TryMatchBlockShortcut(
        string value,
        out NoteBlockType targetType,
        out bool checkedState,
        out string remainingText)
    {
        targetType = NoteBlockType.Paragraph;
        checkedState = false;
        remainingText = string.Empty;

        if (string.IsNullOrEmpty(value) || value[0] != '\\')
        {
            return false;
        }

        string candidate = value[1..];
        if (string.IsNullOrEmpty(candidate))
        {
            return false;
        }

        if (candidate.Equals("```", StringComparison.Ordinal) ||
            candidate.StartsWith("``` ", StringComparison.Ordinal))
        {
            targetType = NoteBlockType.Code;
            remainingText = candidate.Length > 3 ? candidate[4..] : string.Empty;
            return true;
        }

        if (candidate.Equals("---", StringComparison.Ordinal) ||
            candidate.StartsWith("--- ", StringComparison.Ordinal))
        {
            targetType = NoteBlockType.Divider;
            remainingText = string.Empty;
            return true;
        }

        ReadOnlySpan<(string Prefix, NoteBlockType Type, bool Checked)> standardPrefixes =
        [
            ("### ", NoteBlockType.Heading3, false),
            ("## ", NoteBlockType.Heading2, false),
            ("# ", NoteBlockType.Heading1, false),
            ("- ", NoteBlockType.BulletedList, false),
            ("* ", NoteBlockType.BulletedList, false),
            ("1. ", NoteBlockType.NumberedList, false),
            ("[] ", NoteBlockType.Checklist, false),
            ("[ ] ", NoteBlockType.Checklist, false),
            ("[x] ", NoteBlockType.Checklist, true),
            ("[X] ", NoteBlockType.Checklist, true),
            ("> ", NoteBlockType.Quote, false)
        ];

        foreach ((string prefix, NoteBlockType type, bool isChecked) in standardPrefixes)
        {
            if (candidate.StartsWith(prefix, StringComparison.Ordinal))
            {
                targetType = type;
                checkedState = isChecked;
                remainingText = candidate[prefix.Length..];
                return true;
            }
        }

        ReadOnlySpan<(string Prefix, NoteBlockType Type, bool Checked)> backslashAliases =
        [
            ("h1 ", NoteBlockType.Heading1, false),
            ("h2 ", NoteBlockType.Heading2, false),
            ("h3 ", NoteBlockType.Heading3, false),
            ("check ", NoteBlockType.Checklist, false),
            ("todo ", NoteBlockType.Checklist, false),
            ("lista ", NoteBlockType.BulletedList, false),
            ("list ", NoteBlockType.BulletedList, false),
            ("num ", NoteBlockType.NumberedList, false),
            ("quote ", NoteBlockType.Quote, false),
            ("citacao ", NoteBlockType.Quote, false),
            ("code ", NoteBlockType.Code, false),
            ("codigo ", NoteBlockType.Code, false),
            ("hr ", NoteBlockType.Divider, false),
            ("div ", NoteBlockType.Divider, false),
            ("draw ", NoteBlockType.InkCanvas, false),
            ("lousa ", NoteBlockType.InkCanvas, false),
            ("caneta ", NoteBlockType.InkCanvas, false),
            ("desenho ", NoteBlockType.InkCanvas, false)
        ];

        foreach ((string prefix, NoteBlockType type, bool isChecked) in backslashAliases)
        {
            if (candidate.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                targetType = type;
                checkedState = isChecked;
                remainingText = type == NoteBlockType.Divider ? string.Empty : candidate[prefix.Length..];
                return true;
            }
        }

        return false;
    }
}
