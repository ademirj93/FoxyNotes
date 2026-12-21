using FoxyNotes.Application.Models;

namespace FoxyNotes.Application.Services;

public interface ISyncService
{
    event Action<SyncStatusSnapshotDto>? StatusChanged;

    Task<SyncStatusSnapshotDto> GetStatusAsync(CancellationToken ct = default);
    Task<bool> GetAutoSyncEnabledAsync(CancellationToken ct = default);
    Task SetAutoSyncEnabledAsync(bool enabled, CancellationToken ct = default);

    Task<CloudMigrationInspectionDto> InspectMigrationNeedAsync(CloudProviderKind provider, CancellationToken ct = default);
    Task<SyncExecutionResultDto> MigrateOrConnectWorkspaceAsync(
        CloudProviderKind provider,
        CloudMigrationStrategy strategy,
        CancellationToken ct = default);

    Task<SyncExecutionResultDto> SynchronizeNowAsync(CancellationToken ct = default);
    Task<IReadOnlyList<SyncConflictDetailDto>> GetPendingConflictsAsync(CancellationToken ct = default);
    Task ResolveConflictAsync(Guid conflictId, ConflictResolutionChoice choice, CancellationToken ct = default);
    Task<IReadOnlyList<SyncOperationHistoryDto>> GetRecentHistoryAsync(int limit = 30, CancellationToken ct = default);

    void RequestBackgroundSyncDebounced();
    void StartBackgroundLoop();
    Task StopBackgroundLoopAsync();
}
