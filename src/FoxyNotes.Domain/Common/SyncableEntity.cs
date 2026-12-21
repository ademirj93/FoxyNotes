namespace FoxyNotes.Domain.Common;

/// <summary>
/// Base entity carrying UUIDv7 identity, optimistic sync version, logical deletion tombstone, and content hash.
/// </summary>
public abstract class SyncableEntity
{
    public Guid Id { get; protected set; }
    public DateTimeOffset CreatedAt { get; protected set; }
    public DateTimeOffset UpdatedAt { get; protected set; }
    public DateTimeOffset? DeletedAt { get; protected set; }
    public long Version { get; protected set; }
    public long LastSyncedVersion { get; protected set; }
    public string ContentHash { get; protected set; } = string.Empty;
    public SyncStatus SyncStatus { get; protected set; }

    public bool IsDeleted => DeletedAt.HasValue;

    public abstract string ComputeHash();

    protected void InitializeIdentity(Guid? id, DateTimeOffset now)
    {
        Id = id ?? Guid.CreateVersion7();
        CreatedAt = now;
        UpdatedAt = now;
        DeletedAt = null;
        Version = 1;
        LastSyncedVersion = 0;
        SyncStatus = SyncStatus.LocalOnly;
        ContentHash = ComputeHash();
    }

    protected void MarkUpdated(DateTimeOffset now)
    {
        UpdatedAt = now;
        Version++;
        SyncStatus = LastSyncedVersion > 0 ? SyncStatus.PendingUpload : SyncStatus.LocalOnly;
        ContentHash = ComputeHash();
    }

    public void SoftDelete(DateTimeOffset now)
    {
        if (DeletedAt.HasValue)
        {
            return;
        }

        DeletedAt = now;
        UpdatedAt = now;
        Version++;
        SyncStatus = LastSyncedVersion > 0 ? SyncStatus.PendingDelete : SyncStatus.LocalOnly;
        ContentHash = ComputeHash();
    }

    public void Restore(DateTimeOffset now)
    {
        DeletedAt = null;
        MarkUpdated(now);
    }

    public void MarkSynced(long syncedVersion, string syncedHash)
    {
        LastSyncedVersion = syncedVersion;
        ContentHash = syncedHash;
        SyncStatus = SyncStatus.Synced;
    }

    public void MarkConflict()
    {
        SyncStatus = SyncStatus.Conflict;
    }

    public void ResolveConflictKeepLocal(long remoteVersion, DateTimeOffset now)
    {
        LastSyncedVersion = remoteVersion;
        Version = Math.Max(Version + 1, remoteVersion + 1);
        UpdatedAt = now;
        SyncStatus = DeletedAt.HasValue ? SyncStatus.PendingDelete : SyncStatus.PendingUpload;
        ContentHash = ComputeHash();
    }

    protected void ApplyRemoteMetadata(
        Guid id,
        DateTimeOffset createdAt,
        DateTimeOffset updatedAt,
        DateTimeOffset? deletedAt,
        long remoteVersion)
    {
        Id = id;
        CreatedAt = createdAt;
        UpdatedAt = updatedAt;
        DeletedAt = deletedAt;
        Version = remoteVersion;
        LastSyncedVersion = remoteVersion;
        SyncStatus = SyncStatus.Synced;
        ContentHash = ComputeHash();
    }
}
