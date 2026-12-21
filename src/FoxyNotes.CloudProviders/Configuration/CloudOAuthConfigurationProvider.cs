using System.Text.Json;
using FoxyNotes.Application.Abstractions;
using FoxyNotes.Application.Models;

namespace FoxyNotes.CloudProviders.Configuration;

public interface ICloudOAuthConfigurationProvider
{
    Task<CloudOAuthOptions> GetAsync(CancellationToken ct = default);
    Task SaveAsync(CloudOAuthOptions options, CancellationToken ct = default);
}

internal sealed class CloudOAuthConfigurationProvider : ICloudOAuthConfigurationProvider
{
    private const string SecretKey = "cloud.oauth.configuration";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly ISecureCredentialStore _credentialStore;
    private readonly CloudOAuthOptions _initialOptions;

    public CloudOAuthConfigurationProvider(
        ISecureCredentialStore credentialStore,
        CloudOAuthOptions? initialOptions = null)
    {
        _credentialStore = credentialStore;
        _initialOptions = initialOptions ?? new CloudOAuthOptions();
    }

    public async Task<CloudOAuthOptions> GetAsync(CancellationToken ct = default)
    {
        CloudOAuthOptions? persisted = null;
        string? raw = await _credentialStore.GetSecretAsync(SecretKey, ct).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(raw))
        {
            persisted = JsonSerializer.Deserialize<CloudOAuthOptions>(raw, JsonOptions);
        }

        return new CloudOAuthOptions
        {
            GoogleClientId = FirstNonEmpty(
                persisted?.GoogleClientId,
                Environment.GetEnvironmentVariable("FOXYNOTES_GOOGLE_CLIENT_ID"),
                _initialOptions.GoogleClientId),
            GoogleClientSecret = FirstNonEmpty(
                persisted?.GoogleClientSecret,
                Environment.GetEnvironmentVariable("FOXYNOTES_GOOGLE_CLIENT_SECRET"),
                _initialOptions.GoogleClientSecret),
            DropboxAppKey = FirstNonEmpty(
                persisted?.DropboxAppKey,
                Environment.GetEnvironmentVariable("FOXYNOTES_DROPBOX_APP_KEY"),
                _initialOptions.DropboxAppKey),
            OneDriveClientId = FirstNonEmpty(
                persisted?.OneDriveClientId,
                Environment.GetEnvironmentVariable("FOXYNOTES_ONEDRIVE_CLIENT_ID"),
                _initialOptions.OneDriveClientId)
        };
    }

    public async Task SaveAsync(CloudOAuthOptions options, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        var sanitized = new CloudOAuthOptions
        {
            GoogleClientId = TrimOrNull(options.GoogleClientId),
            GoogleClientSecret = TrimOrNull(options.GoogleClientSecret),
            DropboxAppKey = TrimOrNull(options.DropboxAppKey),
            OneDriveClientId = TrimOrNull(options.OneDriveClientId)
        };

        string json = JsonSerializer.Serialize(sanitized, JsonOptions);
        await _credentialStore.SetSecretAsync(SecretKey, json, ct).ConfigureAwait(false);
    }

    private static string? FirstNonEmpty(params string?[] candidates) =>
        candidates.FirstOrDefault(c => !string.IsNullOrWhiteSpace(c))?.Trim();

    private static string? TrimOrNull(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
