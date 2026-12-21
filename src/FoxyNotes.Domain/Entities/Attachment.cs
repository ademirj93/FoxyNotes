using FoxyNotes.Domain.Common;

namespace FoxyNotes.Domain.Entities;

public enum AttachmentKind
{
    Image = 0,
    File = 1
}

public sealed class Attachment : SyncableEntity
{
    public const long MaxSizeBytes = 5 * 1024 * 1024; // 5 MB

    public static readonly IReadOnlySet<string> AllowedExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".webp", ".pdf", ".txt", ".docx", ".xlsx", ".zip"
    };

    private Attachment()
    {
    }

    public Guid NoteId { get; private set; }
    public Note? Note { get; private set; }

    public string OriginalFileName { get; private set; } = string.Empty;
    public string StoredFileName { get; private set; } = string.Empty;
    public string ContentType { get; private set; } = string.Empty;
    public long SizeBytes { get; private set; }
    public string Sha256Hash { get; private set; } = string.Empty;
    public AttachmentKind Kind { get; private set; }

    public static Attachment Create(
        Guid noteId,
        string originalFileName,
        string storedFileName,
        string contentType,
        long sizeBytes,
        string sha256Hash,
        AttachmentKind kind,
        DateTimeOffset now,
        Guid? id = null)
    {
        if (noteId == Guid.Empty)
        {
            throw new DomainException("Attachment must belong to a valid note.");
        }

        if (sizeBytes <= 0 || sizeBytes > MaxSizeBytes)
        {
            throw new DomainException($"Attachment size must be between 1 byte and {MaxSizeBytes} bytes (5 MB).");
        }

        string safeOriginal = Path.GetFileName(DomainGuards.RequireNonEmptyTrimmed(originalFileName, nameof(originalFileName), 255));
        string extension = Path.GetExtension(safeOriginal);
        if (string.IsNullOrWhiteSpace(extension) || !AllowedExtensions.Contains(extension))
        {
            throw new DomainException($"File extension '{extension}' is not allowed.");
        }

        var attachment = new Attachment
        {
            NoteId = noteId,
            OriginalFileName = safeOriginal,
            StoredFileName = DomainGuards.RequireNonEmptyTrimmed(storedFileName, nameof(storedFileName), 255),
            ContentType = DomainGuards.RequireNonEmptyTrimmed(contentType, nameof(contentType), 120),
            SizeBytes = sizeBytes,
            Sha256Hash = DomainGuards.RequireNonEmptyTrimmed(sha256Hash, nameof(sha256Hash), 128),
            Kind = kind
        };

        attachment.InitializeIdentity(id, now);
        return attachment;
    }

    public static Attachment CreateFromRemote(
        Guid id,
        Guid noteId,
        string originalFileName,
        string storedFileName,
        string contentType,
        long sizeBytes,
        string sha256Hash,
        AttachmentKind kind,
        DateTimeOffset createdAt,
        DateTimeOffset updatedAt,
        DateTimeOffset? deletedAt,
        long remoteVersion)
    {
        var att = new Attachment();
        att.ApplyRemoteUpdate(noteId, originalFileName, storedFileName, contentType, sizeBytes, sha256Hash, kind, createdAt, updatedAt, deletedAt, remoteVersion, id);
        return att;
    }

    public void ApplyRemoteUpdate(
        Guid noteId,
        string originalFileName,
        string storedFileName,
        string contentType,
        long sizeBytes,
        string sha256Hash,
        AttachmentKind kind,
        DateTimeOffset createdAt,
        DateTimeOffset updatedAt,
        DateTimeOffset? deletedAt,
        long remoteVersion,
        Guid? explicitId = null)
    {
        NoteId = noteId;
        OriginalFileName = Path.GetFileName(DomainGuards.RequireNonEmptyTrimmed(originalFileName, nameof(originalFileName), 255));
        StoredFileName = DomainGuards.RequireNonEmptyTrimmed(storedFileName, nameof(storedFileName), 255);
        ContentType = DomainGuards.RequireNonEmptyTrimmed(contentType, nameof(contentType), 120);
        SizeBytes = sizeBytes;
        Sha256Hash = DomainGuards.RequireNonEmptyTrimmed(sha256Hash, nameof(sha256Hash), 128);
        Kind = kind;
        ApplyRemoteMetadata(explicitId ?? Id, createdAt, updatedAt, deletedAt, remoteVersion);
    }

    public override string ComputeHash() =>
        DomainHashing.ComputeSha256(
            $"{Id}|{NoteId}|{OriginalFileName}|{StoredFileName}|{SizeBytes}|{Sha256Hash}|{(int)Kind}|{DeletedAt?.UtcTicks ?? 0}");
}
