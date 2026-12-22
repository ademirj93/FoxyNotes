using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using FoxyNotes.Application.Models;
using FoxyNotes.Domain.Common;

namespace FoxyNotes.UI.ViewModels;

public enum DateFilterPreset
{
    Any = 0,
    Today = 1,
    Last7Days = 2,
    Last30Days = 3
}

public sealed partial class NotebookNavItemViewModel : ViewModelBase
{
    public NotebookNavItemViewModel(
        NotebookSummaryDto dto,
        ICommand selectCommand,
        ICommand editCommand,
        ICommand toggleArchiveCommand,
        ICommand deleteCommand,
        ICommand? duplicateCommand = null,
        ICommand? moveNotesCommand = null)
    {
        Summary = dto;
        SelectCommand = selectCommand;
        EditCommand = editCommand;
        ToggleArchiveCommand = toggleArchiveCommand;
        DeleteCommand = deleteCommand;
        DuplicateCommand = duplicateCommand;
        MoveNotesCommand = moveNotesCommand;
    }

    public NotebookSummaryDto Summary { get; }
    public Guid Id => Summary.Id;
    public string Name => Summary.Name;
    public string? Description => Summary.Description;
    public string IconKey => Summary.IconKey;
    public IconType IconType => Summary.IconType;
    public string ColorHex => Summary.ColorHex;
    public int NoteCount => Summary.NoteCount;
    public bool IsArchived => Summary.IsArchived;
    public bool IsDefault => Summary.IsDefault;
    public bool CanModifyLifecycle => !IsDefault;
    public string ArchiveActionText => IsArchived ? "Desarquivar" : "Arquivar";
    public bool ShowInlineDeleteButton => IsSelected && CanModifyLifecycle;

    public ICommand SelectCommand { get; }
    public ICommand EditCommand { get; }
    public ICommand ToggleArchiveCommand { get; }
    public ICommand DeleteCommand { get; }
    public ICommand? DuplicateCommand { get; }
    public ICommand? MoveNotesCommand { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowInlineDeleteButton))]
    private bool _isSelected;
}

public sealed partial class TagNavItemViewModel : ViewModelBase
{
    public TagNavItemViewModel(
        TagSummaryDto dto,
        ICommand selectCommand,
        ICommand editCommand,
        ICommand deleteCommand)
    {
        Summary = dto;
        SelectCommand = selectCommand;
        EditCommand = editCommand;
        DeleteCommand = deleteCommand;
    }

    public TagSummaryDto Summary { get; }
    public Guid Id => Summary.Id;
    public string Name => Summary.Name;
    public string IconKey => Summary.IconKey;
    public IconType IconType => Summary.IconType;
    public string ColorHex => Summary.ColorHex;
    public int NoteCount => Summary.NoteCount;

    public ICommand SelectCommand { get; }
    public ICommand EditCommand { get; }
    public ICommand DeleteCommand { get; }

    [ObservableProperty]
    private bool _isSelected;
}

public sealed class NoteTagChipViewModel
{
    public NoteTagChipViewModel(TagSummaryDto dto, ICommand removeCommand)
    {
        Id = dto.Id;
        Name = dto.Name;
        ColorHex = dto.ColorHex;
        IconKey = dto.IconKey;
        IconType = dto.IconType;
        RemoveCommand = removeCommand;
    }

    public Guid Id { get; }
    public string Name { get; }
    public string ColorHex { get; }
    public string IconKey { get; }
    public IconType IconType { get; }
    public ICommand RemoveCommand { get; }
}

public sealed partial class FilterTagChipViewModel : ViewModelBase
{
    public FilterTagChipViewModel(TagSummaryDto dto, ICommand toggleCommand, bool isSelected)
    {
        Id = dto.Id;
        Name = dto.Name;
        ColorHex = dto.ColorHex;
        IconKey = dto.IconKey;
        IconType = dto.IconType;
        ToggleCommand = toggleCommand;
        _isSelected = isSelected;
    }

    public Guid Id { get; }
    public string Name { get; }
    public string ColorHex { get; }
    public string IconKey { get; }
    public IconType IconType { get; }
    public ICommand ToggleCommand { get; }

    [ObservableProperty]
    private bool _isSelected;
}

public sealed partial class NoteListItemViewModel : ViewModelBase
{
    public NoteListItemViewModel(
        NoteSummaryDto dto,
        ICommand selectCommand,
        ICommand? duplicateCommand = null,
        ICommand? moveCommand = null,
        ICommand? deleteCommand = null)
    {
        Id = dto.Id;
        _notebookId = dto.NotebookId;
        _notebookName = dto.NotebookName;
        _notebookColorHex = dto.NotebookColorHex;
        _displayTitle = string.IsNullOrWhiteSpace(dto.Title) ? "Sem título" : dto.Title;
        _plainTextPreview = string.IsNullOrWhiteSpace(dto.PlainTextPreview) ? "Nota sem conteúdo" : dto.PlainTextPreview;
        _iconKey = dto.IconKey;
        _iconType = dto.IconType;
        _isFavorite = dto.IsFavorite;
        _isArchived = dto.IsArchived;
        _isPinned = dto.IsPinned;
        _updatedAt = dto.UpdatedAt;
        _tags = dto.Tags;
        SelectCommand = selectCommand;
        DuplicateCommand = duplicateCommand;
        MoveCommand = moveCommand;
        DeleteCommand = deleteCommand;
    }

    public Guid Id { get; }
    public ICommand SelectCommand { get; }
    public ICommand? DuplicateCommand { get; }
    public ICommand? MoveCommand { get; }
    public ICommand? DeleteCommand { get; }

    [ObservableProperty]
    private Guid _notebookId;

    [ObservableProperty]
    private string _notebookName;

    [ObservableProperty]
    private string _notebookColorHex;

    [ObservableProperty]
    private string _displayTitle;

    [ObservableProperty]
    private string _plainTextPreview;

    [ObservableProperty]
    private string _iconKey;

    [ObservableProperty]
    private IconType _iconType;

    [ObservableProperty]
    private bool _isFavorite;

    [ObservableProperty]
    private bool _isArchived;

    [ObservableProperty]
    private bool _isPinned;

    [ObservableProperty]
    private DateTimeOffset _updatedAt;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTags))]
    private IReadOnlyList<TagSummaryDto> _tags;

    public bool HasTags => Tags.Count > 0;

    [ObservableProperty]
    private bool _isSelected;

    public void UpdateFromDetail(NoteDetailDto detail)
    {
        NotebookId = detail.NotebookId;
        NotebookName = detail.NotebookName;
        NotebookColorHex = detail.NotebookColorHex;
        DisplayTitle = string.IsNullOrWhiteSpace(detail.Title) ? "Sem título" : detail.Title;
        string preview = detail.Document.ToPreviewText();
        PlainTextPreview = string.IsNullOrWhiteSpace(preview) ? "Nota sem conteúdo" : preview;
        IconKey = detail.IconKey;
        IconType = detail.IconType;
        IsFavorite = detail.IsFavorite;
        IsArchived = detail.IsArchived;
        IsPinned = detail.IsPinned;
        UpdatedAt = detail.UpdatedAt;
        Tags = detail.Tags;
    }
}
