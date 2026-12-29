using System.Collections.Concurrent;
using System.Globalization;
using FoxyNotes.Application.Abstractions;
using FoxyNotes.Application.Models;
using FoxyNotes.Application.Services;
using FoxyNotes.Domain.Common;
using FoxyNotes.Domain.Documents;
using FoxyNotes.Domain.Entities;
using FoxyNotes.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FoxyNotes.Sync;

internal sealed class SyncEngine : ISyncService, IAsyncDisposable, IDisposable
{
    private const string AutoSyncPreferenceKey = "sync.auto_enabled";
    private const string LastSyncPreferenceKey = "sync.last_sync_utc";
    private const string DeviceIdPreferenceKey = "sync.device_id";
    private const int MaxConcurrencyRetries = 3;

    private static readonly TimeSpan PeriodicSyncInterval = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan DebounceDelay = TimeSpan.FromSeconds(3);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IAttachmentStorage _attachmentStorage;
    private readonly IStoragePathProvider _paths;
    private readonly IDateTimeProvider _clock;
    private readonly ILogger<SyncEngine> _logger;

    private readonly SemaphoreSlim _syncLock = new(1, 1);
    private readonly SemaphoreSlim _bgWakeupSignal = new(0, 1);
    private readonly ConcurrentDictionary<CloudProviderKind, bool> _verifiedFolders = new();

    private CancellationTokenSource? _bgLoopCts;
    private CancellationTokenSource _shutdownCts = new();
    private Task? _bgLoopTask;
    private CancellationTokenSource? _debounceCts;
    private readonly object _debounceLock = new();
    private readonly object _lifecycleLock = new();

    private volatile bool _isSyncing;
    private volatile bool _disposed;
    private string? _lastSyncError;

    public SyncEngine(
        IServiceScopeFactory scopeFactory,
        IAttachmentStorage attachmentStorage,
        IStoragePathProvider paths,
        IDateTimeProvider clock,
        ILogger<SyncEngine> logger)
    {
        _scopeFactory = scopeFactory;
        _attachmentStorage = attachmentStorage;
        _paths = paths;
        _clock = clock;
        _logger = logger;
    }

    public event Action<SyncStatusSnapshotDto>? StatusChanged;

    public async Task<SyncStatusSnapshotDto> GetStatusAsync(CancellationToken ct = default)
    {
        await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
        IServiceProvider sp = scope.ServiceProvider;
        ICloudAccountService cloud = sp.GetRequiredService<ICloudAccountService>();
        IPreferenceRepository prefs = sp.GetRequiredService<IPreferenceRepository>();
        FoxyNotesDbContext db = sp.GetRequiredService<FoxyNotesDbContext>();

        CloudProviderKind activeProvider = await cloud.GetActiveProviderKindAsync(ct).ConfigureAwait(false);
        bool autoSync = await ReadAutoSyncEnabledAsync(prefs, ct).ConfigureAwait(false);
        DateTimeOffset? lastSync = await ReadLastSyncAtAsync(prefs, ct).ConfigureAwait(false);
        int pendingConflicts = await db.SyncConflicts.CountAsync(c => c.ResolvedAt == null, ct).ConfigureAwait(false);

        return BuildStatusSnapshot(activeProvider, autoSync, lastSync, pendingConflicts);
    }

    public async Task<bool> GetAutoSyncEnabledAsync(CancellationToken ct = default)
    {
        await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
        IPreferenceRepository prefs = scope.ServiceProvider.GetRequiredService<IPreferenceRepository>();
        return await ReadAutoSyncEnabledAsync(prefs, ct).ConfigureAwait(false);
    }

    public async Task SetAutoSyncEnabledAsync(bool enabled, CancellationToken ct = default)
    {
        await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
        IPreferenceRepository prefs = scope.ServiceProvider.GetRequiredService<IPreferenceRepository>();
        await prefs.SetValueAsync(AutoSyncPreferenceKey, enabled ? "true" : "false", _clock.UtcNow, ct).ConfigureAwait(false);

        SyncStatusSnapshotDto snapshot = await GetStatusAsync(ct).ConfigureAwait(false);
        StatusChanged?.Invoke(snapshot);
    }

    public async Task<CloudMigrationInspectionDto> InspectMigrationNeedAsync(
        CloudProviderKind providerKind,
        CancellationToken ct = default)
    {
        await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
        IServiceProvider sp = scope.ServiceProvider;
        ICloudAccountService cloud = sp.GetRequiredService<ICloudAccountService>();
        FoxyNotesDbContext db = sp.GetRequiredService<FoxyNotesDbContext>();

        ICloudStorageProvider provider = cloud.GetProvider(providerKind)
            ?? throw new DomainException($"Provedor '{providerKind}' não disponível.");

        bool hasRemote = await provider.RemoteWorkspaceExistsAsync(ct).ConfigureAwait(false);

        int nbCount = await db.Notebooks.CountAsync(x => x.DeletedAt == null, ct).ConfigureAwait(false);
        int noteCount = await db.Notes.CountAsync(x => x.DeletedAt == null, ct).ConfigureAwait(false);
        int tagCount = await db.Tags.CountAsync(x => x.DeletedAt == null, ct).ConfigureAwait(false);
        int attCount = await db.Attachments.CountAsync(x => x.DeletedAt == null, ct).ConfigureAwait(false);

        return new CloudMigrationInspectionDto(providerKind, hasRemote, nbCount, noteCount, tagCount, attCount);
    }

    public async Task<SyncExecutionResultDto> MigrateOrConnectWorkspaceAsync(
        CloudProviderKind providerKind,
        CloudMigrationStrategy strategy,
        CancellationToken ct = default)
    {
        await _syncLock.WaitAsync(ct).ConfigureAwait(false);
        _isSyncing = true;
        _lastSyncError = null;
        await NotifyStatusSafeAsync(ct).ConfigureAwait(false);

        try
        {
            await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
            IServiceProvider sp = scope.ServiceProvider;
            ICloudAccountService cloud = sp.GetRequiredService<ICloudAccountService>();
            FoxyNotesDbContext db = sp.GetRequiredService<FoxyNotesDbContext>();
            IPreferenceRepository prefs = sp.GetRequiredService<IPreferenceRepository>();
            IDataPortabilityService portability = sp.GetRequiredService<IDataPortabilityService>();

            ICloudStorageProvider provider = cloud.GetProvider(providerKind)
                ?? throw new DomainException($"Provedor '{providerKind}' não disponível.");

            DateTimeOffset startNow = _clock.UtcNow;
            var opRecord = SyncOperationRecord.Start(
                providerKind.ToString(),
                $"Migration.{strategy}",
                $"Migração inicial ({strategy})",
                startNow);
            db.SyncOperations.Add(opRecord);
            await db.SaveChangesAsync(ct).ConfigureAwait(false);

            try
            {
                await provider.EnsureFolderStructureAsync(ct).ConfigureAwait(false);
                _verifiedFolders[providerKind] = true;

                SyncExecutionResultDto result = strategy switch
                {
                    CloudMigrationStrategy.MigrateLocalToEmptyCloud =>
                        await ExecuteEmptyCloudMigrationAsync(db, prefs, provider, ct).ConfigureAwait(false),
                    CloudMigrationStrategy.MergeLocalAndRemote =>
                        await ExecuteMergeAndPushWithRetriesAsync(db, prefs, provider, isInitialMerge: true, ct).ConfigureAwait(false),
                    CloudMigrationStrategy.ReplaceLocalWithCloud =>
                        await ExecuteReplaceLocalWithCloudAsync(db, portability, provider, ct).ConfigureAwait(false),
                    _ => throw new ArgumentOutOfRangeException(nameof(strategy), strategy, null)
                };

                DateTimeOffset doneNow = _clock.UtcNow;
                await prefs.SetValueAsync(LastSyncPreferenceKey, doneNow.ToString("O", CultureInfo.InvariantCulture), doneNow, ct)
                    .ConfigureAwait(false);

                SyncOperationResult opStatus = result.ConflictsDetected > 0
                    ? SyncOperationResult.ConflictDetected
                    : SyncOperationResult.Succeeded;

                opRecord.Complete(opStatus, doneNow);
                await db.SaveChangesAsync(ct).ConfigureAwait(false);

                _logger.LogInformation(
                    "Cloud migration ({Strategy}) completed for {Provider}: uploaded {UpNotes} notes, downloaded {DownNotes} notes, {Conflicts} conflicts",
                    strategy, providerKind, result.UploadedNotes, result.DownloadedNotes, result.ConflictsDetected);

                return result;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _lastSyncError = ex.Message;
                _verifiedFolders.TryRemove(providerKind, out _);
                opRecord.Complete(SyncOperationResult.Failed, _clock.UtcNow, TruncateError(ex.Message));
                await db.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
                _logger.LogError(ex, "Cloud migration ({Strategy}) failed for {Provider}", strategy, providerKind);
                throw;
            }
        }
        finally
        {
            _isSyncing = false;
            await NotifyStatusSafeAsync(CancellationToken.None).ConfigureAwait(false);
            _syncLock.Release();
        }
    }

    public async Task<SyncExecutionResultDto> SynchronizeNowAsync(CancellationToken ct = default)
    {
        using CancellationTokenSource linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, _shutdownCts.Token);
        CancellationToken effectiveCt = linkedCts.Token;

        await _syncLock.WaitAsync(effectiveCt).ConfigureAwait(false);
        _isSyncing = true;
        _lastSyncError = null;
        await NotifyStatusSafeAsync(effectiveCt).ConfigureAwait(false);

        try
        {
            await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
            IServiceProvider sp = scope.ServiceProvider;
            ICloudAccountService cloud = sp.GetRequiredService<ICloudAccountService>();
            FoxyNotesDbContext db = sp.GetRequiredService<FoxyNotesDbContext>();
            IPreferenceRepository prefs = sp.GetRequiredService<IPreferenceRepository>();

            ICloudStorageProvider? provider = await cloud.GetActiveProviderAsync(effectiveCt).ConfigureAwait(false);
            if (provider is null)
            {
                return new SyncExecutionResultDto(
                    Succeeded: true,
                    0, 0, 0, 0, 0, 0, 0,
                    _clock.UtcNow,
                    "Modo local ativo (nenhuma conta em nuvem conectada).");
            }

            DateTimeOffset startNow = _clock.UtcNow;
            var opRecord = SyncOperationRecord.Start(
                provider.ProviderKind.ToString(),
                "BidirectionalSync",
                "Sincronização bidirecional",
                startNow);
            db.SyncOperations.Add(opRecord);
            await db.SaveChangesAsync(effectiveCt).ConfigureAwait(false);

            try
            {
                if (!_verifiedFolders.ContainsKey(provider.ProviderKind))
                {
                    await provider.EnsureFolderStructureAsync(effectiveCt).ConfigureAwait(false);
                    _verifiedFolders[provider.ProviderKind] = true;
                }

                SyncExecutionResultDto result = await ExecuteMergeAndPushWithRetriesAsync(
                    db, prefs, provider, isInitialMerge: false, effectiveCt).ConfigureAwait(false);

                DateTimeOffset doneNow = _clock.UtcNow;
                await prefs.SetValueAsync(LastSyncPreferenceKey, doneNow.ToString("O", CultureInfo.InvariantCulture), doneNow, effectiveCt)
                    .ConfigureAwait(false);

                SyncOperationResult opStatus = result.ConflictsDetected > 0
                    ? SyncOperationResult.ConflictDetected
                    : SyncOperationResult.Succeeded;

                opRecord.Complete(opStatus, doneNow);
                await db.SaveChangesAsync(effectiveCt).ConfigureAwait(false);

                _logger.LogInformation(
                    "Sync succeeded ({Provider}): up {UpNotes} notes/{UpAtt} files, down {DownNotes} notes/{DownAtt} files, {Conflicts} conflicts",
                    provider.ProviderKind,
                    result.UploadedNotes, result.UploadedAttachments,
                    result.DownloadedNotes, result.DownloadedAttachments,
                    result.ConflictsDetected);

                return result;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _lastSyncError = ex.Message;
                _verifiedFolders.TryRemove(provider.ProviderKind, out _);
                if (!_shutdownCts.IsCancellationRequested)
                {
                    opRecord.Complete(SyncOperationResult.Failed, _clock.UtcNow, TruncateError(ex.Message));
                    await db.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
                }
                _logger.LogError(ex, "Sync failed for {Provider}", provider.ProviderKind);

                return new SyncExecutionResultDto(
                    Succeeded: false,
                    0, 0, 0, 0, 0, 0, 0,
                    _clock.UtcNow,
                    "Falha na sincronização.",
                    ex.Message);
            }
        }
        finally
        {
            _isSyncing = false;
            if (!_shutdownCts.IsCancellationRequested)
            {
                await NotifyStatusSafeAsync(CancellationToken.None).ConfigureAwait(false);
            }
            _syncLock.Release();
        }
    }

    public async Task<IReadOnlyList<SyncConflictDetailDto>> GetPendingConflictsAsync(CancellationToken ct = default)
    {
        await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
        FoxyNotesDbContext db = scope.ServiceProvider.GetRequiredService<FoxyNotesDbContext>();

        List<SyncConflictRecord> records = await db.SyncConflicts
            .AsNoTracking()
            .Where(c => c.ResolvedAt == null)
            .OrderByDescending(c => c.DetectedAt)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        return records.Select(MapConflictDetail).ToList();
    }

    public async Task ResolveConflictAsync(
        Guid conflictId,
        ConflictResolutionChoice choice,
        CancellationToken ct = default)
    {
        await _syncLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
            FoxyNotesDbContext db = scope.ServiceProvider.GetRequiredService<FoxyNotesDbContext>();

            SyncConflictRecord? conflict = await db.SyncConflicts
                .FirstOrDefaultAsync(c => c.Id == conflictId, ct)
                .ConfigureAwait(false);

            if (conflict is null || conflict.ResolvedAt.HasValue)
            {
                throw new DomainException("Conflito não encontrado ou já resolvido.");
            }

            DateTimeOffset now = _clock.UtcNow;

            await using IDbContextTransaction tx = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);

            switch (conflict.EntityType)
            {
                case "Note":
                    await ResolveNoteConflictAsync(db, conflict, choice, now, ct).ConfigureAwait(false);
                    break;
                case "Notebook":
                    await ResolveNotebookConflictAsync(db, conflict, choice, now, ct).ConfigureAwait(false);
                    break;
                case "Tag":
                    await ResolveTagConflictAsync(db, conflict, choice, now, ct).ConfigureAwait(false);
                    break;
                default:
                    throw new DomainException($"Tipo de conflito '{conflict.EntityType}' não suportado.");
            }

            conflict.MarkResolved(now);
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            await tx.CommitAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            await NotifyStatusSafeAsync(CancellationToken.None).ConfigureAwait(false);
            _syncLock.Release();
        }
    }

    public async Task<IReadOnlyList<SyncOperationHistoryDto>> GetRecentHistoryAsync(int limit = 30, CancellationToken ct = default)
    {
        int clamped = Math.Clamp(limit, 1, 200);
        await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
        FoxyNotesDbContext db = scope.ServiceProvider.GetRequiredService<FoxyNotesDbContext>();

        List<SyncOperationRecord> ops = await db.SyncOperations
            .AsNoTracking()
            .OrderByDescending(x => x.StartedAt)
            .Take(clamped)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        return ops.Select(op => new SyncOperationHistoryDto(
            op.Id,
            op.ProviderName,
            op.OperationType,
            op.Summary,
            op.Result,
            op.ErrorMessage,
            op.StartedAt,
            op.CompletedAt)).ToList();
    }

    public void RequestBackgroundSyncDebounced()
    {
        lock (_debounceLock)
        {
            _debounceCts?.Cancel();
            _debounceCts?.Dispose();
            CancellationTokenSource cts = new();
            _debounceCts = cts;

            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(DebounceDelay, cts.Token).ConfigureAwait(false);
                    if (!cts.Token.IsCancellationRequested && _bgWakeupSignal.CurrentCount == 0)
                    {
                        _bgWakeupSignal.Release();
                    }
                }
                catch (OperationCanceledException)
                {
                }
                catch (ObjectDisposedException)
                {
                }
            });
        }
    }

    public void StartBackgroundLoop()
    {
        lock (_lifecycleLock)
        {
            if (_disposed)
            {
                return;
            }

            if (_shutdownCts.IsCancellationRequested)
            {
                _shutdownCts.Dispose();
                _shutdownCts = new CancellationTokenSource();
            }

            if (_bgLoopTask is not null && !_bgLoopTask.IsCompleted)
            {
                return;
            }

            _bgLoopCts?.Dispose();
            _bgLoopCts = new CancellationTokenSource();
            CancellationToken token = _bgLoopCts.Token;

            _bgLoopTask = Task.Run(() => RunBackgroundLoopAsync(token), token);
        }
    }

    public async Task StopBackgroundLoopAsync()
    {
        lock (_debounceLock)
        {
            _debounceCts?.Cancel();
            _debounceCts?.Dispose();
            _debounceCts = null;
        }

        CancellationTokenSource? loopCts;
        Task? loopTask;

        lock (_lifecycleLock)
        {
            if (!_shutdownCts.IsCancellationRequested)
            {
                _shutdownCts.Cancel();
            }

            loopCts = _bgLoopCts;
            loopTask = _bgLoopTask;
        }

        if (loopCts is not null)
        {
            await loopCts.CancelAsync().ConfigureAwait(false);
            if (loopTask is not null)
            {
                Task finished = await Task.WhenAny(loopTask, Task.Delay(350)).ConfigureAwait(false);
                if (ReferenceEquals(finished, loopTask))
                {
                    try
                    {
                        await loopTask.ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                    }

                    lock (_lifecycleLock)
                    {
                        if (ReferenceEquals(_bgLoopCts, loopCts))
                        {
                            _bgLoopCts.Dispose();
                            _bgLoopCts = null;
                            _bgLoopTask = null;
                        }
                    }
                }
            }
            else
            {
                lock (_lifecycleLock)
                {
                    if (ReferenceEquals(_bgLoopCts, loopCts))
                    {
                        _bgLoopCts.Dispose();
                        _bgLoopCts = null;
                    }
                }
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        lock (_debounceLock)
        {
            _debounceCts?.Cancel();
            _debounceCts?.Dispose();
            _debounceCts = null;
        }

        lock (_lifecycleLock)
        {
            if (!_shutdownCts.IsCancellationRequested)
            {
                _shutdownCts.Cancel();
            }

            _bgLoopCts?.Cancel();
            if (_bgLoopTask is null || _bgLoopTask.IsCompleted)
            {
                _bgLoopCts?.Dispose();
                _bgLoopCts = null;
                _bgLoopTask = null;
                _shutdownCts.Dispose();
                _syncLock.Dispose();
                _bgWakeupSignal.Dispose();
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        await StopBackgroundLoopAsync().ConfigureAwait(false);
        Dispose();
    }

    private async Task RunBackgroundLoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(PeriodicSyncInterval);
        try
        {
            while (!ct.IsCancellationRequested)
            {
                Task timerTask = timer.WaitForNextTickAsync(ct).AsTask();
                Task signalTask = _bgWakeupSignal.WaitAsync(ct);

                await Task.WhenAny(timerTask, signalTask).ConfigureAwait(false);
                if (ct.IsCancellationRequested)
                {
                    break;
                }

                await TryAutoSyncIterationAsync(ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task TryAutoSyncIterationAsync(CancellationToken ct)
    {
        try
        {
            if (_isSyncing)
            {
                return;
            }

            await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
            ICloudAccountService cloud = scope.ServiceProvider.GetRequiredService<ICloudAccountService>();
            IPreferenceRepository prefs = scope.ServiceProvider.GetRequiredService<IPreferenceRepository>();

            bool autoSync = await ReadAutoSyncEnabledAsync(prefs, ct).ConfigureAwait(false);
            if (!autoSync)
            {
                return;
            }

            CloudProviderKind active = await cloud.GetActiveProviderKindAsync(ct).ConfigureAwait(false);
            if (active == CloudProviderKind.None)
            {
                return;
            }

            await SynchronizeNowAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Background auto-sync iteration failed safely");
        }
    }

    private async Task<SyncExecutionResultDto> ExecuteEmptyCloudMigrationAsync(
        FoxyNotesDbContext db,
        IPreferenceRepository prefs,
        ICloudStorageProvider provider,
        CancellationToken ct)
    {
        bool existsNow = await provider.RemoteWorkspaceExistsAsync(ct).ConfigureAwait(false);
        if (existsNow)
        {
            throw new DomainException("Já existem dados do FoxyNotes na nuvem. Selecione mesclar ou substituir.");
        }

        return await ExecuteMergeAndPushWithRetriesAsync(db, prefs, provider, isInitialMerge: true, ct)
            .ConfigureAwait(false);
    }

    private async Task<SyncExecutionResultDto> ExecuteReplaceLocalWithCloudAsync(
        FoxyNotesDbContext db,
        IDataPortabilityService portability,
        ICloudStorageProvider provider,
        CancellationToken ct)
    {
        var applier = new SyncWorkspaceApplier(_attachmentStorage, _paths, _logger);
        DownloadedRemoteSnapshot snapshot = await applier
            .FetchRemoteSnapshotAsync(provider, localNoteHashes: null, downloadAllNoteShards: true, ct)
            .ConfigureAwait(false);

        if (!snapshot.HasRemoteData)
        {
            throw new DomainException("Nenhum dado do FoxyNotes foi encontrado nesta conta em nuvem.");
        }

        BackupResultDto backup = await portability.CreateBackupAsync(ct).ConfigureAwait(false);
        _logger.LogInformation("Created mandatory local backup at {BackupDir} before cloud replacement", backup.BackupDirectory);

        return await applier.ReplaceLocalWithRemoteAsync(db, provider, snapshot, _clock.UtcNow, ct)
            .ConfigureAwait(false);
    }

    private async Task<SyncExecutionResultDto> ExecuteMergeAndPushWithRetriesAsync(
        FoxyNotesDbContext db,
        IPreferenceRepository prefs,
        ICloudStorageProvider provider,
        bool isInitialMerge,
        CancellationToken ct)
    {
        string deviceId = await GetOrCreateDeviceIdAsync(prefs, ct).ConfigureAwait(false);
        var applier = new SyncWorkspaceApplier(_attachmentStorage, _paths, _logger);

        for (int attempt = 1; attempt <= MaxConcurrencyRetries; attempt++)
        {
            ct.ThrowIfCancellationRequested();

            try
            {
                Dictionary<Guid, string> localNoteHashes = await db.Notes
                    .AsNoTracking()
                    .ToDictionaryAsync(n => n.Id, n => n.ComputeHash(), ct)
                    .ConfigureAwait(false);

                DownloadedRemoteSnapshot snapshot = await applier
                    .FetchRemoteSnapshotAsync(provider, localNoteHashes, downloadAllNoteShards: false, ct)
                    .ConfigureAwait(false);

                HashSet<string>? existingRemoteNotebookFiles = isInitialMerge && snapshot.HasRemoteData
                    ? await ListFileNamesSetAsync(provider, RemoteSyncPaths.NotebooksDirectory, ct).ConfigureAwait(false)
                    : null;

                DateTimeOffset now = _clock.UtcNow;
                OutgoingSyncPlan plan = await applier
                    .MergeAndPrepareOutgoingPlanAsync(
                        db,
                        provider,
                        snapshot,
                        deviceId,
                        isInitialMerge,
                        now,
                        ct,
                        existingRemoteNotebookFiles)
                    .ConfigureAwait(false);

                int uploadedAttachments = 0;
                int uploadedNotes = plan.NoteShardsToUpload.Count;
                int uploadedNotebooks = plan.EntitiesToMarkSyncedAfterManifest.OfType<Notebook>().Count(n => !n.IsDeleted);

                // Phase 1: Upload new/pending attachment binaries BEFORE shards, catalog, or manifest.
                if (plan.AttachmentsToUpload.Count > 0)
                {
                    HashSet<string> existingImageNames = await ListFileNamesSetAsync(provider, "attachments/images", ct)
                        .ConfigureAwait(false);
                    HashSet<string> existingFileNames = await ListFileNamesSetAsync(provider, "attachments/files", ct)
                        .ConfigureAwait(false);

                    foreach (Attachment att in plan.AttachmentsToUpload)
                    {
                        HashSet<string> existingSet = att.Kind == AttachmentKind.Image ? existingImageNames : existingFileNames;
                        if (existingSet.Contains(att.StoredFileName))
                        {
                            continue;
                        }

                        string localPath = _attachmentStorage.ResolveSafeFilePath(att.Kind, att.StoredFileName);
                        if (!File.Exists(localPath))
                        {
                            _logger.LogWarning("Local attachment {AttachmentId} file missing at sync upload; skipping blob", att.Id);
                            continue;
                        }

                        string remotePath = RemoteSyncPaths.AttachmentPath(att.Kind, att.StoredFileName);
                        await using FileStream fs = new(localPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                        await provider.UploadFileAsync(remotePath, fs, att.ContentType, expectedETagOrRev: null, ct)
                            .ConfigureAwait(false);
                        uploadedAttachments++;
                    }
                }

                bool hasOutgoingChanges = plan.EntitiesToMarkSyncedAfterManifest.Count > 0
                    || plan.NotebookShardsToUpload.Count > 0
                    || (!snapshot.HasRemoteData && (plan.OutgoingCatalog.Notebooks.Count > 0 || plan.OutgoingNoteIndex.Count > 0));

                if (hasOutgoingChanges)
                {
                    // Phase 2: Upload compact notebook and note shards inside FoxyNotes Files/notebooks and notes.
                    foreach (RemoteNotebookDto nbShard in plan.NotebookShardsToUpload)
                    {
                        byte[] nbBytes = SyncJson.SerializeUtf8(nbShard);
                        await using var ms = new MemoryStream(nbBytes, writable: false);
                        await provider.UploadFileAsync(
                            RemoteSyncPaths.NotebookShardPath(nbShard.Id),
                            ms,
                            "application/json",
                            expectedETagOrRev: null,
                            ct).ConfigureAwait(false);
                    }

                    foreach (RemoteNotePayload shard in plan.NoteShardsToUpload)
                    {
                        byte[] shardBytes = SyncJson.SerializeUtf8(shard);
                        await using var ms = new MemoryStream(shardBytes, writable: false);
                        await provider.UploadFileAsync(
                            RemoteSyncPaths.NoteShardPath(shard.Id),
                            ms,
                            "application/json",
                            expectedETagOrRev: null,
                            ct).ConfigureAwait(false);
                    }

                    // Phase 3: Upload catalog database/notes-data.json with optimistic ETag check!
                    byte[] catalogBytes = SyncJson.SerializeUtf8(plan.OutgoingCatalog);
                    string catalogHash = SyncJson.ComputeSha256Hex(catalogBytes);
                    await using (var catalogStream = new MemoryStream(catalogBytes, writable: false))
                    {
                        await provider.UploadFileAsync(
                            RemoteSyncPaths.CatalogPath,
                            catalogStream,
                            "application/json",
                            expectedETagOrRev: snapshot.CatalogETagOrRev,
                            ct).ConfigureAwait(false);
                    }

                    // Phase 4: Publish sync/manifest.json LAST with optimistic ETag check!
                    var outgoingManifest = new RemoteSyncManifest(
                        SchemaVersion: 1,
                        UpdatedAt: now,
                        DeviceId: deviceId,
                        CatalogHash: catalogHash,
                        CatalogUpdatedAt: now,
                        Notes: plan.OutgoingNoteIndex);

                    byte[] manifestBytes = SyncJson.SerializeUtf8(outgoingManifest);
                    await using var manifestStream = new MemoryStream(manifestBytes, writable: false);
                    await provider.UploadFileAsync(
                        RemoteSyncPaths.ManifestPath,
                        manifestStream,
                        "application/json",
                        expectedETagOrRev: snapshot.ManifestETagOrRev,
                        ct).ConfigureAwait(false);

                    // Phase 5: Only mark local entities Synced AFTER manifest commits on cloud.
                    if (plan.EntitiesToMarkSyncedAfterManifest.Count > 0)
                    {
                        foreach (SyncableEntity entity in plan.EntitiesToMarkSyncedAfterManifest)
                        {
                            long ver = plan.TargetVersionsById.GetValueOrDefault(entity.Id, entity.Version);
                            entity.MarkSynced(ver, entity.ComputeHash());
                        }

                        await db.SaveChangesAsync(ct).ConfigureAwait(false);
                    }
                }

                string summary = plan.ConflictsDetected > 0
                    ? $"Sincronização concluída com {plan.ConflictsDetected} conflito(s) aguardando resolução."
                    : $"Sincronizado: ↑ {uploadedNotes} nota(s), ↓ {plan.DownloadedNotes} nota(s).";

                return new SyncExecutionResultDto(
                    Succeeded: true,
                    UploadedNotebooks: uploadedNotebooks,
                    DownloadedNotebooks: plan.DownloadedNotebooks,
                    UploadedNotes: uploadedNotes,
                    DownloadedNotes: plan.DownloadedNotes,
                    UploadedAttachments: uploadedAttachments,
                    DownloadedAttachments: plan.DownloadedAttachments,
                    ConflictsDetected: plan.ConflictsDetected,
                    CompletedAt: _clock.UtcNow,
                    SummaryMessage: summary);
            }
            catch (CloudConcurrencyException ex) when (attempt < MaxConcurrencyRetries)
            {
                _logger.LogWarning(
                    ex,
                    "Optimistic concurrency conflict on sync/manifest.json (attempt {Attempt}/{Max}); re-merging...",
                    attempt,
                    MaxConcurrencyRetries);
                db.ChangeTracker.Clear();
                await Task.Delay(250 * attempt, ct).ConfigureAwait(false);
            }
        }

        throw new CloudConcurrencyException("Concorrência persistente ao publicar manifesto após várias tentativas.");
    }

    private async Task ResolveNoteConflictAsync(
        FoxyNotesDbContext db,
        SyncConflictRecord conflict,
        ConflictResolutionChoice choice,
        DateTimeOffset now,
        CancellationToken ct)
    {
        Note? liveNote = await db.Notes.FirstOrDefaultAsync(n => n.Id == conflict.EntityId, ct).ConfigureAwait(false);
        RemoteNotePayload? remotePayload = SyncJson.DeserializeString<RemoteNotePayload>(conflict.RemotePayloadJson);

        if (liveNote is null && choice != ConflictResolutionChoice.KeepRemote)
        {
            throw new DomainException("A nota local original não foi encontrada no banco de dados.");
        }

        switch (choice)
        {
            case ConflictResolutionChoice.KeepLocal:
                liveNote!.ResolveConflictKeepLocal(conflict.RemoteVersion, now);
                break;

            case ConflictResolutionChoice.KeepRemote:
                if (remotePayload is null)
                {
                    throw new DomainException("Payload remoto do conflito inválido.");
                }

                Guid targetNotebookId = await EnsureValidNotebookIdAsync(db, remotePayload.NotebookId, ct).ConfigureAwait(false);
                NoteDocument remoteDoc = NoteDocument.FromJson(remotePayload.ContentJson);

                if (liveNote is null)
                {
                    liveNote = Note.CreateFromRemote(
                        remotePayload.Id, targetNotebookId, remotePayload.Title, remoteDoc,
                        remotePayload.IconKey, remotePayload.IconType, remotePayload.IsFavorite,
                        remotePayload.IsArchived, remotePayload.IsPinned, remotePayload.CreatedAt,
                        remotePayload.UpdatedAt, remotePayload.DeletedAt, remotePayload.Version);
                    db.Notes.Add(liveNote);
                }
                else
                {
                    liveNote.ApplyRemoteUpdate(
                        targetNotebookId, remotePayload.Title, remoteDoc,
                        remotePayload.IconKey, remotePayload.IconType, remotePayload.IsFavorite,
                        remotePayload.IsArchived, remotePayload.IsPinned, remotePayload.CreatedAt,
                        remotePayload.UpdatedAt, remotePayload.DeletedAt, remotePayload.Version);
                }
                break;

            case ConflictResolutionChoice.KeepBothDuplicateLocal:
                if (remotePayload is null)
                {
                    throw new DomainException("Payload remoto do conflito inválido.");
                }

                // 1. Save local copy as a brand-new UUID note (cloning tags & local attachments)
                Guid validLocalNbId = await EnsureValidNotebookIdAsync(db, liveNote!.NotebookId, ct).ConfigureAwait(false);
                string baseTitle = string.IsNullOrWhiteSpace(liveNote.Title) ? "Nota sem título" : liveNote.Title;
                const string suffix = " (Cópia de conflito)";
                string dupTitle = baseTitle.Length + suffix.Length > 300
                    ? string.Concat(baseTitle.AsSpan(0, 300 - suffix.Length), suffix)
                    : string.Concat(baseTitle, suffix);

                NoteDocument localDoc = liveNote.GetDocument();
                var remappedAttIds = new Dictionary<Guid, Guid>();

                List<Attachment> localAtts = await db.Attachments
                    .Where(a => a.NoteId == liveNote.Id && a.DeletedAt == null)
                    .ToListAsync(ct)
                    .ConfigureAwait(false);

                Guid dupNoteId = Guid.CreateVersion7();
                var clonedAttachments = new List<Attachment>();

                foreach (Attachment origAtt in localAtts)
                {
                    string origPath = _attachmentStorage.ResolveSafeFilePath(origAtt.Kind, origAtt.StoredFileName);
                    if (!File.Exists(origPath))
                    {
                        continue;
                    }

                    Guid newAttId = Guid.CreateVersion7();
                    await using FileStream fs = new(origPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                    StoredAttachmentResult stored = await _attachmentStorage
                        .SaveAsync(newAttId, origAtt.OriginalFileName, fs, ct)
                        .ConfigureAwait(false);

                    var clonedAtt = Attachment.Create(
                        dupNoteId, origAtt.OriginalFileName, stored.StoredFileName, stored.ContentType,
                        stored.SizeBytes, stored.Sha256Hash, stored.Kind, now, id: newAttId);
                    clonedAttachments.Add(clonedAtt);
                    remappedAttIds[origAtt.Id] = newAttId;
                }

                if (remappedAttIds.Count > 0)
                {
                    List<NoteBlock> rewrittenBlocks = localDoc.Blocks
                        .Select(b => b.AttachmentId.HasValue && remappedAttIds.TryGetValue(b.AttachmentId.Value, out Guid mapped)
                            ? b with { AttachmentId = mapped }
                            : b)
                        .ToList();
                    localDoc = new NoteDocument(localDoc.SchemaVersion, rewrittenBlocks);
                }

                var duplicateNote = Note.Create(
                    validLocalNbId,
                    dupTitle,
                    localDoc,
                    now,
                    liveNote.IconKey,
                    liveNote.IconType,
                    id: dupNoteId);
                if (liveNote.IsFavorite) duplicateNote.SetFavorite(true, now);
                if (liveNote.IsPinned) duplicateNote.SetPinned(true, now);
                db.Notes.Add(duplicateNote);

                List<NoteTag> localLinks = await db.NoteTags
                    .AsNoTracking()
                    .Where(nt => nt.NoteId == liveNote.Id && nt.DeletedAt == null)
                    .ToListAsync(ct)
                    .ConfigureAwait(false);

                foreach (NoteTag link in localLinks)
                {
                    db.NoteTags.Add(NoteTag.Create(dupNoteId, link.TagId, now));
                }

                foreach (Attachment clonedAtt in clonedAttachments)
                {
                    db.Attachments.Add(clonedAtt);
                }

                // 2. Apply remote payload to the original UUID
                Guid remoteNbId = await EnsureValidNotebookIdAsync(db, remotePayload.NotebookId, ct).ConfigureAwait(false);
                liveNote.ApplyRemoteUpdate(
                    remoteNbId, remotePayload.Title, NoteDocument.FromJson(remotePayload.ContentJson),
                    remotePayload.IconKey, remotePayload.IconType, remotePayload.IsFavorite,
                    remotePayload.IsArchived, remotePayload.IsPinned, remotePayload.CreatedAt,
                    remotePayload.UpdatedAt, remotePayload.DeletedAt, remotePayload.Version);
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(choice), choice, null);
        }
    }

    private static async Task ResolveNotebookConflictAsync(
        FoxyNotesDbContext db,
        SyncConflictRecord conflict,
        ConflictResolutionChoice choice,
        DateTimeOffset now,
        CancellationToken ct)
    {
        Notebook? liveNb = await db.Notebooks.FirstOrDefaultAsync(x => x.Id == conflict.EntityId, ct).ConfigureAwait(false);
        RemoteNotebookDto? remoteDto = SyncJson.DeserializeString<RemoteNotebookDto>(conflict.RemotePayloadJson);

        if (liveNb is null)
        {
            throw new DomainException("Caderno local não encontrado.");
        }

        switch (choice)
        {
            case ConflictResolutionChoice.KeepLocal:
                liveNb.ResolveConflictKeepLocal(conflict.RemoteVersion, now);
                break;
            case ConflictResolutionChoice.KeepRemote:
                if (remoteDto is null) throw new DomainException("Payload remoto do caderno inválido.");
                liveNb.ApplyRemoteUpdate(
                    remoteDto.Name, remoteDto.Description, remoteDto.IconKey, remoteDto.IconType, remoteDto.ColorHex,
                    remoteDto.IsArchived, remoteDto.IsDefault, remoteDto.CreatedAt, remoteDto.UpdatedAt,
                    remoteDto.DeletedAt, remoteDto.Version);
                break;
            case ConflictResolutionChoice.KeepBothDuplicateLocal:
                if (remoteDto is null) throw new DomainException("Payload remoto do caderno inválido.");
                const string suffix = " (Local)";
                string dupName = liveNb.Name.Length + suffix.Length > 120
                    ? string.Concat(liveNb.Name.AsSpan(0, 120 - suffix.Length), suffix)
                    : string.Concat(liveNb.Name, suffix);

                var dupNb = Notebook.Create(dupName, now, liveNb.Description, liveNb.IconKey, liveNb.IconType, liveNb.ColorHex, isDefault: false);
                db.Notebooks.Add(dupNb);

                liveNb.ApplyRemoteUpdate(
                    remoteDto.Name, remoteDto.Description, remoteDto.IconKey, remoteDto.IconType, remoteDto.ColorHex,
                    remoteDto.IsArchived, remoteDto.IsDefault, remoteDto.CreatedAt, remoteDto.UpdatedAt,
                    remoteDto.DeletedAt, remoteDto.Version);
                break;
        }
    }

    private static async Task ResolveTagConflictAsync(
        FoxyNotesDbContext db,
        SyncConflictRecord conflict,
        ConflictResolutionChoice choice,
        DateTimeOffset now,
        CancellationToken ct)
    {
        Tag? liveTag = await db.Tags.FirstOrDefaultAsync(x => x.Id == conflict.EntityId, ct).ConfigureAwait(false);
        RemoteTagDto? remoteDto = SyncJson.DeserializeString<RemoteTagDto>(conflict.RemotePayloadJson);

        if (liveTag is null)
        {
            throw new DomainException("Tag local não encontrada.");
        }

        switch (choice)
        {
            case ConflictResolutionChoice.KeepLocal:
                liveTag.ResolveConflictKeepLocal(conflict.RemoteVersion, now);
                break;
            case ConflictResolutionChoice.KeepRemote:
                if (remoteDto is null) throw new DomainException("Payload remoto da tag inválido.");
                liveTag.ApplyRemoteUpdate(
                    remoteDto.Name, remoteDto.ColorHex, remoteDto.IconKey, remoteDto.IconType,
                    remoteDto.CreatedAt, remoteDto.UpdatedAt, remoteDto.DeletedAt, remoteDto.Version);
                break;
            case ConflictResolutionChoice.KeepBothDuplicateLocal:
                if (remoteDto is null) throw new DomainException("Payload remoto da tag inválido.");
                const string suffix = " (Local)";
                string dupName = liveTag.Name.Length + suffix.Length > 60
                    ? string.Concat(liveTag.Name.AsSpan(0, 60 - suffix.Length), suffix)
                    : string.Concat(liveTag.Name, suffix);

                liveTag.ApplyRemoteUpdate(
                    remoteDto.Name, remoteDto.ColorHex, remoteDto.IconKey, remoteDto.IconType,
                    remoteDto.CreatedAt, remoteDto.UpdatedAt, remoteDto.DeletedAt, remoteDto.Version);

                string normDup = dupName.ToUpperInvariant();
                bool duplicateExists = await db.Tags.AnyAsync(t => t.DeletedAt == null && t.NormalizedName == normDup, ct).ConfigureAwait(false);
                if (!duplicateExists)
                {
                    db.Tags.Add(Tag.Create(dupName, now, liveTag.ColorHex, liveTag.IconKey, liveTag.IconType));
                }
                break;
        }
    }

    private static async Task<Guid> EnsureValidNotebookIdAsync(FoxyNotesDbContext db, Guid preferredId, CancellationToken ct)
    {
        bool exists = await db.Notebooks.AnyAsync(nb => nb.Id == preferredId, ct).ConfigureAwait(false);
        if (exists)
        {
            return preferredId;
        }

        Notebook? fallback = await db.Notebooks
            .Where(nb => nb.DeletedAt == null)
            .OrderByDescending(nb => nb.IsDefault)
            .FirstOrDefaultAsync(ct)
            .ConfigureAwait(false);

        return fallback?.Id ?? throw new DomainException("Nenhum caderno válido encontrado.");
    }

    private static SyncConflictDetailDto MapConflictDetail(SyncConflictRecord c)
    {
        if (string.Equals(c.EntityType, "Note", StringComparison.Ordinal))
        {
            RemoteNotePayload? local = SyncJson.DeserializeString<RemoteNotePayload>(c.LocalPayloadJson);
            RemoteNotePayload? remote = SyncJson.DeserializeString<RemoteNotePayload>(c.RemotePayloadJson);
            string title = local?.Title is { Length: > 0 } lt ? lt
                : remote?.Title is { Length: > 0 } rt ? rt
                : "Nota sem título";
            return new SyncConflictDetailDto(
                c.Id,
                c.EntityType,
                c.EntityId,
                title,
                local?.BuildPreviewSummary() ?? c.LocalPayloadJson,
                remote?.BuildPreviewSummary() ?? c.RemotePayloadJson,
                c.LocalVersion,
                c.RemoteVersion,
                c.RemoteDeviceId,
                c.DetectedAt);
        }

        if (string.Equals(c.EntityType, "Notebook", StringComparison.Ordinal))
        {
            RemoteNotebookDto? local = SyncJson.DeserializeString<RemoteNotebookDto>(c.LocalPayloadJson);
            RemoteNotebookDto? remote = SyncJson.DeserializeString<RemoteNotebookDto>(c.RemotePayloadJson);
            return new SyncConflictDetailDto(
                c.Id,
                c.EntityType,
                c.EntityId,
                $"Caderno: {local?.Name ?? remote?.Name ?? c.EntityId.ToString("D")}",
                local is null ? string.Empty : $"{local.Name} ({local.UpdatedAt.ToLocalTime():dd/MM HH:mm})",
                remote is null ? string.Empty : $"{remote.Name} ({remote.UpdatedAt.ToLocalTime():dd/MM HH:mm})",
                c.LocalVersion,
                c.RemoteVersion,
                c.RemoteDeviceId,
                c.DetectedAt);
        }

        RemoteTagDto? localTag = SyncJson.DeserializeString<RemoteTagDto>(c.LocalPayloadJson);
        RemoteTagDto? remoteTag = SyncJson.DeserializeString<RemoteTagDto>(c.RemotePayloadJson);
        return new SyncConflictDetailDto(
            c.Id,
            c.EntityType,
            c.EntityId,
            $"Tag: {localTag?.Name ?? remoteTag?.Name ?? c.EntityId.ToString("D")}",
            localTag?.Name ?? c.LocalPayloadJson,
            remoteTag?.Name ?? c.RemotePayloadJson,
            c.LocalVersion,
            c.RemoteVersion,
            c.RemoteDeviceId,
            c.DetectedAt);
    }

    private static async Task<HashSet<string>> ListFileNamesSetAsync(
        ICloudStorageProvider provider,
        string dir,
        CancellationToken ct)
    {
        IReadOnlyList<CloudRemoteFile> files = await provider.ListFilesAsync(dir, ct).ConfigureAwait(false);
        return files.Select(f => Path.GetFileName(f.RelativePath)).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private async Task<string> GetOrCreateDeviceIdAsync(IPreferenceRepository prefs, CancellationToken ct)
    {
        string? existing = await prefs.GetValueAsync(DeviceIdPreferenceKey, ct).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(existing))
        {
            return existing;
        }

        string created = Guid.CreateVersion7().ToString("N");
        await prefs.SetValueAsync(DeviceIdPreferenceKey, created, _clock.UtcNow, ct).ConfigureAwait(false);
        return created;
    }

    private static async Task<bool> ReadAutoSyncEnabledAsync(IPreferenceRepository prefs, CancellationToken ct)
    {
        string? raw = await prefs.GetValueAsync(AutoSyncPreferenceKey, ct).ConfigureAwait(false);
        return !string.Equals(raw, "false", StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<DateTimeOffset?> ReadLastSyncAtAsync(IPreferenceRepository prefs, CancellationToken ct)
    {
        string? raw = await prefs.GetValueAsync(LastSyncPreferenceKey, ct).ConfigureAwait(false);
        return DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTimeOffset parsed)
            ? parsed
            : null;
    }

    private SyncStatusSnapshotDto BuildStatusSnapshot(
        CloudProviderKind provider,
        bool autoSync,
        DateTimeOffset? lastSync,
        int pendingConflicts)
    {
        if (_isSyncing)
        {
            return new SyncStatusSnapshotDto(SyncStateKind.Syncing, provider, autoSync, lastSync, pendingConflicts, "Sincronizando...");
        }

        if (provider == CloudProviderKind.None)
        {
            return new SyncStatusSnapshotDto(SyncStateKind.LocalOnly, provider, autoSync, lastSync, pendingConflicts, "Local (SQLite offline)");
        }

        if (pendingConflicts > 0)
        {
            return new SyncStatusSnapshotDto(
                SyncStateKind.ConflictPending,
                provider,
                autoSync,
                lastSync,
                pendingConflicts,
                $"{provider}: {pendingConflicts} conflito(s)");
        }

        if (!string.IsNullOrWhiteSpace(_lastSyncError))
        {
            return new SyncStatusSnapshotDto(
                SyncStateKind.Error,
                provider,
                autoSync,
                lastSync,
                pendingConflicts,
                $"{provider}: erro de sincronização");
        }

        if (lastSync.HasValue)
        {
            return new SyncStatusSnapshotDto(
                SyncStateKind.Synced,
                provider,
                autoSync,
                lastSync,
                pendingConflicts,
                $"{provider}: sincronizado");
        }

        return new SyncStatusSnapshotDto(
            SyncStateKind.Idle,
            provider,
            autoSync,
            lastSync,
            pendingConflicts,
            $"{provider}: pronto para sincronizar");
    }

    private async Task NotifyStatusSafeAsync(CancellationToken ct)
    {
        if (StatusChanged is null)
        {
            return;
        }

        try
        {
            SyncStatusSnapshotDto snapshot = await GetStatusAsync(ct).ConfigureAwait(false);
            StatusChanged?.Invoke(snapshot);
        }
        catch
        {
        }
    }

    private static string TruncateError(string message) =>
        message.Length <= 500 ? message : string.Concat(message.AsSpan(0, 497), "...");
}
