using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FoxyNotes.Application.Models;
using FoxyNotes.Domain.Common;

namespace FoxyNotes.UI.ViewModels;

public sealed record TagEditorRequest(
    string Name,
    string ColorHex,
    string IconKey,
    IconType IconType);

public sealed partial class TagEditorDialogViewModel : ViewModelBase
{
    public TagEditorDialogViewModel(TagSummaryDto? existingTag = null)
    {
        IsEditMode = existingTag is not null;
        DialogTitle = IsEditMode ? "Editar tag" : "Nova tag";
        ConfirmButtonText = IsEditMode ? "Salvar" : "Criar tag";

        if (existingTag is not null)
        {
            _name = existingTag.Name;
            _selectedColor = existingTag.ColorHex;
            _selectedIcon = existingTag.IconKey;
            _selectedIconType = existingTag.IconType;
        }

        string[] colors = ["#0EA5E9", "#6366F1", "#10B981", "#F59E0B", "#EC4899", "#8B5CF6", "#EF4444", "#14B8A6"];
        AvailableColors = colors
            .Select(c => new SelectableOptionViewModel(c, SelectColorCommand, string.Equals(c, _selectedColor, StringComparison.OrdinalIgnoreCase)))
            .ToList();
    }

    public bool IsEditMode { get; }
    public string DialogTitle { get; }
    public string ConfirmButtonText { get; }
    public IReadOnlyList<SelectableOptionViewModel> AvailableColors { get; }

    public Func<Task<IconSelectionResult?>>? RequestPickIconAsync { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    private string _name = string.Empty;

    [ObservableProperty]
    private string _selectedColor = "#0EA5E9";

    [ObservableProperty]
    private string _selectedIcon = "🏷️";

    [ObservableProperty]
    private IconType _selectedIconType = IconType.Emoji;

    [ObservableProperty]
    private string? _errorMessage;

    public event Action<TagEditorRequest?>? CloseRequested;

    [RelayCommand]
    private void SelectColor(string color)
    {
        SelectedColor = color;
        foreach (SelectableOptionViewModel item in AvailableColors)
        {
            item.IsSelected = string.Equals(item.Value, color, StringComparison.OrdinalIgnoreCase);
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
    }

    [RelayCommand(CanExecute = nameof(CanConfirm))]
    private void Confirm()
    {
        if (string.IsNullOrWhiteSpace(Name))
        {
            ErrorMessage = "Informe o nome da tag.";
            return;
        }

        CloseRequested?.Invoke(new TagEditorRequest(
            Name.Trim(),
            SelectedColor,
            SelectedIcon,
            SelectedIconType));
    }

    [RelayCommand]
    private void Cancel() => CloseRequested?.Invoke(null);

    private bool CanConfirm() => !string.IsNullOrWhiteSpace(Name);
}
