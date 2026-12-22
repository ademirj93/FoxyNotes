using FoxyNotes.Application.Models;
using FoxyNotes.Domain.Entities;

namespace FoxyNotes.Application.Abstractions;

public interface INoteRepository
{
    Task<IReadOnlyList<Note>> QueryAsync(NoteFilterCriteria criteria, CancellationToken ct = default);
    Task<IReadOnlyList<NoteSummaryDto>> QuerySummariesAsync(NoteFilterCriteria criteria, CancellationToken ct = default);
    Task<Note?> GetByIdAsync(Guid id, CancellationToken ct = default);
    Task<NoteSectionCountsDto> GetSectionCountsAsync(CancellationToken ct = default);
    Task AddAsync(Note note, CancellationToken ct = default);
    Task SaveChangesAsync(CancellationToken ct = default);
}
