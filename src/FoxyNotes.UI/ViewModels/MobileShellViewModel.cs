using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FoxyNotes.Application.Abstractions;
using FoxyNotes.Application.Models;
using FoxyNotes.UI.Services;
using Microsoft.Extensions.DependencyInjection;

namespace FoxyNotes.UI.ViewModels;

public enum MobileNavigationTab
{
    Notes = 0,
    Notebooks = 1,
    Tags = 2,
    Guide = 3,
    Settings = 4
}

public enum MobileContextTargetKind
{
    None = 0,
    Note = 1,
    Notebook = 2
}

public sealed partial class MobileShellViewModel : ViewModelBase
{
    private readonly IShareContentService _shareService;
    private readonly IUiDispatcher _dispatcher;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IFileLauncher? _fileLauncher;
    private CancellationTokenSource? _toastCts;
    private TaskCompletionSource<bool>? _updateSheetTcs;

    private MobileContextTargetKind _contextTargetKind;
    private Guid _contextTargetId;
    private Guid _contextSourceNotebookId;
    private bool _contextCanDelete;

    public MobileShellViewModel(
        MainShellViewModel shell,
        IShareContentService shareService,
        IUiDispatcher dispatcher,
        IServiceScopeFactory scopeFactory,
        IFileLauncher? fileLauncher = null)
    {
        Shell = shell;
        _shareService = shareService;
        _dispatcher = dispatcher;
        _scopeFactory = scopeFactory;
        _fileLauncher = fileLauncher;

        Shell.Settings.RequestOpenUpdateDialogAsync = OpenMobileUpdateSheetAsync;
    }

    public Func<string, Task>? RequestOpenExternalUriAsync { get; set; }

    public MainShellViewModel Shell { get; }

    public ObservableCollection<NotebookSummaryDto> AvailableMoveTargets { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotesTab))]
    [NotifyPropertyChangedFor(nameof(IsNotebooksTab))]
    [NotifyPropertyChangedFor(nameof(IsTagsTab))]
    [NotifyPropertyChangedFor(nameof(IsGuideTab))]
    [NotifyPropertyChangedFor(nameof(IsSettingsTab))]
    [NotifyPropertyChangedFor(nameof(ShowNotesListStage))]
    [NotifyPropertyChangedFor(nameof(ShowNotebooksStage))]
    [NotifyPropertyChangedFor(nameof(ShowTagsStage))]
    [NotifyPropertyChangedFor(nameof(ShowGuideStage))]
    [NotifyPropertyChangedFor(nameof(ShowSettingsStage))]
    [NotifyPropertyChangedFor(nameof(ShowFloatingActionButton))]
    private MobileNavigationTab _activeTab = MobileNavigationTab.Notes;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowNotesListStage))]
    [NotifyPropertyChangedFor(nameof(ShowNotebooksStage))]
    [NotifyPropertyChangedFor(nameof(ShowTagsStage))]
    [NotifyPropertyChangedFor(nameof(ShowGuideStage))]
    [NotifyPropertyChangedFor(nameof(ShowSettingsStage))]
    [NotifyPropertyChangedFor(nameof(ShowFloatingActionButton))]
    private bool _isEditorScreenOpen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMobileToast))]
    private string? _mobileToastMessage;

    [ObservableProperty]
    private bool _isActionSheetOpen;

    [ObservableProperty]
    private string _actionSheetTitle = string.Empty;

    [ObservableProperty]
    private string _actionSheetSubtitle = string.Empty;

    [ObservableProperty]
    private string _moveActionLabel = "Mover";

    [ObservableProperty]
    private bool _canDeleteContextTarget = true;

    [ObservableProperty]
    private bool _isMoveSheetOpen;

    [ObservableProperty]
    private string _moveSheetTitle = "Mover para caderno";

    [ObservableProperty]
    private bool _hasMoveTargets;

    [ObservableProperty]
    private bool _isDeleteNoteConfirmOpen;

    [ObservableProperty]
    private string _deleteNoteConfirmTitle = string.Empty;

    [ObservableProperty]
    private DeleteNotebookDialogViewModel? _mobileDeleteNotebookVm;

    [ObservableProperty]
    private bool _isDeleteNotebookSheetOpen;

    [ObservableProperty]
    private bool _isCreateNoteChooserOpen;

    [ObservableProperty]
    private UpdateDialogViewModel? _mobileUpdateVm;

    [ObservableProperty]
    private bool _isUpdateSheetOpen;

    public bool IsNotesTab => ActiveTab == MobileNavigationTab.Notes;
    public bool IsNotebooksTab => ActiveTab == MobileNavigationTab.Notebooks;
    public bool IsTagsTab => ActiveTab == MobileNavigationTab.Tags;
    public bool IsGuideTab => ActiveTab == MobileNavigationTab.Guide;
    public bool IsSettingsTab => ActiveTab == MobileNavigationTab.Settings;

    public bool ShowNotesListStage => !IsEditorScreenOpen && ActiveTab == MobileNavigationTab.Notes;
    public bool ShowNotebooksStage => !IsEditorScreenOpen && ActiveTab == MobileNavigationTab.Notebooks;
    public bool ShowTagsStage => !IsEditorScreenOpen && ActiveTab == MobileNavigationTab.Tags;
    public bool ShowGuideStage => !IsEditorScreenOpen && ActiveTab == MobileNavigationTab.Guide;
    public bool ShowSettingsStage => !IsEditorScreenOpen && ActiveTab == MobileNavigationTab.Settings;
    public bool ShowFloatingActionButton =>
        !IsEditorScreenOpen &&
        ActiveTab is not MobileNavigationTab.Settings and not MobileNavigationTab.Guide;
    public bool HasMobileToast => !string.IsNullOrWhiteSpace(MobileToastMessage);

    public async Task InitializeAsync(CancellationToken ct = default) =>
        await Shell.InitializeAsync(ct);

    [RelayCommand]
    private Task OpenGuideAsync() => SelectTabAsync(MobileNavigationTab.Guide);

    [RelayCommand]
    private async Task SelectTabAsync(MobileNavigationTab tab)
    {
        CloseOverlays();

        if (IsEditorScreenOpen)
        {
            await Shell.FlushPendingSaveAsync();
            IsEditorScreenOpen = false;
        }

        if (tab == MobileNavigationTab.Settings)
        {
            await Shell.OpenSettingsCommand.ExecuteAsync(null);
        }
        else if (Shell.IsSettingsOpen)
        {
            await Shell.CloseSettingsCommand.ExecuteAsync(null);
        }

        ActiveTab = tab;
    }

    [RelayCommand]
    private async Task OpenNoteAsync(NoteListItemViewModel note)
    {
        CloseOverlays();
        await Shell.SelectNoteCommand.ExecuteAsync(note);
        IsEditorScreenOpen = true;
    }

    [RelayCommand]
    private async Task OpenNotebookFilterAsync(NotebookNavItemViewModel notebook)
    {
        CloseOverlays();
        await Shell.SelectNotebookCommand.ExecuteAsync(notebook);
        ActiveTab = MobileNavigationTab.Notes;
        IsEditorScreenOpen = false;
    }

    [RelayCommand]
    private async Task OpenTagFilterAsync(TagNavItemViewModel tag)
    {
        CloseOverlays();
        await Shell.SelectTagCommand.ExecuteAsync(tag);
        ActiveTab = MobileNavigationTab.Notes;
        IsEditorScreenOpen = false;
    }

    [RelayCommand]
    private void OpenNoteActions(NoteListItemViewModel note)
    {
        CloseOverlays();
        _contextTargetKind = MobileContextTargetKind.Note;
        _contextTargetId = note.Id;
        _contextSourceNotebookId = note.NotebookId;
        _contextCanDelete = true;

        ActionSheetTitle = note.DisplayTitle;
        ActionSheetSubtitle = $"Caderno: {note.NotebookName}";
        MoveActionLabel = "Mover para outro caderno";
        CanDeleteContextTarget = true;
        IsActionSheetOpen = true;
    }

    [RelayCommand]
    private void OpenNotebookActions(NotebookNavItemViewModel notebook)
    {
        CloseOverlays();
        _contextTargetKind = MobileContextTargetKind.Notebook;
        _contextTargetId = notebook.Id;
        _contextSourceNotebookId = notebook.Id;
        _contextCanDelete = notebook.CanModifyLifecycle;

        ActionSheetTitle = notebook.Name;
        ActionSheetSubtitle = $"{notebook.NoteCount} nota(s)";
        MoveActionLabel = "Mover notas para outro caderno";
        CanDeleteContextTarget = notebook.CanModifyLifecycle;
        IsActionSheetOpen = true;
    }

    [RelayCommand]
    private void RequestDeleteNoteMobile(NoteListItemViewModel note)
    {
        CloseOverlays();
        _contextTargetKind = MobileContextTargetKind.Note;
        _contextTargetId = note.Id;
        _contextSourceNotebookId = note.NotebookId;
        _contextCanDelete = true;

        DeleteNoteConfirmTitle = note.DisplayTitle;
        IsDeleteNoteConfirmOpen = true;
    }

    [RelayCommand]
    private async Task RequestDeleteNotebookMobileAsync(NotebookNavItemViewModel notebook)
    {
        if (!notebook.CanModifyLifecycle)
        {
            ShowToast("O caderno padrão não pode ser excluído.");
            return;
        }

        CloseOverlays();
        _contextTargetKind = MobileContextTargetKind.Notebook;
        _contextTargetId = notebook.Id;
        _contextSourceNotebookId = notebook.Id;
        _contextCanDelete = true;

        await OpenDeleteNotebookSheetInternalAsync(notebook.Id, notebook.Summary);
    }

    [RelayCommand]
    private async Task DuplicateContextTargetAsync()
    {
        MobileContextTargetKind kind = _contextTargetKind;
        Guid targetId = _contextTargetId;
        IsActionSheetOpen = false;

        if (kind == MobileContextTargetKind.Note)
        {
            NoteDetailDto? copy = await Shell.DuplicateNoteByIdAsync(targetId, selectCopy: false);
            if (copy is not null)
            {
                ShowToast("Cópia da nota criada.");
            }
        }
        else if (kind == MobileContextTargetKind.Notebook)
        {
            NotebookSummaryDto? copy = await Shell.DuplicateNotebookByIdAsync(targetId);
            if (copy is not null)
            {
                ShowToast($"Caderno '{copy.Name}' criado.");
            }
        }
    }

    [RelayCommand]
    private async Task OpenMoveSheetFromContextAsync()
    {
        IsActionSheetOpen = false;
        IReadOnlyList<NotebookSummaryDto> candidates = await LoadActiveTargetNotebooksAsync(_contextSourceNotebookId);

        AvailableMoveTargets.Clear();
        foreach (NotebookSummaryDto nb in candidates)
        {
            AvailableMoveTargets.Add(nb);
        }

        HasMoveTargets = AvailableMoveTargets.Count > 0;
        MoveSheetTitle = _contextTargetKind == MobileContextTargetKind.Notebook
            ? "Mover notas do caderno para:"
            : "Mover nota para:";
        IsMoveSheetOpen = true;
    }

    [RelayCommand]
    private async Task ConfirmMoveToTargetAsync(NotebookSummaryDto targetNotebook)
    {
        MobileContextTargetKind kind = _contextTargetKind;
        Guid targetId = _contextTargetId;
        IsMoveSheetOpen = false;

        if (kind == MobileContextTargetKind.Note)
        {
            bool moved = await Shell.MoveNoteByIdAsync(targetId, targetNotebook.Id);
            if (moved)
            {
                ShowToast($"Nota movida para '{targetNotebook.Name}'.");
            }
        }
        else if (kind == MobileContextTargetKind.Notebook)
        {
            int count = await Shell.MoveAllNotebookNotesByIdAsync(targetId, targetNotebook.Id);
            ShowToast(count > 0
                ? $"{count} nota(s) movida(s) para '{targetNotebook.Name}'."
                : "O caderno não tinha notas ativas para mover.");
        }
    }

    [RelayCommand]
    private async Task RequestDeleteFromActionSheetAsync()
    {
        IsActionSheetOpen = false;
        if (!_contextCanDelete)
        {
            ShowToast("O caderno padrão não pode ser excluído.");
            return;
        }

        if (_contextTargetKind == MobileContextTargetKind.Note)
        {
            DeleteNoteConfirmTitle = ActionSheetTitle;
            IsDeleteNoteConfirmOpen = true;
        }
        else if (_contextTargetKind == MobileContextTargetKind.Notebook)
        {
            NotebookNavItemViewModel? item = Shell.Notebooks.FirstOrDefault(n => n.Id == _contextTargetId);
            if (item is not null)
            {
                await OpenDeleteNotebookSheetInternalAsync(item.Id, item.Summary);
            }
        }
    }

    [RelayCommand]
    private async Task ConfirmDeleteNoteMobileAsync()
    {
        Guid noteId = _contextTargetId;
        IsDeleteNoteConfirmOpen = false;
        await Shell.DeleteNoteByIdDirectAsync(noteId);
        ShowToast("Nota excluída.");
    }

    [RelayCommand]
    private void CloseOverlays()
    {
        IsActionSheetOpen = false;
        IsMoveSheetOpen = false;
        IsDeleteNoteConfirmOpen = false;
        IsDeleteNotebookSheetOpen = false;
        IsCreateNoteChooserOpen = false;
        MobileDeleteNotebookVm = null;

        if (IsUpdateSheetOpen)
        {
            if (MobileUpdateVm is not null)
            {
                MobileUpdateVm.CancelCommand.Execute(null);
            }
            else
            {
                IsUpdateSheetOpen = false;
                _updateSheetTcs?.TrySetResult(false);
                _updateSheetTcs = null;
            }
        }
    }

    [RelayCommand]
    private void OpenCreateNoteChooser()
    {
        CloseOverlays();
        IsCreateNoteChooserOpen = true;
    }

    [RelayCommand]
    private async Task CreateNoteFromFabAsync()
    {
        CloseOverlays();
        await Shell.CreateNewNoteCommand.ExecuteAsync(null);
        if (Shell.HasSelectedNote)
        {
            ActiveTab = MobileNavigationTab.Notes;
            IsEditorScreenOpen = true;
        }
    }

    [RelayCommand]
    private async Task CreateWhiteboardNoteFromFabAsync()
    {
        CloseOverlays();
        await Shell.CreateNewWhiteboardNoteCommand.ExecuteAsync(null);
        if (Shell.HasSelectedNote)
        {
            ActiveTab = MobileNavigationTab.Notes;
            IsEditorScreenOpen = true;
        }
    }

    [RelayCommand]
    private async Task BackToNotesListAsync()
    {
        if (!IsEditorScreenOpen)
        {
            return;
        }

        await Shell.FlushPendingSaveAsync();
        IsEditorScreenOpen = false;
    }

    [RelayCommand]
    private async Task ShareActiveNoteAsync()
    {
        if (!Shell.HasSelectedNote)
        {
            return;
        }

        string title = Shell.Editor.Title;
        string body = Shell.Editor.BuildDocument().ToPlainText();
        bool shared = await _shareService.ShareNoteAsync(title, body);
        ShowToast(shared
            ? "Nota pronta para compartilhamento."
            : "Não foi possível compartilhar a nota neste dispositivo.");
    }

    public async Task<bool> TryHandleSystemBackAsync()
    {
        if (IsActionSheetOpen ||
            IsMoveSheetOpen ||
            IsDeleteNoteConfirmOpen ||
            IsDeleteNotebookSheetOpen ||
            IsCreateNoteChooserOpen ||
            IsUpdateSheetOpen)
        {
            CloseOverlays();
            return true;
        }

        if (IsEditorScreenOpen)
        {
            await BackToNotesListAsync();
            return true;
        }

        if (ActiveTab != MobileNavigationTab.Notes)
        {
            await SelectTabAsync(MobileNavigationTab.Notes);
            return true;
        }

        return false;
    }

    public void ShowToast(string message)
    {
        MobileToastMessage = message;
        _toastCts?.Cancel();
        _toastCts?.Dispose();
        _toastCts = new CancellationTokenSource();
        CancellationToken token = _toastCts.Token;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(3000, token);
                if (!token.IsCancellationRequested)
                {
                    await _dispatcher.InvokeAsync(() =>
                    {
                        MobileToastMessage = null;
                        return Task.CompletedTask;
                    });
                }
            }
            catch (OperationCanceledException)
            {
            }
        }, token);
    }

    private async Task<IReadOnlyList<NotebookSummaryDto>> LoadActiveTargetNotebooksAsync(Guid excludeNotebookId)
    {
        IReadOnlyList<NotebookSummaryDto> active = await Shell.GetActiveNotebooksAsync(includeArchived: false);
        return active.Where(n => n.Id != excludeNotebookId).ToList();
    }

    private async Task OpenDeleteNotebookSheetInternalAsync(Guid notebookId, NotebookSummaryDto fallbackSummary)
    {
        IReadOnlyList<NotebookSummaryDto> allActive = await Shell.GetActiveNotebooksAsync(includeArchived: false);
        IReadOnlyList<NotebookSummaryDto> allWithArchived = await Shell.GetActiveNotebooksAsync(includeArchived: true);
        NotebookSummaryDto targetSummary = allWithArchived.FirstOrDefault(n => n.Id == notebookId) ?? fallbackSummary;

        var deleteVm = new DeleteNotebookDialogViewModel(targetSummary, allActive);
        deleteVm.CloseRequested += decision => _ = CompleteDeleteNotebookMobileAsync(notebookId, decision);
        MobileDeleteNotebookVm = deleteVm;
        IsDeleteNotebookSheetOpen = true;
    }

    private async Task CompleteDeleteNotebookMobileAsync(Guid notebookId, DeleteNotebookDecision? decision)
    {
        IsDeleteNotebookSheetOpen = false;
        MobileDeleteNotebookVm = null;

        if (decision is null)
        {
            return;
        }

        bool deleted = await Shell.DeleteNotebookDirectAsync(notebookId, decision.Mode, decision.TargetNotebookId);
        ShowToast(deleted
            ? "Caderno excluído."
            : (Shell.StatusErrorMessage ?? "Não foi possível excluir o caderno."));
    }

    private Task<bool> OpenMobileUpdateSheetAsync(AvailableUpdateInfoDto updateInfo)
    {
        CloseOverlays();

        _updateSheetTcs?.TrySetResult(false);
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _updateSheetTcs = tcs;

        var updateVm = new UpdateDialogViewModel(_scopeFactory, updateInfo)
        {
            RequestOpenExternalUriAsync = url =>
                RequestOpenExternalUriAsync is not null ? RequestOpenExternalUriAsync(url) : Task.CompletedTask,
            RequestOpenLocalInstallerAsync = path =>
                _fileLauncher is not null ? _fileLauncher.OpenLocalFileAsync(path) : Task.FromResult(false)
        };

        updateVm.CloseRequested += requiresExit =>
        {
            IsUpdateSheetOpen = false;
            MobileUpdateVm = null;
            if (ReferenceEquals(_updateSheetTcs, tcs))
            {
                _updateSheetTcs = null;
            }
            tcs.TrySetResult(requiresExit);
        };

        MobileUpdateVm = updateVm;
        IsUpdateSheetOpen = true;
        return tcs.Task;
    }
}
