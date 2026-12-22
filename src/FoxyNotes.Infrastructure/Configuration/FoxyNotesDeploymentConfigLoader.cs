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
    private const string GoogleClientSecretFileName = "client_secret.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public static (AppUpdateOptions UpdateOptions, CloudOAuthOptions OAuthOptions) Load(string? baseDirectory = null)
    {
        string effectiveBaseDir = baseDirectory ?? AppContext.BaseDirectory;
        DeploymentFileModel? fileConfig = TryLoadFromDisk(effectiveBaseDir);
        (string? googleSecretFileId, string? googleSecretFileSecret) = TryLoadGoogleClientSecretFile(effectiveBaseDir);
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
                googleSecretFileId,
                meta.GetValueOrDefault("FoxyNotes.GoogleClientId")),
            GoogleClientSecret = FirstNonEmpty(
                fileConfig?.OAuth?.GoogleClientSecret,
                googleSecretFileSecret,
                meta.GetValueOrDefault("FoxyNotes.GoogleClientSecret"))
        };

        return (updateOptions, oauthOptions);
    }

    public static (string? ClientId, string? ClientSecret) TryParseGoogleOAuthJson(string? json) =>
        GoogleOAuthConfigParser.TryParse(json);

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
            DeploymentFileModel? parsed = JsonSerializer.Deserialize<DeploymentFileModel>(json, JsonOptions);
            if (!string.IsNullOrWhiteSpace(parsed?.OAuth?.GoogleClientId))
            {
                return parsed;
            }

            (string? clientId, string? clientSecret) = GoogleOAuthConfigParser.TryParse(json);
            if (!string.IsNullOrWhiteSpace(clientId))
            {
                return new DeploymentFileModel
                {
                    UpdateManifestUrl = parsed?.UpdateManifestUrl,
                    OAuth = new OAuthSectionModel
                    {
                        GoogleClientId = clientId,
                        GoogleClientSecret = clientSecret
                    }
                };
            }

            return parsed;
        }
        catch
        {
            return null;
        }
    }

    private static (string? ClientId, string? ClientSecret) TryLoadGoogleClientSecretFile(string baseDir)
    {
        try
        {
            string direct = Path.Combine(baseDir, GoogleClientSecretFileName);
            if (File.Exists(direct))
            {
                return GoogleOAuthConfigParser.TryParse(File.ReadAllText(direct));
            }

            string? wildcard = Directory.EnumerateFiles(baseDir, "client_secret*.json").FirstOrDefault();
            return wildcard is not null ? GoogleOAuthConfigParser.TryParse(File.ReadAllText(wildcard)) : (null, null);
        }
        catch
        {
            return (null, null);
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
