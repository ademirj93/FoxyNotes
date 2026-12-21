using FoxyNotes.Domain.Entities;

namespace FoxyNotes.Application.Models;

public enum CloudMigrationStrategy
{
    MigrateLocalToEmptyCloud = 0,
    MergeLocalAndRemote = 1,
    ReplaceLocalWithCloud = 2
}

public enum ConflictResolutionChoice
{
    KeepLocal = 0,
    KeepRemote = 1,
    KeepBothDuplicateLocal = 2
}

public enum SyncStateKind
{
    LocalOnly = 0,
    Idle = 1,
    Syncing = 2,
    Synced = 3,
    ConflictPending = 4,
    Error = 5
}

public sealed record CloudMigrationInspectionDto(
    CloudProviderKind Provider,
    bool HasRemoteWorkspace,
    int LocalNotebooksCount,
    int LocalNotesCount,
    int LocalTagsCount,
    int LocalAttachmentsCount)
{
    public bool HasMeaningfulLocalData =>
        LocalNotesCount > 0 || LocalTagsCount > 0 || LocalNotebooksCount > 1 || LocalAttachmentsCount > 0;
}

public sealed record SyncExecutionResultDto(
    bool Succeeded,
    int UploadedNotebooks,
    int DownloadedNotebooks,
    int UploadedNotes,
    int DownloadedNotes,
    int UploadedAttachments,
    int DownloadedAttachments,
    int ConflictsDetected,
    DateTimeOffset CompletedAt,
    string SummaryMessage,
    string? ErrorMessage = null);

public sealed record SyncConflictDetailDto(
    Guid ConflictId,
    string EntityType,
    Guid EntityId,
    string Title,
    string LocalPreview,
    string RemotePreview,
    long LocalVersion,
    long RemoteVersion,
    string? RemoteDeviceId,
    DateTimeOffset DetectedAt);

public sealed record SyncOperationHistoryDto(
    Guid Id,
    string ProviderName,
    string OperationType,
    string Summary,
    SyncOperationResult Result,
    string? ErrorMessage,
    DateTimeOffset StartedAt,
    DateTimeOffset? CompletedAt);

public sealed record SyncStatusSnapshotDto(
    SyncStateKind State,
    CloudProviderKind ActiveProvider,
    bool IsAutoSyncEnabled,
    DateTimeOffset? LastSyncAt,
    int PendingConflictsCount,
    string StatusText);
