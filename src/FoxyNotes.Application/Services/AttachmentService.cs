using FoxyNotes.Application.Abstractions;
using FoxyNotes.Application.Models;
using FoxyNotes.Domain.Common;
using FoxyNotes.Domain.Entities;
using Microsoft.Extensions.Logging;

namespace FoxyNotes.Application.Services;

public interface IAttachmentService
{
    Task<IReadOnlyList<AttachmentDto>> GetAttachmentsForNoteAsync(Guid noteId, CancellationToken ct = default);
    Task<AttachmentDto?> GetAttachmentByIdAsync(Guid attachmentId, CancellationToken ct = default);
    Task<AttachmentDto> AddAttachmentAsync(
        Guid noteId,
        string originalFileName,
        Stream contentStream,
        CancellationToken ct = default);
    Task RemoveAttachmentAsync(Guid attachmentId, CancellationToken ct = default);
}

public sealed class AttachmentService : IAttachmentService
{
    private readonly IAttachmentRepository _attachmentRepository;
    private readonly INoteRepository _noteRepository;
    private readonly IAttachmentStorage _attachmentStorage;
    private readonly IDateTimeProvider _clock;
    private readonly ILogger<AttachmentService> _logger;

    public AttachmentService(
        IAttachmentRepository attachmentRepository,
        INoteRepository noteRepository,
        IAttachmentStorage attachmentStorage,
        IDateTimeProvider clock,
        ILogger<AttachmentService> logger)
    {
        _attachmentRepository = attachmentRepository;
        _noteRepository = noteRepository;
        _attachmentStorage = attachmentStorage;
        _clock = clock;
        _logger = logger;
    }

    public async Task<IReadOnlyList<AttachmentDto>> GetAttachmentsForNoteAsync(Guid noteId, CancellationToken ct = default)
    {
        IReadOnlyList<Attachment> items = await _attachmentRepository.GetByNoteIdAsync(noteId, ct).ConfigureAwait(false);
        return items.Select(MapToDto).ToList();
    }

    public async Task<AttachmentDto?> GetAttachmentByIdAsync(Guid attachmentId, CancellationToken ct = default)
    {
        Attachment? item = await _attachmentRepository.GetByIdAsync(attachmentId, ct).ConfigureAwait(false);
        return item is null ? null : MapToDto(item);
    }

    public async Task<AttachmentDto> AddAttachmentAsync(
        Guid noteId,
        string originalFileName,
        Stream contentStream,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(contentStream);

        Note note = await _noteRepository.GetByIdAsync(noteId, ct).ConfigureAwait(false)
            ?? throw new KeyNotFoundException($"Nota '{noteId}' não encontrada.");

        Guid attachmentId = Guid.CreateVersion7();
        StoredAttachmentResult stored = await _attachmentStorage
            .SaveAsync(attachmentId, originalFileName, contentStream, ct)
            .ConfigureAwait(false);

        try
        {
            var entity = Attachment.Create(
                note.Id,
                stored.SafeOriginalFileName,
                stored.StoredFileName,
                stored.ContentType,
                stored.SizeBytes,
                stored.Sha256Hash,
                stored.Kind,
                _clock.UtcNow,
                id: attachmentId);

            await _attachmentRepository.AddAsync(entity, ct).ConfigureAwait(false);
            await _attachmentRepository.SaveChangesAsync(ct).ConfigureAwait(false);

            _logger.LogInformation(
                "Added {Kind} attachment {AttachmentId} ({SizeBytes} bytes) to note {NoteId}",
                entity.Kind,
                entity.Id,
                entity.SizeBytes,
                note.Id);

            return MapToDto(entity);
        }
        catch
        {
            _attachmentStorage.DeleteIfExists(stored.Kind, stored.StoredFileName);
            throw;
        }
    }

    public async Task RemoveAttachmentAsync(Guid attachmentId, CancellationToken ct = default)
    {
        Attachment? attachment = await _attachmentRepository.GetByIdAsync(attachmentId, ct).ConfigureAwait(false);
        if (attachment is null)
        {
            return;
        }

        attachment.SoftDelete(_clock.UtcNow);
        await _attachmentRepository.SaveChangesAsync(ct).ConfigureAwait(false);

        // Remove local blob only if never synced; synced tombstones keep metadata until sync propagates
        if (attachment.LastSyncedVersion == 0)
        {
            _attachmentStorage.DeleteIfExists(attachment.Kind, attachment.StoredFileName);
        }

        _logger.LogInformation("Soft-deleted attachment {AttachmentId}", attachmentId);
    }

    private AttachmentDto MapToDto(Attachment entity) => new(
        entity.Id,
        entity.NoteId,
        entity.OriginalFileName,
        entity.StoredFileName,
        entity.ContentType,
        entity.SizeBytes,
        entity.Sha256Hash,
        entity.Kind,
        _attachmentStorage.ResolveSafeFilePath(entity.Kind, entity.StoredFileName),
        entity.CreatedAt);
}
