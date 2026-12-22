namespace FoxyNotes.Application.Models;

public enum CloudProviderKind
{
    None = 0,
    GoogleDrive = 1
}

public sealed record CloudAccountStatus(
    CloudProviderKind Provider,
    bool IsConnected,
    string? AccountEmail = null,
    string? DisplayName = null,
    DateTimeOffset? ConnectedAt = null);

public sealed record CloudRemoteFile(
    string RelativePath,
    string? RemoteId,
    string? ETagOrRev,
    long SizeBytes,
    DateTimeOffset? ModifiedAt);

public sealed record CloudUploadResult(
    string RelativePath,
    string? RemoteId,
    string? ETagOrRev,
    long SizeBytes);

public sealed class CloudOAuthOptions
{
    public string? GoogleClientId { get; set; }
    public string? GoogleClientSecret { get; set; }
}
