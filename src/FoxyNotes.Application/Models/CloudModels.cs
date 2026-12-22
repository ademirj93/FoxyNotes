using System.Text.Json;

namespace FoxyNotes.Application.Models;

public enum CloudProviderKind
{
    None = 0,
    GoogleDrive = 1
}

public sealed record CloudAccountStatus(
    CloudProviderKind Provider,
    bool IsConnected,
    string? AccountEmail = null,
    string? DisplayName = null,
    DateTimeOffset? ConnectedAt = null);

public sealed record CloudRemoteFile(
    string RelativePath,
    string? RemoteId,
    string? ETagOrRev,
    long SizeBytes,
    DateTimeOffset? ModifiedAt);

public sealed record CloudUploadResult(
    string RelativePath,
    string? RemoteId,
    string? ETagOrRev,
    long SizeBytes);

public sealed class CloudOAuthOptions
{
    public string? GoogleClientId { get; set; }
    public string? GoogleClientSecret { get; set; }
}

public static class GoogleOAuthConfigParser
{
    public static (string? ClientId, string? ClientSecret) TryParse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return (null, null);
        }

        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return (null, null);
            }

            if (TryGetPropertyCaseInsensitive(root, "installed", out JsonElement installed) &&
                installed.ValueKind == JsonValueKind.Object)
            {
                return ExtractClientPair(installed, "client_id", "client_secret");
            }

            if (TryGetPropertyCaseInsensitive(root, "web", out JsonElement web) &&
                web.ValueKind == JsonValueKind.Object)
            {
                return ExtractClientPair(web, "client_id", "client_secret");
            }

            if (TryGetPropertyCaseInsensitive(root, "oauth", out JsonElement oauth) &&
                oauth.ValueKind == JsonValueKind.Object)
            {
                return ExtractClientPair(oauth, "googleClientId", "googleClientSecret");
            }

            (string? camelId, string? camelSecret) = ExtractClientPair(root, "googleClientId", "googleClientSecret");
            if (!string.IsNullOrWhiteSpace(camelId))
            {
                return (camelId, camelSecret);
            }

            return ExtractClientPair(root, "client_id", "client_secret");
        }
        catch
        {
            return (null, null);
        }
    }

    private static (string? ClientId, string? ClientSecret) ExtractClientPair(JsonElement obj, string idProp, string secretProp)
    {
        string? clientId = TryGetPropertyCaseInsensitive(obj, idProp, out JsonElement idEl) && idEl.ValueKind == JsonValueKind.String
            ? TrimOrNull(idEl.GetString())
            : null;
        string? clientSecret = TryGetPropertyCaseInsensitive(obj, secretProp, out JsonElement secEl) && secEl.ValueKind == JsonValueKind.String
            ? TrimOrNull(secEl.GetString())
            : null;
        return (clientId, clientSecret);
    }

    private static bool TryGetPropertyCaseInsensitive(JsonElement element, string propertyName, out JsonElement value)
    {
        foreach (JsonProperty prop in element.EnumerateObject())
        {
            if (string.Equals(prop.Name, propertyName, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    private static string? TrimOrNull(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
