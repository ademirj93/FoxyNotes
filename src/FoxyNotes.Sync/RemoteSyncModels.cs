using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using FoxyNotes.Domain.Common;
using FoxyNotes.Domain.Documents;
using FoxyNotes.Domain.Entities;

namespace FoxyNotes.Sync;

internal static class RemoteSyncPaths
{
    public const string ManifestPath = "sync/manifest.json";
    public const string CatalogPath = "database/notes-data.json";
    public const string NotebooksDirectory = "notebooks";
    public const string NotesDirectory = "notes";

    public static string NotebookShardPath(Guid notebookId) => $"notebooks/{notebookId:D}.json";

    public static string NoteShardPath(Guid noteId) => $"notes/{noteId:D}.json";

    public static string AttachmentPath(AttachmentKind kind, string storedFileName) =>
        kind == AttachmentKind.Image
            ? $"attachments/images/{Path.GetFileName(storedFileName)}"
            : $"attachments/files/{Path.GetFileName(storedFileName)}";
}

internal static class SyncJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    public static readonly JsonSerializerOptions PrettyOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    public static byte[] SerializeUtf8<T>(T value) =>
        JsonSerializer.SerializeToUtf8Bytes(value, Options);

    public static byte[] SerializePrettyUtf8<T>(T value) =>
        JsonSerializer.SerializeToUtf8Bytes(value, PrettyOptions);

    public static string SerializeString<T>(T value) =>
        JsonSerializer.Serialize(value, Options);

    public static T? DeserializeUtf8<T>(byte[] utf8Bytes) =>
        JsonSerializer.Deserialize<T>(utf8Bytes, Options);

    public static T? DeserializeString<T>(string json) =>
        JsonSerializer.Deserialize<T>(json, Options);

    public static string ComputeSha256Hex(byte[] bytes) =>
        Convert.ToHexStringLower(SHA256.HashData(bytes));

    public static string ComputeSha256Hex(string text) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}

internal sealed record RemoteSyncManifest(
    int SchemaVersion,
    DateTimeOffset UpdatedAt,
    string DeviceId,
    string CatalogHash,
    DateTimeOffset CatalogUpdatedAt,
    Dictionary<string, RemoteNoteIndexEntry> Notes);

internal sealed record RemoteNoteIndexEntry(
    Guid NoteId,
    long Version,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? DeletedAt,
    string ContentHash,
    string RelativePath);

internal sealed record RemoteCatalogData(
    int SchemaVersion,
    DateTimeOffset UpdatedAt,
    string DeviceId,
    List<RemoteNotebookDto> Notebooks,
    List<RemoteTagDto> Tags,
    List<RemoteNoteTagDto> NoteTags,
    List<RemoteAttachmentDto> Attachments);

internal sealed record RemoteNotebookDto(
    Guid Id,
    string Name,
    string? Description,
    string IconKey,
    IconType IconType,
    string ColorHex,
    bool IsArchived,
    bool IsDefault,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? DeletedAt,
    long Version,
    string ContentHash)
{
    public static RemoteNotebookDto FromEntity(Notebook nb, long? versionOverride = null) => new(
        nb.Id,
        nb.Name,
        nb.Description,
        nb.IconKey,
        nb.IconType,
        nb.ColorHex,
        nb.IsArchived,
        nb.IsDefault,
        nb.CreatedAt,
        nb.UpdatedAt,
        nb.DeletedAt,
        versionOverride ?? nb.Version,
        nb.ComputeHash());
}

internal sealed record RemoteTagDto(
    Guid Id,
    string Name,
    string ColorHex,
    string IconKey,
    IconType IconType,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? DeletedAt,
    long Version,
    string ContentHash)
{
    public static RemoteTagDto FromEntity(Tag tag, long? versionOverride = null) => new(
        tag.Id,
        tag.Name,
        tag.ColorHex,
        tag.IconKey,
        tag.IconType,
        tag.CreatedAt,
        tag.UpdatedAt,
        tag.DeletedAt,
        versionOverride ?? tag.Version,
        tag.ComputeHash());
}

internal sealed record RemoteNoteTagDto(
    Guid Id,
    Guid NoteId,
    Guid TagId,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? DeletedAt,
    long Version,
    string ContentHash)
{
    public static RemoteNoteTagDto FromEntity(NoteTag link, long? versionOverride = null) => new(
        link.Id,
        link.NoteId,
        link.TagId,
        link.CreatedAt,
        link.UpdatedAt,
        link.DeletedAt,
        versionOverride ?? link.Version,
        link.ComputeHash());
}

internal sealed record RemoteAttachmentDto(
    Guid Id,
    Guid NoteId,
    string OriginalFileName,
    string StoredFileName,
    string ContentType,
    long SizeBytes,
    string Sha256Hash,
    AttachmentKind Kind,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? DeletedAt,
    long Version,
    string ContentHash)
{
    public static RemoteAttachmentDto FromEntity(Attachment att, long? versionOverride = null) => new(
        att.Id,
        att.NoteId,
        att.OriginalFileName,
        att.StoredFileName,
        att.ContentType,
        att.SizeBytes,
        att.Sha256Hash,
        att.Kind,
        att.CreatedAt,
        att.UpdatedAt,
        att.DeletedAt,
        versionOverride ?? att.Version,
        att.ComputeHash());
}

internal sealed record RemoteNotePayload(
    Guid Id,
    Guid NotebookId,
    string Title,
    string ContentJson,
    string IconKey,
    IconType IconType,
    bool IsFavorite,
    bool IsArchived,
    bool IsPinned,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? DeletedAt,
    long Version,
    string ContentHash)
{
    public static RemoteNotePayload FromEntity(Note note, long? versionOverride = null) => new(
        note.Id,
        note.NotebookId,
        note.Title,
        note.ContentJson,
        note.IconKey,
        note.IconType,
        note.IsFavorite,
        note.IsArchived,
        note.IsPinned,
        note.CreatedAt,
        note.UpdatedAt,
        note.DeletedAt,
        versionOverride ?? note.Version,
        note.ComputeHash());

    public string BuildPreviewSummary()
    {
        if (DeletedAt.HasValue)
        {
            return $"[Excluída em {DeletedAt.Value.ToLocalTime():dd/MM/yyyy HH:mm}]";
        }

        string plain = NoteDocument.FromJson(ContentJson).ToPreviewText(220);
        string title = string.IsNullOrWhiteSpace(Title) ? "Nota sem título" : Title;
        return $"{title} — {(string.IsNullOrWhiteSpace(plain) ? "(sem conteúdo)" : plain)}";
    }
}
