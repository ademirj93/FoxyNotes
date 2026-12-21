using System.Collections.ObjectModel;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FoxyNotes.Domain.Common;
using FoxyNotes.UI.Icons;

namespace FoxyNotes.UI.ViewModels;

public sealed record IconSelectionResult(string IconKey, IconType IconType);

public sealed class IconPickerItemViewModel
{
    public IconPickerItemViewModel(IconCatalogEntry entry, ICommand selectCommand)
    {
        Key = entry.Key;
        Label = entry.Label;
        Category = entry.Category;
        IconType = entry.IconType;
        SelectCommand = selectCommand;
    }

    public string Key { get; }
    public string Label { get; }
    public string Category { get; }
    public IconType IconType { get; }
    public ICommand SelectCommand { get; }
}

public sealed partial class CategoryChipViewModel : ViewModelBase
{
    public CategoryChipViewModel(string name, ICommand selectCommand, bool isSelected)
    {
        Name = name;
        SelectCommand = selectCommand;
        _isSelected = isSelected;
    }

    public string Name { get; }
    public ICommand SelectCommand { get; }

    [ObservableProperty]
    private bool _isSelected;
}

public sealed partial class IconPickerViewModel : ViewModelBase
{
    public IconPickerViewModel(bool allowBootstrapIcons = true, IconType initialTab = IconType.BootstrapIcon)
    {
        AllowBootstrapIcons = allowBootstrapIcons;
        _activeType = allowBootstrapIcons ? initialTab : IconType.Emoji;
        TitleText = allowBootstrapIcons ? "Selecionar ícone" : "Inserir emoji";

        RebuildCategories();
        RefreshItems();
    }

    public bool AllowBootstrapIcons { get; }
    public string TitleText { get; }

    public ObservableCollection<CategoryChipViewModel> Categories { get; } = [];
    public ObservableCollection<IconPickerItemViewModel> Items { get; } = [];

    [ObservableProperty]
    private IconType _activeType;

    [ObservableProperty]
    private string _selectedCategory = "Todas";

    [ObservableProperty]
    private string _searchQuery = string.Empty;

    public bool IsBootstrapTabActive => ActiveType == IconType.BootstrapIcon;
    public bool IsEmojiTabActive => ActiveType == IconType.Emoji;
    public bool HasNoItems => Items.Count == 0;

    public event Action<IconSelectionResult?>? SelectionCompleted;

    partial void OnActiveTypeChanged(IconType value)
    {
        OnPropertyChanged(nameof(IsBootstrapTabActive));
        OnPropertyChanged(nameof(IsEmojiTabActive));
        SelectedCategory = "Todas";
        RebuildCategories();
        RefreshItems();
    }

    partial void OnSearchQueryChanged(string value) => RefreshItems();

    [RelayCommand]
    private void SwitchToBootstrap()
    {
        if (AllowBootstrapIcons)
        {
            ActiveType = IconType.BootstrapIcon;
        }
    }

    [RelayCommand]
    private void SwitchToEmojis() => ActiveType = IconType.Emoji;

    [RelayCommand]
    private void SelectCategory(string category)
    {
        SelectedCategory = category;
        foreach (CategoryChipViewModel chip in Categories)
        {
            chip.IsSelected = string.Equals(chip.Name, category, StringComparison.OrdinalIgnoreCase);
        }

        RefreshItems();
    }

    [RelayCommand]
    private void SelectItem(IconPickerItemViewModel item) =>
        SelectionCompleted?.Invoke(new IconSelectionResult(item.Key, item.IconType));

    [RelayCommand]
    private void Cancel() => SelectionCompleted?.Invoke(null);

    private void RebuildCategories()
    {
        Categories.Clear();
        IReadOnlyList<string> source = ActiveType == IconType.BootstrapIcon
            ? IconCatalog.BootstrapCategories
            : IconCatalog.EmojiCategories;

        foreach (string cat in source)
        {
            Categories.Add(new CategoryChipViewModel(cat, SelectCategoryCommand, cat == SelectedCategory));
        }
    }

    private void RefreshItems()
    {
        Items.Clear();
        IReadOnlyList<IconCatalogEntry> filtered = IconCatalog.Filter(ActiveType, SelectedCategory, SearchQuery);
        foreach (IconCatalogEntry entry in filtered)
        {
            Items.Add(new IconPickerItemViewModel(entry, SelectItemCommand));
        }

        OnPropertyChanged(nameof(HasNoItems));
    }
}
