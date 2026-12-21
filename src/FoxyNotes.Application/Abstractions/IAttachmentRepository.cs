using FoxyNotes.Domain.Entities;

namespace FoxyNotes.Application.Abstractions;

public interface IAttachmentRepository
{
    Task<IReadOnlyList<Attachment>> GetByNoteIdAsync(Guid noteId, CancellationToken ct = default);
    Task<Attachment?> GetByIdAsync(Guid id, CancellationToken ct = default);
    Task AddAsync(Attachment attachment, CancellationToken ct = default);
    Task SaveChangesAsync(CancellationToken ct = default);
}
