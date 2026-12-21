using FoxyNotes.Application.Models;

namespace FoxyNotes.Application.Services;

public interface IUpdateService
{
    string GetInstalledVersion();

    Task<string?> GetManifestUrlAsync(CancellationToken ct = default);
    Task SetManifestUrlAsync(string? manifestUrl, CancellationToken ct = default);

    Task<bool> GetAutoCheckEnabledAsync(CancellationToken ct = default);
    Task SetAutoCheckEnabledAsync(bool enabled, CancellationToken ct = default);

    Task<UpdateCheckResultDto> CheckForUpdatesAsync(CancellationToken ct = default);

    Task<DownloadedUpdatePackageDto> DownloadAndVerifyPackageAsync(
        AvailableUpdateInfoDto update,
        IProgress<UpdateDownloadProgress>? progress = null,
        CancellationToken ct = default);

    Task<UpdateInstallLaunchResultDto> ApplyDownloadedUpdateAsync(
        DownloadedUpdatePackageDto downloadedPackage,
        CancellationToken ct = default);

    void DiscardStagedUpdate(DownloadedUpdatePackageDto? downloadedPackage);
}
