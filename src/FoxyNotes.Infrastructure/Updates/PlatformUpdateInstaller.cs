using System.Diagnostics;
using System.Runtime.Versioning;
using FoxyNotes.Application.Models;
using FoxyNotes.Domain.Common;

namespace FoxyNotes.Infrastructure.Updates;

internal static class PlatformUpdateInstaller
{
    public static async Task<UpdateInstallLaunchResultDto> LaunchOrPrepareInstallAsync(
        DownloadedUpdatePackageDto package,
        string backupDirectory,
        AppUpdateOptions options,
        CancellationToken ct)
    {
        switch (package.Asset.PackageFormat)
        {
            case UpdatePackageFormat.WindowsInstallerExe:
            case UpdatePackageFormat.WindowsMsi:
            case UpdatePackageFormat.WindowsMsix:
                return LaunchWindowsUpdate(package, backupDirectory, options);

            case UpdatePackageFormat.LinuxAppImage:
                return await PrepareAndLaunchLinuxAppImageAsync(package, backupDirectory, options, ct)
                    .ConfigureAwait(false);

            case UpdatePackageFormat.GooglePlayStore:
                return new UpdateInstallLaunchResultDto(
                    LaunchedSuccessfully: true,
                    RequiresAppExit: false,
                    ExternalStoreUri: package.Asset.DownloadUrl,
                    StagedPackagePath: null,
                    SafetyBackupDirectory: backupDirectory,
                    StatusMessage: "Redirecionando para a Google Play Store para atualizar com segurança mantendo seus dados.");

            case UpdatePackageFormat.AndroidApk:
                return new UpdateInstallLaunchResultDto(
                    LaunchedSuccessfully: true,
                    RequiresAppExit: false,
                    ExternalStoreUri: null,
                    StagedPackagePath: package.LocalFilePath,
                    SafetyBackupDirectory: backupDirectory,
                    StatusMessage: $"APK validado em '{package.LocalFilePath}'. Confirme a instalação no sistema Android.");

            default:
                throw new DomainException($"Formato de atualização '{package.Asset.PackageFormat}' não suportado.");
        }
    }

    public static string BuildLinuxAppImageSwapScript() =>
        """
        #!/usr/bin/env sh
        set -eu
        APP_PID="$1"
        STAGED_FILE="$2"
        TARGET_FILE="$3"
        BACKUP_FILE="${TARGET_FILE}.bak"

        while kill -0 "$APP_PID" 2>/dev/null; do
          sleep 0.2
        done

        if [ -f "$TARGET_FILE" ]; then
          cp -f "$TARGET_FILE" "$BACKUP_FILE"
        fi

        rollback() {
          if [ -f "$BACKUP_FILE" ]; then
            mv -f "$BACKUP_FILE" "$TARGET_FILE" || cp -f "$BACKUP_FILE" "$TARGET_FILE"
            chmod +x "$TARGET_FILE" || true
          fi
        }

        if mv -f "$STAGED_FILE" "$TARGET_FILE" 2>/dev/null; then
          chmod +x "$TARGET_FILE"
        elif cp -f "$STAGED_FILE" "$TARGET_FILE"; then
          chmod +x "$TARGET_FILE"
          rm -f "$STAGED_FILE" || true
        else
          rollback
          exit 1
        fi

        rm -f "$BACKUP_FILE" || true
        nohup "$TARGET_FILE" >/dev/null 2>&1 &
        rm -f "$0" || true
        """.Replace("\r\n", "\n", StringComparison.Ordinal);

    private static UpdateInstallLaunchResultDto LaunchWindowsUpdate(
        DownloadedUpdatePackageDto package,
        string backupDirectory,
        AppUpdateOptions options)
    {
        if (!File.Exists(package.LocalFilePath))
        {
            throw new FileNotFoundException("Pacote de atualização baixado não foi encontrado.", package.LocalFilePath);
        }

        if (!options.DisableExternalProcessLaunchForTesting)
        {
            ProcessStartInfo startInfo = package.Asset.PackageFormat == UpdatePackageFormat.WindowsMsi
                ? new ProcessStartInfo("msiexec.exe")
                {
                    UseShellExecute = true,
                    ArgumentList = { "/i", package.LocalFilePath }
                }
                : new ProcessStartInfo(package.LocalFilePath)
                {
                    UseShellExecute = true
                };

            Process.Start(startInfo);
        }

        return new UpdateInstallLaunchResultDto(
            LaunchedSuccessfully: true,
            RequiresAppExit: true,
            ExternalStoreUri: null,
            StagedPackagePath: package.LocalFilePath,
            SafetyBackupDirectory: backupDirectory,
            StatusMessage: "Backup concluído e instalador iniciado. O FoxyNotes será encerrado para concluir a atualização.");
    }

    private static async Task<UpdateInstallLaunchResultDto> PrepareAndLaunchLinuxAppImageAsync(
        DownloadedUpdatePackageDto package,
        string backupDirectory,
        AppUpdateOptions options,
        CancellationToken ct)
    {
        if (!File.Exists(package.LocalFilePath))
        {
            throw new FileNotFoundException("AppImage baixado não foi encontrado.", package.LocalFilePath);
        }

        if (OperatingSystem.IsLinux())
        {
            SetLinuxExecutableMode(package.LocalFilePath);
        }

        string? currentAppImage = Environment.GetEnvironmentVariable("APPIMAGE");
        if (string.IsNullOrWhiteSpace(currentAppImage) || !File.Exists(currentAppImage))
        {
            return new UpdateInstallLaunchResultDto(
                LaunchedSuccessfully: true,
                RequiresAppExit: false,
                ExternalStoreUri: null,
                StagedPackagePath: package.LocalFilePath,
                SafetyBackupDirectory: backupDirectory,
                StatusMessage: $"AppImage validado e marcado como executável em '{package.LocalFilePath}'.");
        }

        string scriptPath = Path.Combine(
            Path.GetDirectoryName(package.LocalFilePath)!,
            $"apply-update-{Environment.ProcessId}.sh");

        await File.WriteAllTextAsync(scriptPath, BuildLinuxAppImageSwapScript(), ct).ConfigureAwait(false);

        if (OperatingSystem.IsLinux())
        {
            SetLinuxExecutableMode(scriptPath);
        }

        if (!options.DisableExternalProcessLaunchForTesting)
        {
            var psi = new ProcessStartInfo("/bin/sh")
            {
                UseShellExecute = false,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add(scriptPath);
            psi.ArgumentList.Add(Environment.ProcessId.ToString());
            psi.ArgumentList.Add(package.LocalFilePath);
            psi.ArgumentList.Add(currentAppImage);
            Process.Start(psi);
        }

        return new UpdateInstallLaunchResultDto(
            LaunchedSuccessfully: true,
            RequiresAppExit: true,
            ExternalStoreUri: null,
            StagedPackagePath: package.LocalFilePath,
            SafetyBackupDirectory: backupDirectory,
            StatusMessage: "Backup criado e substituição segura do AppImage preparada. O FoxyNotes será reiniciado.");
    }

    [SupportedOSPlatform("linux")]
    private static void SetLinuxExecutableMode(string filePath)
    {
        File.SetUnixFileMode(
            filePath,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
            UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
            UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
    }
}
