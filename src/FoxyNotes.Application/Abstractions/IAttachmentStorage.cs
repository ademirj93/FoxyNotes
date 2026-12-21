using FoxyNotes.Domain.Entities;

namespace FoxyNotes.Application.Abstractions;

public sealed record StoredAttachmentResult(
    string SafeOriginalFileName,
    string StoredFileName,
    string ContentType,
    long SizeBytes,
    string Sha256Hash,
    AttachmentKind Kind,
    string LocalFilePath);

public interface IAttachmentStorage
{
    Task<StoredAttachmentResult> SaveAsync(
        Guid attachmentId,
        string originalFileName,
        Stream contentStream,
        CancellationToken ct = default);

    string ResolveSafeFilePath(AttachmentKind kind, string storedFileName);
    void DeleteIfExists(AttachmentKind kind, string storedFileName);
}
