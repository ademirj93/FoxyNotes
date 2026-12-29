using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using FoxyNotes.Application.Abstractions;
using FoxyNotes.Application.Models;
using FoxyNotes.Application.Services;
using FoxyNotes.Domain.Common;
using FoxyNotes.Domain.Documents;
using FoxyNotes.Domain.Entities;
using FoxyNotes.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;

namespace FoxyNotes.Infrastructure.Storage;

internal sealed class LocalDataPortabilityService : IDataPortabilityService
{
    private const long MaxMetadataEntryBytes = 50 * 1024 * 1024; // 50 MB

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    private readonly FoxyNotesDbContext _dbContext;
    private readonly LocalStoragePathProvider _paths;
    private readonly IAttachmentStorage _attachmentStorage;
    private readonly IDateTimeProvider _clock;
    private readonly ILogger<LocalDataPortabilityService> _logger;

    public LocalDataPortabilityService(
        FoxyNotesDbContext dbContext,
        LocalStoragePathProvider paths,
        IAttachmentStorage attachmentStorage,
        IDateTimeProvider clock,
        ILogger<LocalDataPortabilityService> logger)
    {
        _dbContext = dbContext;
        _paths = paths;
        _attachmentStorage = attachmentStorage;
        _clock = clock;
        _logger = logger;
    }

    public async Task<BackupResultDto> CreateBackupAsync(CancellationToken ct = default)
    {
        DateTimeOffset now = _clock.UtcNow;
        string folderName = $"backup-{now:yyyyMMdd-HHmmss-fff}";
        string backupDir = Path.Combine(_paths.BackupsDirectory, folderName);
        Directory.CreateDirectory(backupDir);

        string dbBackupPath = Path.Combine(backupDir, "foxynotes.db");

        // Flush WAL checkpoint and perform online atomic backup
        string sourceConnStr = new SqliteConnectionStringBuilder
        {
            DataSource = _paths.DatabaseFilePath,
            DefaultTimeout = 10,
            Pooling = false
        }.ToString();
        string destConnStr = new SqliteConnectionStringBuilder
        {
            DataSource = dbBackupPath,
            DefaultTimeout = 10,
            Pooling = false
        }.ToString();

        for (int attempt = 1; ; attempt++)
        {
            try
            {
                await using var source = new SqliteConnection(sourceConnStr);
                await using var destination = new SqliteConnection(destConnStr);
                await source.OpenAsync(ct).ConfigureAwait(false);
                await destination.OpenAsync(ct).ConfigureAwait(false);
                source.BackupDatabase(destination);
                break;
            }
            catch (SqliteException ex) when (ex.SqliteErrorCode == 5 && attempt < 4)
            {
                await Task.Delay(50 * attempt, ct).ConfigureAwait(false);
            }
        }

        if (Directory.Exists(_paths.AttachmentsDirectory))
        {
            string attachmentsBackupDir = Path.Combine(backupDir, "attachments");
            CopyDirectoryRecursive(_paths.AttachmentsDirectory, attachmentsBackupDir);
        }

        long totalBytes = ComputeDirectoryBytes(backupDir);
        string infoJson = JsonSerializer.Serialize(new
        {
            CreatedAt = now,
            TotalBytes = totalBytes,
            DatabaseFile = "foxynotes.db"
        }, JsonOptions);
        await File.WriteAllTextAsync(Path.Combine(backupDir, "backup-info.json"), infoJson, ct).ConfigureAwait(false);

        _logger.LogInformation("Created local backup at {BackupDir} ({TotalBytes} bytes)", backupDir, totalBytes);
        return new BackupResultDto(backupDir, dbBackupPath, totalBytes, now);
    }

    public async Task ExportToZipAsync(Stream destinationStream, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(destinationStream);

        List<Notebook> notebooks = await _dbContext.Notebooks.AsNoTracking().Where(x => x.DeletedAt == null).ToListAsync(ct).ConfigureAwait(false);
        List<Tag> tags = await _dbContext.Tags.AsNoTracking().Where(x => x.DeletedAt == null).ToListAsync(ct).ConfigureAwait(false);
        List<Note> notes = await _dbContext.Notes.AsNoTracking().Where(x => x.DeletedAt == null).ToListAsync(ct).ConfigureAwait(false);
        List<NoteTag> noteTags = await _dbContext.NoteTags.AsNoTracking().Where(x => x.DeletedAt == null).ToListAsync(ct).ConfigureAwait(false);
        List<Attachment> attachments = await _dbContext.Attachments.AsNoTracking().Where(x => x.DeletedAt == null).ToListAsync(ct).ConfigureAwait(false);

        var bundle = new ExportBundle(
            SchemaVersion: 1,
            ExportedAt: _clock.UtcNow,
            Notebooks: notebooks.Select(nb => new ExportNotebook(
                nb.Id, nb.Name, nb.Description, nb.IconKey, nb.IconType, nb.ColorHex, nb.IsArchived, nb.IsDefault, nb.CreatedAt)).ToList(),
            Tags: tags.Select(t => new ExportTag(
                t.Id, t.Name, t.ColorHex, t.IconKey, t.IconType, t.CreatedAt)).ToList(),
            Notes: notes.Select(n => new ExportNote(
                n.Id, n.NotebookId, n.Title, n.ContentJson, n.IconKey, n.IconType, n.IsFavorite, n.IsArchived, n.IsPinned, n.CreatedAt)).ToList(),
            NoteTags: noteTags.Select(nt => new ExportNoteTag(
                nt.Id, nt.NoteId, nt.TagId, nt.CreatedAt)).ToList(),
            Attachments: attachments.Select(a => new ExportAttachment(
                a.Id, a.NoteId, a.OriginalFileName, a.StoredFileName, a.ContentType, a.SizeBytes, a.Sha256Hash, a.Kind, a.CreatedAt)).ToList());

        using var archive = new ZipArchive(destinationStream, ZipArchiveMode.Create, leaveOpen: true);

        ZipArchiveEntry manifestEntry = archive.CreateEntry("foxynotes-export.json", CompressionLevel.Optimal);
        await using (Stream entryStream = manifestEntry.Open())
        {
            await JsonSerializer.SerializeAsync(entryStream, bundle, JsonOptions, ct).ConfigureAwait(false);
        }

        foreach (Attachment attachment in attachments)
        {
            string localPath = _attachmentStorage.ResolveSafeFilePath(attachment.Kind, attachment.StoredFileName);
            if (!File.Exists(localPath))
            {
                continue;
            }

            string subFolder = attachment.Kind == AttachmentKind.Image ? "images" : "files";
            string entryName = $"attachments/{subFolder}/{attachment.StoredFileName}";
            ZipArchiveEntry fileEntry = archive.CreateEntry(entryName, CompressionLevel.Optimal);

            await using Stream entryStream = fileEntry.Open();
            await using FileStream fs = File.OpenRead(localPath);
            await fs.CopyToAsync(entryStream, ct).ConfigureAwait(false);
        }

        _logger.LogInformation("Exported {NotesCount} notes and {AttachmentsCount} attachments to ZIP", notes.Count, attachments.Count);
    }

    public async Task<ImportResultDto> ImportFromZipAsync(Stream sourceStream, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(sourceStream);

        using var archive = new ZipArchive(sourceStream, ZipArchiveMode.Read, leaveOpen: true);
        ValidateArchiveSafety(archive);

        ZipArchiveEntry manifestEntry = archive.GetEntry("foxynotes-export.json")
            ?? throw new DomainException("Arquivo de exportação inválido: 'foxynotes-export.json' não encontrado.");

        byte[] manifestBytes = await ReadEntryBoundedAsync(manifestEntry, MaxMetadataEntryBytes, ct).ConfigureAwait(false);
        ExportBundle bundle = JsonSerializer.Deserialize<ExportBundle>(manifestBytes, JsonOptions)
            ?? throw new DomainException("Não foi possível ler o manifesto do arquivo exportado.");

        // Always create a safety backup before mutating the database
        BackupResultDto safetyBackup = await CreateBackupAsync(ct).ConfigureAwait(false);

        int notebooksAdded = 0;
        int tagsAdded = 0;
        int notesAdded = 0;
        int noteTagsAdded = 0;
        int attachmentsAdded = 0;
        int skipped = 0;

        var writtenAttachmentPaths = new List<(AttachmentKind Kind, string StoredFileName)>();

        try
        {
            await using IDbContextTransaction tx = await _dbContext.Database.BeginTransactionAsync(ct).ConfigureAwait(false);

            HashSet<Guid> existingNotebookIds = (await _dbContext.Notebooks.AsNoTracking().Select(x => x.Id).ToListAsync(ct).ConfigureAwait(false)).ToHashSet();
            HashSet<Guid> existingNoteIds = (await _dbContext.Notes.AsNoTracking().Select(x => x.Id).ToListAsync(ct).ConfigureAwait(false)).ToHashSet();
            List<Tag> existingActiveTags = await _dbContext.Tags.AsNoTracking().Where(x => x.DeletedAt == null).ToListAsync(ct).ConfigureAwait(false);
            HashSet<Guid> existingAllTagIds = (await _dbContext.Tags.AsNoTracking().Select(x => x.Id).ToListAsync(ct).ConfigureAwait(false)).ToHashSet();
            HashSet<(Guid NoteId, Guid TagId)> existingActiveLinks = (await _dbContext.NoteTags.AsNoTracking().Where(x => x.DeletedAt == null).Select(x => new { x.NoteId, x.TagId }).ToListAsync(ct).ConfigureAwait(false))
                .Select(x => (x.NoteId, x.TagId))
                .ToHashSet();
            HashSet<Guid> existingAttachmentIds = (await _dbContext.Attachments.AsNoTracking().Select(x => x.Id).ToListAsync(ct).ConfigureAwait(false)).ToHashSet();

            Notebook? defaultLocalNotebook = await _dbContext.Notebooks.AsNoTracking()
                .Where(n => n.DeletedAt == null && !n.IsArchived)
                .OrderByDescending(n => n.IsDefault)
                .FirstOrDefaultAsync(ct)
                .ConfigureAwait(false);

            var notebookIdMap = new Dictionary<Guid, Guid>();
            foreach (ExportNotebook nb in bundle.Notebooks)
            {
                if (existingNotebookIds.Contains(nb.Id))
                {
                    notebookIdMap[nb.Id] = nb.Id;
                    skipped++;
                    continue;
                }

                // Avoid importing a second IsDefault notebook when local already has one
                bool isDefault = nb.IsDefault && defaultLocalNotebook is null;
                var created = Notebook.Create(nb.Name, nb.CreatedAt, nb.Description, nb.IconKey, nb.IconType, nb.ColorHex, isDefault, nb.Id);
                if (nb.IsArchived && !isDefault)
                {
                    created.SetArchived(true, nb.CreatedAt);
                }

                await _dbContext.Notebooks.AddAsync(created, ct).ConfigureAwait(false);
                existingNotebookIds.Add(created.Id);
                notebookIdMap[nb.Id] = created.Id;
                notebooksAdded++;
            }

            var tagIdMap = new Dictionary<Guid, Guid>();
            var activeTagByNormalized = existingActiveTags.ToDictionary(t => t.NormalizedName, t => t.Id, StringComparer.Ordinal);
            foreach (ExportTag tag in bundle.Tags)
            {
                string norm = tag.Name.Trim().ToUpperInvariant();
                if (existingAllTagIds.Contains(tag.Id))
                {
                    tagIdMap[tag.Id] = tag.Id;
                    skipped++;
                    continue;
                }

                if (activeTagByNormalized.TryGetValue(norm, out Guid existingTagId))
                {
                    tagIdMap[tag.Id] = existingTagId;
                    skipped++;
                    continue;
                }

                var created = Tag.Create(tag.Name, tag.CreatedAt, tag.ColorHex, tag.IconKey, tag.IconType, tag.Id);
                await _dbContext.Tags.AddAsync(created, ct).ConfigureAwait(false);
                existingAllTagIds.Add(created.Id);
                activeTagByNormalized[norm] = created.Id;
                tagIdMap[tag.Id] = created.Id;
                tagsAdded++;
            }

            foreach (ExportNote n in bundle.Notes)
            {
                if (existingNoteIds.Contains(n.Id))
                {
                    skipped++;
                    continue;
                }

                Guid targetNotebookId = notebookIdMap.TryGetValue(n.NotebookId, out Guid mappedNb)
                    ? mappedNb
                    : defaultLocalNotebook?.Id ?? throw new DomainException("Nenhum caderno válido encontrado para importar notas.");

                NoteDocument doc = NoteDocument.FromJson(n.ContentJson);
                var created = Note.Create(targetNotebookId, n.Title, doc, n.CreatedAt, n.IconKey, n.IconType, n.Id);
                if (n.IsFavorite)
                {
                    created.SetFavorite(true, n.CreatedAt);
                }

                if (n.IsArchived)
                {
                    created.SetArchived(true, n.CreatedAt);
                }

                if (n.IsPinned)
                {
                    created.SetPinned(true, n.CreatedAt);
                }

                await _dbContext.Notes.AddAsync(created, ct).ConfigureAwait(false);
                existingNoteIds.Add(created.Id);
                notesAdded++;
            }

            foreach (ExportNoteTag nt in bundle.NoteTags)
            {
                if (!existingNoteIds.Contains(nt.NoteId))
                {
                    continue;
                }

                Guid mappedTagId = tagIdMap.TryGetValue(nt.TagId, out Guid resolved) ? resolved : nt.TagId;
                if (!existingActiveLinks.Add((nt.NoteId, mappedTagId)))
                {
                    skipped++;
                    continue;
                }

                await _dbContext.NoteTags.AddAsync(NoteTag.Create(nt.NoteId, mappedTagId, nt.CreatedAt), ct).ConfigureAwait(false);
                noteTagsAdded++;
            }

            foreach (ExportAttachment att in bundle.Attachments)
            {
                if (existingAttachmentIds.Contains(att.Id) || !existingNoteIds.Contains(att.NoteId))
                {
                    skipped++;
                    continue;
                }

                string subFolder = att.Kind == AttachmentKind.Image ? "images" : "files";
                string expectedEntryPath = $"attachments/{subFolder}/{Path.GetFileName(att.StoredFileName)}";
                ZipArchiveEntry? fileEntry = archive.GetEntry(expectedEntryPath);
                if (fileEntry is null)
                {
                    continue;
                }

                byte[] fileBytes = await ReadEntryBoundedAsync(fileEntry, Attachment.MaxSizeBytes, ct).ConfigureAwait(false);
                string computedHash = Convert.ToHexStringLower(SHA256.HashData(fileBytes));
                if (!string.Equals(computedHash, att.Sha256Hash, StringComparison.OrdinalIgnoreCase))
                {
                    throw new DomainException($"Falha na verificação de integridade SHA-256 do anexo '{att.OriginalFileName}'.");
                }

                using var ms = new MemoryStream(fileBytes, writable: false);
                StoredAttachmentResult stored = await _attachmentStorage
                    .SaveAsync(att.Id, att.OriginalFileName, ms, ct)
                    .ConfigureAwait(false);

                writtenAttachmentPaths.Add((stored.Kind, stored.StoredFileName));

                var entity = Attachment.Create(
                    att.NoteId,
                    stored.SafeOriginalFileName,
                    stored.StoredFileName,
                    stored.ContentType,
                    stored.SizeBytes,
                    stored.Sha256Hash,
                    stored.Kind,
                    att.CreatedAt,
                    id: att.Id);

                await _dbContext.Attachments.AddAsync(entity, ct).ConfigureAwait(false);
                existingAttachmentIds.Add(entity.Id);
                attachmentsAdded++;
            }

            await _dbContext.SaveChangesAsync(ct).ConfigureAwait(false);
            await tx.CommitAsync(ct).ConfigureAwait(false);

            _logger.LogInformation(
                "Imported data bundle: +{Notebooks} notebooks, +{Tags} tags, +{Notes} notes, +{Attachments} attachments ({Skipped} skipped)",
                notebooksAdded, tagsAdded, notesAdded, attachmentsAdded, skipped);

            return new ImportResultDto(
                notebooksAdded,
                tagsAdded,
                notesAdded,
                noteTagsAdded,
                attachmentsAdded,
                skipped,
                safetyBackup.BackupDirectory);
        }
        catch
        {
            foreach ((AttachmentKind kind, string storedFileName) in writtenAttachmentPaths)
            {
                _attachmentStorage.DeleteIfExists(kind, storedFileName);
            }

            throw;
        }
    }

    private static void ValidateArchiveSafety(ZipArchive archive)
    {
        if (archive.Entries.Count > 10000)
        {
            throw new DomainException("Arquivo ZIP excede o limite de entradas permitidas.");
        }

        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            string normalized = entry.FullName.Replace('\\', '/');
            if (normalized.StartsWith('/') || normalized.Contains("..", StringComparison.Ordinal))
            {
                throw new DomainException($"Entrada insegura detectada no ZIP: '{entry.FullName}'.");
            }
        }
    }

    private static async Task<byte[]> ReadEntryBoundedAsync(ZipArchiveEntry entry, long maxBytes, CancellationToken ct)
    {
        if (entry.Length > maxBytes)
        {
            throw new DomainException($"Entrada '{entry.FullName}' excede o tamanho máximo permitido.");
        }

        await using Stream stream = entry.Open();
        using var ms = new MemoryStream();
        byte[] buffer = new byte[81920];
        long total = 0;

        while (true)
        {
            int read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            total += read;
            if (total > maxBytes)
            {
                throw new DomainException($"Entrada '{entry.FullName}' excede o tamanho máximo permitido.");
            }

            ms.Write(buffer, 0, read);
        }

        return ms.ToArray();
    }

    private static void CopyDirectoryRecursive(string sourceDir, string destinationDir)
    {
        Directory.CreateDirectory(destinationDir);
        foreach (string file in Directory.EnumerateFiles(sourceDir))
        {
            string destFile = Path.Combine(destinationDir, Path.GetFileName(file));
            File.Copy(file, destFile, overwrite: true);
        }

        foreach (string dir in Directory.EnumerateDirectories(sourceDir))
        {
            string destSub = Path.Combine(destinationDir, Path.GetFileName(dir));
            CopyDirectoryRecursive(dir, destSub);
        }
    }

    private static long ComputeDirectoryBytes(string path) =>
        new DirectoryInfo(path).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length);

    private sealed record ExportBundle(
        int SchemaVersion,
        DateTimeOffset ExportedAt,
        IReadOnlyList<ExportNotebook> Notebooks,
        IReadOnlyList<ExportTag> Tags,
        IReadOnlyList<ExportNote> Notes,
        IReadOnlyList<ExportNoteTag> NoteTags,
        IReadOnlyList<ExportAttachment> Attachments);

    private sealed record ExportNotebook(
        Guid Id,
        string Name,
        string? Description,
        string IconKey,
        IconType IconType,
        string ColorHex,
        bool IsArchived,
        bool IsDefault,
        DateTimeOffset CreatedAt);

    private sealed record ExportTag(
        Guid Id,
        string Name,
        string ColorHex,
        string IconKey,
        IconType IconType,
        DateTimeOffset CreatedAt);

    private sealed record ExportNote(
        Guid Id,
        Guid NotebookId,
        string Title,
        string ContentJson,
        string IconKey,
        IconType IconType,
        bool IsFavorite,
        bool IsArchived,
        bool IsPinned,
        DateTimeOffset CreatedAt);

    private sealed record ExportNoteTag(
        Guid Id,
        Guid NoteId,
        Guid TagId,
        DateTimeOffset CreatedAt);

    private sealed record ExportAttachment(
        Guid Id,
        Guid NoteId,
        string OriginalFileName,
        string StoredFileName,
        string ContentType,
        long SizeBytes,
        string Sha256Hash,
        AttachmentKind Kind,
        DateTimeOffset CreatedAt);
}
