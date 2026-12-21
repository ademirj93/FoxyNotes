using FoxyNotes.Application.Abstractions;
using FoxyNotes.Application.Models;
using FoxyNotes.Domain.Common;

namespace FoxyNotes.Application.Services;

public interface ICloudAccountService
{
    Task<CloudProviderKind> GetActiveProviderKindAsync(CancellationToken ct = default);
    Task<IReadOnlyList<CloudAccountStatus>> GetAllStatusesAsync(CancellationToken ct = default);
    Task<CloudAccountStatus> ConnectAsync(CloudProviderKind provider, CancellationToken ct = default);
    Task DisconnectAsync(CloudProviderKind provider, CancellationToken ct = default);
    ICloudStorageProvider? GetProvider(CloudProviderKind provider);
    Task<ICloudStorageProvider?> GetActiveProviderAsync(CancellationToken ct = default);
    Task<CloudOAuthOptions> GetOAuthConfigurationAsync(CancellationToken ct = default);
    Task SaveOAuthConfigurationAsync(CloudOAuthOptions options, CancellationToken ct = default);
}
