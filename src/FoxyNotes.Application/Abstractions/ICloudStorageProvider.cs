using FoxyNotes.Application.Models;

namespace FoxyNotes.Application.Abstractions;

public sealed class CloudConcurrencyException : Exception
{
    public CloudConcurrencyException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}

public interface IBrowserAuthLauncher
{
    Task OpenSystemBrowserAsync(Uri authorizationUri, CancellationToken ct = default);
}

public interface ICloudStorageProvider
{
    CloudProviderKind ProviderKind { get; }
    string DisplayName { get; }

    Task<CloudAccountStatus> GetAccountStatusAsync(CancellationToken ct = default);
    Task<CloudAccountStatus> ConnectAsync(CancellationToken ct = default);
    Task DisconnectAsync(CancellationToken ct = default);

    Task EnsureFolderStructureAsync(CancellationToken ct = default);
    Task<bool> RemoteWorkspaceExistsAsync(CancellationToken ct = default);
    Task<IReadOnlyList<CloudRemoteFile>> ListFilesAsync(string relativeDirectory, CancellationToken ct = default);
    Task<CloudRemoteFile?> GetFileMetadataAsync(string relativePath, CancellationToken ct = default);
    Task<Stream?> DownloadFileAsync(string relativePath, CancellationToken ct = default);
    Task<CloudUploadResult> UploadFileAsync(
        string relativePath,
        Stream content,
        string contentType,
        string? expectedETagOrRev = null,
        CancellationToken ct = default);
    Task DeleteFileAsync(string relativePath, string? expectedETagOrRev = null, CancellationToken ct = default);
}
