namespace FoxyNotes.Domain.Entities;

public enum SyncOperationResult
{
    Pending = 0,
    Succeeded = 1,
    Failed = 2,
    ConflictDetected = 3
}

public sealed class SyncOperationRecord
{
    private SyncOperationRecord()
    {
    }

    public Guid Id { get; private set; }
    public string ProviderName { get; private set; } = string.Empty;
    public string OperationType { get; private set; } = string.Empty;
    public string Summary { get; private set; } = string.Empty;
    public SyncOperationResult Result { get; private set; }
    public string? ErrorMessage { get; private set; }
    public DateTimeOffset StartedAt { get; private set; }
    public DateTimeOffset? CompletedAt { get; private set; }

    public static SyncOperationRecord Start(string providerName, string operationType, string summary, DateTimeOffset now) =>
        new()
        {
            Id = Guid.CreateVersion7(),
            ProviderName = providerName,
            OperationType = operationType,
            Summary = summary,
            Result = SyncOperationResult.Pending,
            StartedAt = now
        };

    public void Complete(SyncOperationResult result, DateTimeOffset now, string? errorMessage = null)
    {
        Result = result;
        CompletedAt = now;
        ErrorMessage = errorMessage;
    }
}
