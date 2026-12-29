using FoxyNotes.Application.Abstractions;
using FoxyNotes.Application.Models;
using FoxyNotes.Domain.Common;
using FoxyNotes.Domain.Documents;
using FoxyNotes.Domain.Entities;
using Microsoft.Extensions.Logging;

namespace FoxyNotes.Application.Services;

public interface INoteService
{
    Task<IReadOnlyList<NoteSummaryDto>> GetNotesAsync(NoteFilterCriteria criteria, CancellationToken ct = default);
    Task<NoteDetailDto?> GetNoteByIdAsync(Guid noteId, CancellationToken ct = default);
    Task<NoteSectionCountsDto> GetSectionCountsAsync(CancellationToken ct = default);
    Task<NoteDetailDto> CreateNoteAsync(
        Guid? notebookId,
        string? title,
        NoteDocument? document = null,
        CancellationToken ct = default,
        string? iconKey = null,
        IconType iconType = IconType.Emoji);
    Task<NoteDetailDto> DuplicateNoteAsync(Guid noteId, Guid? targetNotebookId = null, CancellationToken ct = default);
    Task<NoteDetailDto> UpdateNoteContentAsync(Guid noteId, string? title, NoteDocument document, CancellationToken ct = default);
    Task<NoteDetailDto> SetFavoriteAsync(Guid noteId, bool isFavorite, CancellationToken ct = default);
    Task<NoteDetailDto> SetArchivedAsync(Guid noteId, bool isArchived, CancellationToken ct = default);
    Task<NoteDetailDto> SetPinnedAsync(Guid noteId, bool isPinned, CancellationToken ct = default);
    Task<NoteDetailDto> SetIconAsync(Guid noteId, string iconKey, IconType iconType, CancellationToken ct = default);
    Task<NoteDetailDto> MoveToNotebookAsync(Guid noteId, Guid targetNotebookId, CancellationToken ct = default);
    Task<NoteDetailDto> SetNoteTagsAsync(Guid noteId, IReadOnlyList<Guid> tagIds, CancellationToken ct = default);
    Task DeleteNoteAsync(Guid noteId, CancellationToken ct = default);
}

public sealed class NoteService : INoteService
{
    private readonly INoteRepository _noteRepository;
    private readonly INotebookRepository _notebookRepository;
    private readonly ITagRepository _tagRepository;
    private readonly IDateTimeProvider _clock;
    private readonly ILogger<NoteService> _logger;

    public NoteService(
        INoteRepository noteRepository,
        INotebookRepository notebookRepository,
        ITagRepository tagRepository,
        IDateTimeProvider clock,
        ILogger<NoteService> logger)
    {
        _noteRepository = noteRepository;
        _notebookRepository = notebookRepository;
        _tagRepository = tagRepository;
        _clock = clock;
        _logger = logger;
    }

    public Task<IReadOnlyList<NoteSummaryDto>> GetNotesAsync(NoteFilterCriteria criteria, CancellationToken ct = default) =>
        _noteRepository.QuerySummariesAsync(criteria, ct);

    public async Task<NoteDetailDto?> GetNoteByIdAsync(Guid noteId, CancellationToken ct = default)
    {
        Note? note = await _noteRepository.GetByIdAsync(noteId, ct).ConfigureAwait(false);
        return note is null ? null : MapToDetail(note);
    }

    public Task<NoteSectionCountsDto> GetSectionCountsAsync(CancellationToken ct = default) =>
        _noteRepository.GetSectionCountsAsync(ct);

    public async Task<NoteDetailDto> CreateNoteAsync(
        Guid? notebookId,
        string? title,
        NoteDocument? document = null,
        CancellationToken ct = default,
        string? iconKey = null,
        IconType iconType = IconType.Emoji)
    {
        Notebook? targetNotebook = notebookId.HasValue
            ? await _notebookRepository.GetByIdAsync(notebookId.Value, ct).ConfigureAwait(false)
            : await _notebookRepository.GetDefaultAsync(ct).ConfigureAwait(false);

        if (targetNotebook is null)
        {
            throw new DomainException("No target notebook is available to create the note.");
        }

        var note = Note.Create(targetNotebook.Id, title, document, _clock.UtcNow, iconKey, iconType);
        await _noteRepository.AddAsync(note, ct).ConfigureAwait(false);
        await _noteRepository.SaveChangesAsync(ct).ConfigureAwait(false);

        _logger.LogInformation("Created note {NoteId} in notebook {NotebookId}", note.Id, targetNotebook.Id);

        Note reloaded = await _noteRepository.GetByIdAsync(note.Id, ct).ConfigureAwait(false) ?? note;
        return MapToDetail(reloaded);
    }

    public async Task<NoteDetailDto> UpdateNoteContentAsync(
        Guid noteId,
        string? title,
        NoteDocument document,
        CancellationToken ct = default)
    {
        Note note = await RequireNoteAsync(noteId, ct).ConfigureAwait(false);
        note.UpdateContent(title, document, _clock.UtcNow);
        await _noteRepository.SaveChangesAsync(ct).ConfigureAwait(false);

        _logger.LogDebug("Updated note {NoteId} to version {Version}", note.Id, note.Version);
        return MapToDetail(note);
    }

    public Task<NoteDetailDto> SetFavoriteAsync(Guid noteId, bool isFavorite, CancellationToken ct = default) =>
        MutateNoteAsync(noteId, (note, now) => note.SetFavorite(isFavorite, now), ct);

    public Task<NoteDetailDto> SetArchivedAsync(Guid noteId, bool isArchived, CancellationToken ct = default) =>
        MutateNoteAsync(noteId, (note, now) => note.SetArchived(isArchived, now), ct);

    public Task<NoteDetailDto> SetPinnedAsync(Guid noteId, bool isPinned, CancellationToken ct = default) =>
        MutateNoteAsync(noteId, (note, now) => note.SetPinned(isPinned, now), ct);

    public Task<NoteDetailDto> SetIconAsync(Guid noteId, string iconKey, IconType iconType, CancellationToken ct = default) =>
        MutateNoteAsync(noteId, (note, now) => note.SetIcon(iconKey, iconType, now), ct);

    public async Task<NoteDetailDto> MoveToNotebookAsync(Guid noteId, Guid targetNotebookId, CancellationToken ct = default)
    {
        Notebook? targetNotebook = await _notebookRepository.GetByIdAsync(targetNotebookId, ct).ConfigureAwait(false);
        if (targetNotebook is null)
        {
            throw new DomainException("Target notebook was not found.");
        }

        Note note = await RequireNoteAsync(noteId, ct).ConfigureAwait(false);
        note.MoveToNotebook(targetNotebookId, _clock.UtcNow);
        await _noteRepository.SaveChangesAsync(ct).ConfigureAwait(false);

        Note reloaded = await _noteRepository.GetByIdAsync(note.Id, ct).ConfigureAwait(false) ?? note;
        return MapToDetail(reloaded);
    }

    public async Task<NoteDetailDto> SetNoteTagsAsync(Guid noteId, IReadOnlyList<Guid> tagIds, CancellationToken ct = default)
    {
        await RequireNoteAsync(noteId, ct).ConfigureAwait(false);

        HashSet<Guid> desiredIds = tagIds.Where(id => id != Guid.Empty).ToHashSet();
        IReadOnlyList<NoteTag> existingLinks = await _tagRepository.GetActiveNoteTagsByNoteIdAsync(noteId, ct).ConfigureAwait(false);
        DateTimeOffset now = _clock.UtcNow;

        foreach (NoteTag existing in existingLinks)
        {
            if (!desiredIds.Contains(existing.TagId))
            {
                existing.SoftDelete(now);
            }
        }

        HashSet<Guid> alreadyLinked = existingLinks
            .Where(l => !l.IsDeleted)
            .Select(l => l.TagId)
            .ToHashSet();

        foreach (Guid desiredTagId in desiredIds)
        {
            if (alreadyLinked.Contains(desiredTagId))
            {
                continue;
            }

            Tag? tag = await _tagRepository.GetByIdAsync(desiredTagId, ct).ConfigureAwait(false);
            if (tag is null)
            {
                throw new DomainException($"Tag '{desiredTagId}' não foi encontrada.");
            }

            await _tagRepository.AddNoteTagAsync(NoteTag.Create(noteId, desiredTagId, now), ct).ConfigureAwait(false);
        }

        await _tagRepository.SaveChangesAsync(ct).ConfigureAwait(false);
        Note reloaded = await RequireNoteAsync(noteId, ct).ConfigureAwait(false);
        return MapToDetail(reloaded);
    }

    public async Task<NoteDetailDto> DuplicateNoteAsync(
        Guid noteId,
        Guid? targetNotebookId = null,
        CancellationToken ct = default)
    {
        Note source = await RequireNoteAsync(noteId, ct).ConfigureAwait(false);
        Guid destinationNotebookId = targetNotebookId ?? source.NotebookId;

        Notebook? targetNotebook = await _notebookRepository.GetByIdAsync(destinationNotebookId, ct).ConfigureAwait(false);
        if (targetNotebook is null)
        {
            throw new DomainException("Target notebook was not found.");
        }

        DateTimeOffset now = _clock.UtcNow;
        string copyTitle = BuildCopyTitle(source.Title);
        var copy = Note.Create(
            destinationNotebookId,
            copyTitle,
            source.GetDocument(),
            now,
            source.IconKey,
            source.IconType);

        if (source.IsFavorite)
        {
            copy.SetFavorite(true, now);
        }

        await _noteRepository.AddAsync(copy, ct).ConfigureAwait(false);
        await _noteRepository.SaveChangesAsync(ct).ConfigureAwait(false);

        List<Guid> activeTagIds = source.NoteTags
            .Where(nt => !nt.IsDeleted && nt.Tag is not null && !nt.Tag.IsDeleted)
            .Select(nt => nt.TagId)
            .Distinct()
            .ToList();

        if (activeTagIds.Count > 0)
        {
            foreach (Guid tagId in activeTagIds)
            {
                await _tagRepository.AddNoteTagAsync(NoteTag.Create(copy.Id, tagId, now), ct).ConfigureAwait(false);
            }

            await _tagRepository.SaveChangesAsync(ct).ConfigureAwait(false);
        }

        _logger.LogInformation("Duplicated note {SourceNoteId} into {CopyNoteId} (notebook {NotebookId})", noteId, copy.Id, destinationNotebookId);
        Note reloaded = await _noteRepository.GetByIdAsync(copy.Id, ct).ConfigureAwait(false) ?? copy;
        return MapToDetail(reloaded);
    }

    public async Task DeleteNoteAsync(Guid noteId, CancellationToken ct = default)
    {
        Note note = await RequireNoteAsync(noteId, ct).ConfigureAwait(false);
        note.SoftDelete(_clock.UtcNow);
        await _noteRepository.SaveChangesAsync(ct).ConfigureAwait(false);

        _logger.LogInformation("Soft-deleted note {NoteId} at version {Version}", note.Id, note.Version);
    }

    private async Task<NoteDetailDto> MutateNoteAsync(
        Guid noteId,
        Action<Note, DateTimeOffset> mutator,
        CancellationToken ct)
    {
        Note note = await RequireNoteAsync(noteId, ct).ConfigureAwait(false);
        mutator(note, _clock.UtcNow);
        await _noteRepository.SaveChangesAsync(ct).ConfigureAwait(false);
        return MapToDetail(note);
    }

    private static string BuildCopyTitle(string? sourceTitle)
    {
        const string suffix = " (Cópia)";
        const int maxLength = 300;
        string baseTitle = string.IsNullOrWhiteSpace(sourceTitle) ? "Sem título" : sourceTitle.Trim();
        int maxBase = maxLength - suffix.Length;
        if (baseTitle.Length > maxBase)
        {
            baseTitle = baseTitle[..maxBase].TrimEnd();
        }

        return string.Concat(baseTitle, suffix);
    }

    private async Task<Note> RequireNoteAsync(Guid noteId, CancellationToken ct) =>
        await _noteRepository.GetByIdAsync(noteId, ct).ConfigureAwait(false)
        ?? throw new KeyNotFoundException($"Note '{noteId}' was not found.");

    private static NoteSummaryDto MapToSummary(Note note) => new(
        note.Id,
        note.NotebookId,
        note.Notebook?.Name ?? string.Empty,
        note.Notebook?.ColorHex ?? Notebook.DefaultColorHex,
        note.Title,
        note.PlainTextPreview,
        note.IconKey,
        note.IconType,
        note.IsFavorite,
        note.IsArchived,
        note.IsPinned,
        note.CreatedAt,
        note.UpdatedAt,
        MapTags(note));

    private static NoteDetailDto MapToDetail(Note note) => new(
        note.Id,
        note.NotebookId,
        note.Notebook?.Name ?? string.Empty,
        note.Notebook?.ColorHex ?? Notebook.DefaultColorHex,
        note.Title,
        note.GetDocument(),
        note.IconKey,
        note.IconType,
        note.IsFavorite,
        note.IsArchived,
        note.IsPinned,
        note.CreatedAt,
        note.UpdatedAt,
        note.Version,
        note.SyncStatus,
        MapTags(note));

    private static IReadOnlyList<TagSummaryDto> MapTags(Note note) =>
        note.NoteTags
            .Where(nt => !nt.IsDeleted && nt.Tag is not null && !nt.Tag.IsDeleted)
            .Select(nt => new TagSummaryDto(
                nt.Tag!.Id,
                nt.Tag.Name,
                nt.Tag.ColorHex,
                nt.Tag.IconKey,
                nt.Tag.IconType))
            .OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
}
