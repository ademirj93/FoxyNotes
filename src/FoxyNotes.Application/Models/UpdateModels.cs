namespace FoxyNotes.Application.Models;

public enum UpdatePlatformKind
{
    Windows = 0,
    Linux = 1,
    Android = 2
}

public enum UpdatePackageFormat
{
    WindowsInstallerExe = 0,
    WindowsMsi = 1,
    WindowsMsix = 2,
    LinuxAppImage = 3,
    AndroidApk = 4,
    GooglePlayStore = 5
}

public enum SignatureVerificationStatus
{
    NotApplicable = 0,
    VerifiedTrusted = 1,
    UnsignedOrUnverified = 2,
    InvalidOrUntrusted = 3
}

public readonly record struct SemanticVersion(
    int Major,
    int Minor,
    int Patch,
    string? PreRelease = null,
    int Revision = 0) : IComparable<SemanticVersion>
{
    public static SemanticVersion Parse(string value)
    {
        if (!TryParse(value, out SemanticVersion parsed))
        {
            throw new FormatException($"Versão semântica inválida: '{value}'.");
        }

        return parsed;
    }

    public static bool TryParse(string? value, out SemanticVersion result)
    {
        result = default;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        string trimmed = value.Trim().TrimStart('v', 'V');

        // Strip +build metadata (ignored for SemVer 2.0 precedence)
        int plusIdx = trimmed.IndexOf('+', StringComparison.Ordinal);
        if (plusIdx >= 0)
        {
            trimmed = trimmed[..plusIdx];
        }

        string? preRelease = null;
        int dashIdx = trimmed.IndexOf('-', StringComparison.Ordinal);
        if (dashIdx >= 0)
        {
            preRelease = trimmed[(dashIdx + 1)..];
            trimmed = trimmed[..dashIdx];
            if (string.IsNullOrWhiteSpace(preRelease))
            {
                return false;
            }
        }

        string[] parts = trimmed.Split('.');
        if (parts.Length < 2 || parts.Length > 4)
        {
            return false;
        }

        if (!int.TryParse(parts[0], out int major) || major < 0 ||
            !int.TryParse(parts[1], out int minor) || minor < 0)
        {
            return false;
        }

        int patch = 0;
        if (parts.Length >= 3 && (!int.TryParse(parts[2], out patch) || patch < 0))
        {
            return false;
        }

        int revision = 0;
        if (parts.Length >= 4 && (!int.TryParse(parts[3], out revision) || revision < 0))
        {
            return false;
        }

        result = new SemanticVersion(major, minor, patch, preRelease, revision);
        return true;
    }

    public int CompareTo(SemanticVersion other)
    {
        int c = Major.CompareTo(other.Major);
        if (c != 0) return c;

        c = Minor.CompareTo(other.Minor);
        if (c != 0) return c;

        c = Patch.CompareTo(other.Patch);
        if (c != 0) return c;

        c = Revision.CompareTo(other.Revision);
        if (c != 0) return c;

        bool thisIsStable = string.IsNullOrEmpty(PreRelease);
        bool otherIsStable = string.IsNullOrEmpty(other.PreRelease);

        if (thisIsStable && otherIsStable) return 0;
        if (thisIsStable) return 1;
        if (otherIsStable) return -1;

        string[] aParts = PreRelease!.Split('.');
        string[] bParts = other.PreRelease!.Split('.');
        int count = Math.Min(aParts.Length, bParts.Length);

        for (int i = 0; i < count; i++)
        {
            bool aNum = int.TryParse(aParts[i], out int aInt);
            bool bNum = int.TryParse(bParts[i], out int bInt);

            if (aNum && bNum)
            {
                int nc = aInt.CompareTo(bInt);
                if (nc != 0) return nc;
            }
            else if (aNum != bNum)
            {
                return aNum ? -1 : 1;
            }
            else
            {
                int sc = string.Compare(aParts[i], bParts[i], StringComparison.OrdinalIgnoreCase);
                if (sc != 0) return sc;
            }
        }

        return aParts.Length.CompareTo(bParts.Length);
    }

    public override string ToString()
    {
        string core = Revision > 0
            ? $"{Major}.{Minor}.{Patch}.{Revision}"
            : $"{Major}.{Minor}.{Patch}";

        return string.IsNullOrEmpty(PreRelease)
            ? core
            : $"{core}-{PreRelease}";
    }
}

public sealed record UpdatePackageAsset(
    UpdatePlatformKind Platform,
    string Architecture,
    UpdatePackageFormat PackageFormat,
    string DownloadUrl,
    string FileName,
    long SizeBytes,
    string Sha256,
    bool SignatureRequired = false,
    string? ExpectedSignerThumbprint = null);

public sealed record UpdateManifestDocument(
    int SchemaVersion,
    string Channel,
    string LatestVersion,
    string? MinimumSupportedVersion,
    DateTimeOffset PublishedAt,
    string ReleaseNotes,
    IReadOnlyList<UpdatePackageAsset> Packages);

public sealed record AvailableUpdateInfoDto(
    string InstalledVersion,
    string LatestVersion,
    DateTimeOffset PublishedAt,
    string ReleaseNotes,
    UpdatePackageAsset Asset,
    UpdatePlatformKind CurrentPlatform,
    string CurrentArchitecture)
{
    public bool IsStoreRedirectOnly => Asset.PackageFormat == UpdatePackageFormat.GooglePlayStore;
}

public sealed record UpdateCheckResultDto(
    bool IsServerConfigured,
    bool IsUpdateAvailable,
    string InstalledVersion,
    AvailableUpdateInfoDto? AvailableUpdate,
    string StatusMessage);

public sealed record UpdateDownloadProgress(
    long BytesReceived,
    long? TotalBytes,
    double ProgressPercentage);

public sealed record DownloadedUpdatePackageDto(
    string Version,
    UpdatePackageAsset Asset,
    string LocalFilePath,
    string ActualSha256,
    SignatureVerificationStatus SignatureStatus,
    string SignatureSummary);

public sealed record UpdateInstallLaunchResultDto(
    bool LaunchedSuccessfully,
    bool RequiresAppExit,
    string? ExternalStoreUri,
    string? StagedPackagePath,
    string SafetyBackupDirectory,
    string StatusMessage);
