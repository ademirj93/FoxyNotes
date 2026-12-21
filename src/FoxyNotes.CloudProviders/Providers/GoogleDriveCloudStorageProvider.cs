using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using FoxyNotes.Application.Abstractions;
using FoxyNotes.Application.Models;
using FoxyNotes.CloudProviders.Auth;
using FoxyNotes.CloudProviders.Configuration;
using FoxyNotes.CloudProviders.Resilience;
using FoxyNotes.Domain.Common;
using Google;
using Google.Apis.Download;
using Google.Apis.Drive.v3;
using Google.Apis.Http;
using Google.Apis.Services;
using Google.Apis.Upload;
using Microsoft.Extensions.Logging;
using DriveFile = Google.Apis.Drive.v3.Data.File;

namespace FoxyNotes.CloudProviders.Providers;

internal sealed class GoogleDriveCloudStorageProvider : ICloudStorageProvider, IDisposable
{
    private const string TokenSecretKey = "cloud.google_drive.tokens";
    private const string FolderMimeType = "application/vnd.google-apps.folder";
    private const string DriveScope = "https://www.googleapis.com/auth/drive.file";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly ISecureCredentialStore _credentialStore;
    private readonly ICloudOAuthConfigurationProvider _oauthConfig;
    private readonly IBrowserAuthLauncher _browserLauncher;
    private readonly IDateTimeProvider _clock;
    private readonly ILogger<GoogleDriveCloudStorageProvider> _logger;
    private readonly HttpClient _httpClient = new();
    private readonly SemaphoreSlim _tokenLock = new(1, 1);
    private readonly ConcurrentDictionary<string, string> _folderIdCache = new(StringComparer.Ordinal);

    public GoogleDriveCloudStorageProvider(
        ISecureCredentialStore credentialStore,
        ICloudOAuthConfigurationProvider oauthConfig,
        IBrowserAuthLauncher browserLauncher,
        IDateTimeProvider clock,
        ILogger<GoogleDriveCloudStorageProvider> logger)
    {
        _credentialStore = credentialStore;
        _oauthConfig = oauthConfig;
        _browserLauncher = browserLauncher;
        _clock = clock;
        _logger = logger;
    }

    public CloudProviderKind ProviderKind => CloudProviderKind.GoogleDrive;
    public string DisplayName => "Google Drive";

    public async Task<CloudAccountStatus> GetAccountStatusAsync(CancellationToken ct = default)
    {
        GoogleStoredTokens? tokens = await LoadTokensAsync(ct).ConfigureAwait(false);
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
        if (string.IsNullOrWhiteSpace(config.GoogleClientId))
        {
            throw new DomainException(
                "Google Client ID não configurado. Informe o Client ID OAuth 2.0 (Desktop/PKCE) nas configurações ou via variável FOXYNOTES_GOOGLE_CLIENT_ID.");
        }

        int port = LoopbackOAuthListener.GetAvailableLoopbackPort();
        string redirectUri = $"http://127.0.0.1:{port}/callback/";
        string verifier = PkceHelper.GenerateCodeVerifier();
        string challenge = PkceHelper.ComputeS256CodeChallenge(verifier);
        string state = PkceHelper.GenerateStateToken();

        string query = string.Join("&",
        [
            $"client_id={Uri.EscapeDataString(config.GoogleClientId)}",
            $"redirect_uri={Uri.EscapeDataString(redirectUri)}",
            "response_type=code",
            $"scope={Uri.EscapeDataString(DriveScope)}",
            $"code_challenge={Uri.EscapeDataString(challenge)}",
            "code_challenge_method=S256",
            $"state={Uri.EscapeDataString(state)}",
            "access_type=offline",
            "prompt=consent"
        ]);

        var authorizeUri = new Uri($"https://accounts.google.com/o/oauth2/v2/auth?{query}");

        OAuthCallbackResult callback = await LoopbackOAuthListener.WaitForCallbackAsync(
            redirectUri,
            state,
            TimeSpan.FromMinutes(3),
            uri => _browserLauncher.OpenSystemBrowserAsync(uri, ct),
            authorizeUri,
            ct).ConfigureAwait(false);

        GoogleTokenResponse tokenPayload = await ExchangeCodeForTokensAsync(
            config,
            callback.Code,
            redirectUri,
            verifier,
            ct).ConfigureAwait(false);

        if (string.IsNullOrWhiteSpace(tokenPayload.RefreshToken))
        {
            throw new DomainException("O provedor Google não retornou um refresh token válido.");
        }

        var stored = new GoogleStoredTokens(
            tokenPayload.AccessToken,
            tokenPayload.RefreshToken,
            _clock.UtcNow.AddSeconds(Math.Max(60, tokenPayload.ExpiresIn - 60)),
            null,
            null,
            _clock.UtcNow);

        await SaveTokensAsync(stored, ct).ConfigureAwait(false);

        using DriveService drive = CreateDriveService(config);
        AboutResource.GetRequest aboutReq = drive.About.Get();
        aboutReq.Fields = "user(displayName,emailAddress)";
        Google.Apis.Drive.v3.Data.About about = await ExecuteWithRetryAsync(
            token => aboutReq.ExecuteAsync(token),
            ct).ConfigureAwait(false);

        stored = stored with
        {
            AccountEmail = about.User?.EmailAddress,
            DisplayName = about.User?.DisplayName
        };
        await SaveTokensAsync(stored, ct).ConfigureAwait(false);
        _folderIdCache.Clear();

        _logger.LogInformation("Connected Google Drive account successfully.");
        return new CloudAccountStatus(ProviderKind, true, stored.AccountEmail, stored.DisplayName, stored.ConnectedAt);
    }

    public async Task DisconnectAsync(CancellationToken ct = default)
    {
        GoogleStoredTokens? tokens = await LoadTokensAsync(ct).ConfigureAwait(false);
        if (tokens is not null && !string.IsNullOrWhiteSpace(tokens.RefreshToken))
        {
            try
            {
                using var content = new FormUrlEncodedContent(
                    [new KeyValuePair<string, string>("token", tokens.RefreshToken)]);
                await _httpClient.PostAsync("https://oauth2.googleapis.com/revoke", content, ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Best-effort Google token revocation failed during disconnect.");
            }
        }

        await _credentialStore.RemoveSecretAsync(TokenSecretKey, ct).ConfigureAwait(false);
        _folderIdCache.Clear();
        _logger.LogInformation("Disconnected Google Drive account and cleared protected tokens.");
    }

    public async Task EnsureFolderStructureAsync(CancellationToken ct = default)
    {
        using DriveService drive = await CreateAuthenticatedDriveServiceAsync(ct).ConfigureAwait(false);
        await EnsureDirectoryPathAsync(drive, string.Empty, ct).ConfigureAwait(false);

        foreach (string dir in CloudPathHelper.StandardDirectories)
        {
            await EnsureDirectoryPathAsync(drive, dir, ct).ConfigureAwait(false);
        }
    }

    public async Task<bool> RemoteWorkspaceExistsAsync(CancellationToken ct = default)
    {
        CloudRemoteFile? manifest = await GetFileMetadataAsync("sync/manifest.json", ct).ConfigureAwait(false);
        if (manifest is not null)
        {
            return true;
        }

        CloudRemoteFile? legacyCatalog = await GetFileMetadataAsync("database/notes-data.json", ct).ConfigureAwait(false);
        return legacyCatalog is not null;
    }

    public async Task<IReadOnlyList<CloudRemoteFile>> ListFilesAsync(string relativeDirectory, CancellationToken ct = default)
    {
        using DriveService drive = await CreateAuthenticatedDriveServiceAsync(ct).ConfigureAwait(false);
        string normalizedDir = string.IsNullOrWhiteSpace(relativeDirectory)
            ? string.Empty
            : CloudPathHelper.NormalizeRelativePath(relativeDirectory);

        string? folderId = await TryResolveDirectoryIdAsync(drive, normalizedDir, ct).ConfigureAwait(false);
        if (folderId is null)
        {
            return [];
        }

        var results = new List<CloudRemoteFile>();
        string? pageToken = null;

        do
        {
            FilesResource.ListRequest req = drive.Files.List();
            req.Q = $"'{EscapeQueryValue(folderId)}' in parents and trashed = false and mimeType != '{FolderMimeType}'";
            req.Fields = "nextPageToken, files(id, name, size, modifiedTime, version, md5Checksum)";
            req.PageSize = 1000;
            req.PageToken = pageToken;

            Google.Apis.Drive.v3.Data.FileList list = await ExecuteWithRetryAsync(
                token => req.ExecuteAsync(token),
                ct).ConfigureAwait(false);

            foreach (DriveFile f in list.Files ?? [])
            {
                string rel = string.IsNullOrEmpty(normalizedDir) ? f.Name : $"{normalizedDir}/{f.Name}";
                results.Add(new CloudRemoteFile(
                    rel,
                    f.Id,
                    BuildVersionTag(f),
                    f.Size ?? 0,
                    f.ModifiedTimeDateTimeOffset));
            }

            pageToken = list.NextPageToken;
        }
        while (!string.IsNullOrEmpty(pageToken));

        return results;
    }

    public async Task<CloudRemoteFile?> GetFileMetadataAsync(string relativePath, CancellationToken ct = default)
    {
        using DriveService drive = await CreateAuthenticatedDriveServiceAsync(ct).ConfigureAwait(false);
        string normalized = CloudPathHelper.NormalizeRelativePath(relativePath);
        DriveFile? file = await FindFileByRelativePathAsync(drive, normalized, ct).ConfigureAwait(false);
        if (file is null)
        {
            return null;
        }

        return new CloudRemoteFile(
            normalized,
            file.Id,
            BuildVersionTag(file),
            file.Size ?? 0,
            file.ModifiedTimeDateTimeOffset);
    }

    public async Task<Stream?> DownloadFileAsync(string relativePath, CancellationToken ct = default)
    {
        using DriveService drive = await CreateAuthenticatedDriveServiceAsync(ct).ConfigureAwait(false);
        string normalized = CloudPathHelper.NormalizeRelativePath(relativePath);
        DriveFile? file = await FindFileByRelativePathAsync(drive, normalized, ct).ConfigureAwait(false);
        if (file is null)
        {
            return null;
        }

        var ms = new MemoryStream();
        try
        {
            await ExecuteWithRetryAsync(async token =>
            {
                ms.SetLength(0);
                ms.Position = 0;
                IDownloadProgress progress = await drive.Files.Get(file.Id).DownloadAsync(ms, token).ConfigureAwait(false);
                if (progress.Exception is not null)
                {
                    throw progress.Exception;
                }
            }, ct).ConfigureAwait(false);

            ms.Position = 0;
            return ms;
        }
        catch
        {
            await ms.DisposeAsync().ConfigureAwait(false);
            throw;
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
        string[] segments = CloudPathHelper.SplitSegments(normalized);
        string fileName = segments[^1];
        string parentDir = segments.Length > 1 ? string.Join('/', segments[..^1]) : string.Empty;

        using var buffered = new MemoryStream();
        await content.CopyToAsync(buffered, ct).ConfigureAwait(false);
        byte[] bytes = buffered.ToArray();

        using DriveService drive = await CreateAuthenticatedDriveServiceAsync(ct).ConfigureAwait(false);
        string parentId = await EnsureDirectoryPathAsync(drive, parentDir, ct).ConfigureAwait(false);
        DriveFile? existing = await FindChildByNameAsync(drive, parentId, fileName, isFolder: false, ct).ConfigureAwait(false);

        if (expectedETagOrRev is not null && existing is not null)
        {
            string currentTag = BuildVersionTag(existing);
            if (!string.Equals(currentTag, expectedETagOrRev, StringComparison.Ordinal))
            {
                throw new CloudConcurrencyException(
                    $"Conflito de concorrência ao atualizar '{normalized}' no Google Drive.");
            }
        }

        DriveFile uploaded = await ExecuteWithRetryAsync(async token =>
        {
            using var uploadStream = new MemoryStream(bytes, writable: false);
            if (existing is null)
            {
                var metadata = new DriveFile
                {
                    Name = fileName,
                    Parents = [parentId]
                };
                FilesResource.CreateMediaUpload req = drive.Files.Create(metadata, uploadStream, contentType);
                req.Fields = "id, name, size, version, md5Checksum";
                IUploadProgress progress = await req.UploadAsync(token).ConfigureAwait(false);
                if (progress.Exception is not null)
                {
                    throw progress.Exception;
                }

                return req.ResponseBody ?? throw new InvalidOperationException("Google Drive upload returned empty response.");
            }
            else
            {
                var metadata = new DriveFile { Name = fileName };
                FilesResource.UpdateMediaUpload req = drive.Files.Update(metadata, existing.Id, uploadStream, contentType);
                req.Fields = "id, name, size, version, md5Checksum";
                IUploadProgress progress = await req.UploadAsync(token).ConfigureAwait(false);
                if (progress.Exception is not null)
                {
                    throw progress.Exception;
                }

                return req.ResponseBody ?? throw new InvalidOperationException("Google Drive update returned empty response.");
            }
        }, ct).ConfigureAwait(false);

        return new CloudUploadResult(normalized, uploaded.Id, BuildVersionTag(uploaded), uploaded.Size ?? bytes.LongLength);
    }

    public async Task DeleteFileAsync(string relativePath, string? expectedETagOrRev = null, CancellationToken ct = default)
    {
        using DriveService drive = await CreateAuthenticatedDriveServiceAsync(ct).ConfigureAwait(false);
        string normalized = CloudPathHelper.NormalizeRelativePath(relativePath);
        DriveFile? existing = await FindFileByRelativePathAsync(drive, normalized, ct).ConfigureAwait(false);
        if (existing is null)
        {
            return;
        }

        if (expectedETagOrRev is not null && !string.Equals(BuildVersionTag(existing), expectedETagOrRev, StringComparison.Ordinal))
        {
            throw new CloudConcurrencyException($"Conflito de concorrência ao remover '{normalized}' no Google Drive.");
        }

        await ExecuteWithRetryAsync(
            token => drive.Files.Delete(existing.Id).ExecuteAsync(token),
            ct).ConfigureAwait(false);
    }

    public void Dispose()
    {
        _httpClient.Dispose();
        _tokenLock.Dispose();
    }

    private async Task<DriveService> CreateAuthenticatedDriveServiceAsync(CancellationToken ct)
    {
        CloudOAuthOptions config = await _oauthConfig.GetAsync(ct).ConfigureAwait(false);
        GoogleStoredTokens? tokens = await LoadTokensAsync(ct).ConfigureAwait(false);
        if (tokens is null || string.IsNullOrWhiteSpace(tokens.RefreshToken))
        {
            throw new DomainException("Conta Google Drive não conectada.");
        }

        return CreateDriveService(config);
    }

    private DriveService CreateDriveService(CloudOAuthOptions config) =>
        new(new BaseClientService.Initializer
        {
            ApplicationName = "FoxyNotes",
            HttpClientInitializer = new GoogleBearerInitializer(this, config)
        });

    private async Task<string> EnsureValidAccessTokenAsync(CloudOAuthOptions config, bool forceRefresh, CancellationToken ct)
    {
        await _tokenLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            GoogleStoredTokens tokens = await LoadTokensAsync(ct).ConfigureAwait(false)
                ?? throw new DomainException("Conta Google Drive não conectada.");

            if (!forceRefresh && !string.IsNullOrWhiteSpace(tokens.AccessToken) && tokens.ExpiresAt > _clock.UtcNow.AddMinutes(1))
            {
                return tokens.AccessToken;
            }

            if (string.IsNullOrWhiteSpace(config.GoogleClientId) || string.IsNullOrWhiteSpace(tokens.RefreshToken))
            {
                throw new DomainException("Credenciais OAuth do Google Drive ausentes ou expiradas. Reconecte a conta.");
            }

            GoogleTokenResponse refreshed = await RefreshAccessTokenAsync(config, tokens.RefreshToken, ct).ConfigureAwait(false);
            GoogleStoredTokens updated = tokens with
            {
                AccessToken = refreshed.AccessToken,
                RefreshToken = string.IsNullOrWhiteSpace(refreshed.RefreshToken) ? tokens.RefreshToken : refreshed.RefreshToken,
                ExpiresAt = _clock.UtcNow.AddSeconds(Math.Max(60, refreshed.ExpiresIn - 60))
            };

            await SaveTokensAsync(updated, ct).ConfigureAwait(false);
            return updated.AccessToken;
        }
        finally
        {
            _tokenLock.Release();
        }
    }

    private async Task<GoogleTokenResponse> ExchangeCodeForTokensAsync(
        CloudOAuthOptions config,
        string code,
        string redirectUri,
        string codeVerifier,
        CancellationToken ct)
    {
        var formParams = new List<KeyValuePair<string, string>>
        {
            new("code", code),
            new("client_id", config.GoogleClientId!),
            new("redirect_uri", redirectUri),
            new("grant_type", "authorization_code"),
            new("code_verifier", codeVerifier)
        };

        if (!string.IsNullOrWhiteSpace(config.GoogleClientSecret))
        {
            formParams.Add(new("client_secret", config.GoogleClientSecret));
        }

        return await PostTokenRequestAsync(formParams, ct).ConfigureAwait(false);
    }

    private async Task<GoogleTokenResponse> RefreshAccessTokenAsync(
        CloudOAuthOptions config,
        string refreshToken,
        CancellationToken ct)
    {
        var formParams = new List<KeyValuePair<string, string>>
        {
            new("refresh_token", refreshToken),
            new("client_id", config.GoogleClientId!),
            new("grant_type", "refresh_token")
        };

        if (!string.IsNullOrWhiteSpace(config.GoogleClientSecret))
        {
            formParams.Add(new("client_secret", config.GoogleClientSecret));
        }

        return await PostTokenRequestAsync(formParams, ct).ConfigureAwait(false);
    }

    private async Task<GoogleTokenResponse> PostTokenRequestAsync(
        List<KeyValuePair<string, string>> formParams,
        CancellationToken ct)
    {
        using var content = new FormUrlEncodedContent(formParams);
        using HttpResponseMessage response = await _httpClient
            .PostAsync("https://oauth2.googleapis.com/token", content, ct)
            .ConfigureAwait(false);

        string body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new DomainException($"Falha na autenticação OAuth do Google Drive (HTTP {(int)response.StatusCode}).");
        }

        return JsonSerializer.Deserialize<GoogleTokenResponse>(body, JsonOptions)
            ?? throw new DomainException("Resposta de token OAuth inválida do Google Drive.");
    }

    private async Task<string> EnsureDirectoryPathAsync(DriveService drive, string relativeDir, CancellationToken ct)
    {
        string rootId = await EnsureRootFolderAsync(drive, ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(relativeDir))
        {
            return rootId;
        }

        if (_folderIdCache.TryGetValue(relativeDir, out string? cached))
        {
            return cached;
        }

        string currentParent = rootId;
        string currentPath = string.Empty;
        foreach (string segment in CloudPathHelper.SplitSegments(relativeDir))
        {
            currentPath = string.IsNullOrEmpty(currentPath) ? segment : $"{currentPath}/{segment}";
            if (_folderIdCache.TryGetValue(currentPath, out string? segCached))
            {
                currentParent = segCached;
                continue;
            }

            DriveFile? folder = await FindChildByNameAsync(drive, currentParent, segment, isFolder: true, ct).ConfigureAwait(false);
            if (folder is null)
            {
                var toCreate = new DriveFile
                {
                    Name = segment,
                    MimeType = FolderMimeType,
                    Parents = [currentParent]
                };
                FilesResource.CreateRequest createReq = drive.Files.Create(toCreate);
                createReq.Fields = "id";
                folder = await ExecuteWithRetryAsync(token => createReq.ExecuteAsync(token), ct).ConfigureAwait(false);
            }

            currentParent = folder.Id;
            _folderIdCache[currentPath] = currentParent;
        }

        return currentParent;
    }

    private async Task<string?> TryResolveDirectoryIdAsync(DriveService drive, string relativeDir, CancellationToken ct)
    {
        if (_folderIdCache.TryGetValue(relativeDir, out string? cached))
        {
            return cached;
        }

        DriveFile? root = await FindRootFolderAsync(drive, ct).ConfigureAwait(false);
        if (root is null)
        {
            return null;
        }

        _folderIdCache[string.Empty] = root.Id;
        if (string.IsNullOrEmpty(relativeDir))
        {
            return root.Id;
        }

        string currentParent = root.Id;
        string currentPath = string.Empty;
        foreach (string segment in CloudPathHelper.SplitSegments(relativeDir))
        {
            currentPath = string.IsNullOrEmpty(currentPath) ? segment : $"{currentPath}/{segment}";
            DriveFile? child = await FindChildByNameAsync(drive, currentParent, segment, isFolder: true, ct).ConfigureAwait(false);
            if (child is null)
            {
                return null;
            }

            currentParent = child.Id;
            _folderIdCache[currentPath] = currentParent;
        }

        return currentParent;
    }

    private async Task<string> EnsureRootFolderAsync(DriveService drive, CancellationToken ct)
    {
        if (_folderIdCache.TryGetValue(string.Empty, out string? cached))
        {
            return cached;
        }

        DriveFile? existing = await FindRootFolderAsync(drive, ct).ConfigureAwait(false);
        if (existing is not null)
        {
            _folderIdCache[string.Empty] = existing.Id;
            return existing.Id;
        }

        var root = new DriveFile
        {
            Name = CloudPathHelper.WorkspaceRootFolder,
            MimeType = FolderMimeType
        };
        FilesResource.CreateRequest req = drive.Files.Create(root);
        req.Fields = "id";
        DriveFile created = await ExecuteWithRetryAsync(token => req.ExecuteAsync(token), ct).ConfigureAwait(false);
        _folderIdCache[string.Empty] = created.Id;
        return created.Id;
    }

    private async Task<DriveFile?> FindRootFolderAsync(DriveService drive, CancellationToken ct)
    {
        FilesResource.ListRequest req = drive.Files.List();
        req.Q = $"name = '{EscapeQueryValue(CloudPathHelper.WorkspaceRootFolder)}' and mimeType = '{FolderMimeType}' and 'root' in parents and trashed = false";
        req.Fields = "files(id, name)";
        req.PageSize = 1;
        Google.Apis.Drive.v3.Data.FileList list = await ExecuteWithRetryAsync(token => req.ExecuteAsync(token), ct).ConfigureAwait(false);
        return list.Files?.FirstOrDefault();
    }

    private async Task<DriveFile?> FindFileByRelativePathAsync(DriveService drive, string normalizedPath, CancellationToken ct)
    {
        string[] segments = CloudPathHelper.SplitSegments(normalizedPath);
        string fileName = segments[^1];
        string parentDir = segments.Length > 1 ? string.Join('/', segments[..^1]) : string.Empty;

        string? parentId = await TryResolveDirectoryIdAsync(drive, parentDir, ct).ConfigureAwait(false);
        if (parentId is null)
        {
            return null;
        }

        return await FindChildByNameAsync(drive, parentId, fileName, isFolder: false, ct).ConfigureAwait(false);
    }

    private async Task<DriveFile?> FindChildByNameAsync(
        DriveService drive,
        string parentId,
        string name,
        bool isFolder,
        CancellationToken ct)
    {
        FilesResource.ListRequest req = drive.Files.List();
        string mimeCondition = isFolder ? $"mimeType = '{FolderMimeType}'" : $"mimeType != '{FolderMimeType}'";
        req.Q = $"'{EscapeQueryValue(parentId)}' in parents and name = '{EscapeQueryValue(name)}' and {mimeCondition} and trashed = false";
        req.Fields = "files(id, name, size, modifiedTime, version, md5Checksum)";
        req.PageSize = 1;

        Google.Apis.Drive.v3.Data.FileList list = await ExecuteWithRetryAsync(token => req.ExecuteAsync(token), ct).ConfigureAwait(false);
        return list.Files?.FirstOrDefault();
    }

    private static string BuildVersionTag(DriveFile file) =>
        $"{file.Version?.ToString() ?? "0"}:{file.Md5Checksum ?? string.Empty}";

    private static string EscapeQueryValue(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("'", "\\'", StringComparison.Ordinal);

    private Task<T> ExecuteWithRetryAsync<T>(Func<CancellationToken, Task<T>> action, CancellationToken ct) =>
        CloudRetryPolicy.ExecuteAsync(action, ExtractTransientDelay, _logger, maxAttempts: 4, ct);

    private Task ExecuteWithRetryAsync(Func<CancellationToken, Task> action, CancellationToken ct) =>
        CloudRetryPolicy.ExecuteAsync(action, ExtractTransientDelay, _logger, maxAttempts: 4, ct);

    private static TimeSpan? ExtractTransientDelay(Exception ex) => ex switch
    {
        GoogleApiException gae when CloudRetryPolicy.IsTransientStatusCode(gae.HttpStatusCode) => TimeSpan.Zero,
        HttpRequestException => TimeSpan.Zero,
        _ => null
    };

    private async Task<GoogleStoredTokens?> LoadTokensAsync(CancellationToken ct)
    {
        string? raw = await _credentialStore.GetSecretAsync(TokenSecretKey, ct).ConfigureAwait(false);
        return string.IsNullOrWhiteSpace(raw) ? null : JsonSerializer.Deserialize<GoogleStoredTokens>(raw, JsonOptions);
    }

    private Task SaveTokensAsync(GoogleStoredTokens tokens, CancellationToken ct) =>
        _credentialStore.SetSecretAsync(TokenSecretKey, JsonSerializer.Serialize(tokens, JsonOptions), ct);

    private sealed class GoogleBearerInitializer : IConfigurableHttpClientInitializer, IHttpExecuteInterceptor, IHttpUnsuccessfulResponseHandler
    {
        private readonly GoogleDriveCloudStorageProvider _owner;
        private readonly CloudOAuthOptions _config;

        public GoogleBearerInitializer(GoogleDriveCloudStorageProvider owner, CloudOAuthOptions config)
        {
            _owner = owner;
            _config = config;
        }

        public void Initialize(ConfigurableHttpClient httpClient)
        {
            httpClient.MessageHandler.AddExecuteInterceptor(this);
            httpClient.MessageHandler.AddUnsuccessfulResponseHandler(this);
        }

        public async Task InterceptAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string token = await _owner.EnsureValidAccessTokenAsync(_config, forceRefresh: false, cancellationToken).ConfigureAwait(false);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        public async Task<bool> HandleResponseAsync(HandleUnsuccessfulResponseArgs args)
        {
            if (args.Response.StatusCode != HttpStatusCode.Unauthorized || args.CurrentFailedTry > 1)
            {
                return false;
            }

            string token = await _owner.EnsureValidAccessTokenAsync(_config, forceRefresh: true, args.CancellationToken).ConfigureAwait(false);
            args.Request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            return true;
        }
    }

    private sealed record GoogleStoredTokens(
        string AccessToken,
        string RefreshToken,
        DateTimeOffset ExpiresAt,
        string? AccountEmail,
        string? DisplayName,
        DateTimeOffset ConnectedAt);

    private sealed class GoogleTokenResponse
    {
        [JsonPropertyName("access_token")]
        public string AccessToken { get; init; } = string.Empty;

        [JsonPropertyName("refresh_token")]
        public string? RefreshToken { get; init; }

        [JsonPropertyName("expires_in")]
        public int ExpiresIn { get; init; }
    }
}
