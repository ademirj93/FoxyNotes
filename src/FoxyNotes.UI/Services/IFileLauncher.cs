namespace FoxyNotes.UI.Services;

public interface IFileLauncher
{
    Task<bool> OpenLocalFileAsync(string localFilePath, CancellationToken ct = default);
}
