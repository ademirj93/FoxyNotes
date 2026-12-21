using System.Net;
using System.Text.Json;
using FoxyNotes.Application.Abstractions;
using FoxyNotes.Application.Models;
using FoxyNotes.CloudProviders.Configuration;
using FoxyNotes.CloudProviders.Resilience;
using FoxyNotes.Domain.Common;
using Microsoft.Extensions.Logging;
using Microsoft.Graph;
using Microsoft.Graph.Drives.Item.Items.Item.CreateUploadSession;
using Microsoft.Graph.Models;
using Microsoft.Graph.Models.ODataErrors;
using Microsoft.Identity.Client;
using Microsoft.Kiota.Abstractions.Authentication;

namespace FoxyNotes.CloudProviders.Providers;

internal sealed class OneDriveCloudStorageProvider : ICloudStorageProvider, IDisposable
{
    private const string MsalCacheSecretKey = "cloud.onedrive.msal_cache";
    private const string MetaSecretKey = "cloud.onedrive.metadata";
    private const long SimpleUploadLimitBytes = 3_500_000; // Use chunked upload session above 3.5 MB (supports up to 5 MB cleanly)

    private static readonly string[] Scopes = ["Files.ReadWrite.AppFolder", "User.Read"];
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly ISecureCredentialStore _credentialStore;
    private readonly ICloudOAuthConfigurationProvider _oauthConfig;
    private readonly IDateTimeProvider _clock;
    private readonly ILogger<OneDriveCloudStorageProvider> _logger;
    private readonly SemaphoreSlim _clientLock = new(1, 1);

    private IPublicClientApplication? _msalApp;
    private string? _cachedClientId;

    public OneDriveCloudStorageProvider(
        ISecureCredentialStore credentialStore,
        ICloudOAuthConfigurationProvider oauthConfig,
        IDateTimeProvider clock,
        ILogger<OneDriveCloudStorageProvider> logger)
    {
        _credentialStore = credentialStore;
        _oauthConfig = oauthConfig;
        _clock = clock;
        _logger = logger;
    }

    public CloudProviderKind ProviderKind => CloudProviderKind.OneDrive;
    public string DisplayName => "Microsoft OneDrive";

    public async Task<CloudAccountStatus> GetAccountStatusAsync(CancellationToken ct = default)
    {
        OneDriveAccountMeta? meta = await LoadMetaAsync(ct).ConfigureAwait(false);
        if (meta is null)
        {
            return new CloudAccountStatus(ProviderKind, false);
        }

        CloudOAuthOptions config = await _oauthConfig.GetAsync(ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(config.OneDriveClientId))
        {
            return new CloudAccountStatus(ProviderKind, false);
        }

        IPublicClientApplication app = await GetOrCreateMsalAppAsync(config.OneDriveClientId, ct).ConfigureAwait(false);
        IEnumerable<IAccount> accounts = await app.GetAccountsAsync().ConfigureAwait(false);
        if (!accounts.Any())
        {
            return new CloudAccountStatus(ProviderKind, false);
        }

        return new CloudAccountStatus(ProviderKind, true, meta.AccountEmail, meta.DisplayName, meta.ConnectedAt);
    }

    public async Task<CloudAccountStatus> ConnectAsync(CancellationToken ct = default)
    {
        CloudOAuthOptions config = await _oauthConfig.GetAsync(ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(config.OneDriveClientId))
        {
            throw new DomainException(
                "OneDrive Client ID não configurado. Informe o Client ID (Public Client / Entra ID) nas configurações ou via variável FOXYNOTES_ONEDRIVE_CLIENT_ID.");
        }

        IPublicClientApplication app = await GetOrCreateMsalAppAsync(config.OneDriveClientId, ct).ConfigureAwait(false);

        AuthenticationResult result = await app.AcquireTokenInteractive(Scopes)
            .WithUseEmbeddedWebView(false)
            .ExecuteAsync(ct)
            .ConfigureAwait(false);

        var meta = new OneDriveAccountMeta(
            result.Account.Username,
            result.Account.Username,
            _clock.UtcNow);

        using GraphServiceClient graph = CreateGraphClient(app);
        User? me = await ExecuteWithRetryAsync(token => graph.Me.GetAsync(cancellationToken: token), ct).ConfigureAwait(false);
        if (me is not null)
        {
            meta = meta with
            {
                AccountEmail = me.Mail ?? me.UserPrincipalName ?? result.Account.Username,
                DisplayName = me.DisplayName ?? result.Account.Username
            };
        }

        await SaveMetaAsync(meta, ct).ConfigureAwait(false);
        _logger.LogInformation("Connected Microsoft OneDrive account successfully.");

        return new CloudAccountStatus(ProviderKind, true, meta.AccountEmail, meta.DisplayName, meta.ConnectedAt);
    }

    public async Task DisconnectAsync(CancellationToken ct = default)
    {
        try
        {
            CloudOAuthOptions config = await _oauthConfig.GetAsync(ct).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(config.OneDriveClientId))
            {
                IPublicClientApplication app = await GetOrCreateMsalAppAsync(config.OneDriveClientId, ct).ConfigureAwait(false);
                foreach (IAccount account in await app.GetAccountsAsync().ConfigureAwait(false))
                {
                    await app.RemoveAsync(account).ConfigureAwait(false);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Best-effort MSAL account removal failed during disconnect.");
        }

        await _credentialStore.RemoveSecretAsync(MsalCacheSecretKey, ct).ConfigureAwait(false);
        await _credentialStore.RemoveSecretAsync(MetaSecretKey, ct).ConfigureAwait(false);
        _logger.LogInformation("Disconnected Microsoft OneDrive account and cleared protected cache.");
    }

    public async Task EnsureFolderStructureAsync(CancellationToken ct = default)
    {
        (GraphServiceClient graph, string driveId, string rootId) = await GetAppRootAsync(ct).ConfigureAwait(false);
        using (graph)
        {
            foreach (string dir in CloudPathHelper.StandardDirectories)
            {
                await EnsureSubdirectoryAsync(graph, driveId, rootId, dir, ct).ConfigureAwait(false);
            }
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
        (GraphServiceClient graph, string driveId, string rootId) = await GetAppRootAsync(ct).ConfigureAwait(false);
        using (graph)
        {
            string normalizedDir = string.IsNullOrWhiteSpace(relativeDirectory)
                ? string.Empty
                : CloudPathHelper.NormalizeRelativePath(relativeDirectory);

            try
            {
                string targetFolderId = rootId;
                if (!string.IsNullOrEmpty(normalizedDir))
                {
                    DriveItem? folder = await ExecuteWithRetryAsync(
                        token => graph.Drives[driveId].Items[rootId].ItemWithPath(normalizedDir).GetAsync(cancellationToken: token),
                        ct).ConfigureAwait(false);

                    if (folder?.Id is null)
                    {
                        return [];
                    }

                    targetFolderId = folder.Id;
                }

                var results = new List<CloudRemoteFile>();
                DriveItemCollectionResponse? page = await ExecuteWithRetryAsync(
                    token => graph.Drives[driveId].Items[targetFolderId].Children.GetAsync(cancellationToken: token),
                    ct).ConfigureAwait(false);

                while (page is not null)
                {
                    foreach (DriveItem item in page.Value ?? [])
                    {
                        if (item.File is not null && !string.IsNullOrEmpty(item.Name))
                        {
                            string rel = string.IsNullOrEmpty(normalizedDir) ? item.Name : $"{normalizedDir}/{item.Name}";
                            results.Add(new CloudRemoteFile(
                                rel,
                                item.Id,
                                item.ETag,
                                item.Size ?? 0,
                                item.LastModifiedDateTime));
                        }
                    }

                    if (string.IsNullOrEmpty(page.OdataNextLink))
                    {
                        break;
                    }

                    page = await ExecuteWithRetryAsync(
                        token => graph.Drives[driveId].Items[targetFolderId].Children.WithUrl(page.OdataNextLink).GetAsync(cancellationToken: token),
                        ct).ConfigureAwait(false);
                }

                return results;
            }
            catch (ODataError err) when (err.ResponseStatusCode == (int)HttpStatusCode.NotFound)
            {
                return [];
            }
        }
    }

    public async Task<CloudRemoteFile?> GetFileMetadataAsync(string relativePath, CancellationToken ct = default)
    {
        (GraphServiceClient graph, string driveId, string rootId) = await GetAppRootAsync(ct).ConfigureAwait(false);
        using (graph)
        {
            string normalized = CloudPathHelper.NormalizeRelativePath(relativePath);
            try
            {
                DriveItem? item = await ExecuteWithRetryAsync(
                    token => graph.Drives[driveId].Items[rootId].ItemWithPath(normalized).GetAsync(cancellationToken: token),
                    ct).ConfigureAwait(false);

                if (item is null || item.File is null)
                {
                    return null;
                }

                return new CloudRemoteFile(normalized, item.Id, item.ETag, item.Size ?? 0, item.LastModifiedDateTime);
            }
            catch (ODataError err) when (err.ResponseStatusCode == (int)HttpStatusCode.NotFound)
            {
                return null;
            }
        }
    }

    public async Task<Stream?> DownloadFileAsync(string relativePath, CancellationToken ct = default)
    {
        (GraphServiceClient graph, string driveId, string rootId) = await GetAppRootAsync(ct).ConfigureAwait(false);
        using (graph)
        {
            string normalized = CloudPathHelper.NormalizeRelativePath(relativePath);
            try
            {
                return await ExecuteWithRetryAsync(async token =>
                {
                    await using Stream? remote = await graph.Drives[driveId].Items[rootId]
                        .ItemWithPath(normalized)
                        .Content
                        .GetAsync(cancellationToken: token)
                        .ConfigureAwait(false);

                    if (remote is null)
                    {
                        return (Stream?)null;
                    }

                    var ms = new MemoryStream();
                    await remote.CopyToAsync(ms, token).ConfigureAwait(false);
                    ms.Position = 0;
                    return (Stream?)ms;
                }, ct).ConfigureAwait(false);
            }
            catch (ODataError err) when (err.ResponseStatusCode == (int)HttpStatusCode.NotFound)
            {
                return null;
            }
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

        using var buffered = new MemoryStream();
        await content.CopyToAsync(buffered, ct).ConfigureAwait(false);
        byte[] bytes = buffered.ToArray();

        (GraphServiceClient graph, string driveId, string rootId) = await GetAppRootAsync(ct).ConfigureAwait(false);
        using (graph)
        {
            try
            {
                DriveItem uploaded;
                if (bytes.LongLength <= SimpleUploadLimitBytes)
                {
                    uploaded = await ExecuteWithRetryAsync(async token =>
                    {
                        using var uploadStream = new MemoryStream(bytes, writable: false);
                        return await graph.Drives[driveId].Items[rootId]
                            .ItemWithPath(normalized)
                            .Content
                            .PutAsync(uploadStream, cfg =>
                            {
                                if (!string.IsNullOrWhiteSpace(expectedETagOrRev))
                                {
                                    cfg.Headers.Add("If-Match", expectedETagOrRev);
                                }
                            }, token)
                            .ConfigureAwait(false)
                            ?? throw new InvalidOperationException("OneDrive upload returned null item.");
                    }, ct).ConfigureAwait(false);
                }
                else
                {
                    var body = new CreateUploadSessionPostRequestBody
                    {
                        Item = new DriveItemUploadableProperties
                        {
                            AdditionalData = new Dictionary<string, object>
                            {
                                ["@microsoft.graph.conflictBehavior"] = "replace"
                            }
                        }
                    };

                    UploadSession session = await ExecuteWithRetryAsync(
                        token => graph.Drives[driveId].Items[rootId]
                            .ItemWithPath(normalized)
                            .CreateUploadSession
                            .PostAsync(body, cfg =>
                            {
                                if (!string.IsNullOrWhiteSpace(expectedETagOrRev))
                                {
                                    cfg.Headers.Add("If-Match", expectedETagOrRev);
                                }
                            }, token),
                        ct).ConfigureAwait(false)
                        ?? throw new InvalidOperationException("Failed to create OneDrive upload session.");

                    using var uploadStream = new MemoryStream(bytes, writable: false);
                    var task = new LargeFileUploadTask<DriveItem>(session, uploadStream, 320 * 1024, graph.RequestAdapter);
                    UploadResult<DriveItem> uploadResult = await task.UploadAsync(progress: null, cancellationToken: ct).ConfigureAwait(false);
                    if (!uploadResult.UploadSucceeded || uploadResult.ItemResponse is null)
                    {
                        throw new InvalidOperationException("OneDrive chunked upload did not complete.");
                    }

                    uploaded = uploadResult.ItemResponse;
                }

                return new CloudUploadResult(normalized, uploaded.Id, uploaded.ETag, uploaded.Size ?? bytes.LongLength);
            }
            catch (ODataError err) when (err.ResponseStatusCode == (int)HttpStatusCode.PreconditionFailed)
            {
                throw new CloudConcurrencyException($"Conflito de ETag ao atualizar '{normalized}' no OneDrive.", err);
            }
        }
    }

    public async Task DeleteFileAsync(string relativePath, string? expectedETagOrRev = null, CancellationToken ct = default)
    {
        (GraphServiceClient graph, string driveId, string rootId) = await GetAppRootAsync(ct).ConfigureAwait(false);
        using (graph)
        {
            string normalized = CloudPathHelper.NormalizeRelativePath(relativePath);
            try
            {
                await ExecuteWithRetryAsync(
                    token => graph.Drives[driveId].Items[rootId]
                        .ItemWithPath(normalized)
                        .DeleteAsync(cfg =>
                        {
                            if (!string.IsNullOrWhiteSpace(expectedETagOrRev))
                            {
                                cfg.Headers.Add("If-Match", expectedETagOrRev);
                            }
                        }, token),
                    ct).ConfigureAwait(false);
            }
            catch (ODataError err) when (err.ResponseStatusCode == (int)HttpStatusCode.NotFound)
            {
                // Already deleted
            }
            catch (ODataError err) when (err.ResponseStatusCode == (int)HttpStatusCode.PreconditionFailed)
            {
                throw new CloudConcurrencyException($"Conflito de ETag ao excluir '{normalized}' no OneDrive.", err);
            }
        }
    }

    public void Dispose() => _clientLock.Dispose();

    private async Task<(GraphServiceClient Graph, string DriveId, string AppRootId)> GetAppRootAsync(CancellationToken ct)
    {
        CloudOAuthOptions config = await _oauthConfig.GetAsync(ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(config.OneDriveClientId))
        {
            throw new DomainException("OneDrive Client ID não configurado.");
        }

        IPublicClientApplication app = await GetOrCreateMsalAppAsync(config.OneDriveClientId, ct).ConfigureAwait(false);
        IEnumerable<IAccount> accounts = await app.GetAccountsAsync().ConfigureAwait(false);
        if (!accounts.Any())
        {
            throw new DomainException("Conta Microsoft OneDrive não conectada.");
        }

        GraphServiceClient graph = CreateGraphClient(app);
        Drive drive = await ExecuteWithRetryAsync(token => graph.Me.Drive.GetAsync(cancellationToken: token), ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Não foi possível acessar o Drive da conta Microsoft.");

        string driveId = drive.Id ?? throw new InvalidOperationException("Drive ID vazio.");
        DriveItem appRoot = await ExecuteWithRetryAsync(
            token => graph.Drives[driveId].Special["approot"].GetAsync(cancellationToken: token),
            ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Pasta AppRoot do OneDrive indisponível.");

        return (graph, driveId, appRoot.Id!);
    }

    private async Task EnsureSubdirectoryAsync(
        GraphServiceClient graph,
        string driveId,
        string rootId,
        string relativeDir,
        CancellationToken ct)
    {
        string currentPath = string.Empty;
        string parentId = rootId;

        foreach (string segment in CloudPathHelper.SplitSegments(relativeDir))
        {
            currentPath = string.IsNullOrEmpty(currentPath) ? segment : $"{currentPath}/{segment}";
            try
            {
                DriveItem? existing = await ExecuteWithRetryAsync(
                    token => graph.Drives[driveId].Items[rootId].ItemWithPath(currentPath).GetAsync(cancellationToken: token),
                    ct).ConfigureAwait(false);

                if (existing?.Id is not null)
                {
                    parentId = existing.Id;
                    continue;
                }
            }
            catch (ODataError err) when (err.ResponseStatusCode == (int)HttpStatusCode.NotFound)
            {
            }

            var folderItem = new DriveItem
            {
                Name = segment,
                Folder = new Folder(),
                AdditionalData = new Dictionary<string, object>
                {
                    ["@microsoft.graph.conflictBehavior"] = "fail"
                }
            };

            try
            {
                DriveItem created = await ExecuteWithRetryAsync(
                    token => graph.Drives[driveId].Items[parentId].Children.PostAsync(folderItem, cancellationToken: token),
                    ct).ConfigureAwait(false)
                    ?? throw new InvalidOperationException($"Falha ao criar pasta '{segment}' no OneDrive.");
                parentId = created.Id!;
            }
            catch (ODataError err) when (err.ResponseStatusCode == (int)HttpStatusCode.Conflict)
            {
                DriveItem? resolved = await ExecuteWithRetryAsync(
                    token => graph.Drives[driveId].Items[rootId].ItemWithPath(currentPath).GetAsync(cancellationToken: token),
                    ct).ConfigureAwait(false);
                if (resolved?.Id is not null)
                {
                    parentId = resolved.Id;
                }
            }
        }
    }

    private async Task<IPublicClientApplication> GetOrCreateMsalAppAsync(string clientId, CancellationToken ct)
    {
        await _clientLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_msalApp is not null && string.Equals(_cachedClientId, clientId, StringComparison.Ordinal))
            {
                return _msalApp;
            }

            IPublicClientApplication app = PublicClientApplicationBuilder.Create(clientId)
                .WithAuthority(AadAuthorityAudience.AzureAdAndPersonalMicrosoftAccount)
                .WithRedirectUri("http://localhost")
                .Build();

            app.UserTokenCache.SetBeforeAccessAsync(async args =>
            {
                string? b64 = await _credentialStore.GetSecretAsync(MsalCacheSecretKey).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(b64))
                {
                    args.TokenCache.DeserializeMsalV3(Convert.FromBase64String(b64));
                }
            });

            app.UserTokenCache.SetAfterAccessAsync(async args =>
            {
                if (args.HasStateChanged)
                {
                    byte[] serialized = args.TokenCache.SerializeMsalV3();
                    await _credentialStore.SetSecretAsync(MsalCacheSecretKey, Convert.ToBase64String(serialized)).ConfigureAwait(false);
                }
            });

            _msalApp = app;
            _cachedClientId = clientId;
            return app;
        }
        finally
        {
            _clientLock.Release();
        }
    }

    private static GraphServiceClient CreateGraphClient(IPublicClientApplication app) =>
        new(new BaseBearerTokenAuthenticationProvider(new MsalTokenProvider(app)));

    private Task<T> ExecuteWithRetryAsync<T>(Func<CancellationToken, Task<T>> action, CancellationToken ct) =>
        CloudRetryPolicy.ExecuteAsync(action, ExtractTransientDelay, _logger, maxAttempts: 4, ct);

    private Task ExecuteWithRetryAsync(Func<CancellationToken, Task> action, CancellationToken ct) =>
        CloudRetryPolicy.ExecuteAsync(action, ExtractTransientDelay, _logger, maxAttempts: 4, ct);

    private static TimeSpan? ExtractTransientDelay(Exception ex) => ex switch
    {
        ODataError err when CloudRetryPolicy.IsTransientStatusCode((HttpStatusCode)err.ResponseStatusCode) => TimeSpan.Zero,
        HttpRequestException => TimeSpan.Zero,
        _ => null
    };

    private async Task<OneDriveAccountMeta?> LoadMetaAsync(CancellationToken ct)
    {
        string? raw = await _credentialStore.GetSecretAsync(MetaSecretKey, ct).ConfigureAwait(false);
        return string.IsNullOrWhiteSpace(raw) ? null : JsonSerializer.Deserialize<OneDriveAccountMeta>(raw, JsonOptions);
    }

    private Task SaveMetaAsync(OneDriveAccountMeta meta, CancellationToken ct) =>
        _credentialStore.SetSecretAsync(MetaSecretKey, JsonSerializer.Serialize(meta, JsonOptions), ct);

    private sealed class MsalTokenProvider : IAccessTokenProvider
    {
        private readonly IPublicClientApplication _app;

        public MsalTokenProvider(IPublicClientApplication app)
        {
            _app = app;
        }

        public AllowedHostsValidator AllowedHostsValidator { get; } = new(["graph.microsoft.com"]);

        public async Task<string> GetAuthorizationTokenAsync(
            Uri uri,
            Dictionary<string, object>? additionalAuthenticationContext = null,
            CancellationToken cancellationToken = default)
        {
            IEnumerable<IAccount> accounts = await _app.GetAccountsAsync().ConfigureAwait(false);
            IAccount? account = accounts.FirstOrDefault()
                ?? throw new DomainException("Conta Microsoft OneDrive não conectada.");

            try
            {
                AuthenticationResult result = await _app.AcquireTokenSilent(Scopes, account)
                    .ExecuteAsync(cancellationToken)
                    .ConfigureAwait(false);
                return result.AccessToken;
            }
            catch (MsalUiRequiredException ex)
            {
                throw new DomainException("Sessão do OneDrive expirada. Reconecte a conta nas Configurações.", ex);
            }
        }
    }

    private sealed record OneDriveAccountMeta(
        string? AccountEmail,
        string? DisplayName,
        DateTimeOffset ConnectedAt);
}
