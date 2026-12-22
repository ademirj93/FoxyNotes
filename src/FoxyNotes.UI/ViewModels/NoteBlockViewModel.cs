using System.Windows.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using FoxyNotes.Application.Models;
using FoxyNotes.Domain.Documents;

namespace FoxyNotes.UI.ViewModels;

public sealed partial class NoteBlockViewModel : ViewModelBase, IDisposable
{
    private bool _suppressShortcuts;
    private bool _suppressNotifications;
    private bool _runsDirty;

    public NoteBlockViewModel(
        NoteBlock block,
        ICommand? openAttachmentCommand = null,
        ICommand? removeAttachmentBlockCommand = null,
        ICommand? duplicateBlockCommand = null,
        ICommand? deleteBlockCommand = null)
    {
        Id = block.Id;
        _blockType = block.Type;
        _isChecked = block.IsChecked;
        _language = block.Language;
        _attachmentId = block.AttachmentId;
        _caption = block.Caption;
        _runs = block.Runs.Count > 0 ? block.Runs : [new TextRun(string.Empty)];
        _rawMarkupText = InlineMarkupParser.Serialize(_runs);
        OpenAttachmentCommand = openAttachmentCommand;
        RemoveAttachmentBlockCommand = removeAttachmentBlockCommand;
        DuplicateBlockCommand = duplicateBlockCommand;
        DeleteBlockCommand = deleteBlockCommand;
    }

    public Guid Id { get; }
    public ICommand? OpenAttachmentCommand { get; }
    public ICommand? RemoveAttachmentBlockCommand { get; }
    public ICommand? DuplicateBlockCommand { get; }
    public ICommand? DeleteBlockCommand { get; }

    [ObservableProperty]
    private NoteBlockType _blockType;

    [ObservableProperty]
    private string _rawMarkupText;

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
    private string _attachmentFileName = string.Empty;

    [ObservableProperty]
    private long _attachmentSizeBytes;

    [ObservableProperty]
    private string _attachmentLocalPath = string.Empty;

    [ObservableProperty]
    private Bitmap? _imagePreview;

    [ObservableProperty]
    private int _listIndex = 1;

    [ObservableProperty]
    private bool _isEditing;

    public bool IsDivider => BlockType == NoteBlockType.Divider;
    public bool IsImage => BlockType == NoteBlockType.Image;
    public bool IsAttachment => BlockType == NoteBlockType.Attachment;
    public bool IsCode => BlockType == NoteBlockType.Code;
    public bool IsTextEditable => BlockType is not NoteBlockType.Divider and not NoteBlockType.Image and not NoteBlockType.Attachment;
    public bool IsStandardTextBlock => IsTextEditable && !IsCode;
    public bool IsChecklist => BlockType == NoteBlockType.Checklist;
    public bool IsBulleted => BlockType == NoteBlockType.BulletedList;
    public bool IsNumbered => BlockType == NoteBlockType.NumberedList;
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
        _ => "Escreva algo ou use #, ##, -, 1., [], > ..."
    };

    public event Action? ContentChanged;
    public event Action<NoteBlockViewModel>? DividerShortcutTriggered;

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

    partial void OnListIndexChanged(int value) => OnPropertyChanged(nameof(ListNumberLabel));

    partial void OnImagePreviewChanged(Bitmap? value) => OnPropertyChanged(nameof(HasImagePreview));

    partial void OnCaptionChanged(string? value)
    {
        if (!_suppressNotifications)
        {
            ContentChanged?.Invoke();
        }
    }

    partial void OnBlockTypeChanged(NoteBlockType value)
    {
        OnPropertyChanged(nameof(IsDivider));
        OnPropertyChanged(nameof(IsImage));
        OnPropertyChanged(nameof(IsAttachment));
        OnPropertyChanged(nameof(IsTextEditable));
        OnPropertyChanged(nameof(IsStandardTextBlock));
        OnPropertyChanged(nameof(IsChecklist));
        OnPropertyChanged(nameof(IsBulleted));
        OnPropertyChanged(nameof(IsNumbered));
        OnPropertyChanged(nameof(IsQuote));
        OnPropertyChanged(nameof(IsCode));
        OnPropertyChanged(nameof(BlockFontSize));
        OnPropertyChanged(nameof(BlockFontWeight));
        OnPropertyChanged(nameof(BlockFontFamily));
        OnPropertyChanged(nameof(BlockPlaceholder));

        if (!_suppressNotifications)
        {
            ContentChanged?.Invoke();
        }
    }

    partial void OnIsCheckedChanged(bool value)
    {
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
        }
    }

    partial void OnRawMarkupTextChanged(string value)
    {
        if (!_suppressShortcuts && BlockType == NoteBlockType.Paragraph && TryApplyMarkdownPrefixShortcut(value))
        {
            return;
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
            ContentChanged?.Invoke();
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
        return BlockType switch
        {
            NoteBlockType.Divider => new NoteBlock(Id, NoteBlockType.Divider, []),
            NoteBlockType.Image => new NoteBlock(Id, NoteBlockType.Image, [], AttachmentId: AttachmentId, Caption: Caption),
            NoteBlockType.Attachment => new NoteBlock(Id, NoteBlockType.Attachment, [], AttachmentId: AttachmentId, Caption: Caption ?? AttachmentFileName),
            _ => new NoteBlock(Id, BlockType, Runs, IsChecked: IsChecked, Language: Language)
        };
    }

    private bool TryApplyMarkdownPrefixShortcut(string value)
    {
        (string prefix, NoteBlockType targetType, bool checkedState)? matched = value switch
        {
            "# " => ("# ", NoteBlockType.Heading1, false),
            "## " => ("## ", NoteBlockType.Heading2, false),
            "### " => ("### ", NoteBlockType.Heading3, false),
            "- " or "* " => (value, NoteBlockType.BulletedList, false),
            "1. " => ("1. ", NoteBlockType.NumberedList, false),
            "[] " or "[ ] " => (value, NoteBlockType.Checklist, false),
            "[x] " or "[X] " => (value, NoteBlockType.Checklist, true),
            "> " => ("> ", NoteBlockType.Quote, false),
            "```" => ("```", NoteBlockType.Code, false),
            _ => null
        };

        if (matched is not null)
        {
            _suppressShortcuts = true;
            _suppressNotifications = true;
            try
            {
                BlockType = matched.Value.targetType;
                IsChecked = matched.Value.checkedState;
                RawMarkupText = string.Empty;
                Runs = [new TextRun(string.Empty)];
            }
            finally
            {
                _suppressShortcuts = false;
                _suppressNotifications = false;
            }

            ContentChanged?.Invoke();
            return true;
        }

        if (value == "---")
        {
            _suppressShortcuts = true;
            _suppressNotifications = true;
            try
            {
                BlockType = NoteBlockType.Divider;
                RawMarkupText = string.Empty;
                Runs = [];
            }
            finally
            {
                _suppressShortcuts = false;
                _suppressNotifications = false;
            }

            DividerShortcutTriggered?.Invoke(this);
            ContentChanged?.Invoke();
            return true;
        }

        return false;
    }
}
