using FoxyNotes.Domain.Common;

namespace FoxyNotes.Domain.Entities;

public sealed class NoteTag : SyncableEntity
{
    private NoteTag()
    {
    }

    public Guid NoteId { get; private set; }
    public Note? Note { get; private set; }

    public Guid TagId { get; private set; }
    public Tag? Tag { get; private set; }

    public static NoteTag Create(Guid noteId, Guid tagId, DateTimeOffset now, Guid? id = null)
    {
        if (noteId == Guid.Empty || tagId == Guid.Empty)
        {
            throw new DomainException("NoteId and TagId must be valid identifiers.");
        }

        var link = new NoteTag
        {
            NoteId = noteId,
            TagId = tagId
        };

        link.InitializeIdentity(id, now);
        return link;
    }

    public static NoteTag CreateFromRemote(
        Guid id,
        Guid noteId,
        Guid tagId,
        DateTimeOffset createdAt,
        DateTimeOffset updatedAt,
        DateTimeOffset? deletedAt,
        long remoteVersion)
    {
        var link = new NoteTag();
        link.ApplyRemoteUpdate(noteId, tagId, createdAt, updatedAt, deletedAt, remoteVersion, id);
        return link;
    }

    public void ApplyRemoteUpdate(
        Guid noteId,
        Guid tagId,
        DateTimeOffset createdAt,
        DateTimeOffset updatedAt,
        DateTimeOffset? deletedAt,
        long remoteVersion,
        Guid? explicitId = null)
    {
        NoteId = noteId;
        TagId = tagId;
        ApplyRemoteMetadata(explicitId ?? Id, createdAt, updatedAt, deletedAt, remoteVersion);
    }

    public override string ComputeHash() =>
        DomainHashing.ComputeSha256($"{Id}|{NoteId}|{TagId}|{DeletedAt?.UtcTicks ?? 0}");
}
