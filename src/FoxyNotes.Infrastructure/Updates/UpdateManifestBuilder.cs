using System.Text.Json;
using System.Text.Json.Serialization;
using FoxyNotes.Application.Models;

namespace FoxyNotes.Infrastructure.Updates;

public static class UpdateManifestBuilder
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    public static async Task<UpdateManifestDocument> BuildFromDirectoryAsync(
        string releaseDirectory,
        string version,
        string baseDownloadUrl,
        string releaseNotes,
        DateTimeOffset publishedAt,
        string channel = "stable",
        string? playStoreUrl = null,
        CancellationToken ct = default)
    {
        if (!Directory.Exists(releaseDirectory))
        {
            throw new DirectoryNotFoundException($"Diretório de artefatos não encontrado: '{releaseDirectory}'.");
        }

        _ = SemanticVersion.Parse(version);
        string normalizedBaseUrl = baseDownloadUrl.TrimEnd('/');
        var packages = new List<UpdatePackageAsset>();

        foreach (string file in Directory.EnumerateFiles(releaseDirectory).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            string fileName = Path.GetFileName(file);
            if (string.Equals(fileName, "manifest.json", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            (UpdatePlatformKind platform, UpdatePackageFormat format, string arch)? descriptor =
                InferAssetDescriptor(fileName);
            if (descriptor is null)
            {
                continue;
            }

            long size = new FileInfo(file).Length;
            string sha256 = await PackageIntegrityAndSignatureVerifier
                .ComputeFileSha256HexAsync(file, ct)
                .ConfigureAwait(false);

            packages.Add(new UpdatePackageAsset(
                descriptor.Value.platform,
                descriptor.Value.arch,
                descriptor.Value.format,
                $"{normalizedBaseUrl}/{Uri.EscapeDataString(fileName)}",
                fileName,
                size,
                sha256));
        }

        if (!string.IsNullOrWhiteSpace(playStoreUrl) &&
            packages.All(p => p.PackageFormat != UpdatePackageFormat.GooglePlayStore))
        {
            packages.Add(new UpdatePackageAsset(
                UpdatePlatformKind.Android,
                "any",
                UpdatePackageFormat.GooglePlayStore,
                playStoreUrl.Trim(),
                "GooglePlayStore",
                0,
                string.Empty));
        }

        return new UpdateManifestDocument(
            SchemaVersion: 1,
            Channel: channel,
            LatestVersion: version,
            MinimumSupportedVersion: null,
            PublishedAt: publishedAt,
            ReleaseNotes: releaseNotes,
            Packages: packages);
    }

    public static string SerializeManifest(UpdateManifestDocument document) =>
        JsonSerializer.Serialize(document, JsonOptions);

    internal static (UpdatePlatformKind Platform, UpdatePackageFormat Format, string Arch)? InferAssetDescriptor(string fileName)
    {
        string lower = fileName.ToLowerInvariant();
        string arch = lower.Contains("arm64", StringComparison.Ordinal) || lower.Contains("aarch64", StringComparison.Ordinal)
            ? "arm64"
            : "x64";

        if (lower.EndsWith(".exe", StringComparison.Ordinal))
        {
            return (UpdatePlatformKind.Windows, UpdatePackageFormat.WindowsInstallerExe, arch);
        }

        if (lower.EndsWith(".msi", StringComparison.Ordinal))
        {
            return (UpdatePlatformKind.Windows, UpdatePackageFormat.WindowsMsi, arch);
        }

        if (lower.EndsWith(".msix", StringComparison.Ordinal))
        {
            return (UpdatePlatformKind.Windows, UpdatePackageFormat.WindowsMsix, arch);
        }

        if (lower.EndsWith(".appimage", StringComparison.Ordinal))
        {
            return (UpdatePlatformKind.Linux, UpdatePackageFormat.LinuxAppImage, arch);
        }

        if (lower.EndsWith(".apk", StringComparison.Ordinal))
        {
            return (UpdatePlatformKind.Android, UpdatePackageFormat.AndroidApk, "any");
        }

        return null;
    }
}
