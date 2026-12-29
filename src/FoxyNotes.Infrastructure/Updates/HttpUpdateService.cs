using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using FoxyNotes.Application.Abstractions;
using FoxyNotes.Application.Models;
using FoxyNotes.Application.Services;
using FoxyNotes.Domain.Common;
using Microsoft.Extensions.Logging;

namespace FoxyNotes.Infrastructure.Updates;

internal sealed class HttpUpdateService : IUpdateService
{
    private const string ManifestUrlPreferenceKey = "updates.manifest_url";
    private const string AutoCheckPreferenceKey = "updates.auto_check_enabled";
    private const string ManifestUrlEnvVar = "FOXYNOTES_UPDATE_URL";
    private const long MaxManifestBytes = 2 * 1024 * 1024; // 2 MB
    private const long MaxShaSidecarBytes = 4096; // 4 KB
    private const long MaxPackageBytes = 512L * 1024 * 1024; // 512 MB

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    private static readonly HttpClient SharedHttpClient = CreateDefaultHttpClient();

    private readonly HttpClient _httpClient;
    private readonly AppUpdateOptions _options;
    private readonly IPreferenceRepository _preferences;
    private readonly IStoragePathProvider _paths;
    private readonly IDataPortabilityService _portability;
    private readonly IDateTimeProvider _clock;
    private readonly ILogger<HttpUpdateService> _logger;

    public HttpUpdateService(
        IPreferenceRepository preferences,
        IStoragePathProvider paths,
        IDataPortabilityService portability,
        IDateTimeProvider clock,
        ILogger<HttpUpdateService> logger,
        AppUpdateOptions? options = null,
        HttpClient? httpClient = null)
    {
        _preferences = preferences;
        _paths = paths;
        _portability = portability;
        _clock = clock;
        _logger = logger;
        _options = options ?? new AppUpdateOptions();
        _httpClient = httpClient ?? SharedHttpClient;
    }

    public string GetInstalledVersion()
    {
        if (!string.IsNullOrWhiteSpace(_options.InstalledVersionOverride) &&
            SemanticVersion.TryParse(_options.InstalledVersionOverride, out SemanticVersion over))
        {
            return over.ToString();
        }

        Assembly? entry = Assembly.GetEntryAssembly() ?? typeof(IUpdateService).Assembly;
        string? infoVer = entry.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (SemanticVersion.TryParse(infoVer, out SemanticVersion parsedInfo))
        {
            return parsedInfo.ToString();
        }

        Version? asmVer = entry.GetName().Version;
        if (asmVer is not null)
        {
            return new SemanticVersion(
                asmVer.Major,
                asmVer.Minor,
                Math.Max(0, asmVer.Build),
                PreRelease: null,
                Revision: Math.Max(0, asmVer.Revision)).ToString();
        }

        return "0.7.0";
    }

    public async Task<string?> GetManifestUrlAsync(CancellationToken ct = default)
    {
        string? pref = await _preferences.GetValueAsync(ManifestUrlPreferenceKey, ct).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(pref))
        {
            return pref.Trim();
        }

        string? env = Environment.GetEnvironmentVariable(ManifestUrlEnvVar);
        if (!string.IsNullOrWhiteSpace(env))
        {
            return env.Trim();
        }

        return string.IsNullOrWhiteSpace(_options.DefaultManifestUrl)
            ? null
            : _options.DefaultManifestUrl.Trim();
    }

    public async Task SetManifestUrlAsync(string? manifestUrl, CancellationToken ct = default)
    {
        string normalized = manifestUrl?.Trim() ?? string.Empty;
        if (!string.IsNullOrEmpty(normalized))
        {
            ValidateEndpointUri(normalized);
        }

        await _preferences
            .SetValueAsync(ManifestUrlPreferenceKey, normalized, _clock.UtcNow, ct)
            .ConfigureAwait(false);
    }

    public async Task<bool> GetAutoCheckEnabledAsync(CancellationToken ct = default)
    {
        string? raw = await _preferences.GetValueAsync(AutoCheckPreferenceKey, ct).ConfigureAwait(false);
        return !string.Equals(raw, "false", StringComparison.OrdinalIgnoreCase);
    }

    public Task SetAutoCheckEnabledAsync(bool enabled, CancellationToken ct = default) =>
        _preferences.SetValueAsync(AutoCheckPreferenceKey, enabled ? "true" : "false", _clock.UtcNow, ct);

    public async Task<UpdateCheckResultDto> CheckForUpdatesAsync(CancellationToken ct = default)
    {
        string installedText = GetInstalledVersion();
        SemanticVersion installed = SemanticVersion.Parse(installedText);

        string? manifestUrl = await GetManifestUrlAsync(ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(manifestUrl))
        {
            return new UpdateCheckResultDto(
                IsServerConfigured: false,
                IsUpdateAvailable: false,
                InstalledVersion: installedText,
                AvailableUpdate: null,
                StatusMessage: "Nenhum servidor de atualizações configurado. Informe uma URL HTTPS nas configurações.");
        }

        Uri manifestUri = ValidateEndpointUri(manifestUrl);

        _logger.LogInformation("Checking for FoxyNotes updates from {ManifestHost}", manifestUri.Host);

        (UpdatePlatformKind platform, string arch) = DetectCurrentRuntimeTarget();
        UpdateManifestDocument manifest = await ResolveManifestAsync(manifestUri, installed, platform, arch, ct)
            .ConfigureAwait(false);

        if (!SemanticVersion.TryParse(manifest.LatestVersion, out SemanticVersion latest))
        {
            throw new InvalidDataException($"Versão inválida recebida do servidor: '{manifest.LatestVersion}'.");
        }

        if (latest.CompareTo(installed) <= 0)
        {
            return new UpdateCheckResultDto(
                IsServerConfigured: true,
                IsUpdateAvailable: false,
                InstalledVersion: installedText,
                AvailableUpdate: null,
                StatusMessage: $"Você já está na versão mais recente ({installedText}).");
        }

        UpdatePackageAsset? matchingAsset = SelectPackageAsset(manifest.Packages, platform, arch);
        if (matchingAsset is null)
        {
            return new UpdateCheckResultDto(
                IsServerConfigured: true,
                IsUpdateAvailable: false,
                InstalledVersion: installedText,
                AvailableUpdate: null,
                StatusMessage: $"Versão {latest} publicada, mas ainda sem pacote disponível para {platform} ({arch}).");
        }

        ValidateEndpointUri(matchingAsset.DownloadUrl);

        var info = new AvailableUpdateInfoDto(
            installedText,
            latest.ToString(),
            manifest.PublishedAt,
            manifest.ReleaseNotes,
            matchingAsset,
            platform,
            arch);

        return new UpdateCheckResultDto(
            IsServerConfigured: true,
            IsUpdateAvailable: true,
            InstalledVersion: installedText,
            AvailableUpdate: info,
            StatusMessage: $"Nova versão {latest} disponível!");
    }

    public async Task<DownloadedUpdatePackageDto> DownloadAndVerifyPackageAsync(
        AvailableUpdateInfoDto update,
        IProgress<UpdateDownloadProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(update);

        if (update.IsStoreRedirectOnly)
        {
            ValidateEndpointUri(update.Asset.DownloadUrl);
            return new DownloadedUpdatePackageDto(
                update.LatestVersion,
                update.Asset,
                string.Empty,
                update.Asset.Sha256,
                SignatureVerificationStatus.NotApplicable,
                "Atualização gerenciada pela Google Play Store.");
        }

        Uri packageUri = ValidateEndpointUri(update.Asset.DownloadUrl);
        string safeFileName = Path.GetFileName(update.Asset.FileName);
        if (string.IsNullOrWhiteSpace(safeFileName))
        {
            throw new DomainException("Nome de arquivo inválido no manifesto de atualização.");
        }

        string safeVersionDir = update.LatestVersion.Replace('/', '_').Replace('\\', '_');
        string stagingDir = Path.Combine(_paths.DataRootDirectory, "updates", "staging", safeVersionDir);
        Directory.CreateDirectory(stagingDir);

        string finalPath = Path.GetFullPath(Path.Combine(stagingDir, safeFileName));
        if (!finalPath.StartsWith(Path.GetFullPath(stagingDir) + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            throw new DomainException("Caminho de destino da atualização inválido.");
        }

        string tempPath = $"{finalPath}.{Guid.NewGuid():N}.tmp";

        try
        {
            using HttpResponseMessage response = await SendGetWithValidatedRedirectsAsync(packageUri, ct)
                .ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            long? contentLength = response.Content.Headers.ContentLength ??
                (update.Asset.SizeBytes > 0 ? update.Asset.SizeBytes : null);

            if (contentLength is > MaxPackageBytes)
            {
                throw new DomainException("O pacote de atualização excede o tamanho máximo de segurança.");
            }

            await using (Stream networkStream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var fileStream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                byte[] buffer = new byte[81920];
                long received = 0;

                while (true)
                {
                    using var chunkTimeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    chunkTimeoutCts.CancelAfter(TimeSpan.FromSeconds(90));

                    int read;
                    try
                    {
                        read = await networkStream.ReadAsync(buffer, chunkTimeoutCts.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                    {
                        throw new DomainException("A conexão estagnou durante o download da atualização. Verifique sua internet e tente novamente.");
                    }

                    if (read == 0)
                    {
                        break;
                    }

                    received += read;
                    if (received > MaxPackageBytes)
                    {
                        throw new DomainException("Download abortado: tamanho excedeu o limite permitido.");
                    }

                    await fileStream.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);

                    double pct = contentLength is > 0
                        ? Math.Clamp(received * 100.0 / contentLength.Value, 0, 100)
                        : 0;
                    progress?.Report(new UpdateDownloadProgress(received, contentLength, pct));
                }
            }

            PackageVerificationReport report = await PackageIntegrityAndSignatureVerifier
                .VerifyDownloadedPackageAsync(tempPath, update.Asset, ct)
                .ConfigureAwait(false);

            File.Move(tempPath, finalPath, overwrite: true);
            progress?.Report(new UpdateDownloadProgress(update.Asset.SizeBytes, update.Asset.SizeBytes, 100));

            _logger.LogInformation(
                "Downloaded and verified update package {Version} ({FileName}, SHA-256 verified, {SigStatus})",
                update.LatestVersion,
                safeFileName,
                report.SignatureStatus);

            return new DownloadedUpdatePackageDto(
                update.LatestVersion,
                update.Asset,
                finalPath,
                report.Sha256Hex,
                report.SignatureStatus,
                report.SignatureSummary);
        }
        catch
        {
            TryDeleteFileQuietly(tempPath);
            TryDeleteFileQuietly(finalPath);
            throw;
        }
    }

    public async Task<UpdateInstallLaunchResultDto> ApplyDownloadedUpdateAsync(
        DownloadedUpdatePackageDto downloadedPackage,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(downloadedPackage);

        // Mandatory safety backup of user database & attachments before any update action
        BackupResultDto backup = await _portability.CreateBackupAsync(ct).ConfigureAwait(false);

        if (!downloadedPackage.Asset.PackageFormat.Equals(UpdatePackageFormat.GooglePlayStore))
        {
            // Re-verify integrity immediately prior to execution so tampered staged files are rejected
            await PackageIntegrityAndSignatureVerifier
                .VerifyDownloadedPackageAsync(downloadedPackage.LocalFilePath, downloadedPackage.Asset, ct)
                .ConfigureAwait(false);
        }

        UpdateInstallLaunchResultDto launchResult = await PlatformUpdateInstaller
            .LaunchOrPrepareInstallAsync(downloadedPackage, backup.BackupDirectory, _options, ct)
            .ConfigureAwait(false);

        _logger.LogInformation(
            "Prepared platform update installation for {Version} ({Format}) with backup at {BackupDir}",
            downloadedPackage.Version,
            downloadedPackage.Asset.PackageFormat,
            backup.BackupDirectory);

        return launchResult;
    }

    public void DiscardStagedUpdate(DownloadedUpdatePackageDto? downloadedPackage)
    {
        if (downloadedPackage is null || string.IsNullOrWhiteSpace(downloadedPackage.LocalFilePath))
        {
            return;
        }

        TryDeleteFileQuietly(downloadedPackage.LocalFilePath);
    }

    private async Task<UpdateManifestDocument> ResolveManifestAsync(
        Uri manifestUri,
        SemanticVersion installed,
        UpdatePlatformKind platform,
        string arch,
        CancellationToken ct)
    {
        bool isDirectGitHubApi = IsGitHubApiReleasesUri(manifestUri);
        if (isDirectGitHubApi)
        {
            return await FetchGitHubReleaseManifestAsync(manifestUri, installed, ct).ConfigureAwait(false);
        }

        using HttpResponseMessage response = await SendGetWithValidatedRedirectsAsync(manifestUri, ct)
            .ConfigureAwait(false);

        if (response.StatusCode == HttpStatusCode.NotFound &&
            TryBuildGitHubApiReleasesUri(manifestUri, out Uri? gitHubApiUri) &&
            gitHubApiUri is not null)
        {
            _logger.LogInformation(
                "Manifesto JSON não encontrado (404) em {ManifestHost}; consultando GitHub Releases API em {ApiUri}.",
                manifestUri.Host,
                gitHubApiUri);
            return await FetchGitHubReleaseManifestAsync(gitHubApiUri, installed, ct).ConfigureAwait(false);
        }

        response.EnsureSuccessStatusCode();

        if (response.Content.Headers.ContentLength is > MaxManifestBytes)
        {
            throw new DomainException("O manifesto de atualização excede o tamanho máximo permitido.");
        }

        byte[] jsonBytes = await ReadBoundedBytesAsync(response.Content, MaxManifestBytes, ct).ConfigureAwait(false);
        UpdateManifestDocument manifest = JsonSerializer.Deserialize<UpdateManifestDocument>(StripUtf8Bom(jsonBytes), JsonOptions)
            ?? throw new InvalidDataException("Manifesto de atualização vazio ou inválido.");

        // If a partial single-platform manifest.json was uploaded to a multi-device GitHub release,
        // inspect the GitHub release assets so all platforms in the same release still auto-update.
        if (SemanticVersion.TryParse(manifest.LatestVersion, out SemanticVersion latest) &&
            latest.CompareTo(installed) > 0 &&
            SelectPackageAsset(manifest.Packages, platform, arch) is null &&
            TryBuildGitHubApiReleasesUri(manifestUri, out Uri? multiDeviceFallbackUri) &&
            multiDeviceFallbackUri is not null)
        {
            try
            {
                UpdateManifestDocument gitHubManifest = await FetchGitHubReleaseManifestAsync(multiDeviceFallbackUri, installed, ct)
                    .ConfigureAwait(false);
                if (SelectPackageAsset(gitHubManifest.Packages, platform, arch) is not null)
                {
                    return gitHubManifest;
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Fallback via GitHub Releases API falhou para manifesto parcial.");
            }
        }

        return manifest;
    }

    private async Task<UpdateManifestDocument> FetchGitHubReleaseManifestAsync(
        Uri apiUri,
        SemanticVersion installed,
        CancellationToken ct)
    {
        using HttpResponseMessage response = await SendGetWithValidatedRedirectsAsync(apiUri, ct, isGitHubApi: true)
            .ConfigureAwait(false);

        HttpResponseMessage activeResponse = response;
        HttpResponseMessage? listFallbackResponse = null;

        try
        {
            if (activeResponse.StatusCode == HttpStatusCode.NotFound &&
                apiUri.AbsolutePath.EndsWith("/releases/latest", StringComparison.OrdinalIgnoreCase))
            {
                Uri listUri = new(apiUri.ToString()[..^"/latest".Length] + "?per_page=10");
                ValidateEndpointUri(listUri.ToString());
                listFallbackResponse = await SendGetWithValidatedRedirectsAsync(listUri, ct, isGitHubApi: true)
                    .ConfigureAwait(false);
                activeResponse = listFallbackResponse;
            }

            activeResponse.EnsureSuccessStatusCode();

            if (activeResponse.Content.Headers.ContentLength is > MaxManifestBytes)
            {
                throw new DomainException("A resposta de versão do GitHub excede o tamanho máximo permitido.");
            }

            byte[] jsonBytes = await ReadBoundedBytesAsync(activeResponse.Content, MaxManifestBytes, ct)
                .ConfigureAwait(false);

            using JsonDocument doc = JsonDocument.Parse(StripUtf8Bom(jsonBytes).ToArray());
            JsonElement releaseElement = SelectReleaseJsonElement(doc.RootElement)
                ?? throw new DomainException("Nenhuma release publicada encontrada no repositório GitHub.");

            string? tagText = releaseElement.TryGetProperty("tag_name", out JsonElement tagEl) ? tagEl.GetString() : null;
            string? nameText = releaseElement.TryGetProperty("name", out JsonElement nameEl) ? nameEl.GetString() : null;

            string versionText = TryNormalizeVersion(tagText)
                ?? TryNormalizeVersion(nameText)
                ?? throw new InvalidDataException("A release do GitHub não possui número de versão válido (ex.: v1.0.2).");

            SemanticVersion releaseVersion = SemanticVersion.Parse(versionText);
            DateTimeOffset publishedAt = releaseElement.TryGetProperty("published_at", out JsonElement pubEl) &&
                                         pubEl.ValueKind == JsonValueKind.String &&
                                         DateTimeOffset.TryParse(pubEl.GetString(), out DateTimeOffset parsedPub)
                ? parsedPub
                : _clock.UtcNow;

            string releaseNotes = releaseElement.TryGetProperty("body", out JsonElement bodyEl) &&
                                  bodyEl.ValueKind == JsonValueKind.String &&
                                  !string.IsNullOrWhiteSpace(bodyEl.GetString())
                ? bodyEl.GetString()!
                : $"Versão {releaseVersion} publicada no GitHub Releases.";

            if (releaseVersion.CompareTo(installed) <= 0 ||
                !releaseElement.TryGetProperty("assets", out JsonElement assetsEl) ||
                assetsEl.ValueKind != JsonValueKind.Array)
            {
                return new UpdateManifestDocument(1, "stable", releaseVersion.ToString(), null, publishedAt, releaseNotes, []);
            }

            var rawAssets = new List<(string Name, long Size, string DownloadUrl, string? Digest)>();
            var sidecarShaUrls = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            foreach (JsonElement assetEl in assetsEl.EnumerateArray())
            {
                string? name = assetEl.TryGetProperty("name", out JsonElement nEl) ? nEl.GetString() : null;
                string? url = assetEl.TryGetProperty("browser_download_url", out JsonElement uEl) ? uEl.GetString() : null;
                long size = assetEl.TryGetProperty("size", out JsonElement sEl) && sEl.TryGetInt64(out long sVal) ? sVal : 0;
                string? digest = assetEl.TryGetProperty("digest", out JsonElement dEl) ? dEl.GetString() : null;

                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(url))
                {
                    continue;
                }

                if (name.EndsWith(".sha256", StringComparison.OrdinalIgnoreCase))
                {
                    sidecarShaUrls[name] = url;
                    continue;
                }

                rawAssets.Add((name, size, url, digest));
            }

            // Prefer official versioned/signed packages over generic legacy APK filenames
            rawAssets.Sort((a, b) =>
            {
                int Score(string fileName) =>
                    (fileName.StartsWith("FoxyNotes-", StringComparison.OrdinalIgnoreCase) ? 0 : 1) +
                    (fileName.Contains("unsigned", StringComparison.OrdinalIgnoreCase) ? 2 : 0);
                int cmp = Score(a.Name).CompareTo(Score(b.Name));
                return cmp != 0 ? cmp : StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name);
            });

            var packages = new List<UpdatePackageAsset>();
            foreach ((string name, long size, string url, string? digest) in rawAssets)
            {
                (UpdatePlatformKind assetPlatform, UpdatePackageFormat format, string assetArch)? descriptor =
                    UpdateManifestBuilder.InferAssetDescriptor(name);
                if (descriptor is null)
                {
                    continue;
                }

                string? sha256 = ExtractSha256Hex(digest);
                if (sha256 is null && sidecarShaUrls.TryGetValue($"{name}.sha256", out string? shaUrl))
                {
                    sha256 = await FetchSha256SidecarAsync(shaUrl, ct).ConfigureAwait(false);
                }

                if (string.IsNullOrWhiteSpace(sha256))
                {
                    continue;
                }

                packages.Add(new UpdatePackageAsset(
                    descriptor.Value.assetPlatform,
                    descriptor.Value.assetArch,
                    descriptor.Value.format,
                    url,
                    name,
                    size,
                    sha256));
            }

            return new UpdateManifestDocument(
                SchemaVersion: 1,
                Channel: "stable",
                LatestVersion: releaseVersion.ToString(),
                MinimumSupportedVersion: null,
                PublishedAt: publishedAt,
                ReleaseNotes: releaseNotes,
                Packages: packages);
        }
        finally
        {
            listFallbackResponse?.Dispose();
        }
    }

    private async Task<string?> FetchSha256SidecarAsync(string shaUrl, CancellationToken ct)
    {
        try
        {
            Uri uri = ValidateEndpointUri(shaUrl);
            using HttpResponseMessage resp = await SendGetWithValidatedRedirectsAsync(uri, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                return null;
            }

            byte[] bytes = await ReadBoundedBytesAsync(resp.Content, MaxShaSidecarBytes, ct).ConfigureAwait(false);
            return ExtractSha256Hex(System.Text.Encoding.UTF8.GetString(bytes));
        }
        catch
        {
            return null;
        }
    }

    private static JsonElement? SelectReleaseJsonElement(JsonElement root)
    {
        if (root.ValueKind == JsonValueKind.Object)
        {
            bool isDraft = root.TryGetProperty("draft", out JsonElement draftEl) && draftEl.ValueKind == JsonValueKind.True;
            return isDraft ? null : root;
        }

        if (root.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        JsonElement? bestElement = null;
        SemanticVersion bestVersion = default;

        foreach (JsonElement item in root.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            bool isDraft = item.TryGetProperty("draft", out JsonElement dEl) && dEl.ValueKind == JsonValueKind.True;
            if (isDraft)
            {
                continue;
            }

            string? tag = item.TryGetProperty("tag_name", out JsonElement tEl) ? tEl.GetString() : null;
            string? name = item.TryGetProperty("name", out JsonElement nEl) ? nEl.GetString() : null;
            string? normalized = TryNormalizeVersion(tag) ?? TryNormalizeVersion(name);
            if (normalized is null || !SemanticVersion.TryParse(normalized, out SemanticVersion ver))
            {
                continue;
            }

            if (bestElement is null || ver.CompareTo(bestVersion) > 0)
            {
                bestElement = item;
                bestVersion = ver;
            }
        }

        return bestElement;
    }

    internal static bool IsGitHubApiReleasesUri(Uri uri) =>
        string.Equals(uri.Host, "api.github.com", StringComparison.OrdinalIgnoreCase) &&
        uri.AbsolutePath.Contains("/releases", StringComparison.OrdinalIgnoreCase);

    internal static bool TryBuildGitHubApiReleasesUri(Uri uri, out Uri? apiUri)
    {
        apiUri = null;
        string[] segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);

        if (string.Equals(uri.Host, "api.github.com", StringComparison.OrdinalIgnoreCase))
        {
            if (segments.Length >= 4 &&
                string.Equals(segments[0], "repos", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(segments[3], "releases", StringComparison.OrdinalIgnoreCase))
            {
                apiUri = uri;
                return true;
            }

            return false;
        }

        if (!string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(uri.Host, "www.github.com", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // Patterns:
        // /{owner}/{repo}/releases/latest/download/manifest.json
        // /{owner}/{repo}/releases/download/{tag}/manifest.json
        // /{owner}/{repo}/releases/tag/{tag}
        // /{owner}/{repo}/releases/latest  or  /{owner}/{repo}/releases
        if (segments.Length >= 3 &&
            string.Equals(segments[2], "releases", StringComparison.OrdinalIgnoreCase))
        {
            string owner = segments[0];
            string repo = segments[1];

            if (segments.Length >= 5 &&
                (string.Equals(segments[3], "download", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(segments[3], "tag", StringComparison.OrdinalIgnoreCase)))
            {
                string tag = Uri.EscapeDataString(segments[4]);
                apiUri = new Uri($"https://api.github.com/repos/{owner}/{repo}/releases/tags/{tag}");
                return true;
            }

            apiUri = new Uri($"https://api.github.com/repos/{owner}/{repo}/releases/latest");
            return true;
        }

        return false;
    }

    private static ReadOnlySpan<byte> StripUtf8Bom(byte[] bytes) =>
        bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF
            ? bytes.AsSpan(3)
            : bytes.AsSpan();

    private static string? TryNormalizeVersion(string? raw) =>
        SemanticVersion.TryParse(raw, out SemanticVersion ver) ? ver.ToString() : null;

    private static string? ExtractSha256Hex(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        string trimmed = raw.Trim();
        if (trimmed.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed["sha256:".Length..].Trim();
        }

        int spaceIndex = trimmed.IndexOfAny([' ', '\t', '\r', '\n']);
        string token = spaceIndex > 0 ? trimmed[..spaceIndex] : trimmed;
        if (token.Length != 64)
        {
            return null;
        }

        foreach (char c in token)
        {
            if (!Uri.IsHexDigit(c))
            {
                return null;
            }
        }

        return token.ToLowerInvariant();
    }

    private async Task<HttpResponseMessage> SendGetWithValidatedRedirectsAsync(
        Uri initialUri,
        CancellationToken ct = default,
        bool isGitHubApi = false)
    {
        const int maxRedirects = 5;
        Uri currentUri = initialUri;

        for (int hop = 0; hop <= maxRedirects; hop++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, currentUri);
            if (!request.Headers.UserAgent.Any())
            {
                request.Headers.UserAgent.ParseAdd("FoxyNotes-Updater/1.0.3.4");
            }

            if (isGitHubApi || IsGitHubApiReleasesUri(currentUri))
            {
                request.Headers.Accept.ParseAdd("application/vnd.github+json");
            }

            using var headerTimeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            headerTimeoutCts.CancelAfter(TimeSpan.FromSeconds(45));

            HttpResponseMessage response;
            try
            {
                response = await _httpClient
                    .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, headerTimeoutCts.Token)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new DomainException("Tempo limite esgotado ao conectar ao servidor de atualizações.");
            }

            int status = (int)response.StatusCode;
            if (status is 301 or 302 or 303 or 307 or 308 && response.Headers.Location is not null)
            {
                Uri nextUri = response.Headers.Location.IsAbsoluteUri
                    ? response.Headers.Location
                    : new Uri(currentUri, response.Headers.Location);

                response.Dispose();
                ValidateEndpointUri(nextUri.ToString());
                currentUri = nextUri;
                continue;
            }

            return response;
        }

        throw new DomainException("Muitos redirecionamentos ao consultar o servidor de atualizações.");
    }

    private Uri ValidateEndpointUri(string rawUrl)
    {
        if (!Uri.TryCreate(rawUrl, UriKind.Absolute, out Uri? uri))
        {
            throw new DomainException("URL de atualização inválida.");
        }

        if (uri.Scheme == Uri.UriSchemeHttps)
        {
            return uri;
        }

        if (_options.AllowInsecureLoopbackHttpForTesting &&
            uri.Scheme == Uri.UriSchemeHttp &&
            uri.IsLoopback)
        {
            return uri;
        }

        throw new DomainException("Por segurança, apenas URLs HTTPS são permitidas para atualizações.");
    }

    private (UpdatePlatformKind Platform, string Arch) DetectCurrentRuntimeTarget()
    {
        UpdatePlatformKind platform = _options.SimulatedPlatformOverride ?? (
            OperatingSystem.IsAndroid() ? UpdatePlatformKind.Android :
            OperatingSystem.IsLinux() ? UpdatePlatformKind.Linux :
            UpdatePlatformKind.Windows);

        string arch = _options.SimulatedArchitectureOverride ?? RuntimeInformation.OSArchitecture switch
        {
            Architecture.Arm64 => "arm64",
            Architecture.X64 => "x64",
            Architecture.X86 => "x86",
            _ => "any"
        };

        return (platform, arch);
    }

    private static UpdatePackageAsset? SelectPackageAsset(
        IReadOnlyList<UpdatePackageAsset> assets,
        UpdatePlatformKind platform,
        string architecture)
    {
        List<UpdatePackageAsset> forPlatform = assets
            .Where(a => a.Platform == platform)
            .ToList();

        if (forPlatform.Count == 0)
        {
            return null;
        }

        return forPlatform.FirstOrDefault(a => string.Equals(a.Architecture, architecture, StringComparison.OrdinalIgnoreCase))
            ?? forPlatform.FirstOrDefault(a => string.Equals(a.Architecture, "any", StringComparison.OrdinalIgnoreCase));
    }

    private static async Task<byte[]> ReadBoundedBytesAsync(HttpContent content, long maxBytes, CancellationToken ct)
    {
        await using Stream stream = await content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var ms = new MemoryStream();
        byte[] buffer = new byte[16384];
        long total = 0;

        while (true)
        {
            int read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            total += read;
            if (total > maxBytes)
            {
                throw new DomainException("Resposta do servidor de atualizações excede o limite de segurança.");
            }

            ms.Write(buffer, 0, read);
        }

        return ms.ToArray();
    }

    private static void TryDeleteFileQuietly(string? path)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
        }
    }

    private static HttpClient CreateDefaultHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            AllowAutoRedirect = false
        };

        var client = new HttpClient(handler, disposeHandler: true)
        {
            // Individual header (45s) and stalled-chunk (90s) timeouts are enforced via CancellationTokenSource
            // so large 85 MB+ APK downloads over slower mobile connections do not time out globally.
            Timeout = Timeout.InfiniteTimeSpan
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("FoxyNotes-Updater/1.0.3.4");
        return client;
    }
}
