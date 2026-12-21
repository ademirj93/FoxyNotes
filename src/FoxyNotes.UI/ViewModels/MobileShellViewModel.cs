using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FoxyNotes.Application.Abstractions;
using FoxyNotes.Application.Models;
using FoxyNotes.UI.Services;

namespace FoxyNotes.UI.ViewModels;

public enum MobileNavigationTab
{
    Notes = 0,
    Notebooks = 1,
    Tags = 2,
    Settings = 3
}

public sealed partial class MobileShellViewModel : ViewModelBase
{
    private readonly IShareContentService _shareService;
    private readonly IUiDispatcher _dispatcher;
    private CancellationTokenSource? _toastCts;

    public MobileShellViewModel(
        MainShellViewModel shell,
        IShareContentService shareService,
        IUiDispatcher dispatcher)
    {
        Shell = shell;
        _shareService = shareService;
        _dispatcher = dispatcher;
    }

    public MainShellViewModel Shell { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotesTab))]
    [NotifyPropertyChangedFor(nameof(IsNotebooksTab))]
    [NotifyPropertyChangedFor(nameof(IsTagsTab))]
    [NotifyPropertyChangedFor(nameof(IsSettingsTab))]
    [NotifyPropertyChangedFor(nameof(ShowNotesListStage))]
    [NotifyPropertyChangedFor(nameof(ShowNotebooksStage))]
    [NotifyPropertyChangedFor(nameof(ShowTagsStage))]
    [NotifyPropertyChangedFor(nameof(ShowSettingsStage))]
    [NotifyPropertyChangedFor(nameof(ShowFloatingActionButton))]
    private MobileNavigationTab _activeTab = MobileNavigationTab.Notes;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowNotesListStage))]
    [NotifyPropertyChangedFor(nameof(ShowNotebooksStage))]
    [NotifyPropertyChangedFor(nameof(ShowTagsStage))]
    [NotifyPropertyChangedFor(nameof(ShowSettingsStage))]
    [NotifyPropertyChangedFor(nameof(ShowFloatingActionButton))]
    private bool _isEditorScreenOpen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMobileToast))]
    private string? _mobileToastMessage;

    public bool IsNotesTab => ActiveTab == MobileNavigationTab.Notes;
    public bool IsNotebooksTab => ActiveTab == MobileNavigationTab.Notebooks;
    public bool IsTagsTab => ActiveTab == MobileNavigationTab.Tags;
    public bool IsSettingsTab => ActiveTab == MobileNavigationTab.Settings;

    public bool ShowNotesListStage => !IsEditorScreenOpen && ActiveTab == MobileNavigationTab.Notes;
    public bool ShowNotebooksStage => !IsEditorScreenOpen && ActiveTab == MobileNavigationTab.Notebooks;
    public bool ShowTagsStage => !IsEditorScreenOpen && ActiveTab == MobileNavigationTab.Tags;
    public bool ShowSettingsStage => !IsEditorScreenOpen && ActiveTab == MobileNavigationTab.Settings;
    public bool ShowFloatingActionButton => !IsEditorScreenOpen && ActiveTab != MobileNavigationTab.Settings;
    public bool HasMobileToast => !string.IsNullOrWhiteSpace(MobileToastMessage);

    public async Task InitializeAsync(CancellationToken ct = default) =>
        await Shell.InitializeAsync(ct);

    [RelayCommand]
    private async Task SelectTabAsync(MobileNavigationTab tab)
    {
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
        await Shell.SelectNoteCommand.ExecuteAsync(note);
        IsEditorScreenOpen = true;
    }

    [RelayCommand]
    private async Task OpenNotebookFilterAsync(NotebookNavItemViewModel notebook)
    {
        await Shell.SelectNotebookCommand.ExecuteAsync(notebook);
        ActiveTab = MobileNavigationTab.Notes;
        IsEditorScreenOpen = false;
    }

    [RelayCommand]
    private async Task OpenTagFilterAsync(TagNavItemViewModel tag)
    {
        await Shell.SelectTagCommand.ExecuteAsync(tag);
        ActiveTab = MobileNavigationTab.Notes;
        IsEditorScreenOpen = false;
    }

    [RelayCommand]
    private async Task CreateNoteFromFabAsync()
    {
        await Shell.CreateNewNoteCommand.ExecuteAsync(null);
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
}
