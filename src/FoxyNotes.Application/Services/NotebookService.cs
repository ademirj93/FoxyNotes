using FoxyNotes.Application.Abstractions;
using FoxyNotes.Application.Models;
using FoxyNotes.Domain.Common;
using FoxyNotes.Domain.Entities;
using Microsoft.Extensions.Logging;

namespace FoxyNotes.Application.Services;

public interface INotebookService
{
    Task<IReadOnlyList<NotebookSummaryDto>> GetNotebooksAsync(bool includeArchived = false, CancellationToken ct = default);
    Task<NotebookSummaryDto> CreateNotebookAsync(
        string name,
        string? description = null,
        string? iconKey = null,
        IconType iconType = IconType.Emoji,
        string? colorHex = null,
        CancellationToken ct = default);
    Task<NotebookSummaryDto> UpdateNotebookAsync(
        Guid notebookId,
        string name,
        string? description,
        string iconKey,
        IconType iconType,
        string colorHex,
        CancellationToken ct = default);
    Task<NotebookSummaryDto> SetArchivedAsync(Guid notebookId, bool isArchived, CancellationToken ct = default);
    Task<NotebookSummaryDto> DuplicateNotebookAsync(Guid notebookId, CancellationToken ct = default);
    Task<int> MoveAllNotesAsync(Guid sourceNotebookId, Guid targetNotebookId, CancellationToken ct = default);
    Task DeleteNotebookAsync(
        Guid notebookId,
        NotebookDeleteMode deleteMode = NotebookDeleteMode.MoveNotesToAnotherNotebook,
        Guid? targetNotebookId = null,
        CancellationToken ct = default);
}

public sealed class NotebookService : INotebookService
{
    private readonly INotebookRepository _notebookRepository;
    private readonly IDateTimeProvider _clock;
    private readonly ILogger<NotebookService> _logger;

    public NotebookService(
        INotebookRepository notebookRepository,
        IDateTimeProvider clock,
        ILogger<NotebookService> logger)
    {
        _notebookRepository = notebookRepository;
        _clock = clock;
        _logger = logger;
    }

    public async Task<IReadOnlyList<NotebookSummaryDto>> GetNotebooksAsync(
        bool includeArchived = false,
        CancellationToken ct = default)
    {
        IReadOnlyList<Notebook> notebooks = await _notebookRepository.GetAllAsync(includeArchived, ct).ConfigureAwait(false);
        IReadOnlyDictionary<Guid, int> counts = await _notebookRepository.GetActiveNoteCountsAsync(ct).ConfigureAwait(false);

        return notebooks
            .Select(nb => Map(nb, counts.GetValueOrDefault(nb.Id, 0)))
            .ToList();
    }

    public async Task<NotebookSummaryDto> CreateNotebookAsync(
        string name,
        string? description = null,
        string? iconKey = null,
        IconType iconType = IconType.Emoji,
        string? colorHex = null,
        CancellationToken ct = default)
    {
        var notebook = Notebook.Create(name, _clock.UtcNow, description, iconKey, iconType, colorHex);
        await _notebookRepository.AddAsync(notebook, ct).ConfigureAwait(false);
        await _notebookRepository.SaveChangesAsync(ct).ConfigureAwait(false);

        _logger.LogInformation("Created notebook {NotebookId}", notebook.Id);
        return Map(notebook, 0);
    }

    public async Task<NotebookSummaryDto> UpdateNotebookAsync(
        Guid notebookId,
        string name,
        string? description,
        string iconKey,
        IconType iconType,
        string colorHex,
        CancellationToken ct = default)
    {
        Notebook notebook = await RequireNotebookAsync(notebookId, ct).ConfigureAwait(false);

        notebook.UpdateDetails(name, description, iconKey, iconType, colorHex, _clock.UtcNow);
        await _notebookRepository.SaveChangesAsync(ct).ConfigureAwait(false);

        IReadOnlyDictionary<Guid, int> counts = await _notebookRepository.GetActiveNoteCountsAsync(ct).ConfigureAwait(false);
        return Map(notebook, counts.GetValueOrDefault(notebook.Id, 0));
    }

    public async Task<NotebookSummaryDto> SetArchivedAsync(Guid notebookId, bool isArchived, CancellationToken ct = default)
    {
        Notebook notebook = await RequireNotebookAsync(notebookId, ct).ConfigureAwait(false);
        notebook.SetArchived(isArchived, _clock.UtcNow);
        await _notebookRepository.SaveChangesAsync(ct).ConfigureAwait(false);

        _logger.LogInformation("Notebook {NotebookId} archived state set to {IsArchived}", notebookId, isArchived);
        IReadOnlyDictionary<Guid, int> counts = await _notebookRepository.GetActiveNoteCountsAsync(ct).ConfigureAwait(false);
        return Map(notebook, counts.GetValueOrDefault(notebook.Id, 0));
    }

    public async Task DeleteNotebookAsync(
        Guid notebookId,
        NotebookDeleteMode deleteMode = NotebookDeleteMode.MoveNotesToAnotherNotebook,
        Guid? targetNotebookId = null,
        CancellationToken ct = default)
    {
        Notebook notebook = await RequireNotebookAsync(notebookId, ct).ConfigureAwait(false);
        notebook.EnsureCanDelete();

        IReadOnlyList<Note> notesInNotebook = await _notebookRepository
            .GetActiveNotesInNotebookAsync(notebookId, ct)
            .ConfigureAwait(false);

        if (notesInNotebook.Count > 0 && deleteMode == NotebookDeleteMode.MoveNotesToAnotherNotebook)
        {
            if (!targetNotebookId.HasValue || targetNotebookId.Value == notebookId)
            {
                throw new DomainException("Selecione outro caderno de destino para mover as notas antes de excluir.");
            }

            Notebook targetNotebook = await _notebookRepository.GetByIdAsync(targetNotebookId.Value, ct).ConfigureAwait(false)
                ?? throw new DomainException("O caderno de destino selecionado não foi encontrado.");

            if (targetNotebook.IsArchived)
            {
                throw new DomainException("Não é possível mover notas para um caderno arquivado.");
            }
        }

        DateTimeOffset now = _clock.UtcNow;

        await _notebookRepository.ExecuteInTransactionAsync(async token =>
        {
            if (notesInNotebook.Count > 0)
            {
                if (deleteMode == NotebookDeleteMode.MoveNotesToAnotherNotebook)
                {
                    foreach (Note note in notesInNotebook)
                    {
                        note.MoveToNotebook(targetNotebookId!.Value, now);
                    }
                }
                else
                {
                    foreach (Note note in notesInNotebook)
                    {
                        note.SoftDelete(now);
                    }
                }
            }

            notebook.SoftDelete(now);
            await _notebookRepository.SaveChangesAsync(token).ConfigureAwait(false);
        }, ct).ConfigureAwait(false);

        _logger.LogInformation(
            "Soft-deleted notebook {NotebookId} ({Mode}, affected notes: {Count})",
            notebookId,
            deleteMode,
            notesInNotebook.Count);
    }

    public async Task<NotebookSummaryDto> DuplicateNotebookAsync(Guid notebookId, CancellationToken ct = default)
    {
        Notebook source = await RequireNotebookAsync(notebookId, ct).ConfigureAwait(false);
        DateTimeOffset now = _clock.UtcNow;

        const string suffix = " (Cópia)";
        const int maxNameLen = 120;
        string baseName = source.Name.Trim();
        if (baseName.Length > maxNameLen - suffix.Length)
        {
            baseName = baseName[..(maxNameLen - suffix.Length)].TrimEnd();
        }

        var copy = Notebook.Create(
            string.Concat(baseName, suffix),
            now,
            source.Description,
            source.IconKey,
            source.IconType,
            source.ColorHex,
            isDefault: false);

        await _notebookRepository.AddAsync(copy, ct).ConfigureAwait(false);
        await _notebookRepository.SaveChangesAsync(ct).ConfigureAwait(false);

        _logger.LogInformation("Duplicated notebook {SourceNotebookId} into {CopyNotebookId}", notebookId, copy.Id);
        return Map(copy, 0);
    }

    public async Task<int> MoveAllNotesAsync(Guid sourceNotebookId, Guid targetNotebookId, CancellationToken ct = default)
    {
        if (sourceNotebookId == targetNotebookId)
        {
            throw new DomainException("Selecione um caderno de destino diferente do atual.");
        }

        _ = await RequireNotebookAsync(sourceNotebookId, ct).ConfigureAwait(false);
        Notebook target = await RequireNotebookAsync(targetNotebookId, ct).ConfigureAwait(false);
        if (target.IsArchived)
        {
            throw new DomainException("Não é possível mover notas para um caderno arquivado.");
        }

        IReadOnlyList<Note> notes = await _notebookRepository
            .GetActiveNotesInNotebookAsync(sourceNotebookId, ct)
            .ConfigureAwait(false);

        if (notes.Count == 0)
        {
            return 0;
        }

        DateTimeOffset now = _clock.UtcNow;
        foreach (Note note in notes)
        {
            note.MoveToNotebook(targetNotebookId, now);
        }

        await _notebookRepository.SaveChangesAsync(ct).ConfigureAwait(false);
        _logger.LogInformation("Moved {Count} notes from notebook {Source} to {Target}", notes.Count, sourceNotebookId, targetNotebookId);
        return notes.Count;
    }

    private async Task<Notebook> RequireNotebookAsync(Guid notebookId, CancellationToken ct) =>
        await _notebookRepository.GetByIdAsync(notebookId, ct).ConfigureAwait(false)
        ?? throw new KeyNotFoundException($"Notebook '{notebookId}' was not found.");

    private static NotebookSummaryDto Map(Notebook notebook, int noteCount) => new(
        notebook.Id,
        notebook.Name,
        notebook.Description,
        notebook.IconKey,
        notebook.IconType,
        notebook.ColorHex,
        notebook.IsArchived,
        notebook.IsDefault,
        noteCount,
        notebook.UpdatedAt);
}
