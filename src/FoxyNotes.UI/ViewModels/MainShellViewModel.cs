using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FoxyNotes.Application.Abstractions;
using FoxyNotes.Application.Models;
using FoxyNotes.Application.Services;
using FoxyNotes.Domain.Common;
using FoxyNotes.Domain.Documents;
using FoxyNotes.UI.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FoxyNotes.UI.ViewModels;

public sealed record NotebookFilterOption(Guid? NotebookId, string DisplayName);

public sealed record SettingsViewSlot(SettingsViewModel Settings);

public sealed partial class MainShellViewModel : ViewModelBase
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IThemeManager _themeManager;
    private readonly IUiDispatcher _dispatcher;
    private readonly IDateTimeProvider _clock;
    private readonly ILogger<MainShellViewModel> _logger;
    private readonly ISyncService? _syncService;

    private readonly List<TagSummaryDto> _allTagsCache = [];
    private readonly HashSet<Guid> _selectedFilterTagIds = [];
    private readonly CancellationTokenSource _shutdownCts = new();

    private SettingsViewSlot? _settingsSlot;
    private CancellationTokenSource? _autoSaveCts;
    private CancellationTokenSource? _searchCts;
    private DateTimeOffset? _lastObservedSyncAt;
    private bool _hasUnsavedChanges;
    private bool _isInitialized;
    private volatile bool _isShuttingDown;
    private bool _isSyncingNoteNotebookCombo;
    private bool _isUpdatingFilters;

    public MainShellViewModel(
        IServiceScopeFactory scopeFactory,
        IThemeManager themeManager,
        IUiDispatcher dispatcher,
        IDateTimeProvider clock,
        SettingsViewModel settingsViewModel,
        NoteEditorViewModel editorViewModel,
        ILogger<MainShellViewModel> logger,
        ISyncService? syncService = null)
    {
        _scopeFactory = scopeFactory;
        _themeManager = themeManager;
        _dispatcher = dispatcher;
        _clock = clock;
        Settings = settingsViewModel;
        Editor = editorViewModel;
        _logger = logger;
        _syncService = syncService;

        Settings.ViewModeChanged += () => _ = ReloadViewModeFromSettingsAsync();
        Settings.DataImported += () => _ = ReloadAfterImportAsync();
        Settings.CloudConnectionChanged += () => _ = RefreshCloudIndicatorAsync();
        Settings.AvailableUpdateChanged += info => AvailableUpdate = info;
        Settings.ApplicationExitRequested += () => ApplicationExitRequested?.Invoke();
        Editor.DocumentModified += OnEditorDocumentModified;
        Editor.NoteIconChanged += OnEditorNoteIconChanged;
        Editor.TagRemoveRequested += tagId => _ = RemoveTagFromActiveNoteAsync(tagId);

        if (_syncService is not null)
        {
            _syncService.StatusChanged += OnSyncStatusChanged;
        }
    }

    public SettingsViewModel Settings { get; }
    public NoteEditorViewModel Editor { get; }

    public ObservableCollection<NotebookNavItemViewModel> Notebooks { get; } = [];
    public ObservableCollection<NotebookSummaryDto> ActiveNotebooksForMove { get; } = [];
    public ObservableCollection<NotebookFilterOption> NotebookFilterOptions { get; } = [];
    public ObservableCollection<TagNavItemViewModel> Tags { get; } = [];
    public ObservableCollection<FilterTagChipViewModel> FilterTagChips { get; } = [];
    public ObservableCollection<NoteListItemViewModel> Notes { get; } = [];

    public Func<NotebookSummaryDto?, Task<CreateNotebookRequest?>>? RequestNotebookDialogAsync { get; set; }
    public Func<NotebookSummaryDto, IReadOnlyList<NotebookSummaryDto>, Task<DeleteNotebookDecision?>>? RequestDeleteNotebookDialogAsync { get; set; }
    public Func<string, string, IReadOnlyList<NotebookSummaryDto>, Task<Guid?>>? RequestPickTargetNotebookDialogAsync { get; set; }
    public Func<TagSummaryDto?, Task<TagEditorRequest?>>? RequestTagDialogAsync { get; set; }
    public Func<IReadOnlyList<TagSummaryDto>, IReadOnlyCollection<Guid>, Task<IReadOnlyList<Guid>?>>? RequestManageNoteTagsDialogAsync { get; set; }

    [ObservableProperty]
    private bool _isSidebarCollapsed;

    [ObservableProperty]
    private bool _isSettingsOpen;

    [ObservableProperty]
    private bool _showArchivedNotebooks;

    [ObservableProperty]
    private NoteSectionFilter _activeSection = NoteSectionFilter.All;

    [ObservableProperty]
    private Guid? _activeNotebookId;

    [ObservableProperty]
    private string _activeSectionTitle = "Todas as notas";

    [ObservableProperty]
    private string _searchQuery = string.Empty;

    [ObservableProperty]
    private string _tagSearchQuery = string.Empty;

    [ObservableProperty]
    private bool _isFiltersPanelOpen;

    [ObservableProperty]
    private NotebookFilterOption? _selectedFilterNotebook;

    [ObservableProperty]
    private bool _filterOnlyFavorites;

    [ObservableProperty]
    private DateFilterPreset _filterUpdatedPreset = DateFilterPreset.Any;

    [ObservableProperty]
    private DateFilterPreset _filterCreatedPreset = DateFilterPreset.Any;

    [ObservableProperty]
    private NotesViewMode _viewMode = NotesViewMode.DetailedList;

    [ObservableProperty]
    private NotebookSummaryDto? _selectedNoteNotebook;

    [ObservableProperty]
    private TagNavItemViewModel? _pendingDeleteTag;

    public bool IsCompactView => ViewMode == NotesViewMode.CompactList;
    public bool IsDetailedView => ViewMode == NotesViewMode.DetailedList;
    public bool IsCardGridView => ViewMode == NotesViewMode.CardGrid;

    public ObservableCollection<NoteListItemViewModel>? CompactNotes => IsCompactView ? Notes : null;
    public ObservableCollection<NoteListItemViewModel>? DetailedNotes => IsDetailedView ? Notes : null;
    public ObservableCollection<NoteListItemViewModel>? CardGridNotes => IsCardGridView ? Notes : null;

    public bool IsAllSectionActive => !IsSettingsOpen && ActiveSection == NoteSectionFilter.All;
    public bool IsFavoritesSectionActive => !IsSettingsOpen && ActiveSection == NoteSectionFilter.Favorites;
    public bool IsRecentSectionActive => !IsSettingsOpen && ActiveSection == NoteSectionFilter.Recent;
    public bool IsArchivedSectionActive => !IsSettingsOpen && ActiveSection == NoteSectionFilter.Archived;
    public SettingsViewSlot? SettingsSlot => IsSettingsOpen ? (_settingsSlot ??= new SettingsViewSlot(Settings)) : null;

    public bool IsUpdatedAny => FilterUpdatedPreset == DateFilterPreset.Any;
    public bool IsUpdatedToday => FilterUpdatedPreset == DateFilterPreset.Today;
    public bool IsUpdated7Days => FilterUpdatedPreset == DateFilterPreset.Last7Days;
    public bool IsUpdated30Days => FilterUpdatedPreset == DateFilterPreset.Last30Days;

    public bool IsCreatedAny => FilterCreatedPreset == DateFilterPreset.Any;
    public bool IsCreatedToday => FilterCreatedPreset == DateFilterPreset.Today;
    public bool IsCreated7Days => FilterCreatedPreset == DateFilterPreset.Last7Days;
    public bool IsCreated30Days => FilterCreatedPreset == DateFilterPreset.Last30Days;

    public int ActiveFilterCount
    {
        get
        {
            int count = _selectedFilterTagIds.Count;
            if (ActiveSection != NoteSectionFilter.Notebook && SelectedFilterNotebook?.NotebookId is not null)
            {
                count++;
            }

            if (FilterOnlyFavorites)
            {
                count++;
            }

            if (FilterUpdatedPreset != DateFilterPreset.Any)
            {
                count++;
            }

            if (FilterCreatedPreset != DateFilterPreset.Any)
            {
                count++;
            }

            return count;
        }
    }

    public string FilterButtonText => ActiveFilterCount > 0 ? $"Filtros ({ActiveFilterCount})" : "Filtros";
    public bool HasActiveFilters => ActiveFilterCount > 0;
    public bool HasPendingDeleteTag => PendingDeleteTag is not null;

    [ObservableProperty]
    private int _allNotesCount;

    [ObservableProperty]
    private int _favoritesCount;

    [ObservableProperty]
    private int _recentCount;

    [ObservableProperty]
    private int _archivedCount;

    [ObservableProperty]
    private bool _hasSelectedNote;

    [ObservableProperty]
    private Guid? _selectedNoteId;

    [ObservableProperty]
    private bool _isDeleteConfirmVisible;

    [ObservableProperty]
    private string? _statusErrorMessage;

    [ObservableProperty]
    private string _syncIndicatorText = "Armazenamento local ativo";

    [ObservableProperty]
    private bool _hasSyncConflicts;

    [ObservableProperty]
    private bool _isCloudSyncEnabled;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAvailableUpdate))]
    [NotifyPropertyChangedFor(nameof(AvailableUpdateLabel))]
    private AvailableUpdateInfoDto? _availableUpdate;

    public bool HasAvailableUpdate => AvailableUpdate is not null;
    public string AvailableUpdateLabel => AvailableUpdate is null
        ? string.Empty
        : $"Atualização v{AvailableUpdate.LatestVersion}";

    public event Action? ApplicationExitRequested;

    public bool HasNoNotes => Notes.Count == 0;
    public bool HasNoTags => Tags.Count == 0;

    partial void OnActiveSectionChanged(NoteSectionFilter value)
    {
        NotifySectionProperties();
        NotifyFilterSummaryProperties();
    }

    partial void OnIsSettingsOpenChanged(bool value)
    {
        OnPropertyChanged(nameof(SettingsSlot));
        NotifySectionProperties();
    }

    partial void OnPendingDeleteTagChanged(TagNavItemViewModel? value) =>
        OnPropertyChanged(nameof(HasPendingDeleteTag));

    partial void OnViewModeChanged(NotesViewMode value)
    {
        OnPropertyChanged(nameof(IsCompactView));
        OnPropertyChanged(nameof(IsDetailedView));
        OnPropertyChanged(nameof(IsCardGridView));
        OnPropertyChanged(nameof(CompactNotes));
        OnPropertyChanged(nameof(DetailedNotes));
        OnPropertyChanged(nameof(CardGridNotes));
    }

    partial void OnShowArchivedNotebooksChanged(bool value)
    {
        if (_isInitialized)
        {
            _ = RefreshSidebarAndCountsAsync();
        }
    }

    partial void OnTagSearchQueryChanged(string value) => RebuildSidebarTagsCollection();

    partial void OnSelectedFilterNotebookChanged(NotebookFilterOption? value)
    {
        if (!_isInitialized || _isUpdatingFilters)
        {
            return;
        }

        NotifyFilterSummaryProperties();
        _ = LoadNotesAsync();
    }

    partial void OnFilterOnlyFavoritesChanged(bool value)
    {
        if (!_isInitialized || _isUpdatingFilters)
        {
            return;
        }

        NotifyFilterSummaryProperties();
        _ = LoadNotesAsync();
    }

    partial void OnFilterUpdatedPresetChanged(DateFilterPreset value)
    {
        OnPropertyChanged(nameof(IsUpdatedAny));
        OnPropertyChanged(nameof(IsUpdatedToday));
        OnPropertyChanged(nameof(IsUpdated7Days));
        OnPropertyChanged(nameof(IsUpdated30Days));
        NotifyFilterSummaryProperties();

        if (_isInitialized && !_isUpdatingFilters)
        {
            _ = LoadNotesAsync();
        }
    }

    partial void OnFilterCreatedPresetChanged(DateFilterPreset value)
    {
        OnPropertyChanged(nameof(IsCreatedAny));
        OnPropertyChanged(nameof(IsCreatedToday));
        OnPropertyChanged(nameof(IsCreated7Days));
        OnPropertyChanged(nameof(IsCreated30Days));
        NotifyFilterSummaryProperties();

        if (_isInitialized && !_isUpdatingFilters)
        {
            _ = LoadNotesAsync();
        }
    }

    partial void OnSelectedNoteNotebookChanged(NotebookSummaryDto? value)
    {
        if (_isSyncingNoteNotebookCombo || value is null || !SelectedNoteId.HasValue)
        {
            return;
        }

        if (value.Id == Editor.NotebookId)
        {
            return;
        }

        _ = MoveActiveNoteToNotebookAsync(value.Id);
    }

    partial void OnSearchQueryChanged(string value)
    {
        if (!_isInitialized)
        {
            return;
        }

        _searchCts?.Cancel();
        _searchCts?.Dispose();
        _searchCts = new CancellationTokenSource();
        CancellationToken token = _searchCts.Token;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(180, token);
                await _dispatcher.InvokeAsync(() => LoadNotesAsync());
            }
            catch (OperationCanceledException)
            {
            }
        }, token);
    }

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        try
        {
            using CancellationTokenSource linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, _shutdownCts.Token);
            CancellationToken initCt = linkedCts.Token;

            await using (AsyncServiceScope scope = _scopeFactory.CreateAsyncScope())
            {
                IAppInitializer initializer = scope.ServiceProvider.GetRequiredService<IAppInitializer>();
                await initializer.InitializeAsync(initCt);

                ISettingsService settingsService = scope.ServiceProvider.GetRequiredService<ISettingsService>();
                AppThemeMode theme = await settingsService.GetThemeModeAsync(initCt);
                _themeManager.ApplyTheme(theme);

                ViewMode = await settingsService.GetNotesViewModeAsync(initCt);
                IsSidebarCollapsed = await settingsService.GetSidebarCollapsedAsync(initCt);
            }

            await RefreshSidebarAndCountsAsync(initCt);
            await LoadNotesAsync(initCt);

            if (Notes.Count > 0)
            {
                await SelectNoteByIdAsync(Notes[0].Id, initCt);
            }

            await RefreshCloudIndicatorAsync(initCt);

            _isInitialized = true;

            if (_syncService is not null && !_isShuttingDown)
            {
                _syncService.StartBackgroundLoop();
                _ = RunStartupSyncIfEnabledAsync(_shutdownCts.Token);
            }

            if (!_isShuttingDown)
            {
                _ = CheckUpdatesOnStartupIfEnabledAsync(_shutdownCts.Token);
                _ = SchedulePostStartupMemoryTrimAsync(_shutdownCts.Token);
            }
        }
        catch (OperationCanceledException) when (_isShuttingDown)
        {
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to initialize application shell.");
            StatusErrorMessage = "Falha ao inicializar banco de dados local.";
        }
    }

    private static async Task SchedulePostStartupMemoryTrimAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(1200, ct).ConfigureAwait(false);
            System.Runtime.GCSettings.LargeObjectHeapCompactionMode =
                System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(2, GCCollectionMode.Optimized, blocking: false, compacting: true);
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
        }
    }

    public async Task FlushPendingSaveAsync()
    {
        _autoSaveCts?.Cancel();
        if (_hasUnsavedChanges && SelectedNoteId.HasValue)
        {
            await SaveSelectedNoteAsync(SelectedNoteId.Value, Editor.Title, Editor.BuildDocument());
        }
    }

    public async Task ShutdownAsync()
    {
        if (_isShuttingDown)
        {
            return;
        }

        _isShuttingDown = true;
        _shutdownCts.Cancel();
        _searchCts?.Cancel();
        _autoSaveCts?.Cancel();

        try
        {
            await FlushPendingSaveAsync();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Flush on shutdown encountered an error.");
        }

        if (_syncService is not null)
        {
            _syncService.StatusChanged -= OnSyncStatusChanged;
            await _syncService.StopBackgroundLoopAsync();
        }
    }

    [RelayCommand]
    private async Task ToggleSidebarAsync()
    {
        IsSidebarCollapsed = !IsSidebarCollapsed;
        await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
        ISettingsService settings = scope.ServiceProvider.GetRequiredService<ISettingsService>();
        await settings.SetSidebarCollapsedAsync(IsSidebarCollapsed);
    }

    [RelayCommand]
    private void ToggleFiltersPanel() => IsFiltersPanelOpen = !IsFiltersPanelOpen;

    [RelayCommand]
    private void SetUpdatedPreset(DateFilterPreset preset) => FilterUpdatedPreset = preset;

    [RelayCommand]
    private void SetCreatedPreset(DateFilterPreset preset) => FilterCreatedPreset = preset;

    [RelayCommand]
    private void ToggleFilterTag(FilterTagChipViewModel chip)
    {
        if (_selectedFilterTagIds.Contains(chip.Id))
        {
            _selectedFilterTagIds.Remove(chip.Id);
            chip.IsSelected = false;
        }
        else
        {
            _selectedFilterTagIds.Add(chip.Id);
            chip.IsSelected = true;
        }

        UpdateSidebarSelectionStates();
        NotifyFilterSummaryProperties();
        _ = LoadNotesAsync();
    }

    [RelayCommand]
    private async Task ClearAllFiltersAsync()
    {
        _isUpdatingFilters = true;
        try
        {
            _selectedFilterTagIds.Clear();
            foreach (FilterTagChipViewModel chip in FilterTagChips)
            {
                chip.IsSelected = false;
            }

            SelectedFilterNotebook = NotebookFilterOptions.FirstOrDefault();
            FilterOnlyFavorites = false;
            FilterUpdatedPreset = DateFilterPreset.Any;
            FilterCreatedPreset = DateFilterPreset.Any;

            if (ActiveSection == NoteSectionFilter.Tag)
            {
                ActiveSection = NoteSectionFilter.All;
                ActiveSectionTitle = "Todas as notas";
            }
        }
        finally
        {
            _isUpdatingFilters = false;
        }

        UpdateSidebarSelectionStates();
        NotifyFilterSummaryProperties();
        await LoadNotesAsync();
        await SelectFirstAvailableNoteIfMissingAsync();
    }

    [RelayCommand]
    private async Task SelectSectionAsync(NoteSectionFilter section)
    {
        await FlushPendingSaveAsync();
        IsSettingsOpen = false;
        ActiveSection = section;
        ActiveNotebookId = null;

        if (section != NoteSectionFilter.Tag)
        {
            _selectedFilterTagIds.Clear();
            SyncFilterTagChipsState();
        }

        ActiveSectionTitle = section switch
        {
            NoteSectionFilter.Favorites => "Favoritos",
            NoteSectionFilter.Recent => "Recentes",
            NoteSectionFilter.Archived => "Arquivadas",
            _ => "Todas as notas"
        };

        UpdateSidebarSelectionStates();
        await LoadNotesAsync();
        await SelectFirstAvailableNoteIfMissingAsync();
    }

    [RelayCommand]
    private async Task SelectNotebookAsync(NotebookNavItemViewModel notebook)
    {
        await FlushPendingSaveAsync();
        IsSettingsOpen = false;
        ActiveSection = NoteSectionFilter.Notebook;
        ActiveNotebookId = notebook.Id;
        ActiveSectionTitle = notebook.Name;

        UpdateSidebarSelectionStates();
        await LoadNotesAsync();
        await SelectFirstAvailableNoteIfMissingAsync();
    }

    [RelayCommand]
    private async Task SelectTagAsync(TagNavItemViewModel tag)
    {
        await FlushPendingSaveAsync();
        IsSettingsOpen = false;
        ActiveSection = NoteSectionFilter.Tag;
        ActiveNotebookId = null;

        _selectedFilterTagIds.Clear();
        _selectedFilterTagIds.Add(tag.Id);
        SyncFilterTagChipsState();

        ActiveSectionTitle = $"#{tag.Name}";

        UpdateSidebarSelectionStates();
        NotifyFilterSummaryProperties();
        await LoadNotesAsync();
        await SelectFirstAvailableNoteIfMissingAsync();
    }

    [RelayCommand]
    private async Task SelectNoteAsync(NoteListItemViewModel noteItem)
    {
        if (SelectedNoteId == noteItem.Id && HasSelectedNote)
        {
            return;
        }

        await FlushPendingSaveAsync();
        await SelectNoteByIdAsync(noteItem.Id);
    }

    [RelayCommand]
    private Task CreateNewNoteAsync() =>
        CreateNoteCoreAsync(NoteDocument.Empty(), iconKey: null, IconType.Emoji, focusTextEditor: true);

    [RelayCommand]
    private Task CreateNewWhiteboardNoteAsync() =>
        CreateNoteCoreAsync(NoteDocument.Whiteboard(), iconKey: "pen", IconType.BootstrapIcon, focusTextEditor: false);

    private async Task CreateNoteCoreAsync(
        NoteDocument document,
        string? iconKey,
        IconType iconType,
        bool focusTextEditor)
    {
        await FlushPendingSaveAsync();
        IsSettingsOpen = false;
        StatusErrorMessage = null;

        Guid? targetNotebookId = ActiveSection == NoteSectionFilter.Notebook ? ActiveNotebookId : null;
        if (ActiveSection is NoteSectionFilter.Archived or NoteSectionFilter.Tag)
        {
            ActiveSection = NoteSectionFilter.All;
            ActiveNotebookId = null;
            _selectedFilterTagIds.Clear();
            SyncFilterTagChipsState();
            ActiveSectionTitle = "Todas as notas";
            UpdateSidebarSelectionStates();
        }

        await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
        INoteService noteService = scope.ServiceProvider.GetRequiredService<INoteService>();
        NoteDetailDto created = await noteService.CreateNoteAsync(
            targetNotebookId,
            string.Empty,
            document,
            iconKey: iconKey,
            iconType: iconType);

        await RefreshSidebarAndCountsAsync();
        await LoadNotesAsync();
        await SelectNoteByIdAsync(created.Id);
        if (focusTextEditor)
        {
            Editor.FocusFirstEditableBlock();
        }
        NotifyLocalChangeForSync();
    }

    [RelayCommand]
    private async Task CreateNewNotebookAsync()
    {
        if (RequestNotebookDialogAsync is null)
        {
            return;
        }

        CreateNotebookRequest? request = await RequestNotebookDialogAsync(null);
        if (request is null)
        {
            return;
        }

        await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
        INotebookService notebookService = scope.ServiceProvider.GetRequiredService<INotebookService>();
        NotebookSummaryDto created = await notebookService.CreateNotebookAsync(
            request.Name,
            request.Description,
            request.IconKey,
            request.IconType,
            request.ColorHex);

        await RefreshSidebarAndCountsAsync();
        NotebookNavItemViewModel? navItem = Notebooks.FirstOrDefault(n => n.Id == created.Id);
        if (navItem is not null)
        {
            await SelectNotebookAsync(navItem);
        }
        NotifyLocalChangeForSync();
    }

    [RelayCommand]
    private async Task EditNotebookAsync(NotebookNavItemViewModel notebook)
    {
        if (RequestNotebookDialogAsync is null)
        {
            return;
        }

        CreateNotebookRequest? request = await RequestNotebookDialogAsync(notebook.Summary);
        if (request is null)
        {
            return;
        }

        await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
        INotebookService notebookService = scope.ServiceProvider.GetRequiredService<INotebookService>();
        NotebookSummaryDto updated = await notebookService.UpdateNotebookAsync(
            notebook.Id,
            request.Name,
            request.Description,
            request.IconKey,
            request.IconType,
            request.ColorHex);

        if (ActiveSection == NoteSectionFilter.Notebook && ActiveNotebookId == updated.Id)
        {
            ActiveSectionTitle = updated.Name;
        }

        await RefreshSidebarAndCountsAsync();
        await LoadNotesAsync();
        if (SelectedNoteId.HasValue)
        {
            await SelectNoteByIdAsync(SelectedNoteId.Value);
        }
        NotifyLocalChangeForSync();
    }

    [RelayCommand]
    private async Task ToggleArchiveNotebookAsync(NotebookNavItemViewModel notebook)
    {
        if (notebook.IsDefault)
        {
            return;
        }

        StatusErrorMessage = null;
        try
        {
            await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
            INotebookService notebookService = scope.ServiceProvider.GetRequiredService<INotebookService>();
            await notebookService.SetArchivedAsync(notebook.Id, !notebook.IsArchived);

            if (ActiveNotebookId == notebook.Id && !notebook.IsArchived && !ShowArchivedNotebooks)
            {
                ActiveSection = NoteSectionFilter.All;
                ActiveNotebookId = null;
                ActiveSectionTitle = "Todas as notas";
            }

            await RefreshSidebarAndCountsAsync();
            await LoadNotesAsync();
            NotifyLocalChangeForSync();
        }
        catch (DomainException ex)
        {
            StatusErrorMessage = ex.Message;
        }
    }

    [RelayCommand]
    private async Task DeleteNotebookAsync(NotebookNavItemViewModel notebook)
    {
        if (notebook.IsDefault || RequestDeleteNotebookDialogAsync is null)
        {
            return;
        }

        await FlushPendingSaveAsync();

        await using AsyncServiceScope queryScope = _scopeFactory.CreateAsyncScope();
        INotebookService queryService = queryScope.ServiceProvider.GetRequiredService<INotebookService>();
        IReadOnlyList<NotebookSummaryDto> allNotebooks = await queryService.GetNotebooksAsync(includeArchived: false);
        NotebookSummaryDto? freshTarget = (await queryService.GetNotebooksAsync(includeArchived: true))
            .FirstOrDefault(n => n.Id == notebook.Id);

        if (freshTarget is null)
        {
            return;
        }

        DeleteNotebookDecision? decision = await RequestDeleteNotebookDialogAsync(freshTarget, allNotebooks);
        if (decision is null)
        {
            return;
        }

        await DeleteNotebookDirectAsync(notebook.Id, decision.Mode, decision.TargetNotebookId);
    }

    public async Task<IReadOnlyList<NotebookSummaryDto>> GetActiveNotebooksAsync(bool includeArchived = false)
    {
        await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
        INotebookService notebookService = scope.ServiceProvider.GetRequiredService<INotebookService>();
        return await notebookService.GetNotebooksAsync(includeArchived);
    }

    public async Task<bool> DeleteNotebookDirectAsync(Guid notebookId, NotebookDeleteMode mode, Guid? targetNotebookId)
    {
        try
        {
            await FlushPendingSaveAsync();
            await using AsyncServiceScope deleteScope = _scopeFactory.CreateAsyncScope();
            INotebookService deleteService = deleteScope.ServiceProvider.GetRequiredService<INotebookService>();
            await deleteService.DeleteNotebookAsync(notebookId, mode, targetNotebookId);

            if (ActiveNotebookId == notebookId)
            {
                ActiveSection = NoteSectionFilter.All;
                ActiveNotebookId = null;
                ActiveSectionTitle = "Todas as notas";
            }

            await RefreshSidebarAndCountsAsync();
            await LoadNotesAsync();
            await SelectFirstAvailableNoteIfMissingAsync();
            NotifyLocalChangeForSync();
            return true;
        }
        catch (DomainException ex)
        {
            StatusErrorMessage = ex.Message;
            return false;
        }
    }

    [RelayCommand]
    private async Task DuplicateNotebookAsync(NotebookNavItemViewModel notebook) =>
        await DuplicateNotebookByIdAsync(notebook.Id);

    public async Task<NotebookSummaryDto?> DuplicateNotebookByIdAsync(Guid notebookId)
    {
        await FlushPendingSaveAsync();
        StatusErrorMessage = null;

        try
        {
            await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
            INotebookService notebookService = scope.ServiceProvider.GetRequiredService<INotebookService>();
            INoteService noteService = scope.ServiceProvider.GetRequiredService<INoteService>();
            IAttachmentService attachmentService = scope.ServiceProvider.GetRequiredService<IAttachmentService>();

            NotebookSummaryDto duplicatedNotebook = await notebookService.DuplicateNotebookAsync(notebookId);
            IReadOnlyList<NoteSummaryDto> sourceNotes = await noteService.GetNotesAsync(
                new NoteFilterCriteria(Section: NoteSectionFilter.All, NotebookId: notebookId, RecentLimit: 5000));

            foreach (NoteSummaryDto sourceNote in sourceNotes)
            {
                await DuplicateNoteWithAttachmentsCoreAsync(
                    noteService,
                    attachmentService,
                    sourceNote.Id,
                    duplicatedNotebook.Id);
            }

            await RefreshSidebarAndCountsAsync();
            await LoadNotesAsync();
            NotifyLocalChangeForSync();
            return duplicatedNotebook;
        }
        catch (DomainException ex)
        {
            StatusErrorMessage = ex.Message;
            return null;
        }
    }

    [RelayCommand]
    private async Task MoveNotebookNotesAsync(NotebookNavItemViewModel notebook)
    {
        if (RequestPickTargetNotebookDialogAsync is null)
        {
            return;
        }

        await FlushPendingSaveAsync();
        await using AsyncServiceScope queryScope = _scopeFactory.CreateAsyncScope();
        INotebookService notebookService = queryScope.ServiceProvider.GetRequiredService<INotebookService>();
        IReadOnlyList<NotebookSummaryDto> candidates = (await notebookService.GetNotebooksAsync(includeArchived: false))
            .Where(n => n.Id != notebook.Id)
            .ToList();

        Guid? targetId = await RequestPickTargetNotebookDialogAsync(
            "Mover notas do caderno",
            $"Escolha o caderno de destino para as notas de \"{notebook.Name}\":",
            candidates);

        if (targetId.HasValue)
        {
            await MoveAllNotebookNotesByIdAsync(notebook.Id, targetId.Value);
        }
    }

    public async Task<int> MoveAllNotebookNotesByIdAsync(Guid sourceNotebookId, Guid targetNotebookId)
    {
        await FlushPendingSaveAsync();
        StatusErrorMessage = null;

        try
        {
            await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
            INotebookService notebookService = scope.ServiceProvider.GetRequiredService<INotebookService>();
            int movedCount = await notebookService.MoveAllNotesAsync(sourceNotebookId, targetNotebookId);

            await RefreshSidebarAndCountsAsync();
            await LoadNotesAsync();
            if (SelectedNoteId.HasValue)
            {
                await SelectNoteByIdAsync(SelectedNoteId.Value);
            }

            NotifyLocalChangeForSync();
            return movedCount;
        }
        catch (DomainException ex)
        {
            StatusErrorMessage = ex.Message;
            return 0;
        }
    }

    [RelayCommand]
    private async Task CreateNewTagAsync()
    {
        if (RequestTagDialogAsync is null)
        {
            return;
        }

        TagEditorRequest? request = await RequestTagDialogAsync(null);
        if (request is null)
        {
            return;
        }

        try
        {
            await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
            ITagService tagService = scope.ServiceProvider.GetRequiredService<ITagService>();
            await tagService.CreateTagAsync(request.Name, request.ColorHex, request.IconKey, request.IconType);
            await RefreshSidebarAndCountsAsync();
        }
        catch (DomainException ex)
        {
            StatusErrorMessage = ex.Message;
        }
    }

    [RelayCommand]
    private async Task EditTagAsync(TagNavItemViewModel tag)
    {
        if (RequestTagDialogAsync is null)
        {
            return;
        }

        TagEditorRequest? request = await RequestTagDialogAsync(tag.Summary);
        if (request is null)
        {
            return;
        }

        try
        {
            await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
            ITagService tagService = scope.ServiceProvider.GetRequiredService<ITagService>();
            TagSummaryDto updated = await tagService.UpdateTagAsync(
                tag.Id,
                request.Name,
                request.ColorHex,
                request.IconKey,
                request.IconType);

            if (ActiveSection == NoteSectionFilter.Tag && _selectedFilterTagIds.Contains(updated.Id) && _selectedFilterTagIds.Count == 1)
            {
                ActiveSectionTitle = $"#{updated.Name}";
            }

            await RefreshSidebarAndCountsAsync();
            await LoadNotesAsync();
            if (SelectedNoteId.HasValue)
            {
                await SelectNoteByIdAsync(SelectedNoteId.Value);
            }
        }
        catch (DomainException ex)
        {
            StatusErrorMessage = ex.Message;
        }
    }

    [RelayCommand]
    private void RequestDeleteTag(TagNavItemViewModel tag) => PendingDeleteTag = tag;

    [RelayCommand]
    private void CancelDeleteTag() => PendingDeleteTag = null;

    [RelayCommand]
    private async Task ConfirmDeleteTagAsync()
    {
        if (PendingDeleteTag is null)
        {
            return;
        }

        Guid tagId = PendingDeleteTag.Id;
        PendingDeleteTag = null;

        await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
        ITagService tagService = scope.ServiceProvider.GetRequiredService<ITagService>();
        await tagService.DeleteTagAsync(tagId);

        _selectedFilterTagIds.Remove(tagId);
        if (ActiveSection == NoteSectionFilter.Tag && _selectedFilterTagIds.Count == 0)
        {
            ActiveSection = NoteSectionFilter.All;
            ActiveSectionTitle = "Todas as notas";
        }

        await RefreshSidebarAndCountsAsync();
        await LoadNotesAsync();
        if (SelectedNoteId.HasValue)
        {
            await SelectNoteByIdAsync(SelectedNoteId.Value);
        }
        NotifyLocalChangeForSync();
    }

    [RelayCommand]
    private async Task ManageNoteTagsAsync()
    {
        if (!SelectedNoteId.HasValue || RequestManageNoteTagsDialogAsync is null)
        {
            return;
        }

        await FlushPendingSaveAsync();

        await using AsyncServiceScope readScope = _scopeFactory.CreateAsyncScope();
        ITagService tagService = readScope.ServiceProvider.GetRequiredService<ITagService>();
        IReadOnlyList<TagSummaryDto> allTags = await tagService.GetTagsAsync();
        HashSet<Guid> assigned = Editor.Tags.Select(t => t.Id).ToHashSet();

        IReadOnlyList<Guid>? selectedIds = await RequestManageNoteTagsDialogAsync(allTags, assigned);
        if (selectedIds is null)
        {
            await RefreshSidebarAndCountsAsync();
            return;
        }

        await using AsyncServiceScope writeScope = _scopeFactory.CreateAsyncScope();
        INoteService noteService = writeScope.ServiceProvider.GetRequiredService<INoteService>();
        NoteDetailDto updated = await noteService.SetNoteTagsAsync(SelectedNoteId.Value, selectedIds);
        ApplyDetailToEditor(updated);

        await RefreshSidebarAndCountsAsync();
        await LoadNotesAsync();
        NotifyLocalChangeForSync();
    }

    [RelayCommand]
    private async Task SetViewModeAsync(NotesViewMode mode)
    {
        ViewMode = mode;
        await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
        ISettingsService settings = scope.ServiceProvider.GetRequiredService<ISettingsService>();
        await settings.SetNotesViewModeAsync(mode);
    }

    [RelayCommand]
    private async Task ToggleFavoriteAsync()
    {
        if (!SelectedNoteId.HasValue)
        {
            return;
        }

        await FlushPendingSaveAsync();
        await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
        INoteService noteService = scope.ServiceProvider.GetRequiredService<INoteService>();
        NoteDetailDto updated = await noteService.SetFavoriteAsync(SelectedNoteId.Value, !Editor.IsFavorite);
        ApplyDetailToEditor(updated);
        await RefreshSidebarAndCountsAsync();
        await LoadNotesAsync();
        NotifyLocalChangeForSync();
    }

    [RelayCommand]
    private async Task TogglePinnedAsync()
    {
        if (!SelectedNoteId.HasValue)
        {
            return;
        }

        await FlushPendingSaveAsync();
        await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
        INoteService noteService = scope.ServiceProvider.GetRequiredService<INoteService>();
        NoteDetailDto updated = await noteService.SetPinnedAsync(SelectedNoteId.Value, !Editor.IsPinned);
        ApplyDetailToEditor(updated);
        await LoadNotesAsync();
        NotifyLocalChangeForSync();
    }

    [RelayCommand]
    private async Task ToggleArchivedAsync()
    {
        if (!SelectedNoteId.HasValue)
        {
            return;
        }

        await FlushPendingSaveAsync();
        await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
        INoteService noteService = scope.ServiceProvider.GetRequiredService<INoteService>();
        NoteDetailDto updated = await noteService.SetArchivedAsync(SelectedNoteId.Value, !Editor.IsArchived);
        ApplyDetailToEditor(updated);
        await RefreshSidebarAndCountsAsync();
        await LoadNotesAsync();
        await SelectFirstAvailableNoteIfMissingAsync();
        NotifyLocalChangeForSync();
    }

    [RelayCommand]
    private void RequestDeleteNote()
    {
        if (SelectedNoteId.HasValue)
        {
            IsDeleteConfirmVisible = true;
        }
    }

    [RelayCommand]
    private void CancelDeleteNote() => IsDeleteConfirmVisible = false;

    [RelayCommand]
    private async Task ConfirmDeleteNoteAsync()
    {
        if (!SelectedNoteId.HasValue)
        {
            return;
        }

        await DeleteNoteByIdDirectAsync(SelectedNoteId.Value);
    }

    [RelayCommand]
    private async Task DeleteNoteFromItemAsync(NoteListItemViewModel noteItem)
    {
        if (SelectedNoteId != noteItem.Id || !HasSelectedNote)
        {
            await FlushPendingSaveAsync();
            await SelectNoteByIdAsync(noteItem.Id);
        }

        if (SelectedNoteId.HasValue)
        {
            IsDeleteConfirmVisible = true;
        }
    }

    public async Task DeleteNoteByIdDirectAsync(Guid noteId)
    {
        bool deletingSelected = SelectedNoteId == noteId;
        if (deletingSelected)
        {
            _autoSaveCts?.Cancel();
            _hasUnsavedChanges = false;
            IsDeleteConfirmVisible = false;
        }

        await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
        INoteService noteService = scope.ServiceProvider.GetRequiredService<INoteService>();
        await noteService.DeleteNoteAsync(noteId);

        if (deletingSelected)
        {
            SelectedNoteId = null;
            HasSelectedNote = false;
            Editor.Clear();
        }

        await RefreshSidebarAndCountsAsync();
        await LoadNotesAsync();
        await SelectFirstAvailableNoteIfMissingAsync();
        NotifyLocalChangeForSync();
    }

    [RelayCommand]
    private async Task DuplicateNoteItemAsync(NoteListItemViewModel noteItem) =>
        await DuplicateNoteByIdAsync(noteItem.Id, selectCopy: true);

    public async Task<NoteDetailDto?> DuplicateNoteByIdAsync(Guid noteId, bool selectCopy = true)
    {
        await FlushPendingSaveAsync();
        StatusErrorMessage = null;

        try
        {
            await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
            INoteService noteService = scope.ServiceProvider.GetRequiredService<INoteService>();
            IAttachmentService attachmentService = scope.ServiceProvider.GetRequiredService<IAttachmentService>();

            NoteDetailDto copy = await DuplicateNoteWithAttachmentsCoreAsync(noteService, attachmentService, noteId, null);

            await RefreshSidebarAndCountsAsync();
            await LoadNotesAsync();
            if (selectCopy)
            {
                await SelectNoteByIdAsync(copy.Id);
            }

            NotifyLocalChangeForSync();
            return copy;
        }
        catch (DomainException ex)
        {
            StatusErrorMessage = ex.Message;
            return null;
        }
    }

    [RelayCommand]
    private async Task MoveNoteItemAsync(NoteListItemViewModel noteItem)
    {
        if (RequestPickTargetNotebookDialogAsync is null)
        {
            return;
        }

        await FlushPendingSaveAsync();
        await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
        INotebookService notebookService = scope.ServiceProvider.GetRequiredService<INotebookService>();
        IReadOnlyList<NotebookSummaryDto> candidates = (await notebookService.GetNotebooksAsync(includeArchived: false))
            .Where(n => n.Id != noteItem.NotebookId)
            .ToList();

        Guid? targetId = await RequestPickTargetNotebookDialogAsync(
            "Mover nota",
            $"Selecione o caderno de destino para \"{noteItem.DisplayTitle}\":",
            candidates);

        if (targetId.HasValue)
        {
            await MoveNoteByIdAsync(noteItem.Id, targetId.Value);
        }
    }

    public async Task<bool> MoveNoteByIdAsync(Guid noteId, Guid targetNotebookId)
    {
        await FlushPendingSaveAsync();
        StatusErrorMessage = null;

        try
        {
            await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
            INoteService noteService = scope.ServiceProvider.GetRequiredService<INoteService>();
            NoteDetailDto updated = await noteService.MoveToNotebookAsync(noteId, targetNotebookId);

            if (SelectedNoteId == noteId)
            {
                ApplyDetailToEditor(updated);
            }

            await RefreshSidebarAndCountsAsync();
            await LoadNotesAsync();
            NotifyLocalChangeForSync();
            return true;
        }
        catch (DomainException ex)
        {
            StatusErrorMessage = ex.Message;
            return false;
        }
    }

    private static async Task<NoteDetailDto> DuplicateNoteWithAttachmentsCoreAsync(
        INoteService noteService,
        IAttachmentService attachmentService,
        Guid sourceNoteId,
        Guid? targetNotebookId)
    {
        NoteDetailDto copy = await noteService.DuplicateNoteAsync(sourceNoteId, targetNotebookId);
        IReadOnlyList<AttachmentDto> sourceAttachments = await attachmentService.GetAttachmentsForNoteAsync(sourceNoteId);
        if (sourceAttachments.Count == 0)
        {
            return copy;
        }

        var idMap = new Dictionary<Guid, Guid>();
        foreach (AttachmentDto att in sourceAttachments)
        {
            if (!File.Exists(att.LocalFilePath))
            {
                continue;
            }

            await using FileStream stream = File.OpenRead(att.LocalFilePath);
            AttachmentDto clonedAtt = await attachmentService.AddAttachmentAsync(copy.Id, att.OriginalFileName, stream);
            idMap[att.Id] = clonedAtt.Id;
        }

        if (idMap.Count == 0 || copy.Document.Blocks.All(b => !b.AttachmentId.HasValue))
        {
            return copy;
        }

        List<FoxyNotes.Domain.Documents.NoteBlock> remappedBlocks = copy.Document.Blocks
            .Select(block => block.AttachmentId.HasValue && idMap.TryGetValue(block.AttachmentId.Value, out Guid mappedId)
                ? block with { AttachmentId = mappedId }
                : block)
            .ToList();

        var remappedDoc = new FoxyNotes.Domain.Documents.NoteDocument(copy.Document.SchemaVersion, remappedBlocks);
        return await noteService.UpdateNoteContentAsync(copy.Id, copy.Title, remappedDoc);
    }

    [RelayCommand]
    private async Task OpenSettingsAsync()
    {
        await FlushPendingSaveAsync();
        await Settings.LoadAsync();
        IsSettingsOpen = true;
    }

    [RelayCommand]
    private async Task CloseSettingsAsync()
    {
        IsSettingsOpen = false;
        await RefreshSidebarAndCountsAsync();
    }

    [RelayCommand]
    private void ClearSearch() => SearchQuery = string.Empty;

    private async Task MoveActiveNoteToNotebookAsync(Guid targetNotebookId)
    {
        if (!SelectedNoteId.HasValue)
        {
            return;
        }

        await FlushPendingSaveAsync();
        await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
        INoteService noteService = scope.ServiceProvider.GetRequiredService<INoteService>();
        NoteDetailDto updated = await noteService.MoveToNotebookAsync(SelectedNoteId.Value, targetNotebookId);
        ApplyDetailToEditor(updated);
        await RefreshSidebarAndCountsAsync();
        await LoadNotesAsync();
        NotifyLocalChangeForSync();
    }

    private async Task RemoveTagFromActiveNoteAsync(Guid tagId)
    {
        if (!SelectedNoteId.HasValue)
        {
            return;
        }

        List<Guid> remaining = Editor.Tags.Where(t => t.Id != tagId).Select(t => t.Id).ToList();
        await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
        INoteService noteService = scope.ServiceProvider.GetRequiredService<INoteService>();
        NoteDetailDto updated = await noteService.SetNoteTagsAsync(SelectedNoteId.Value, remaining);
        ApplyDetailToEditor(updated);
        await RefreshSidebarAndCountsAsync();
        await LoadNotesAsync();
        NotifyLocalChangeForSync();
    }

    private void OnEditorDocumentModified()
    {
        if (!HasSelectedNote || !SelectedNoteId.HasValue)
        {
            return;
        }

        _hasUnsavedChanges = true;
        _autoSaveCts?.Cancel();
        _autoSaveCts?.Dispose();
        _autoSaveCts = new CancellationTokenSource();
        CancellationToken token = _autoSaveCts.Token;

        Guid noteId = SelectedNoteId.Value;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(450, token);
                await _dispatcher.InvokeAsync(() =>
                {
                    if (!SelectedNoteId.HasValue || SelectedNoteId.Value != noteId)
                    {
                        return Task.CompletedTask;
                    }

                    return SaveSelectedNoteAsync(noteId, Editor.Title, Editor.BuildDocument());
                });
            }
            catch (OperationCanceledException)
            {
            }
        }, token);
    }

    private async void OnEditorNoteIconChanged(string iconKey, IconType iconType)
    {
        if (!SelectedNoteId.HasValue)
        {
            return;
        }

        try
        {
            await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
            INoteService noteService = scope.ServiceProvider.GetRequiredService<INoteService>();
            NoteDetailDto updated = await noteService.SetIconAsync(SelectedNoteId.Value, iconKey, iconType);

            if (SelectedNoteId == updated.Id)
            {
                Editor.UpdatedAt = updated.UpdatedAt;
                Editor.AutoSaveStatusText = "Salvo automaticamente";
            }

            UpdateNoteItemInList(updated);
            NotifyLocalChangeForSync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to update icon for note {NoteId}.", SelectedNoteId);
        }
    }

    private async Task SaveSelectedNoteAsync(Guid noteId, string title, NoteDocument document)
    {
        try
        {
            await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
            INoteService noteService = scope.ServiceProvider.GetRequiredService<INoteService>();
            NoteDetailDto updated = await noteService.UpdateNoteContentAsync(noteId, title, document);

            if (SelectedNoteId == noteId)
            {
                Editor.UpdatedAt = updated.UpdatedAt;
                Editor.AutoSaveStatusText = "Salvo automaticamente";
                _hasUnsavedChanges = false;
            }

            if (!string.IsNullOrWhiteSpace(SearchQuery))
            {
                await LoadNotesAsync();
            }
            else
            {
                UpdateNoteItemInList(updated);
            }

            NotifyLocalChangeForSync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Auto-save failed for note {NoteId}.", noteId);
            Editor.AutoSaveStatusText = "Erro ao salvar";
        }
    }

    private void UpdateNoteItemInList(NoteDetailDto updated)
    {
        int currentIndex = -1;
        for (int i = 0; i < Notes.Count; i++)
        {
            if (Notes[i].Id == updated.Id)
            {
                currentIndex = i;
                break;
            }
        }

        if (currentIndex < 0)
        {
            return;
        }

        Notes[currentIndex].UpdateFromDetail(updated);

        int targetIndex = 0;
        if (ActiveSection != NoteSectionFilter.Recent && !updated.IsPinned)
        {
            while (targetIndex < Notes.Count && Notes[targetIndex].IsPinned && Notes[targetIndex].Id != updated.Id)
            {
                targetIndex++;
            }
        }

        if (currentIndex != targetIndex && targetIndex < Notes.Count)
        {
            Notes.Move(currentIndex, targetIndex);
        }
    }

    private async Task RefreshSidebarAndCountsAsync(CancellationToken ct = default)
    {
        await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
        INotebookService notebookService = scope.ServiceProvider.GetRequiredService<INotebookService>();
        ITagService tagService = scope.ServiceProvider.GetRequiredService<ITagService>();
        INoteService noteService = scope.ServiceProvider.GetRequiredService<INoteService>();

        IReadOnlyList<NotebookSummaryDto> notebooks = await notebookService.GetNotebooksAsync(ShowArchivedNotebooks, ct);
        IReadOnlyList<NotebookSummaryDto> activeNotebooks = ShowArchivedNotebooks
            ? notebooks.Where(n => !n.IsArchived).ToList()
            : notebooks;
        IReadOnlyList<TagSummaryDto> tags = await tagService.GetTagsAsync(ct);
        NoteSectionCountsDto counts = await noteService.GetSectionCountsAsync(ct);

        Notebooks.Clear();
        foreach (NotebookSummaryDto nb in notebooks)
        {
            Notebooks.Add(new NotebookNavItemViewModel(
                nb,
                SelectNotebookCommand,
                EditNotebookCommand,
                ToggleArchiveNotebookCommand,
                DeleteNotebookCommand,
                DuplicateNotebookCommand,
                MoveNotebookNotesCommand)
            {
                IsSelected = ActiveSection == NoteSectionFilter.Notebook && ActiveNotebookId == nb.Id
            });
        }

        _isSyncingNoteNotebookCombo = true;
        try
        {
            ActiveNotebooksForMove.Clear();
            foreach (NotebookSummaryDto nb in activeNotebooks)
            {
                ActiveNotebooksForMove.Add(nb);
            }

            SelectedNoteNotebook = ActiveNotebooksForMove.FirstOrDefault(n => n.Id == Editor.NotebookId);
        }
        finally
        {
            _isSyncingNoteNotebookCombo = false;
        }

        _isUpdatingFilters = true;
        try
        {
            Guid? previousFilterNbId = SelectedFilterNotebook?.NotebookId;
            NotebookFilterOptions.Clear();
            NotebookFilterOptions.Add(new NotebookFilterOption(null, "Todos os cadernos"));
            foreach (NotebookSummaryDto nb in activeNotebooks)
            {
                NotebookFilterOptions.Add(new NotebookFilterOption(nb.Id, nb.Name));
            }

            SelectedFilterNotebook = NotebookFilterOptions.FirstOrDefault(o => o.NotebookId == previousFilterNbId)
                                     ?? NotebookFilterOptions[0];
        }
        finally
        {
            _isUpdatingFilters = false;
        }

        _allTagsCache.Clear();
        _allTagsCache.AddRange(tags);

        FilterTagChips.Clear();
        foreach (TagSummaryDto tag in tags)
        {
            FilterTagChips.Add(new FilterTagChipViewModel(tag, ToggleFilterTagCommand, _selectedFilterTagIds.Contains(tag.Id)));
        }

        RebuildSidebarTagsCollection();

        AllNotesCount = counts.AllCount;
        FavoritesCount = counts.FavoritesCount;
        RecentCount = counts.RecentCount;
        ArchivedCount = counts.ArchivedCount;
        NotifyFilterSummaryProperties();
    }

    private void RebuildSidebarTagsCollection()
    {
        Tags.Clear();
        IEnumerable<TagSummaryDto> source = _allTagsCache;

        if (!string.IsNullOrWhiteSpace(TagSearchQuery))
        {
            string q = TagSearchQuery.Trim();
            source = source.Where(t => t.Name.Contains(q, StringComparison.OrdinalIgnoreCase));
        }

        foreach (TagSummaryDto tag in source)
        {
            Tags.Add(new TagNavItemViewModel(tag, SelectTagCommand, EditTagCommand, RequestDeleteTagCommand)
            {
                IsSelected = _selectedFilterTagIds.Contains(tag.Id)
            });
        }

        OnPropertyChanged(nameof(HasNoTags));
    }

    private async Task LoadNotesAsync(CancellationToken ct = default)
    {
        await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
        INoteService noteService = scope.ServiceProvider.GetRequiredService<INoteService>();

        Guid? effectiveNotebookId = ActiveSection == NoteSectionFilter.Notebook
            ? ActiveNotebookId
            : SelectedFilterNotebook?.NotebookId;

        DateTimeOffset? updatedFrom = ResolvePresetStart(FilterUpdatedPreset);
        DateTimeOffset? createdFrom = ResolvePresetStart(FilterCreatedPreset);

        var criteria = new NoteFilterCriteria(
            Section: ActiveSection,
            NotebookId: effectiveNotebookId,
            TagIds: _selectedFilterTagIds.Count > 0 ? _selectedFilterTagIds.ToList() : null,
            OnlyFavorites: FilterOnlyFavorites,
            CreatedFrom: createdFrom,
            UpdatedFrom: updatedFrom,
            SearchQuery: SearchQuery);

        IReadOnlyList<NoteSummaryDto> results = await noteService.GetNotesAsync(criteria, ct);

        Notes.Clear();
        foreach (NoteSummaryDto summary in results)
        {
            Notes.Add(new NoteListItemViewModel(
                summary,
                SelectNoteCommand,
                DuplicateNoteItemCommand,
                MoveNoteItemCommand,
                DeleteNoteFromItemCommand)
            {
                IsSelected = SelectedNoteId == summary.Id
            });
        }

        OnPropertyChanged(nameof(HasNoNotes));
    }

    private DateTimeOffset? ResolvePresetStart(DateFilterPreset preset)
    {
        DateTimeOffset now = _clock.UtcNow;
        return preset switch
        {
            DateFilterPreset.Today => new DateTimeOffset(now.Date, TimeSpan.Zero),
            DateFilterPreset.Last7Days => now.AddDays(-7),
            DateFilterPreset.Last30Days => now.AddDays(-30),
            _ => null
        };
    }

    private async Task SelectNoteByIdAsync(Guid noteId, CancellationToken ct = default)
    {
        await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
        INoteService noteService = scope.ServiceProvider.GetRequiredService<INoteService>();
        IAttachmentService attachmentService = scope.ServiceProvider.GetRequiredService<IAttachmentService>();

        NoteDetailDto? detail = await noteService.GetNoteByIdAsync(noteId, ct);
        if (detail is null)
        {
            HasSelectedNote = false;
            SelectedNoteId = null;
            Editor.Clear();
            return;
        }

        IReadOnlyList<AttachmentDto> attachments = await attachmentService.GetAttachmentsForNoteAsync(detail.Id, ct);
        ApplyDetailToEditor(detail, attachments);
        foreach (NoteListItemViewModel item in Notes)
        {
            item.IsSelected = item.Id == detail.Id;
        }
    }

    private void ApplyDetailToEditor(NoteDetailDto detail, IReadOnlyList<AttachmentDto>? attachments = null)
    {
        SelectedNoteId = detail.Id;
        HasSelectedNote = true;
        IsDeleteConfirmVisible = false;
        _hasUnsavedChanges = false;
        Editor.LoadNote(detail, attachments);

        _isSyncingNoteNotebookCombo = true;
        try
        {
            SelectedNoteNotebook = ActiveNotebooksForMove.FirstOrDefault(n => n.Id == detail.NotebookId);
        }
        finally
        {
            _isSyncingNoteNotebookCombo = false;
        }
    }

    private async Task SelectFirstAvailableNoteIfMissingAsync()
    {
        if (Notes.Count == 0)
        {
            HasSelectedNote = false;
            SelectedNoteId = null;
            Editor.Clear();
            return;
        }

        if (!SelectedNoteId.HasValue || Notes.All(n => n.Id != SelectedNoteId.Value))
        {
            await SelectNoteByIdAsync(Notes[0].Id);
        }
    }

    private void SyncFilterTagChipsState()
    {
        foreach (FilterTagChipViewModel chip in FilterTagChips)
        {
            chip.IsSelected = _selectedFilterTagIds.Contains(chip.Id);
        }
    }

    private void UpdateSidebarSelectionStates()
    {
        foreach (NotebookNavItemViewModel nb in Notebooks)
        {
            nb.IsSelected = ActiveSection == NoteSectionFilter.Notebook && ActiveNotebookId == nb.Id;
        }

        foreach (TagNavItemViewModel tag in Tags)
        {
            tag.IsSelected = _selectedFilterTagIds.Contains(tag.Id);
        }
    }

    private void NotifySectionProperties()
    {
        OnPropertyChanged(nameof(IsAllSectionActive));
        OnPropertyChanged(nameof(IsFavoritesSectionActive));
        OnPropertyChanged(nameof(IsRecentSectionActive));
        OnPropertyChanged(nameof(IsArchivedSectionActive));
    }

    private void NotifyFilterSummaryProperties()
    {
        OnPropertyChanged(nameof(ActiveFilterCount));
        OnPropertyChanged(nameof(FilterButtonText));
        OnPropertyChanged(nameof(HasActiveFilters));
    }

    private async Task ReloadViewModeFromSettingsAsync()
    {
        await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
        ISettingsService settings = scope.ServiceProvider.GetRequiredService<ISettingsService>();
        ViewMode = await settings.GetNotesViewModeAsync();
    }

    private async Task ReloadAfterImportAsync()
    {
        await RefreshSidebarAndCountsAsync();
        await LoadNotesAsync();
        if (SelectedNoteId.HasValue)
        {
            await SelectNoteByIdAsync(SelectedNoteId.Value);
        }
        else
        {
            await SelectFirstAvailableNoteIfMissingAsync();
        }
    }

    private async Task RefreshCloudIndicatorAsync(CancellationToken ct = default)
    {
        if (_syncService is not null)
        {
            SyncStatusSnapshotDto syncStatus = await _syncService.GetStatusAsync(ct);
            ApplySyncSnapshot(syncStatus);
            return;
        }

        await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
        ICloudAccountService? cloudService = scope.ServiceProvider.GetService<ICloudAccountService>();
        if (cloudService is null)
        {
            SyncIndicatorText = "Armazenamento local ativo";
            IsCloudSyncEnabled = false;
            HasSyncConflicts = false;
            return;
        }

        CloudProviderKind active = await cloudService.GetActiveProviderKindAsync(ct);
        if (active == CloudProviderKind.None)
        {
            SyncIndicatorText = "Armazenamento local ativo";
            IsCloudSyncEnabled = false;
            HasSyncConflicts = false;
            return;
        }

        ICloudStorageProvider? provider = cloudService.GetProvider(active);
        CloudAccountStatus? status = provider is not null
            ? await provider.GetAccountStatusAsync(ct)
            : null;

        IsCloudSyncEnabled = status is { IsConnected: true };
        HasSyncConflicts = false;
        SyncIndicatorText = status is { IsConnected: true }
            ? $"Conectado: {provider!.DisplayName}"
            : "Armazenamento local ativo";
    }

    [RelayCommand]
    private async Task TriggerManualSyncFromSidebarAsync()
    {
        if (_syncService is null)
        {
            return;
        }

        if (HasSyncConflicts)
        {
            await Settings.OpenConflictResolutionCommand.ExecuteAsync(null);
            return;
        }

        SyncExecutionResultDto result = await _syncService.SynchronizeNowAsync();
        if (result.DownloadedNotes > 0 || result.DownloadedNotebooks > 0 || result.DownloadedAttachments > 0)
        {
            await ReloadAfterImportAsync();
        }
    }

    [RelayCommand]
    private async Task OpenAvailableUpdateFromSidebarAsync()
    {
        if (AvailableUpdate is null || Settings.RequestOpenUpdateDialogAsync is null)
        {
            return;
        }

        bool requiresExit = await Settings.RequestOpenUpdateDialogAsync(AvailableUpdate);
        if (requiresExit)
        {
            ApplicationExitRequested?.Invoke();
        }
    }

    private async Task CheckUpdatesOnStartupIfEnabledAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(900, ct).ConfigureAwait(false);

            await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
            IUpdateService? updateService = scope.ServiceProvider.GetService<IUpdateService>();
            if (updateService is null)
            {
                return;
            }

            if (!await updateService.GetAutoCheckEnabledAsync(ct).ConfigureAwait(false))
            {
                return;
            }

            string? url = await updateService.GetManifestUrlAsync(ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(url))
            {
                return;
            }

            UpdateCheckResultDto check = await updateService.CheckForUpdatesAsync(ct).ConfigureAwait(false);
            if (!ct.IsCancellationRequested && check.IsUpdateAvailable && check.AvailableUpdate is not null)
            {
                await _dispatcher.InvokeAsync(() =>
                {
                    AvailableUpdate = check.AvailableUpdate;
                    Settings.SetDetectedAvailableUpdate(check.AvailableUpdate);
                    return Task.CompletedTask;
                });
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Startup update check did not complete.");
        }
    }

    private void NotifyLocalChangeForSync()
    {
        if (!_isShuttingDown)
        {
            _syncService?.RequestBackgroundSyncDebounced();
        }
    }

    private async Task RunStartupSyncIfEnabledAsync(CancellationToken ct)
    {
        if (_syncService is null)
        {
            return;
        }

        try
        {
            await Task.Delay(350, ct).ConfigureAwait(false);

            SyncStatusSnapshotDto status = await _syncService.GetStatusAsync(ct).ConfigureAwait(false);
            if (status.ActiveProvider != CloudProviderKind.None && status.IsAutoSyncEnabled)
            {
                SyncExecutionResultDto result = await _syncService.SynchronizeNowAsync(ct).ConfigureAwait(false);
                if (!ct.IsCancellationRequested &&
                    (result.DownloadedNotes > 0 || result.DownloadedNotebooks > 0 || result.DownloadedAttachments > 0))
                {
                    await _dispatcher.InvokeAsync(ReloadAfterImportAsync);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Startup sync check failed safely.");
        }
    }

    private void OnSyncStatusChanged(SyncStatusSnapshotDto snapshot)
    {
        _ = _dispatcher.InvokeAsync(async () =>
        {
            ApplySyncSnapshot(snapshot);
            if (snapshot.State == SyncStateKind.Synced &&
                snapshot.LastSyncAt.HasValue &&
                snapshot.LastSyncAt != _lastObservedSyncAt)
            {
                _lastObservedSyncAt = snapshot.LastSyncAt;
                if (!_hasUnsavedChanges)
                {
                    await ReloadAfterImportAsync();
                }
                if (IsSettingsOpen)
                {
                    await Settings.RefreshSyncStateCommand.ExecuteAsync(null);
                }
            }
        });
    }

    private void ApplySyncSnapshot(SyncStatusSnapshotDto snapshot)
    {
        SyncIndicatorText = snapshot.StatusText;
        HasSyncConflicts = snapshot.PendingConflictsCount > 0;
        IsCloudSyncEnabled = snapshot.ActiveProvider != CloudProviderKind.None;
        if (snapshot.LastSyncAt.HasValue)
        {
            _lastObservedSyncAt = snapshot.LastSyncAt;
        }
    }
}
