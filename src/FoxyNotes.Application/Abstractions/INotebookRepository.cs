using FoxyNotes.Domain.Entities;

namespace FoxyNotes.Application.Abstractions;

public interface INotebookRepository
{
    Task<IReadOnlyList<Notebook>> GetAllAsync(bool includeArchived, CancellationToken ct = default);
    Task<Notebook?> GetByIdAsync(Guid id, CancellationToken ct = default);
    Task<Notebook?> GetDefaultAsync(CancellationToken ct = default);
    Task<IReadOnlyDictionary<Guid, int>> GetActiveNoteCountsAsync(CancellationToken ct = default);
    Task<IReadOnlyList<Note>> GetActiveNotesInNotebookAsync(Guid notebookId, CancellationToken ct = default);
    Task AddAsync(Notebook notebook, CancellationToken ct = default);
    Task ExecuteInTransactionAsync(Func<CancellationToken, Task> action, CancellationToken ct = default);
    Task SaveChangesAsync(CancellationToken ct = default);
}
