using FoxyNotes.Application.Abstractions;
using FoxyNotes.Application.Models;
using FoxyNotes.Application.Services;
using FoxyNotes.CloudProviders.Configuration;
using FoxyNotes.Domain.Common;

namespace FoxyNotes.CloudProviders;

internal sealed class CloudAccountService : ICloudAccountService
{
    private const string ActiveProviderPreferenceKey = "cloud.active_provider";

    private readonly IReadOnlyDictionary<CloudProviderKind, ICloudStorageProvider> _providers;
    private readonly IPreferenceRepository _preferenceRepository;
    private readonly ICloudOAuthConfigurationProvider _oauthConfig;
    private readonly IDateTimeProvider _clock;

    public CloudAccountService(
        IEnumerable<ICloudStorageProvider> providers,
        IPreferenceRepository preferenceRepository,
        ICloudOAuthConfigurationProvider oauthConfig,
        IDateTimeProvider clock)
    {
        _providers = providers.ToDictionary(p => p.ProviderKind);
        _preferenceRepository = preferenceRepository;
        _oauthConfig = oauthConfig;
        _clock = clock;
    }

    public async Task<CloudProviderKind> GetActiveProviderKindAsync(CancellationToken ct = default)
    {
        string? raw = await _preferenceRepository.GetValueAsync(ActiveProviderPreferenceKey, ct).ConfigureAwait(false);
        return Enum.TryParse<CloudProviderKind>(raw, ignoreCase: true, out CloudProviderKind kind)
            ? kind
            : CloudProviderKind.None;
    }

    public async Task<IReadOnlyList<CloudAccountStatus>> GetAllStatusesAsync(CancellationToken ct = default)
    {
        var list = new List<CloudAccountStatus>(3);
        foreach (CloudProviderKind kind in new[] { CloudProviderKind.GoogleDrive, CloudProviderKind.Dropbox, CloudProviderKind.OneDrive })
        {
            if (_providers.TryGetValue(kind, out ICloudStorageProvider? provider))
            {
                list.Add(await provider.GetAccountStatusAsync(ct).ConfigureAwait(false));
            }
        }

        return list;
    }

    public async Task<CloudAccountStatus> ConnectAsync(CloudProviderKind providerKind, CancellationToken ct = default)
    {
        ICloudStorageProvider provider = RequireProvider(providerKind);
        CloudAccountStatus status = await provider.ConnectAsync(ct).ConfigureAwait(false);
        await _preferenceRepository
            .SetValueAsync(ActiveProviderPreferenceKey, providerKind.ToString(), _clock.UtcNow, ct)
            .ConfigureAwait(false);
        return status;
    }

    public async Task DisconnectAsync(CloudProviderKind providerKind, CancellationToken ct = default)
    {
        ICloudStorageProvider provider = RequireProvider(providerKind);
        await provider.DisconnectAsync(ct).ConfigureAwait(false);

        CloudProviderKind currentActive = await GetActiveProviderKindAsync(ct).ConfigureAwait(false);
        if (currentActive == providerKind)
        {
            await _preferenceRepository
                .SetValueAsync(ActiveProviderPreferenceKey, CloudProviderKind.None.ToString(), _clock.UtcNow, ct)
                .ConfigureAwait(false);
        }
    }

    public ICloudStorageProvider? GetProvider(CloudProviderKind provider) =>
        _providers.GetValueOrDefault(provider);

    public async Task<ICloudStorageProvider?> GetActiveProviderAsync(CancellationToken ct = default)
    {
        CloudProviderKind active = await GetActiveProviderKindAsync(ct).ConfigureAwait(false);
        return active == CloudProviderKind.None ? null : GetProvider(active);
    }

    public Task<CloudOAuthOptions> GetOAuthConfigurationAsync(CancellationToken ct = default) =>
        _oauthConfig.GetAsync(ct);

    public Task SaveOAuthConfigurationAsync(CloudOAuthOptions options, CancellationToken ct = default) =>
        _oauthConfig.SaveAsync(options, ct);

    private ICloudStorageProvider RequireProvider(CloudProviderKind kind) =>
        _providers.TryGetValue(kind, out ICloudStorageProvider? provider)
            ? provider
            : throw new DomainException($"Provedor '{kind}' não registrado.");
}
