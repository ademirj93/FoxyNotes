using System.Text.Json;
using Dropbox.Api;
using Dropbox.Api.Files;
using Dropbox.Api.Users;
using FoxyNotes.Application.Abstractions;
using FoxyNotes.Application.Models;
using FoxyNotes.CloudProviders.Auth;
using FoxyNotes.CloudProviders.Configuration;
using FoxyNotes.CloudProviders.Resilience;
using FoxyNotes.Domain.Common;
using Microsoft.Extensions.Logging;

namespace FoxyNotes.CloudProviders.Providers;

internal sealed class DropboxCloudStorageProvider : ICloudStorageProvider
{
    private const string TokenSecretKey = "cloud.dropbox.tokens";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly ISecureCredentialStore _credentialStore;
    private readonly ICloudOAuthConfigurationProvider _oauthConfig;
    private readonly IBrowserAuthLauncher _browserLauncher;
    private readonly IDateTimeProvider _clock;
    private readonly ILogger<DropboxCloudStorageProvider> _logger;

    public DropboxCloudStorageProvider(
        ISecureCredentialStore credentialStore,
        ICloudOAuthConfigurationProvider oauthConfig,
        IBrowserAuthLauncher browserLauncher,
        IDateTimeProvider clock,
        ILogger<DropboxCloudStorageProvider> logger)
    {
        _credentialStore = credentialStore;
        _oauthConfig = oauthConfig;
        _browserLauncher = browserLauncher;
        _clock = clock;
        _logger = logger;
    }

    public CloudProviderKind ProviderKind => CloudProviderKind.Dropbox;
    public string DisplayName => "Dropbox";

    public async Task<CloudAccountStatus> GetAccountStatusAsync(CancellationToken ct = default)
    {
        DropboxStoredTokens? tokens = await LoadTokensAsync(ct).ConfigureAwait(false);
        if (tokens is null || string.IsNullOrWhiteSpace(tokens.RefreshToken))
        {
            return new CloudAccountStatus(ProviderKind, false);
        }

        return new CloudAccountStatus(
            ProviderKind,
            true,
            tokens.AccountEmail,
            tokens.DisplayName,
            tokens.ConnectedAt);
    }

    public async Task<CloudAccountStatus> ConnectAsync(CancellationToken ct = default)
    {
        CloudOAuthOptions config = await _oauthConfig.GetAsync(ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(config.DropboxAppKey))
        {
            throw new DomainException(
                "Dropbox App Key não configurada. Informe a App Key nas configurações ou via variável FOXYNOTES_DROPBOX_APP_KEY.");
        }

        int port = LoopbackOAuthListener.GetAvailableLoopbackPort();
        string redirectUri = $"http://127.0.0.1:{port}/callback/";
        var pkceFlow = new PKCEOAuthFlow();
        string state = PkceHelper.GenerateStateToken();

        Uri authorizeUri = pkceFlow.GetAuthorizeUri(
            OAuthResponseType.Code,
            config.DropboxAppKey,
            redirectUri,
            state: state,
            tokenAccessType: TokenAccessType.Offline);

        OAuthCallbackResult callback = await LoopbackOAuthListener.WaitForCallbackAsync(
            redirectUri,
            state,
            TimeSpan.FromMinutes(3),
            uri => _browserLauncher.OpenSystemBrowserAsync(uri, ct),
            authorizeUri,
            ct).ConfigureAwait(false);

        OAuth2Response oauthResponse = await pkceFlow.ProcessCodeFlowAsync(
            code: callback.Code,
            appKey: config.DropboxAppKey,
            redirectUri: redirectUri).ConfigureAwait(false);

        if (string.IsNullOrWhiteSpace(oauthResponse.RefreshToken))
        {
            throw new DomainException("O Dropbox não retornou um refresh token offline válido.");
        }

        using var client = new DropboxClient(oauthResponse.RefreshToken, config.DropboxAppKey);
        FullAccount account = await ExecuteWithRetryAsync(
            _ => client.Users.GetCurrentAccountAsync(),
            ct).ConfigureAwait(false);

        var stored = new DropboxStoredTokens(
            oauthResponse.RefreshToken,
            account.Email,
            account.Name?.DisplayName,
            _clock.UtcNow);

        await SaveTokensAsync(stored, ct).ConfigureAwait(false);
        _logger.LogInformation("Connected Dropbox account successfully.");

        return new CloudAccountStatus(ProviderKind, true, stored.AccountEmail, stored.DisplayName, stored.ConnectedAt);
    }

    public async Task DisconnectAsync(CancellationToken ct = default)
    {
        try
        {
            CloudOAuthOptions config = await _oauthConfig.GetAsync(ct).ConfigureAwait(false);
            DropboxStoredTokens? tokens = await LoadTokensAsync(ct).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(config.DropboxAppKey) &&
                tokens is not null &&
                !string.IsNullOrWhiteSpace(tokens.RefreshToken))
            {
                using var client = new DropboxClient(tokens.RefreshToken, config.DropboxAppKey);
                await client.Auth.TokenRevokeAsync().ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Best-effort Dropbox token revocation failed during disconnect.");
        }

        await _credentialStore.RemoveSecretAsync(TokenSecretKey, ct).ConfigureAwait(false);
        _logger.LogInformation("Disconnected Dropbox account and cleared protected tokens.");
    }

    public async Task EnsureFolderStructureAsync(CancellationToken ct = default)
    {
        using DropboxClient client = await CreateClientAsync(ct).ConfigureAwait(false);
        await EnsureFolderExistsAsync(client, $"/{CloudPathHelper.WorkspaceRootFolder}", ct).ConfigureAwait(false);

        foreach (string dir in CloudPathHelper.StandardDirectories)
        {
            await EnsureFolderExistsAsync(client, ToDropboxPath(dir), ct).ConfigureAwait(false);
        }
    }

    public async Task<bool> RemoteWorkspaceExistsAsync(CancellationToken ct = default)
    {
        CloudRemoteFile? manifest = await GetFileMetadataAsync("sync/manifest.json", ct).ConfigureAwait(false);
        if (manifest is not null)
        {
            return true;
        }

        CloudRemoteFile? catalog = await GetFileMetadataAsync("database/notes-data.json", ct).ConfigureAwait(false);
        return catalog is not null;
    }

    public async Task<IReadOnlyList<CloudRemoteFile>> ListFilesAsync(string relativeDirectory, CancellationToken ct = default)
    {
        using DropboxClient client = await CreateClientAsync(ct).ConfigureAwait(false);
        string folderPath = string.IsNullOrWhiteSpace(relativeDirectory)
            ? $"/{CloudPathHelper.WorkspaceRootFolder}"
            : ToDropboxPath(relativeDirectory);

        string normalizedDir = string.IsNullOrWhiteSpace(relativeDirectory)
            ? string.Empty
            : CloudPathHelper.NormalizeRelativePath(relativeDirectory);

        try
        {
            var results = new List<CloudRemoteFile>();
            ListFolderResult page = await ExecuteWithRetryAsync(
                _ => client.Files.ListFolderAsync(folderPath, recursive: false),
                ct).ConfigureAwait(false);

            while (true)
            {
                foreach (Metadata entry in page.Entries)
                {
                    if (entry is FileMetadata file)
                    {
                        string rel = string.IsNullOrEmpty(normalizedDir) ? file.Name : $"{normalizedDir}/{file.Name}";
                        results.Add(new CloudRemoteFile(
                            rel,
                            file.Id,
                            file.Rev,
                            (long)file.Size,
                            new DateTimeOffset(DateTime.SpecifyKind(file.ServerModified, DateTimeKind.Utc))));
                    }
                }

                if (!page.HasMore)
                {
                    break;
                }

                page = await ExecuteWithRetryAsync(
                    _ => client.Files.ListFolderContinueAsync(page.Cursor),
                    ct).ConfigureAwait(false);
            }

            return results;
        }
        catch (ApiException<ListFolderError> ex) when (ex.ErrorResponse.IsPath && ex.ErrorResponse.AsPath.Value.IsNotFound)
        {
            return [];
        }
    }

    public async Task<CloudRemoteFile?> GetFileMetadataAsync(string relativePath, CancellationToken ct = default)
    {
        using DropboxClient client = await CreateClientAsync(ct).ConfigureAwait(false);
        string normalized = CloudPathHelper.NormalizeRelativePath(relativePath);
        string path = ToDropboxPath(normalized);

        try
        {
            Metadata meta = await ExecuteWithRetryAsync(
                _ => client.Files.GetMetadataAsync(path),
                ct).ConfigureAwait(false);

            if (meta is not FileMetadata file)
            {
                return null;
            }

            return new CloudRemoteFile(
                normalized,
                file.Id,
                file.Rev,
                (long)file.Size,
                new DateTimeOffset(DateTime.SpecifyKind(file.ServerModified, DateTimeKind.Utc)));
        }
        catch (ApiException<GetMetadataError> ex) when (ex.ErrorResponse.IsPath && ex.ErrorResponse.AsPath.Value.IsNotFound)
        {
            return null;
        }
    }

    public async Task<Stream?> DownloadFileAsync(string relativePath, CancellationToken ct = default)
    {
        using DropboxClient client = await CreateClientAsync(ct).ConfigureAwait(false);
        string path = ToDropboxPath(relativePath);

        try
        {
            return await ExecuteWithRetryAsync(async _ =>
            {
                using Dropbox.Api.Stone.IDownloadResponse<FileMetadata> response =
                    await client.Files.DownloadAsync(path).ConfigureAwait(false);

                var ms = new MemoryStream();
                await using Stream remoteStream = await response.GetContentAsStreamAsync().ConfigureAwait(false);
                await remoteStream.CopyToAsync(ms, ct).ConfigureAwait(false);
                ms.Position = 0;
                return (Stream?)ms;
            }, ct).ConfigureAwait(false);
        }
        catch (ApiException<DownloadError> ex) when (ex.ErrorResponse.IsPath && ex.ErrorResponse.AsPath.Value.IsNotFound)
        {
            return null;
        }
    }

    public async Task<CloudUploadResult> UploadFileAsync(
        string relativePath,
        Stream content,
        string contentType,
        string? expectedETagOrRev = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        string normalized = CloudPathHelper.NormalizeRelativePath(relativePath);
        string path = ToDropboxPath(normalized);

        using var buffered = new MemoryStream();
        await content.CopyToAsync(buffered, ct).ConfigureAwait(false);
        byte[] bytes = buffered.ToArray();

        using DropboxClient client = await CreateClientAsync(ct).ConfigureAwait(false);

        WriteMode mode = string.IsNullOrWhiteSpace(expectedETagOrRev)
            ? WriteMode.Overwrite.Instance
            : new WriteMode.Update(expectedETagOrRev);

        try
        {
            FileMetadata uploaded = await ExecuteWithRetryAsync(async _ =>
            {
                using var uploadStream = new MemoryStream(bytes, writable: false);
                return await client.Files.UploadAsync(
                    path,
                    mode: mode,
                    autorename: false,
                    mute: true,
                    body: uploadStream).ConfigureAwait(false);
            }, ct).ConfigureAwait(false);

            return new CloudUploadResult(normalized, uploaded.Id, uploaded.Rev, (long)uploaded.Size);
        }
        catch (ApiException<UploadError> ex) when (ex.ErrorResponse.IsPath && ex.ErrorResponse.AsPath.Value.Reason.IsConflict)
        {
            throw new CloudConcurrencyException(
                $"Conflito de revisão (rev) ao atualizar '{normalized}' no Dropbox.", ex);
        }
    }

    public async Task DeleteFileAsync(string relativePath, string? expectedETagOrRev = null, CancellationToken ct = default)
    {
        using DropboxClient client = await CreateClientAsync(ct).ConfigureAwait(false);
        string path = ToDropboxPath(relativePath);

        try
        {
            await ExecuteWithRetryAsync(
                _ => client.Files.DeleteV2Async(path, parentRev: expectedETagOrRev),
                ct).ConfigureAwait(false);
        }
        catch (ApiException<DeleteError> ex) when (ex.ErrorResponse.IsPathLookup && ex.ErrorResponse.AsPathLookup.Value.IsNotFound)
        {
            // Already absent
        }
        catch (ApiException<DeleteError> ex) when (ex.ErrorResponse.IsPathWrite && ex.ErrorResponse.AsPathWrite.Value.IsConflict)
        {
            throw new CloudConcurrencyException($"Conflito de revisão ao excluir '{relativePath}' no Dropbox.", ex);
        }
    }

    private async Task<DropboxClient> CreateClientAsync(CancellationToken ct)
    {
        CloudOAuthOptions config = await _oauthConfig.GetAsync(ct).ConfigureAwait(false);
        DropboxStoredTokens? tokens = await LoadTokensAsync(ct).ConfigureAwait(false);

        if (tokens is null || string.IsNullOrWhiteSpace(tokens.RefreshToken))
        {
            throw new DomainException("Conta Dropbox não conectada.");
        }

        if (string.IsNullOrWhiteSpace(config.DropboxAppKey))
        {
            throw new DomainException("Dropbox App Key não configurada.");
        }

        return new DropboxClient(tokens.RefreshToken, config.DropboxAppKey);
    }

    private async Task EnsureFolderExistsAsync(DropboxClient client, string dropboxPath, CancellationToken ct)
    {
        try
        {
            await ExecuteWithRetryAsync(
                _ => client.Files.CreateFolderV2Async(dropboxPath, autorename: false),
                ct).ConfigureAwait(false);
        }
        catch (ApiException<CreateFolderError> ex) when (ex.ErrorResponse.IsPath && ex.ErrorResponse.AsPath.Value.IsConflict)
        {
            // Folder already exists
        }
    }

    private static string ToDropboxPath(string relativePath) =>
        $"/{CloudPathHelper.WorkspaceRootFolder}/{CloudPathHelper.NormalizeRelativePath(relativePath)}";

    private Task<T> ExecuteWithRetryAsync<T>(Func<CancellationToken, Task<T>> action, CancellationToken ct) =>
        CloudRetryPolicy.ExecuteAsync(action, ExtractTransientDelay, _logger, maxAttempts: 4, ct);

    private static TimeSpan? ExtractTransientDelay(Exception ex) => ex switch
    {
        RateLimitException rate => TimeSpan.FromSeconds(Math.Max(1, rate.RetryAfter)),
        RetryException => TimeSpan.Zero,
        HttpRequestException => TimeSpan.Zero,
        _ => null
    };

    private async Task<DropboxStoredTokens?> LoadTokensAsync(CancellationToken ct)
    {
        string? raw = await _credentialStore.GetSecretAsync(TokenSecretKey, ct).ConfigureAwait(false);
        return string.IsNullOrWhiteSpace(raw) ? null : JsonSerializer.Deserialize<DropboxStoredTokens>(raw, JsonOptions);
    }

    private Task SaveTokensAsync(DropboxStoredTokens tokens, CancellationToken ct) =>
        _credentialStore.SetSecretAsync(TokenSecretKey, JsonSerializer.Serialize(tokens, JsonOptions), ct);

    private sealed record DropboxStoredTokens(
        string RefreshToken,
        string? AccountEmail,
        string? DisplayName,
        DateTimeOffset ConnectedAt);
}
