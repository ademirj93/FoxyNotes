using FoxyNotes.Domain.Common;
using FoxyNotes.Domain.Documents;

namespace FoxyNotes.Domain.Entities;

public sealed class Note : SyncableEntity
{
    public const string DefaultIconKey = "📝";

    private Note()
    {
    }

    public Guid NotebookId { get; private set; }
    public Notebook? Notebook { get; private set; }

    public string Title { get; private set; } = string.Empty;
    public string ContentJson { get; private set; } = string.Empty;
    public string PlainTextPreview { get; private set; } = string.Empty;
    public string IconKey { get; private set; } = DefaultIconKey;
    public IconType IconType { get; private set; } = IconType.Emoji;
    public bool IsFavorite { get; private set; }
    public bool IsArchived { get; private set; }
    public bool IsPinned { get; private set; }

    public ICollection<NoteTag> NoteTags { get; private set; } = new List<NoteTag>();
    public ICollection<Attachment> Attachments { get; private set; } = new List<Attachment>();

    public static Note Create(
        Guid notebookId,
        string? title,
        NoteDocument? document,
        DateTimeOffset now,
        string? iconKey = null,
        IconType iconType = IconType.Emoji,
        Guid? id = null)
    {
        if (notebookId == Guid.Empty)
        {
            throw new DomainException("A note must belong to a valid notebook.");
        }

        NoteDocument effectiveDocument = document ?? NoteDocument.Empty();
        var note = new Note
        {
            NotebookId = notebookId,
            Title = NormalizeTitle(title),
            ContentJson = effectiveDocument.ToJson(),
            PlainTextPreview = effectiveDocument.ToPreviewText(),
            IconKey = string.IsNullOrWhiteSpace(iconKey) ? DefaultIconKey : iconKey.Trim(),
            IconType = iconType,
            IsFavorite = false,
            IsArchived = false,
            IsPinned = false
        };

        note.InitializeIdentity(id, now);
        return note;
    }

    public NoteDocument GetDocument() => NoteDocument.FromJson(ContentJson);

    public string GetPlainText() => GetDocument().ToPlainText();

    public void UpdateContent(string? title, NoteDocument document, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(document);

        string normalizedTitle = NormalizeTitle(title);
        string nextJson = document.ToJson();
        string nextPreview = document.ToPreviewText();

        if (string.Equals(Title, normalizedTitle, StringComparison.Ordinal) &&
            string.Equals(ContentJson, nextJson, StringComparison.Ordinal))
        {
            return;
        }

        Title = normalizedTitle;
        ContentJson = nextJson;
        PlainTextPreview = nextPreview;

        MarkUpdated(now);
    }

    public void SetIcon(string iconKey, IconType iconType, DateTimeOffset now)
    {
        string normalized = string.IsNullOrWhiteSpace(iconKey) ? DefaultIconKey : iconKey.Trim();
        if (string.Equals(IconKey, normalized, StringComparison.Ordinal) && IconType == iconType)
        {
            return;
        }

        IconKey = normalized;
        IconType = iconType;
        MarkUpdated(now);
    }

    public void SetFavorite(bool isFavorite, DateTimeOffset now)
    {
        if (IsFavorite == isFavorite)
        {
            return;
        }

        IsFavorite = isFavorite;
        MarkUpdated(now);
    }

    public void SetArchived(bool isArchived, DateTimeOffset now)
    {
        if (IsArchived == isArchived)
        {
            return;
        }

        IsArchived = isArchived;
        MarkUpdated(now);
    }

    public void SetPinned(bool isPinned, DateTimeOffset now)
    {
        if (IsPinned == isPinned)
        {
            return;
        }

        IsPinned = isPinned;
        MarkUpdated(now);
    }

    public void MoveToNotebook(Guid notebookId, DateTimeOffset now)
    {
        if (notebookId == Guid.Empty)
        {
            throw new DomainException("Target notebook id cannot be empty.");
        }

        if (NotebookId == notebookId)
        {
            return;
        }

        NotebookId = notebookId;
        MarkUpdated(now);
    }

    public static Note CreateFromRemote(
        Guid id,
        Guid notebookId,
        string? title,
        NoteDocument document,
        string iconKey,
        IconType iconType,
        bool isFavorite,
        bool isArchived,
        bool isPinned,
        DateTimeOffset createdAt,
        DateTimeOffset updatedAt,
        DateTimeOffset? deletedAt,
        long remoteVersion)
    {
        var note = new Note();
        note.ApplyRemoteUpdate(notebookId, title, document, iconKey, iconType, isFavorite, isArchived, isPinned, createdAt, updatedAt, deletedAt, remoteVersion, id);
        return note;
    }

    public void ApplyRemoteUpdate(
        Guid notebookId,
        string? title,
        NoteDocument document,
        string iconKey,
        IconType iconType,
        bool isFavorite,
        bool isArchived,
        bool isPinned,
        DateTimeOffset createdAt,
        DateTimeOffset updatedAt,
        DateTimeOffset? deletedAt,
        long remoteVersion,
        Guid? explicitId = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        NotebookId = notebookId;
        Title = NormalizeTitle(title);
        ContentJson = document.ToJson();
        PlainTextPreview = document.ToPreviewText();
        IconKey = string.IsNullOrWhiteSpace(iconKey) ? DefaultIconKey : iconKey.Trim();
        IconType = iconType;
        IsFavorite = isFavorite;
        IsArchived = isArchived;
        IsPinned = isPinned;
        ApplyRemoteMetadata(explicitId ?? Id, createdAt, updatedAt, deletedAt, remoteVersion);
    }

    public override string ComputeHash() =>
        DomainHashing.ComputeSha256(
            $"{Id}|{NotebookId}|{Title}|{ContentJson}|{IconKey}|{(int)IconType}|{IsFavorite}|{IsArchived}|{IsPinned}|{DeletedAt?.UtcTicks ?? 0}");

    private static string NormalizeTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return string.Empty;
        }

        string trimmed = title.Trim();
        if (trimmed.Length > 300)
        {
            throw new DomainException("Note title cannot exceed 300 characters.");
        }

        return trimmed;
    }
}
