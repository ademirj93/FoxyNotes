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
        ICommand deleteCommand)
    {
        Summary = dto;
        SelectCommand = selectCommand;
        EditCommand = editCommand;
        ToggleArchiveCommand = toggleArchiveCommand;
        DeleteCommand = deleteCommand;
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

    public ICommand SelectCommand { get; }
    public ICommand EditCommand { get; }
    public ICommand ToggleArchiveCommand { get; }
    public ICommand DeleteCommand { get; }

    [ObservableProperty]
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
    public NoteListItemViewModel(NoteSummaryDto dto, ICommand selectCommand)
    {
        Id = dto.Id;
        NotebookId = dto.NotebookId;
        NotebookName = dto.NotebookName;
        NotebookColorHex = dto.NotebookColorHex;
        DisplayTitle = string.IsNullOrWhiteSpace(dto.Title) ? "Sem título" : dto.Title;
        PlainTextPreview = string.IsNullOrWhiteSpace(dto.PlainTextPreview) ? "Nota sem conteúdo" : dto.PlainTextPreview;
        IconKey = dto.IconKey;
        IconType = dto.IconType;
        IsFavorite = dto.IsFavorite;
        IsArchived = dto.IsArchived;
        IsPinned = dto.IsPinned;
        UpdatedAt = dto.UpdatedAt;
        Tags = dto.Tags;
        SelectCommand = selectCommand;
    }

    public Guid Id { get; }
    public Guid NotebookId { get; }
    public string NotebookName { get; }
    public string NotebookColorHex { get; }
    public string DisplayTitle { get; }
    public string PlainTextPreview { get; }
    public string IconKey { get; }
    public IconType IconType { get; }
    public bool IsFavorite { get; }
    public bool IsArchived { get; }
    public bool IsPinned { get; }
    public DateTimeOffset UpdatedAt { get; }
    public IReadOnlyList<TagSummaryDto> Tags { get; }
    public bool HasTags => Tags.Count > 0;
    public ICommand SelectCommand { get; }

    [ObservableProperty]
    private bool _isSelected;
}
