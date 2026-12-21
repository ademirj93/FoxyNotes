using FoxyNotes.Domain.Entities;

namespace FoxyNotes.Application.Abstractions;

public interface ITagRepository
{
    Task<IReadOnlyList<Tag>> GetAllAsync(CancellationToken ct = default);
    Task<Tag?> GetByIdAsync(Guid id, CancellationToken ct = default);
    Task<Tag?> GetByNameAsync(string name, CancellationToken ct = default);
    Task<IReadOnlyDictionary<Guid, int>> GetActiveNoteCountsAsync(CancellationToken ct = default);
    Task<IReadOnlyList<NoteTag>> GetActiveNoteTagsByNoteIdAsync(Guid noteId, CancellationToken ct = default);
    Task<IReadOnlyList<NoteTag>> GetActiveNoteTagsByTagIdAsync(Guid tagId, CancellationToken ct = default);
    Task AddAsync(Tag tag, CancellationToken ct = default);
    Task AddNoteTagAsync(NoteTag noteTag, CancellationToken ct = default);
    Task ExecuteInTransactionAsync(Func<CancellationToken, Task> action, CancellationToken ct = default);
    Task SaveChangesAsync(CancellationToken ct = default);
}
