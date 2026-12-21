using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FoxyNotes.Application.Models;
using FoxyNotes.Domain.Common;

namespace FoxyNotes.UI.ViewModels;

public sealed record CreateNotebookRequest(
    string Name,
    string? Description,
    string IconKey,
    IconType IconType,
    string ColorHex);

public sealed partial class SelectableOptionViewModel : ViewModelBase
{
    public SelectableOptionViewModel(string value, ICommand selectCommand, bool isSelected = false)
    {
        Value = value;
        SelectCommand = selectCommand;
        _isSelected = isSelected;
    }

    public string Value { get; }
    public ICommand SelectCommand { get; }

    [ObservableProperty]
    private bool _isSelected;
}

public sealed partial class CreateNotebookDialogViewModel : ViewModelBase
{
    public CreateNotebookDialogViewModel(NotebookSummaryDto? existingNotebook = null)
    {
        IsEditMode = existingNotebook is not null;
        DialogTitle = IsEditMode ? "Editar caderno" : "Criar novo caderno";
        ConfirmButtonText = IsEditMode ? "Salvar alterações" : "Criar caderno";

        if (existingNotebook is not null)
        {
            _name = existingNotebook.Name;
            _description = existingNotebook.Description ?? string.Empty;
            _selectedColor = existingNotebook.ColorHex;
            _selectedIcon = existingNotebook.IconKey;
            _selectedIconType = existingNotebook.IconType;
        }

        string[] colors = ["#6366F1", "#0EA5E9", "#10B981", "#F59E0B", "#EC4899", "#8B5CF6", "#EF4444", "#64748B"];
        string[] icons = ["📓", "📘", "📗", "📙", "🗂️", "💡", "🚀", "🧪", "🏠", "💼"];

        AvailableColors = colors.Select(c => new SelectableOptionViewModel(c, SelectColorCommand, string.Equals(c, _selectedColor, StringComparison.OrdinalIgnoreCase))).ToList();
        AvailableIcons = icons.Select(i => new SelectableOptionViewModel(i, SelectIconCommand, _selectedIconType == IconType.Emoji && i == _selectedIcon)).ToList();
    }

    public bool IsEditMode { get; }
    public string DialogTitle { get; }
    public string ConfirmButtonText { get; }
    public IReadOnlyList<SelectableOptionViewModel> AvailableColors { get; }
    public IReadOnlyList<SelectableOptionViewModel> AvailableIcons { get; }

    public Func<Task<IconSelectionResult?>>? RequestPickIconAsync { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    private string _name = string.Empty;

    [ObservableProperty]
    private string _description = string.Empty;

    [ObservableProperty]
    private string _selectedColor = "#6366F1";

    [ObservableProperty]
    private string _selectedIcon = "📓";

    [ObservableProperty]
    private IconType _selectedIconType = IconType.Emoji;

    [ObservableProperty]
    private string? _errorMessage;

    public event Action<CreateNotebookRequest?>? CloseRequested;

    [RelayCommand]
    private void SelectColor(string color)
    {
        SelectedColor = color;
        foreach (SelectableOptionViewModel item in AvailableColors)
        {
            item.IsSelected = item.Value == color;
        }
    }

    [RelayCommand]
    private void SelectIcon(string icon)
    {
        SelectedIcon = icon;
        SelectedIconType = IconType.Emoji;
        foreach (SelectableOptionViewModel item in AvailableIcons)
        {
            item.IsSelected = item.Value == icon;
        }
    }

    [RelayCommand]
    private async Task OpenIconPickerAsync()
    {
        if (RequestPickIconAsync is null)
        {
            return;
        }

        IconSelectionResult? picked = await RequestPickIconAsync();
        if (picked is null)
        {
            return;
        }

        SelectedIcon = picked.IconKey;
        SelectedIconType = picked.IconType;
        foreach (SelectableOptionViewModel item in AvailableIcons)
        {
            item.IsSelected = picked.IconType == IconType.Emoji && item.Value == picked.IconKey;
        }
    }

    [RelayCommand(CanExecute = nameof(CanConfirm))]
    private void Confirm()
    {
        if (string.IsNullOrWhiteSpace(Name))
        {
            ErrorMessage = "Informe o nome do caderno.";
            return;
        }

        CloseRequested?.Invoke(new CreateNotebookRequest(
            Name.Trim(),
            string.IsNullOrWhiteSpace(Description) ? null : Description.Trim(),
            SelectedIcon,
            SelectedIconType,
            SelectedColor));
    }

    [RelayCommand]
    private void Cancel() => CloseRequested?.Invoke(null);

    private bool CanConfirm() => !string.IsNullOrWhiteSpace(Name);
}
