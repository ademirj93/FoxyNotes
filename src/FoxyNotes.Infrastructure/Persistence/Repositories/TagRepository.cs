using FoxyNotes.Application.Abstractions;
using FoxyNotes.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace FoxyNotes.Infrastructure.Persistence.Repositories;

internal sealed class TagRepository : ITagRepository
{
    private readonly FoxyNotesDbContext _dbContext;

    public TagRepository(FoxyNotesDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task<IReadOnlyList<Tag>> GetAllAsync(CancellationToken ct = default) =>
        await _dbContext.Tags
            .AsNoTracking()
            .Where(t => t.DeletedAt == null)
            .OrderBy(t => t.Name)
            .ToListAsync(ct)
            .ConfigureAwait(false);

    public Task<Tag?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        _dbContext.Tags
            .FirstOrDefaultAsync(t => t.DeletedAt == null && t.Id == id, ct);

    public Task<Tag?> GetByNameAsync(string name, CancellationToken ct = default)
    {
        string normalized = name.Trim().ToUpperInvariant();
        return _dbContext.Tags
            .FirstOrDefaultAsync(t => t.DeletedAt == null && t.NormalizedName == normalized, ct);
    }

    public async Task<IReadOnlyDictionary<Guid, int>> GetActiveNoteCountsAsync(CancellationToken ct = default)
    {
        return await _dbContext.NoteTags
            .AsNoTracking()
            .Where(nt => nt.DeletedAt == null && nt.Note != null && nt.Note.DeletedAt == null && !nt.Note.IsArchived)
            .GroupBy(nt => nt.TagId)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count, ct)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<NoteTag>> GetActiveNoteTagsByNoteIdAsync(Guid noteId, CancellationToken ct = default) =>
        await _dbContext.NoteTags
            .Where(nt => nt.DeletedAt == null && nt.NoteId == noteId)
            .ToListAsync(ct)
            .ConfigureAwait(false);

    public async Task<IReadOnlyList<NoteTag>> GetActiveNoteTagsByTagIdAsync(Guid tagId, CancellationToken ct = default) =>
        await _dbContext.NoteTags
            .Where(nt => nt.DeletedAt == null && nt.TagId == tagId)
            .ToListAsync(ct)
            .ConfigureAwait(false);

    public Task AddAsync(Tag tag, CancellationToken ct = default) =>
        _dbContext.Tags.AddAsync(tag, ct).AsTask();

    public Task AddNoteTagAsync(NoteTag noteTag, CancellationToken ct = default) =>
        _dbContext.NoteTags.AddAsync(noteTag, ct).AsTask();

    public async Task ExecuteInTransactionAsync(Func<CancellationToken, Task> action, CancellationToken ct = default)
    {
        await using IDbContextTransaction tx = await _dbContext.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
        await action(ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
    }

    public Task SaveChangesAsync(CancellationToken ct = default) =>
        _dbContext.SaveChangesAsync(ct);
}
