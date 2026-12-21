using FoxyNotes.Domain.Common;

namespace FoxyNotes.Domain.Entities;

public sealed class Tag : SyncableEntity
{
    public const string DefaultColorHex = "#0EA5E9";
    public const string DefaultIconKey = "🏷️";

    private Tag()
    {
    }

    public string Name { get; private set; } = string.Empty;
    public string NormalizedName { get; private set; } = string.Empty;
    public string ColorHex { get; private set; } = DefaultColorHex;
    public string IconKey { get; private set; } = DefaultIconKey;
    public IconType IconType { get; private set; } = IconType.Emoji;

    public ICollection<NoteTag> NoteTags { get; private set; } = new List<NoteTag>();

    public static Tag Create(
        string name,
        DateTimeOffset now,
        string? colorHex = null,
        string? iconKey = null,
        IconType iconType = IconType.Emoji,
        Guid? id = null)
    {
        string trimmed = DomainGuards.RequireNonEmptyTrimmed(name, nameof(name), 60);
        var tag = new Tag
        {
            Name = trimmed,
            NormalizedName = trimmed.ToUpperInvariant(),
            ColorHex = DomainGuards.NormalizeHexColor(colorHex, DefaultColorHex),
            IconKey = string.IsNullOrWhiteSpace(iconKey) ? DefaultIconKey : iconKey.Trim(),
            IconType = iconType
        };

        tag.InitializeIdentity(id, now);
        return tag;
    }

    public void Update(string name, string colorHex, string iconKey, IconType iconType, DateTimeOffset now)
    {
        string trimmed = DomainGuards.RequireNonEmptyTrimmed(name, nameof(name), 60);
        Name = trimmed;
        NormalizedName = trimmed.ToUpperInvariant();
        ColorHex = DomainGuards.NormalizeHexColor(colorHex, DefaultColorHex);
        IconKey = string.IsNullOrWhiteSpace(iconKey) ? DefaultIconKey : iconKey.Trim();
        IconType = iconType;

        MarkUpdated(now);
    }

    public static Tag CreateFromRemote(
        Guid id,
        string name,
        string colorHex,
        string iconKey,
        IconType iconType,
        DateTimeOffset createdAt,
        DateTimeOffset updatedAt,
        DateTimeOffset? deletedAt,
        long remoteVersion)
    {
        var tag = new Tag();
        tag.ApplyRemoteUpdate(name, colorHex, iconKey, iconType, createdAt, updatedAt, deletedAt, remoteVersion, id);
        return tag;
    }

    public void ApplyRemoteUpdate(
        string name,
        string colorHex,
        string iconKey,
        IconType iconType,
        DateTimeOffset createdAt,
        DateTimeOffset updatedAt,
        DateTimeOffset? deletedAt,
        long remoteVersion,
        Guid? explicitId = null)
    {
        string trimmed = DomainGuards.RequireNonEmptyTrimmed(name, nameof(name), 60);
        Name = trimmed;
        NormalizedName = trimmed.ToUpperInvariant();
        ColorHex = DomainGuards.NormalizeHexColor(colorHex, DefaultColorHex);
        IconKey = string.IsNullOrWhiteSpace(iconKey) ? DefaultIconKey : iconKey.Trim();
        IconType = iconType;
        ApplyRemoteMetadata(explicitId ?? Id, createdAt, updatedAt, deletedAt, remoteVersion);
    }

    public override string ComputeHash() =>
        DomainHashing.ComputeSha256(
            $"{Id}|{Name}|{ColorHex}|{IconKey}|{(int)IconType}|{DeletedAt?.UtcTicks ?? 0}");
}
