using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FoxyNotes.Application.Models;
using FoxyNotes.Application.Services;
using FoxyNotes.Domain.Common;
using Microsoft.Extensions.DependencyInjection;

namespace FoxyNotes.UI.ViewModels;

public sealed partial class SelectableTagItemViewModel : ViewModelBase
{
    public SelectableTagItemViewModel(TagSummaryDto tag, bool isAssigned)
    {
        Id = tag.Id;
        Name = tag.Name;
        ColorHex = tag.ColorHex;
        IconKey = tag.IconKey;
        IconType = tag.IconType;
        _isAssigned = isAssigned;
    }

    public Guid Id { get; }
    public string Name { get; }
    public string ColorHex { get; }
    public string IconKey { get; }
    public IconType IconType { get; }

    [ObservableProperty]
    private bool _isAssigned;
}

public sealed partial class ManageNoteTagsDialogViewModel : ViewModelBase
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly List<SelectableTagItemViewModel> _allItems = [];

    public ManageNoteTagsDialogViewModel(
        IServiceScopeFactory scopeFactory,
        IReadOnlyList<TagSummaryDto> allTags,
        IReadOnlyCollection<Guid> assignedTagIds)
    {
        _scopeFactory = scopeFactory;
        foreach (TagSummaryDto tag in allTags)
        {
            _allItems.Add(new SelectableTagItemViewModel(tag, assignedTagIds.Contains(tag.Id)));
        }

        RefreshFiltered();
    }

    public ObservableCollection<SelectableTagItemViewModel> FilteredTags { get; } = [];

    [ObservableProperty]
    private string _searchQuery = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(QuickCreateTagCommand))]
    private string _newTagName = string.Empty;

    [ObservableProperty]
    private string? _errorMessage;

    public bool HasNoTags => FilteredTags.Count == 0;

    public event Action<IReadOnlyList<Guid>?>? CloseRequested;

    partial void OnSearchQueryChanged(string value) => RefreshFiltered();

    [RelayCommand(CanExecute = nameof(CanQuickCreate))]
    private async Task QuickCreateTagAsync()
    {
        ErrorMessage = null;
        try
        {
            await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
            ITagService tagService = scope.ServiceProvider.GetRequiredService<ITagService>();
            TagSummaryDto created = await tagService.CreateTagAsync(NewTagName.Trim());

            _allItems.Add(new SelectableTagItemViewModel(created, isAssigned: true));
            NewTagName = string.Empty;
            RefreshFiltered();
        }
        catch (DomainException ex)
        {
            ErrorMessage = ex.Message;
        }
    }

    [RelayCommand]
    private void Confirm()
    {
        List<Guid> selectedIds = _allItems
            .Where(t => t.IsAssigned)
            .Select(t => t.Id)
            .ToList();

        CloseRequested?.Invoke(selectedIds);
    }

    [RelayCommand]
    private void Cancel() => CloseRequested?.Invoke(null);

    private bool CanQuickCreate() => !string.IsNullOrWhiteSpace(NewTagName);

    private void RefreshFiltered()
    {
        FilteredTags.Clear();
        IEnumerable<SelectableTagItemViewModel> source = _allItems;

        if (!string.IsNullOrWhiteSpace(SearchQuery))
        {
            string q = SearchQuery.Trim();
            source = source.Where(t => t.Name.Contains(q, StringComparison.OrdinalIgnoreCase));
        }

        foreach (SelectableTagItemViewModel item in source.OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase))
        {
            FilteredTags.Add(item);
        }

        OnPropertyChanged(nameof(HasNoTags));
    }
}
