using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Platform.Storage;

namespace FoxyNotes.UI.Services;

public sealed class AvaloniaFileLauncher : IFileLauncher
{
    private Func<TopLevel?>? _topLevelProvider;

    public void AttachTopLevelProvider(Func<TopLevel?> provider) =>
        _topLevelProvider = provider;

    public async Task<bool> OpenLocalFileAsync(string localFilePath, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(localFilePath) || !File.Exists(localFilePath))
        {
            return false;
        }

        TopLevel? topLevel = _topLevelProvider?.Invoke();
        if (topLevel is not null)
        {
            IStorageFile? storageFile = await topLevel.StorageProvider.TryGetFileFromPathAsync(new Uri(localFilePath));
            if (storageFile is not null)
            {
                return await topLevel.Launcher.LaunchFileAsync(storageFile);
            }
        }

        if (OperatingSystem.IsWindows() || OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        {
            Process.Start(new ProcessStartInfo(localFilePath) { UseShellExecute = true });
            return true;
        }

        return false;
    }
}
