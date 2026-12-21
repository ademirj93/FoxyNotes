namespace FoxyNotes.Domain.Common;

public enum SyncStatus
{
    LocalOnly = 0,
    Synced = 1,
    PendingUpload = 2,
    PendingDelete = 3,
    Conflict = 4
}
