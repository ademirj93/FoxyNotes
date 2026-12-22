using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FoxyNotes.Application.Models;

namespace FoxyNotes.UI.ViewModels;

public sealed partial class SelectNotebookDialogViewModel : ViewModelBase
{
    public SelectNotebookDialogViewModel(
        string title,
        string subtitle,
        IReadOnlyList<NotebookSummaryDto> availableTargets)
    {
        Title = title;
        Subtitle = subtitle;
        AvailableTargets = availableTargets;
        _selectedNotebook = availableTargets.FirstOrDefault();
    }

    public string Title { get; }
    public string Subtitle { get; }
    public IReadOnlyList<NotebookSummaryDto> AvailableTargets { get; }
    public bool HasTargets => AvailableTargets.Count > 0;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    private NotebookSummaryDto? _selectedNotebook;

    public event Action<Guid?>? CloseRequested;

    [RelayCommand(CanExecute = nameof(CanConfirm))]
    private void Confirm() => CloseRequested?.Invoke(SelectedNotebook?.Id);

    [RelayCommand]
    private void Cancel() => CloseRequested?.Invoke(null);

    private bool CanConfirm() => SelectedNotebook is not null;
}
