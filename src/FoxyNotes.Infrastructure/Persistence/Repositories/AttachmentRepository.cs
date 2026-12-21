using FoxyNotes.Application.Abstractions;
using FoxyNotes.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace FoxyNotes.Infrastructure.Persistence.Repositories;

internal sealed class AttachmentRepository : IAttachmentRepository
{
    private readonly FoxyNotesDbContext _dbContext;

    public AttachmentRepository(FoxyNotesDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task<IReadOnlyList<Attachment>> GetByNoteIdAsync(Guid noteId, CancellationToken ct = default) =>
        await _dbContext.Attachments
            .AsNoTracking()
            .Where(a => a.DeletedAt == null && a.NoteId == noteId)
            .OrderBy(a => a.CreatedAt)
            .ToListAsync(ct)
            .ConfigureAwait(false);

    public Task<Attachment?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        _dbContext.Attachments
            .FirstOrDefaultAsync(a => a.DeletedAt == null && a.Id == id, ct);

    public Task AddAsync(Attachment attachment, CancellationToken ct = default) =>
        _dbContext.Attachments.AddAsync(attachment, ct).AsTask();

    public Task SaveChangesAsync(CancellationToken ct = default) =>
        _dbContext.SaveChangesAsync(ct);
}
