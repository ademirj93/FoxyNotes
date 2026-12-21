using FoxyNotes.Application.Abstractions;
using FoxyNotes.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace FoxyNotes.Infrastructure.Persistence.Repositories;

internal sealed class NotebookRepository : INotebookRepository
{
    private readonly FoxyNotesDbContext _dbContext;

    public NotebookRepository(FoxyNotesDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task<IReadOnlyList<Notebook>> GetAllAsync(bool includeArchived, CancellationToken ct = default)
    {
        IQueryable<Notebook> query = _dbContext.Notebooks
            .AsNoTracking()
            .Where(nb => nb.DeletedAt == null);

        if (!includeArchived)
        {
            query = query.Where(nb => !nb.IsArchived);
        }

        return await query
            .OrderByDescending(nb => nb.IsDefault)
            .ThenBy(nb => nb.Name)
            .ToListAsync(ct)
            .ConfigureAwait(false);
    }

    public Task<Notebook?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        _dbContext.Notebooks
            .FirstOrDefaultAsync(nb => nb.DeletedAt == null && nb.Id == id, ct);

    public Task<Notebook?> GetDefaultAsync(CancellationToken ct = default) =>
        _dbContext.Notebooks
            .Where(nb => nb.DeletedAt == null && !nb.IsArchived)
            .OrderByDescending(nb => nb.IsDefault)
            .ThenBy(nb => nb.CreatedAt)
            .FirstOrDefaultAsync(ct);

    public async Task<IReadOnlyDictionary<Guid, int>> GetActiveNoteCountsAsync(CancellationToken ct = default)
    {
        return await _dbContext.Notes
            .AsNoTracking()
            .Where(n => n.DeletedAt == null && !n.IsArchived)
            .GroupBy(n => n.NotebookId)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count, ct)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<Note>> GetActiveNotesInNotebookAsync(Guid notebookId, CancellationToken ct = default) =>
        await _dbContext.Notes
            .Where(n => n.DeletedAt == null && n.NotebookId == notebookId)
            .ToListAsync(ct)
            .ConfigureAwait(false);

    public Task AddAsync(Notebook notebook, CancellationToken ct = default) =>
        _dbContext.Notebooks.AddAsync(notebook, ct).AsTask();

    public async Task ExecuteInTransactionAsync(Func<CancellationToken, Task> action, CancellationToken ct = default)
    {
        await using IDbContextTransaction tx = await _dbContext.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
        await action(ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
    }

    public Task SaveChangesAsync(CancellationToken ct = default) =>
        _dbContext.SaveChangesAsync(ct);
}
