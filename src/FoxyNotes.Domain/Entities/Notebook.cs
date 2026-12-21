using FoxyNotes.Domain.Common;

namespace FoxyNotes.Domain.Entities;

public sealed class Notebook : SyncableEntity
{
    public const string DefaultColorHex = "#6366F1";
    public const string DefaultIconKey = "📓";

    private Notebook()
    {
    }

    public string Name { get; private set; } = string.Empty;
    public string? Description { get; private set; }
    public string IconKey { get; private set; } = DefaultIconKey;
    public IconType IconType { get; private set; } = IconType.Emoji;
    public string ColorHex { get; private set; } = DefaultColorHex;
    public bool IsArchived { get; private set; }
    public bool IsDefault { get; private set; }

    public ICollection<Note> Notes { get; private set; } = new List<Note>();

    public static Notebook Create(
        string name,
        DateTimeOffset now,
        string? description = null,
        string? iconKey = null,
        IconType iconType = IconType.Emoji,
        string? colorHex = null,
        bool isDefault = false,
        Guid? id = null)
    {
        var notebook = new Notebook
        {
            Name = DomainGuards.RequireNonEmptyTrimmed(name, nameof(name), 120),
            Description = DomainGuards.NormalizeOptional(description, nameof(description), 500),
            IconKey = string.IsNullOrWhiteSpace(iconKey) ? DefaultIconKey : iconKey.Trim(),
            IconType = iconType,
            ColorHex = DomainGuards.NormalizeHexColor(colorHex, DefaultColorHex),
            IsArchived = false,
            IsDefault = isDefault
        };

        notebook.InitializeIdentity(id, now);
        return notebook;
    }

    public void UpdateDetails(
        string name,
        string? description,
        string iconKey,
        IconType iconType,
        string colorHex,
        DateTimeOffset now)
    {
        Name = DomainGuards.RequireNonEmptyTrimmed(name, nameof(name), 120);
        Description = DomainGuards.NormalizeOptional(description, nameof(description), 500);
        IconKey = string.IsNullOrWhiteSpace(iconKey) ? DefaultIconKey : iconKey.Trim();
        IconType = iconType;
        ColorHex = DomainGuards.NormalizeHexColor(colorHex, DefaultColorHex);

        MarkUpdated(now);
    }

    public void SetArchived(bool archived, DateTimeOffset now)
    {
        if (IsDefault && archived)
        {
            throw new DomainException("The default notebook cannot be archived.");
        }

        if (IsArchived == archived)
        {
            return;
        }

        IsArchived = archived;
        MarkUpdated(now);
    }

    public void EnsureCanDelete()
    {
        if (IsDefault)
        {
            throw new DomainException("The default notebook cannot be deleted.");
        }
    }

    public static Notebook CreateFromRemote(
        Guid id,
        string name,
        string? description,
        string iconKey,
        IconType iconType,
        string colorHex,
        bool isArchived,
        bool isDefault,
        DateTimeOffset createdAt,
        DateTimeOffset updatedAt,
        DateTimeOffset? deletedAt,
        long remoteVersion)
    {
        var nb = new Notebook();
        nb.ApplyRemoteUpdate(name, description, iconKey, iconType, colorHex, isArchived, isDefault, createdAt, updatedAt, deletedAt, remoteVersion, id);
        return nb;
    }

    public void ApplyRemoteUpdate(
        string name,
        string? description,
        string iconKey,
        IconType iconType,
        string colorHex,
        bool isArchived,
        bool isDefault,
        DateTimeOffset createdAt,
        DateTimeOffset updatedAt,
        DateTimeOffset? deletedAt,
        long remoteVersion,
        Guid? explicitId = null)
    {
        Name = DomainGuards.RequireNonEmptyTrimmed(name, nameof(name), 120);
        Description = DomainGuards.NormalizeOptional(description, nameof(description), 500);
        IconKey = string.IsNullOrWhiteSpace(iconKey) ? DefaultIconKey : iconKey.Trim();
        IconType = iconType;
        ColorHex = DomainGuards.NormalizeHexColor(colorHex, DefaultColorHex);
        IsArchived = isArchived;
        IsDefault = isDefault;
        ApplyRemoteMetadata(explicitId ?? Id, createdAt, updatedAt, deletedAt, remoteVersion);
    }

    public override string ComputeHash() =>
        DomainHashing.ComputeSha256(
            $"{Id}|{Name}|{Description ?? string.Empty}|{IconKey}|{(int)IconType}|{ColorHex}|{IsArchived}|{IsDefault}|{DeletedAt?.UtcTicks ?? 0}");
}
