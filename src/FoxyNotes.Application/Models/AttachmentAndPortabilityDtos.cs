using FoxyNotes.Domain.Entities;

namespace FoxyNotes.Application.Models;

public sealed record AttachmentDto(
    Guid Id,
    Guid NoteId,
    string OriginalFileName,
    string StoredFileName,
    string ContentType,
    long SizeBytes,
    string Sha256Hash,
    AttachmentKind Kind,
    string LocalFilePath,
    DateTimeOffset CreatedAt);

public sealed record BackupResultDto(
    string BackupDirectory,
    string DatabaseBackupPath,
    long TotalBytes,
    DateTimeOffset CreatedAt);

public sealed record ImportResultDto(
    int NotebooksAdded,
    int TagsAdded,
    int NotesAdded,
    int NoteTagsAdded,
    int AttachmentsAdded,
    int SkippedExistingCount,
    string SafetyBackupDirectory);
