using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FoxyNotes.Application.Models;
using FoxyNotes.Domain.Common;

namespace FoxyNotes.UI.ViewModels;

public sealed record DeleteNotebookDecision(
    NotebookDeleteMode Mode,
    Guid? TargetNotebookId);

public sealed partial class DeleteNotebookDialogViewModel : ViewModelBase
{
    public DeleteNotebookDialogViewModel(
        NotebookSummaryDto notebookToDelete,
        IReadOnlyList<NotebookSummaryDto> availableTargetNotebooks)
    {
        NotebookName = notebookToDelete.Name;
        NoteCount = notebookToDelete.NoteCount;
        AvailableTargets = availableTargetNotebooks
            .Where(nb => nb.Id != notebookToDelete.Id && !nb.IsArchived)
            .ToList();

        SelectedTargetNotebook = AvailableTargets.FirstOrDefault();
        _deleteMode = AvailableTargets.Count > 0
            ? NotebookDeleteMode.MoveNotesToAnotherNotebook
            : NotebookDeleteMode.DeleteNotesWithNotebook;
    }

    public string NotebookName { get; }
    public int NoteCount { get; }
    public bool HasNotes => NoteCount > 0;
    public IReadOnlyList<NotebookSummaryDto> AvailableTargets { get; }
    public bool CanMoveNotes => AvailableTargets.Count > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMoveMode))]
    [NotifyPropertyChangedFor(nameof(IsDeleteNotesMode))]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    private NotebookDeleteMode _deleteMode;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    private NotebookSummaryDto? _selectedTargetNotebook;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    private bool _explicitDeleteNotesConfirmed;

    public bool IsMoveMode => DeleteMode == NotebookDeleteMode.MoveNotesToAnotherNotebook;
    public bool IsDeleteNotesMode => DeleteMode == NotebookDeleteMode.DeleteNotesWithNotebook;

    public event Action<DeleteNotebookDecision?>? CloseRequested;

    [RelayCommand]
    private void ChooseMoveMode()
    {
        if (CanMoveNotes)
        {
            DeleteMode = NotebookDeleteMode.MoveNotesToAnotherNotebook;
        }
    }

    [RelayCommand]
    private void ChooseDeleteNotesMode() =>
        DeleteMode = NotebookDeleteMode.DeleteNotesWithNotebook;

    [RelayCommand(CanExecute = nameof(CanConfirm))]
    private void Confirm()
    {
        Guid? targetId = DeleteMode == NotebookDeleteMode.MoveNotesToAnotherNotebook
            ? SelectedTargetNotebook?.Id
            : null;

        CloseRequested?.Invoke(new DeleteNotebookDecision(DeleteMode, targetId));
    }

    [RelayCommand]
    private void Cancel() => CloseRequested?.Invoke(null);

    private bool CanConfirm()
    {
        if (!HasNotes)
        {
            return true;
        }

        if (DeleteMode == NotebookDeleteMode.MoveNotesToAnotherNotebook)
        {
            return SelectedTargetNotebook is not null;
        }

        return ExplicitDeleteNotesConfirmed;
    }
}
