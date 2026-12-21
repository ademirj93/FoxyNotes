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
            return new SemanticVersion(asmVer.Major, asmVer.Minor, Math.Max(0, asmVer.Build)).ToString();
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

        using HttpResponseMessage response = await SendGetWithValidatedRedirectsAsync(manifestUri, ct)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        if (response.Content.Headers.ContentLength is > MaxManifestBytes)
        {
            throw new DomainException("O manifesto de atualização excede o tamanho máximo permitido.");
        }

        byte[] jsonBytes = await ReadBoundedBytesAsync(response.Content, MaxManifestBytes, ct).ConfigureAwait(false);
        UpdateManifestDocument manifest = JsonSerializer.Deserialize<UpdateManifestDocument>(jsonBytes, JsonOptions)
            ?? throw new InvalidDataException("Manifesto de atualização vazio ou inválido.");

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

        (UpdatePlatformKind platform, string arch) = DetectCurrentRuntimeTarget();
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
                    int read = await networkStream.ReadAsync(buffer, ct).ConfigureAwait(false);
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

    private async Task<HttpResponseMessage> SendGetWithValidatedRedirectsAsync(Uri initialUri, CancellationToken ct)
    {
        const int maxRedirects = 5;
        Uri currentUri = initialUri;

        for (int hop = 0; hop <= maxRedirects; hop++)
        {
            HttpResponseMessage response = await _httpClient
                .GetAsync(currentUri, HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(false);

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
            Timeout = TimeSpan.FromSeconds(45)
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("FoxyNotes-Updater/0.7.0");
        return client;
    }
}
