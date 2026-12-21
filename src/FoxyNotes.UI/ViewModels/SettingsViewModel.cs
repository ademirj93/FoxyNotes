using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FoxyNotes.Application.Models;
using FoxyNotes.Application.Services;
using FoxyNotes.Domain.Common;
using FoxyNotes.Domain.Entities;
using FoxyNotes.UI.Services;
using Microsoft.Extensions.DependencyInjection;

namespace FoxyNotes.UI.ViewModels;

public sealed class SyncOperationHistoryItemViewModel
{
    public SyncOperationHistoryItemViewModel(SyncOperationHistoryDto dto)
    {
        ProviderName = dto.ProviderName;
        OperationType = dto.OperationType;
        Summary = string.IsNullOrWhiteSpace(dto.ErrorMessage) ? dto.Summary : $"{dto.Summary} — {dto.ErrorMessage}";
        IsError = dto.Result == SyncOperationResult.Failed;
        IsConflict = dto.Result == SyncOperationResult.ConflictDetected;
        TimestampText = dto.StartedAt.ToLocalTime().ToString("dd/MM/yyyy HH:mm:ss");
        ResultLabel = dto.Result switch
        {
            SyncOperationResult.Succeeded => "Concluído",
            SyncOperationResult.ConflictDetected => "Conflito",
            SyncOperationResult.Failed => "Falha",
            _ => "Em andamento"
        };
    }

    public string ProviderName { get; }
    public string OperationType { get; }
    public string Summary { get; }
    public bool IsError { get; }
    public bool IsConflict { get; }
    public string TimestampText { get; }
    public string ResultLabel { get; }
}

public sealed partial class CloudProviderCardViewModel : ViewModelBase
{
    public CloudProviderCardViewModel(
        CloudAccountStatus status,
        bool isActiveProvider,
        ICommand connectCommand,
        ICommand disconnectCommand)
    {
        Provider = status.Provider;
        DisplayName = status.Provider switch
        {
            CloudProviderKind.GoogleDrive => "Google Drive",
            CloudProviderKind.Dropbox => "Dropbox",
            CloudProviderKind.OneDrive => "Microsoft OneDrive",
            _ => status.Provider.ToString()
        };
        IsConnected = status.IsConnected;
        IsActiveProvider = isActiveProvider;
        AccountLabel = status.IsConnected
            ? (string.IsNullOrWhiteSpace(status.AccountEmail) ? "Conta conectada" : status.AccountEmail)
            : "Não conectado";
        ConnectCommand = connectCommand;
        DisconnectCommand = disconnectCommand;
    }

    public CloudProviderKind Provider { get; }
    public string DisplayName { get; }
    public bool IsConnected { get; }
    public bool IsActiveProvider { get; }
    public string AccountLabel { get; }
    public ICommand ConnectCommand { get; }
    public ICommand DisconnectCommand { get; }
}

public sealed partial class SettingsViewModel : ViewModelBase
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IThemeManager _themeManager;
    private bool _isLoading;

    public SettingsViewModel(IServiceScopeFactory scopeFactory, IThemeManager themeManager)
    {
        _scopeFactory = scopeFactory;
        _themeManager = themeManager;
    }

    public ObservableCollection<CloudProviderCardViewModel> CloudProviders { get; } = [];
    public ObservableCollection<SyncOperationHistoryItemViewModel> SyncHistory { get; } = [];

    [ObservableProperty]
    private AppThemeMode _selectedThemeMode = AppThemeMode.System;

    [ObservableProperty]
    private NotesViewMode _defaultViewMode = NotesViewMode.DetailedList;

    [ObservableProperty]
    private string _dataRootDirectory = string.Empty;

    [ObservableProperty]
    private string _databaseFilePath = string.Empty;

    [ObservableProperty]
    private long _totalUsedBytes;

    [ObservableProperty]
    private string _storageModeDescription = "Banco SQLite local (sem conta em nuvem conectada)";

    [ObservableProperty]
    private string? _portabilityStatusMessage;

    [ObservableProperty]
    private bool _isPortabilityError;

    [ObservableProperty]
    private bool _isPortabilityBusy;

    [ObservableProperty]
    private bool _isCloudBusy;

    [ObservableProperty]
    private string? _cloudStatusMessage;

    [ObservableProperty]
    private bool _isCloudError;

    [ObservableProperty]
    private bool _isOAuthConfigExpanded;

    [ObservableProperty]
    private string _googleClientId = string.Empty;

    [ObservableProperty]
    private string _googleClientSecret = string.Empty;

    [ObservableProperty]
    private string _dropboxAppKey = string.Empty;

    [ObservableProperty]
    private string _oneDriveClientId = string.Empty;

    [ObservableProperty]
    private bool _isAutoSyncEnabled = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSynchronizeNow))]
    private bool _isSyncBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSynchronizeNow))]
    private bool _hasConnectedCloudAccount;

    [ObservableProperty]
    private string _syncStateSummary = "Armazenamento local (sem conta conectada)";

    [ObservableProperty]
    private string _lastSyncDisplay = "Nunca sincronizado";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPendingConflicts))]
    private int _pendingConflictsCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSyncOperationMessage))]
    private string? _syncOperationMessage;

    [ObservableProperty]
    private bool _isSyncOperationError;

    [ObservableProperty]
    private string _appVersion = "1.0.0";

    [ObservableProperty]
    private bool _isAutoCheckUpdatesEnabled = true;

    [ObservableProperty]
    private string _updateManifestUrl = string.Empty;

    [ObservableProperty]
    private bool _isUpdateConfigExpanded;

    [ObservableProperty]
    private bool _isUpdateBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUpdateStatus))]
    private string? _updateStatusMessage;

    [ObservableProperty]
    private bool _isUpdateError;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAvailableUpdate))]
    [NotifyPropertyChangedFor(nameof(AvailableUpdateButtonText))]
    private AvailableUpdateInfoDto? _availableUpdate;

    public string RuntimeInfo => $".NET {Environment.Version} • {RuntimeInformation.OSDescription}";

    public bool IsSystemTheme => SelectedThemeMode == AppThemeMode.System;
    public bool IsLightTheme => SelectedThemeMode == AppThemeMode.Light;
    public bool IsDarkTheme => SelectedThemeMode == AppThemeMode.Dark;

    public bool IsCompactDefaultView => DefaultViewMode == NotesViewMode.CompactList;
    public bool IsDetailedDefaultView => DefaultViewMode == NotesViewMode.DetailedList;
    public bool IsCardGridDefaultView => DefaultViewMode == NotesViewMode.CardGrid;

    public bool HasPortabilityStatus => !string.IsNullOrWhiteSpace(PortabilityStatusMessage);
    public bool HasCloudStatus => !string.IsNullOrWhiteSpace(CloudStatusMessage);
    public bool HasPendingConflicts => PendingConflictsCount > 0;
    public bool HasSyncOperationMessage => !string.IsNullOrWhiteSpace(SyncOperationMessage);
    public bool HasSyncHistory => SyncHistory.Count > 0;
    public bool CanSynchronizeNow => !IsSyncBusy && HasConnectedCloudAccount;
    public bool HasUpdateStatus => !string.IsNullOrWhiteSpace(UpdateStatusMessage);
    public bool HasAvailableUpdate => AvailableUpdate is not null;
    public string AvailableUpdateButtonText => AvailableUpdate is null
        ? "Atualizar"
        : $"Atualizar para {AvailableUpdate.LatestVersion}";

    public Func<Task<Stream?>>? RequestOpenExportDestinationAsync { get; set; }
    public Func<Task<Stream?>>? RequestOpenImportSourceAsync { get; set; }
    public Func<CloudMigrationInspectionDto, Task<CloudMigrationStrategy?>>? RequestMigrationStrategyAsync { get; set; }
    public Func<Task<bool>>? RequestConflictResolutionAsync { get; set; }
    public Func<AvailableUpdateInfoDto, Task<bool>>? RequestOpenUpdateDialogAsync { get; set; }

    public event Action? ViewModeChanged;
    public event Action? DataImported;
    public event Action? CloudConnectionChanged;
    public event Action<AvailableUpdateInfoDto?>? AvailableUpdateChanged;
    public event Action? ApplicationExitRequested;

    partial void OnPortabilityStatusMessageChanged(string? value) =>
        OnPropertyChanged(nameof(HasPortabilityStatus));

    partial void OnCloudStatusMessageChanged(string? value) =>
        OnPropertyChanged(nameof(HasCloudStatus));

    public async Task LoadAsync(CancellationToken ct = default)
    {
        _isLoading = true;
        try
        {
            await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
            ISettingsService settings = scope.ServiceProvider.GetRequiredService<ISettingsService>();

            SelectedThemeMode = await settings.GetThemeModeAsync(ct);
            DefaultViewMode = await settings.GetNotesViewModeAsync(ct);

            StorageInfoDto storage = settings.GetStorageInfo();
            DataRootDirectory = storage.DataRootDirectory;
            DatabaseFilePath = storage.DatabaseFilePath;
            TotalUsedBytes = storage.TotalUsedBytes;

            await RefreshCloudStateInternalAsync(scope.ServiceProvider, ct);
            await RefreshSyncStateInternalAsync(scope.ServiceProvider, ct);
            await RefreshUpdateStateInternalAsync(scope.ServiceProvider, ct);
        }
        finally
        {
            _isLoading = false;
        }
    }

    partial void OnIsAutoCheckUpdatesEnabledChanged(bool value)
    {
        if (_isLoading)
        {
            return;
        }

        _ = PersistAutoCheckUpdatesPreferenceAsync(value);
    }

    partial void OnIsAutoSyncEnabledChanged(bool value)
    {
        if (_isLoading)
        {
            return;
        }

        _ = PersistAutoSyncPreferenceAsync(value);
    }

    partial void OnSelectedThemeModeChanged(AppThemeMode value)
    {
        OnPropertyChanged(nameof(IsSystemTheme));
        OnPropertyChanged(nameof(IsLightTheme));
        OnPropertyChanged(nameof(IsDarkTheme));

        if (_isLoading)
        {
            return;
        }

        _themeManager.ApplyTheme(value);
        _ = PersistThemeAsync(value);
    }

    partial void OnDefaultViewModeChanged(NotesViewMode value)
    {
        OnPropertyChanged(nameof(IsCompactDefaultView));
        OnPropertyChanged(nameof(IsDetailedDefaultView));
        OnPropertyChanged(nameof(IsCardGridDefaultView));

        if (_isLoading)
        {
            return;
        }

        _ = PersistViewModeAsync(value);
    }

    [RelayCommand]
    private void SetTheme(AppThemeMode mode) => SelectedThemeMode = mode;

    [RelayCommand]
    private void SetDefaultViewMode(NotesViewMode mode) => DefaultViewMode = mode;

    [RelayCommand]
    private void ToggleOAuthConfig() => IsOAuthConfigExpanded = !IsOAuthConfigExpanded;

    [RelayCommand]
    private async Task SaveOAuthConfigAsync()
    {
        IsCloudError = false;
        CloudStatusMessage = null;

        await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
        ICloudAccountService? cloudService = scope.ServiceProvider.GetService<ICloudAccountService>();
        if (cloudService is null)
        {
            return;
        }

        await cloudService.SaveOAuthConfigurationAsync(new CloudOAuthOptions
        {
            GoogleClientId = GoogleClientId,
            GoogleClientSecret = GoogleClientSecret,
            DropboxAppKey = DropboxAppKey,
            OneDriveClientId = OneDriveClientId
        });

        CloudStatusMessage = "Client IDs OAuth 2.0 salvos com proteção criptográfica local.";
    }

    [RelayCommand]
    private async Task ConnectCloudProviderAsync(CloudProviderKind provider)
    {
        if (IsCloudBusy)
        {
            return;
        }

        IsCloudBusy = true;
        IsCloudError = false;
        CloudStatusMessage = "Aguardando autorização OAuth 2.0 (PKCE) no navegador...";

        try
        {
            await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
            ICloudAccountService? cloudService = scope.ServiceProvider.GetService<ICloudAccountService>();
            if (cloudService is null)
            {
                return;
            }

            CloudAccountStatus status = await cloudService.ConnectAsync(provider);

            ISyncService? syncService = scope.ServiceProvider.GetService<ISyncService>();
            if (syncService is not null)
            {
                CloudStatusMessage = "Inspecionando estrutura do FoxyNotes na nuvem...";
                CloudMigrationInspectionDto inspection = await syncService.InspectMigrationNeedAsync(provider);
                CloudMigrationStrategy? chosenStrategy = RequestMigrationStrategyAsync is not null
                    ? await RequestMigrationStrategyAsync(inspection)
                    : (inspection.HasRemoteWorkspace
                        ? CloudMigrationStrategy.MergeLocalAndRemote
                        : CloudMigrationStrategy.MigrateLocalToEmptyCloud);

                if (chosenStrategy is null)
                {
                    await cloudService.DisconnectAsync(provider);
                    await RefreshCloudStateInternalAsync(scope.ServiceProvider);
                    await RefreshSyncStateInternalAsync(scope.ServiceProvider);
                    CloudConnectionChanged?.Invoke();
                    CloudStatusMessage = "Conexão cancelada antes da migração inicial.";
                    return;
                }

                CloudStatusMessage = "Sincronizando dados iniciais com a nuvem...";
                SyncExecutionResultDto syncResult = await syncService.MigrateOrConnectWorkspaceAsync(provider, chosenStrategy.Value);
                IsSyncOperationError = !syncResult.Succeeded;
                SyncOperationMessage = syncResult.SummaryMessage;
                DataImported?.Invoke();
                syncService.StartBackgroundLoop();
            }

            await RefreshCloudStateInternalAsync(scope.ServiceProvider);
            await RefreshSyncStateInternalAsync(scope.ServiceProvider);
            CloudConnectionChanged?.Invoke();

            CloudStatusMessage = $"Conta {provider} conectada ({status.AccountEmail ?? "autenticada"}).";
        }
        catch (DomainException ex)
        {
            IsCloudError = true;
            CloudStatusMessage = ex.Message;
        }
        catch (Exception ex)
        {
            IsCloudError = true;
            CloudStatusMessage = $"Falha ao conectar provedor: {ex.Message}";
        }
        finally
        {
            IsCloudBusy = false;
        }
    }

    [RelayCommand]
    private async Task DisconnectCloudProviderAsync(CloudProviderKind provider)
    {
        if (IsCloudBusy)
        {
            return;
        }

        IsCloudBusy = true;
        IsCloudError = false;
        CloudStatusMessage = null;

        try
        {
            await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
            ICloudAccountService? cloudService = scope.ServiceProvider.GetService<ICloudAccountService>();
            if (cloudService is null)
            {
                return;
            }

            await cloudService.DisconnectAsync(provider);
            await RefreshCloudStateInternalAsync(scope.ServiceProvider);
            await RefreshSyncStateInternalAsync(scope.ServiceProvider);
            CloudConnectionChanged?.Invoke();

            CloudStatusMessage = $"Conta {provider} desconectada e tokens locais removidos.";
        }
        catch (Exception ex)
        {
            IsCloudError = true;
            CloudStatusMessage = $"Falha ao desconectar provedor: {ex.Message}";
        }
        finally
        {
            IsCloudBusy = false;
        }
    }

    [RelayCommand]
    private async Task RefreshStorageInfoAsync()
    {
        await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
        ISettingsService settings = scope.ServiceProvider.GetRequiredService<ISettingsService>();
        StorageInfoDto storage = settings.GetStorageInfo();
        DataRootDirectory = storage.DataRootDirectory;
        DatabaseFilePath = storage.DatabaseFilePath;
        TotalUsedBytes = storage.TotalUsedBytes;
    }

    [RelayCommand]
    private async Task CreateBackupNowAsync()
    {
        if (IsPortabilityBusy)
        {
            return;
        }

        IsPortabilityBusy = true;
        IsPortabilityError = false;
        PortabilityStatusMessage = null;

        try
        {
            await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
            IDataPortabilityService portability = scope.ServiceProvider.GetRequiredService<IDataPortabilityService>();
            BackupResultDto backup = await portability.CreateBackupAsync();

            await RefreshStorageInfoAsync();
            PortabilityStatusMessage = $"Backup criado com sucesso em: {backup.BackupDirectory}";
        }
        catch (Exception ex)
        {
            IsPortabilityError = true;
            PortabilityStatusMessage = $"Falha ao criar backup: {ex.Message}";
        }
        finally
        {
            IsPortabilityBusy = false;
        }
    }

    [RelayCommand]
    private async Task ExportDataAsync()
    {
        if (IsPortabilityBusy || RequestOpenExportDestinationAsync is null)
        {
            return;
        }

        Stream? destStream = await RequestOpenExportDestinationAsync();
        if (destStream is null)
        {
            return;
        }

        IsPortabilityBusy = true;
        IsPortabilityError = false;
        PortabilityStatusMessage = null;

        try
        {
            await using (destStream)
            {
                await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
                IDataPortabilityService portability = scope.ServiceProvider.GetRequiredService<IDataPortabilityService>();
                await portability.ExportToZipAsync(destStream);
            }

            PortabilityStatusMessage = "Dados locais e anexos exportados com sucesso (.zip).";
        }
        catch (Exception ex)
        {
            IsPortabilityError = true;
            PortabilityStatusMessage = $"Erro ao exportar dados: {ex.Message}";
        }
        finally
        {
            IsPortabilityBusy = false;
        }
    }

    [RelayCommand]
    private async Task ImportDataAsync()
    {
        if (IsPortabilityBusy || RequestOpenImportSourceAsync is null)
        {
            return;
        }

        Stream? sourceStream = await RequestOpenImportSourceAsync();
        if (sourceStream is null)
        {
            return;
        }

        IsPortabilityBusy = true;
        IsPortabilityError = false;
        PortabilityStatusMessage = null;

        try
        {
            ImportResultDto result;
            await using (sourceStream)
            {
                await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
                IDataPortabilityService portability = scope.ServiceProvider.GetRequiredService<IDataPortabilityService>();
                result = await portability.ImportFromZipAsync(sourceStream);
            }

            await RefreshStorageInfoAsync();
            DataImported?.Invoke();
            PortabilityStatusMessage =
                $"Importação concluída (+{result.NotebooksAdded} caderno(s), +{result.NotesAdded} nota(s), +{result.TagsAdded} tag(s), +{result.AttachmentsAdded} anexo(s)). Backup de segurança salvo antes da operação.";
        }
        catch (DomainException ex)
        {
            IsPortabilityError = true;
            PortabilityStatusMessage = ex.Message;
        }
        catch (Exception ex)
        {
            IsPortabilityError = true;
            PortabilityStatusMessage = $"Erro ao importar arquivo: {ex.Message}";
        }
        finally
        {
            IsPortabilityBusy = false;
        }
    }

    private async Task RefreshCloudStateInternalAsync(IServiceProvider sp, CancellationToken ct = default)
    {
        ICloudAccountService? cloudService = sp.GetService<ICloudAccountService>();
        if (cloudService is null)
        {
            CloudProviders.Clear();
            StorageModeDescription = "Banco SQLite local (sem conta em nuvem conectada)";
            return;
        }

        CloudProviderKind active = await cloudService.GetActiveProviderKindAsync(ct);
        IReadOnlyList<CloudAccountStatus> statuses = await cloudService.GetAllStatusesAsync(ct);
        CloudOAuthOptions oauth = await cloudService.GetOAuthConfigurationAsync(ct);

        GoogleClientId = oauth.GoogleClientId ?? string.Empty;
        GoogleClientSecret = oauth.GoogleClientSecret ?? string.Empty;
        DropboxAppKey = oauth.DropboxAppKey ?? string.Empty;
        OneDriveClientId = oauth.OneDriveClientId ?? string.Empty;

        CloudProviders.Clear();
        foreach (CloudAccountStatus status in statuses)
        {
            CloudProviders.Add(new CloudProviderCardViewModel(
                status,
                status.Provider == active && status.IsConnected,
                ConnectCloudProviderCommand,
                DisconnectCloudProviderCommand));
        }

        CloudAccountStatus? activeStatus = statuses.FirstOrDefault(s => s.Provider == active && s.IsConnected);
        HasConnectedCloudAccount = activeStatus is not null;
        StorageModeDescription = activeStatus is not null
            ? $"Armazenamento local SQLite + Conta {activeStatus.Provider} conectada ({activeStatus.AccountEmail ?? "autenticada"})"
            : "Banco SQLite local (sem conta em nuvem conectada)";
    }

    [RelayCommand]
    private async Task SynchronizeNowAsync()
    {
        if (IsSyncBusy)
        {
            return;
        }

        IsSyncBusy = true;
        IsSyncOperationError = false;
        SyncOperationMessage = "Sincronizando com o provedor em nuvem...";

        try
        {
            await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
            ISyncService? syncService = scope.ServiceProvider.GetService<ISyncService>();
            if (syncService is null)
            {
                return;
            }

            SyncExecutionResultDto result = await syncService.SynchronizeNowAsync();
            IsSyncOperationError = !result.Succeeded;
            SyncOperationMessage = result.ErrorMessage ?? result.SummaryMessage;

            await RefreshStorageInfoAsync();
            await RefreshSyncStateInternalAsync(scope.ServiceProvider);
            CloudConnectionChanged?.Invoke();

            if (result.DownloadedNotes > 0 || result.DownloadedNotebooks > 0 || result.DownloadedAttachments > 0)
            {
                DataImported?.Invoke();
            }
        }
        catch (Exception ex)
        {
            IsSyncOperationError = true;
            SyncOperationMessage = $"Erro ao sincronizar: {ex.Message}";
        }
        finally
        {
            IsSyncBusy = false;
        }
    }

    [RelayCommand]
    private async Task OpenConflictResolutionAsync()
    {
        if (RequestConflictResolutionAsync is null)
        {
            return;
        }

        bool resolvedAny = await RequestConflictResolutionAsync();
        await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
        await RefreshSyncStateInternalAsync(scope.ServiceProvider);
        CloudConnectionChanged?.Invoke();

        if (resolvedAny)
        {
            DataImported?.Invoke();
            if (HasConnectedCloudAccount && PendingConflictsCount == 0)
            {
                await SynchronizeNowAsync();
            }
        }
    }

    [RelayCommand]
    private async Task RefreshSyncStateAsync()
    {
        await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
        await RefreshSyncStateInternalAsync(scope.ServiceProvider);
    }

    public async Task RefreshSyncStateInternalAsync(IServiceProvider sp, CancellationToken ct = default)
    {
        ISyncService? syncService = sp.GetService<ISyncService>();
        if (syncService is null)
        {
            return;
        }

        bool previousLoading = _isLoading;
        _isLoading = true;
        try
        {
            SyncStatusSnapshotDto snapshot = await syncService.GetStatusAsync(ct);
            IsAutoSyncEnabled = snapshot.IsAutoSyncEnabled;
            HasConnectedCloudAccount = snapshot.ActiveProvider != CloudProviderKind.None;
            SyncStateSummary = snapshot.StatusText;
            PendingConflictsCount = snapshot.PendingConflictsCount;
            LastSyncDisplay = snapshot.LastSyncAt.HasValue
                ? snapshot.LastSyncAt.Value.ToLocalTime().ToString("dd/MM/yyyy HH:mm:ss")
                : "Nunca sincronizado";

            IReadOnlyList<SyncOperationHistoryDto> history = await syncService.GetRecentHistoryAsync(20, ct);
            SyncHistory.Clear();
            foreach (SyncOperationHistoryDto entry in history)
            {
                SyncHistory.Add(new SyncOperationHistoryItemViewModel(entry));
            }
            OnPropertyChanged(nameof(HasSyncHistory));
        }
        finally
        {
            _isLoading = previousLoading;
        }
    }

    private async Task PersistAutoSyncPreferenceAsync(bool enabled)
    {
        await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
        ISyncService? syncService = scope.ServiceProvider.GetService<ISyncService>();
        if (syncService is not null)
        {
            await syncService.SetAutoSyncEnabledAsync(enabled);
            await RefreshSyncStateInternalAsync(scope.ServiceProvider);
            CloudConnectionChanged?.Invoke();
        }
    }

    private async Task PersistThemeAsync(AppThemeMode mode)
    {
        await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
        ISettingsService settings = scope.ServiceProvider.GetRequiredService<ISettingsService>();
        await settings.SetThemeModeAsync(mode);
    }

    private async Task PersistViewModeAsync(NotesViewMode mode)
    {
        await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
        ISettingsService settings = scope.ServiceProvider.GetRequiredService<ISettingsService>();
        await settings.SetNotesViewModeAsync(mode);
        ViewModeChanged?.Invoke();
    }

    [RelayCommand]
    private void ToggleUpdateConfig() => IsUpdateConfigExpanded = !IsUpdateConfigExpanded;

    [RelayCommand]
    private async Task SaveUpdateUrlAsync()
    {
        IsUpdateError = false;
        UpdateStatusMessage = null;
        try
        {
            await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
            IUpdateService? updateService = scope.ServiceProvider.GetService<IUpdateService>();
            if (updateService is null)
            {
                return;
            }

            await updateService.SetManifestUrlAsync(UpdateManifestUrl);
            UpdateStatusMessage = string.IsNullOrWhiteSpace(UpdateManifestUrl)
                ? "URL do servidor de versões removida."
                : "URL HTTPS do servidor de versões salva com segurança.";
        }
        catch (DomainException ex)
        {
            IsUpdateError = true;
            UpdateStatusMessage = ex.Message;
        }
    }

    [RelayCommand]
    private async Task CheckForUpdatesAsync()
    {
        if (IsUpdateBusy)
        {
            return;
        }

        IsUpdateBusy = true;
        IsUpdateError = false;
        UpdateStatusMessage = "Consultando servidor de versões...";

        try
        {
            await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
            IUpdateService? updateService = scope.ServiceProvider.GetService<IUpdateService>();
            if (updateService is null)
            {
                UpdateStatusMessage = "Serviço de atualização indisponível.";
                return;
            }

            await updateService.SetManifestUrlAsync(UpdateManifestUrl);
            UpdateCheckResultDto result = await updateService.CheckForUpdatesAsync();

            AppVersion = result.InstalledVersion;
            AvailableUpdate = result.AvailableUpdate;
            AvailableUpdateChanged?.Invoke(result.AvailableUpdate);
            IsUpdateError = false;
            UpdateStatusMessage = result.StatusMessage;
        }
        catch (DomainException ex)
        {
            IsUpdateError = true;
            UpdateStatusMessage = ex.Message;
        }
        catch (Exception ex)
        {
            IsUpdateError = true;
            UpdateStatusMessage = $"Erro ao verificar atualizações: {ex.Message}";
        }
        finally
        {
            IsUpdateBusy = false;
        }
    }

    [RelayCommand]
    private async Task OpenAvailableUpdateAsync()
    {
        if (AvailableUpdate is null || RequestOpenUpdateDialogAsync is null)
        {
            return;
        }

        bool requiresAppExit = await RequestOpenUpdateDialogAsync(AvailableUpdate);
        if (requiresAppExit)
        {
            ApplicationExitRequested?.Invoke();
        }
    }

    public void SetDetectedAvailableUpdate(AvailableUpdateInfoDto? info)
    {
        AvailableUpdate = info;
        if (info is not null)
        {
            UpdateStatusMessage = $"Nova versão {info.LatestVersion} disponível!";
            IsUpdateError = false;
        }
    }

    private async Task RefreshUpdateStateInternalAsync(IServiceProvider sp, CancellationToken ct = default)
    {
        IUpdateService? updateService = sp.GetService<IUpdateService>();
        if (updateService is null)
        {
            return;
        }

        AppVersion = updateService.GetInstalledVersion();
        UpdateManifestUrl = await updateService.GetManifestUrlAsync(ct) ?? string.Empty;
        IsAutoCheckUpdatesEnabled = await updateService.GetAutoCheckEnabledAsync(ct);
    }

    private async Task PersistAutoCheckUpdatesPreferenceAsync(bool enabled)
    {
        await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
        IUpdateService? updateService = scope.ServiceProvider.GetService<IUpdateService>();
        if (updateService is not null)
        {
            await updateService.SetAutoCheckEnabledAsync(enabled);
        }
    }
}
