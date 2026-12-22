using System.Reflection;
using System.Text.Json;
using FoxyNotes.Application.Models;
using FoxyNotes.Infrastructure.Updates;

namespace FoxyNotes.Infrastructure.Configuration;

public static class FoxyNotesDeploymentConfigLoader
{
    public const string OfficialGitHubUpdateManifestUrl =
        "https://github.com/ademirj93/FoxyNotes/releases/latest/download/manifest.json";

    private const string ConfigFileName = "foxynotes.config.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public static (AppUpdateOptions UpdateOptions, CloudOAuthOptions OAuthOptions) Load(string? baseDirectory = null)
    {
        DeploymentFileModel? fileConfig = TryLoadFromDisk(baseDirectory ?? AppContext.BaseDirectory);
        Dictionary<string, string> meta = ReadEntryAssemblyMetadata();

        var updateOptions = new AppUpdateOptions
        {
            DefaultManifestUrl = FirstNonEmpty(
                fileConfig?.UpdateManifestUrl,
                meta.GetValueOrDefault("FoxyNotes.UpdateManifestUrl"),
                OfficialGitHubUpdateManifestUrl)
        };

        var oauthOptions = new CloudOAuthOptions
        {
            GoogleClientId = FirstNonEmpty(
                fileConfig?.OAuth?.GoogleClientId,
                meta.GetValueOrDefault("FoxyNotes.GoogleClientId")),
            GoogleClientSecret = FirstNonEmpty(
                fileConfig?.OAuth?.GoogleClientSecret,
                meta.GetValueOrDefault("FoxyNotes.GoogleClientSecret"))
        };

        return (updateOptions, oauthOptions);
    }

    private static DeploymentFileModel? TryLoadFromDisk(string baseDir)
    {
        try
        {
            string fullPath = Path.Combine(baseDir, ConfigFileName);
            if (!File.Exists(fullPath))
            {
                return null;
            }

            string json = File.ReadAllText(fullPath);
            return JsonSerializer.Deserialize<DeploymentFileModel>(json, JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    private static Dictionary<string, string> ReadEntryAssemblyMetadata()
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        Assembly? entry = Assembly.GetEntryAssembly();
        if (entry is null)
        {
            return result;
        }

        foreach (AssemblyMetadataAttribute attr in entry.GetCustomAttributes<AssemblyMetadataAttribute>())
        {
            if (!string.IsNullOrWhiteSpace(attr.Key) && !string.IsNullOrWhiteSpace(attr.Value))
            {
                result[attr.Key] = attr.Value.Trim();
            }
        }

        return result;
    }

    private static string? FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim();

    private sealed class DeploymentFileModel
    {
        public string? UpdateManifestUrl { get; set; }
        public OAuthSectionModel? OAuth { get; set; }
    }

    private sealed class OAuthSectionModel
    {
        public string? GoogleClientId { get; set; }
        public string? GoogleClientSecret { get; set; }
    }
}
