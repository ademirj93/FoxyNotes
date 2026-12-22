using FoxyNotes.Domain.Common;

namespace FoxyNotes.CloudProviders;

internal static class CloudPathHelper
{
    public const string WorkspaceRootFolder = "FoxyNotes Files";

    public static readonly IReadOnlyList<string> StandardDirectories =
    [
        "database",
        "notebooks",
        "notes",
        "attachments",
        "attachments/images",
        "attachments/files",
        "backups",
        "sync"
    ];

    public static string NormalizeRelativePath(string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            throw new DomainException("Caminho remoto inválido.");
        }

        string normalized = relativePath.Replace('\\', '/').Trim('/');
        string[] segments = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0 || segments.Any(s => s is "." or ".."))
        {
            throw new DomainException($"Caminho remoto inseguro: '{relativePath}'.");
        }

        return string.Join('/', segments);
    }

    public static string[] SplitSegments(string relativePath) =>
        NormalizeRelativePath(relativePath).Split('/', StringSplitOptions.RemoveEmptyEntries);
}
