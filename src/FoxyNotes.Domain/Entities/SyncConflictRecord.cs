namespace FoxyNotes.Domain.Entities;

public sealed class SyncConflictRecord
{
    private SyncConflictRecord()
    {
    }

    public Guid Id { get; private set; }
    public string EntityType { get; private set; } = string.Empty;
    public Guid EntityId { get; private set; }
    public string LocalPayloadJson { get; private set; } = string.Empty;
    public string RemotePayloadJson { get; private set; } = string.Empty;
    public long LocalVersion { get; private set; }
    public long RemoteVersion { get; private set; }
    public string? RemoteDeviceId { get; private set; }
    public DateTimeOffset DetectedAt { get; private set; }
    public DateTimeOffset? ResolvedAt { get; private set; }

    public static SyncConflictRecord Create(
        string entityType,
        Guid entityId,
        string localPayloadJson,
        string remotePayloadJson,
        long localVersion,
        long remoteVersion,
        string? remoteDeviceId,
        DateTimeOffset now) =>
        new()
        {
            Id = Guid.CreateVersion7(),
            EntityType = entityType,
            EntityId = entityId,
            LocalPayloadJson = localPayloadJson,
            RemotePayloadJson = remotePayloadJson,
            LocalVersion = localVersion,
            RemoteVersion = remoteVersion,
            RemoteDeviceId = remoteDeviceId,
            DetectedAt = now
        };

    public void MarkResolved(DateTimeOffset now)
    {
        ResolvedAt = now;
    }
}
