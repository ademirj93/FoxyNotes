using FoxyNotes.Application.Abstractions;

namespace FoxyNotes.Infrastructure.Storage;

public sealed class LocalStorageOptions
{
    public string? CustomRootDirectory { get; init; }
}

public sealed class LocalStoragePathProvider : IStoragePathProvider
{
    private const string AppFolderName = "FoxyNotes";

    public LocalStoragePathProvider(LocalStorageOptions? options = null)
    {
        DataRootDirectory = !string.IsNullOrWhiteSpace(options?.CustomRootDirectory)
            ? Path.GetFullPath(options.CustomRootDirectory)
            : ResolveDefaultRootDirectory();

        DatabaseFilePath = Path.Combine(DataRootDirectory, "data", "foxynotes.db");
        AttachmentsDirectory = Path.Combine(DataRootDirectory, "attachments");
        BackupsDirectory = Path.Combine(DataRootDirectory, "backups");
    }

    public string DataRootDirectory { get; }
    public string DatabaseFilePath { get; }
    public string AttachmentsDirectory { get; }
    public string BackupsDirectory { get; }

    public void EnsureDirectoriesCreated()
    {
        Directory.CreateDirectory(DataRootDirectory);
        Directory.CreateDirectory(Path.GetDirectoryName(DatabaseFilePath)!);
        Directory.CreateDirectory(Path.Combine(AttachmentsDirectory, "images"));
        Directory.CreateDirectory(Path.Combine(AttachmentsDirectory, "files"));
        Directory.CreateDirectory(BackupsDirectory);
    }

    public long CalculateLocalStorageBytes()
    {
        if (!Directory.Exists(DataRootDirectory))
        {
            return 0;
        }

        long total = 0;
        var directoryInfo = new DirectoryInfo(DataRootDirectory);
        foreach (FileInfo file in directoryInfo.EnumerateFiles("*", SearchOption.AllDirectories))
        {
            total += file.Length;
        }

        return total;
    }

    private static string ResolveDefaultRootDirectory()
    {
        if (OperatingSystem.IsLinux())
        {
            string? xdgDataHome = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
            if (!string.IsNullOrWhiteSpace(xdgDataHome))
            {
                return Path.Combine(xdgDataHome, AppFolderName);
            }

            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.Combine(home, ".local", "share", AppFolderName);
        }

        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(localAppData, AppFolderName);
    }
}
