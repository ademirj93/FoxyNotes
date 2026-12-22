using System.Text.Json;
using FoxyNotes.Application.Abstractions;
using FoxyNotes.Application.Models;
using FoxyNotes.Domain.Common;
using FoxyNotes.Domain.Documents;
using FoxyNotes.Domain.Entities;
using FoxyNotes.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;

namespace FoxyNotes.Sync;

internal sealed record DownloadedRemoteSnapshot(
    RemoteSyncManifest? Manifest,
    string? ManifestETagOrRev,
    RemoteCatalogData? Catalog,
    string? CatalogETagOrRev,
    Dictionary<Guid, RemoteNotePayload> DownloadedShards,
    bool HasRemoteData);

internal sealed record OutgoingSyncPlan(
    List<Attachment> AttachmentsToUpload,
    List<RemoteNotebookDto> NotebookShardsToUpload,
    List<RemoteNotePayload> NoteShardsToUpload,
    Dictionary<string, RemoteNoteIndexEntry> OutgoingNoteIndex,
    RemoteCatalogData OutgoingCatalog,
    List<SyncableEntity> EntitiesToMarkSyncedAfterManifest,
    Dictionary<Guid, long> TargetVersionsById,
    int DownloadedNotebooks,
    int DownloadedNotes,
    int DownloadedAttachments,
    int ConflictsDetected);

internal sealed class SyncWorkspaceApplier
{
    private readonly IAttachmentStorage _attachmentStorage;
    private readonly IStoragePathProvider _paths;
    private readonly ILogger _logger;

    public SyncWorkspaceApplier(
        IAttachmentStorage attachmentStorage,
        IStoragePathProvider paths,
        ILogger logger)
    {
        _attachmentStorage = attachmentStorage;
        _paths = paths;
        _logger = logger;
    }

    public async Task<DownloadedRemoteSnapshot> FetchRemoteSnapshotAsync(
        ICloudStorageProvider provider,
        IReadOnlyDictionary<Guid, string>? localNoteHashes,
        bool downloadAllNoteShards,
        CancellationToken ct)
    {
        CloudRemoteFile? manifestMeta = await provider
            .GetFileMetadataAsync(RemoteSyncPaths.ManifestPath, ct)
            .ConfigureAwait(false);

        RemoteSyncManifest? manifest = manifestMeta is not null
            ? await DownloadJsonAsync<RemoteSyncManifest>(provider, RemoteSyncPaths.ManifestPath, ct).ConfigureAwait(false)
            : null;

        CloudRemoteFile? catalogMeta = await provider
            .GetFileMetadataAsync(RemoteSyncPaths.CatalogPath, ct)
            .ConfigureAwait(false);

        RemoteCatalogData? catalog = catalogMeta is not null
            ? await DownloadJsonAsync<RemoteCatalogData>(provider, RemoteSyncPaths.CatalogPath, ct).ConfigureAwait(false)
            : null;

        var downloadedShards = new Dictionary<Guid, RemoteNotePayload>();

        if (manifest is not null && manifest.Notes.Count > 0)
        {
            foreach (RemoteNoteIndexEntry entry in manifest.Notes.Values)
            {
                bool needsDownload = downloadAllNoteShards
                    || localNoteHashes is null
                    || !localNoteHashes.TryGetValue(entry.NoteId, out string? localHash)
                    || !string.Equals(localHash, entry.ContentHash, StringComparison.OrdinalIgnoreCase);

                if (!needsDownload)
                {
                    continue;
                }

                string shardPath = string.IsNullOrWhiteSpace(entry.RelativePath)
                    ? RemoteSyncPaths.NoteShardPath(entry.NoteId)
                    : entry.RelativePath;

                CloudRemoteFile? shardMeta = await provider.GetFileMetadataAsync(shardPath, ct).ConfigureAwait(false);
                if (shardMeta is null)
                {
                    continue;
                }

                RemoteNotePayload? payload = await DownloadJsonAsync<RemoteNotePayload>(provider, shardPath, ct).ConfigureAwait(false);
                if (payload is not null)
                {
                    downloadedShards[payload.Id] = payload;
                }
            }
        }
        else if (catalog is not null)
        {
            // Fallback for cloud workspaces without manifest.json
            IReadOnlyList<CloudRemoteFile> shardFiles = await provider
                .ListFilesAsync(RemoteSyncPaths.NotesDirectory, ct)
                .ConfigureAwait(false);

            foreach (CloudRemoteFile file in shardFiles)
            {
                if (!file.RelativePath.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                RemoteNotePayload? payload = await DownloadJsonAsync<RemoteNotePayload>(provider, file.RelativePath, ct).ConfigureAwait(false);
                if (payload is not null)
                {
                    downloadedShards[payload.Id] = payload;
                }
            }
        }

        bool hasRemoteData = manifest is not null || catalog is not null;
        return new DownloadedRemoteSnapshot(
            manifest,
            manifestMeta?.ETagOrRev,
            catalog,
            catalogMeta?.ETagOrRev,
            downloadedShards,
            hasRemoteData);
    }

    public async Task<SyncExecutionResultDto> ReplaceLocalWithRemoteAsync(
        FoxyNotesDbContext dbContext,
        ICloudStorageProvider provider,
        DownloadedRemoteSnapshot snapshot,
        DateTimeOffset now,
        CancellationToken ct)
    {
        RemoteCatalogData catalog = snapshot.Catalog
            ?? new RemoteCatalogData(1, now, "cloud", [], [], [], []);

        // 1. Download and SHA-256 verify all active remote attachments BEFORE mutating local DB or files.
        var verifiedAttachments = new Dictionary<Guid, byte[]>();
        foreach (RemoteAttachmentDto att in catalog.Attachments)
        {
            if (att.DeletedAt.HasValue)
            {
                continue;
            }

            byte[] bytes = await DownloadAndVerifyAttachmentBytesAsync(provider, att, ct).ConfigureAwait(false);
            verifiedAttachments[att.Id] = bytes;
        }

        // 2. Atomically replace local database contents inside a SQLite transaction.
        await using IDbContextTransaction tx = await dbContext.Database.BeginTransactionAsync(ct).ConfigureAwait(false);

        await dbContext.NoteTags.ExecuteDeleteAsync(ct).ConfigureAwait(false);
        await dbContext.Attachments.ExecuteDeleteAsync(ct).ConfigureAwait(false);
        await dbContext.Notes.ExecuteDeleteAsync(ct).ConfigureAwait(false);
        await dbContext.Tags.ExecuteDeleteAsync(ct).ConfigureAwait(false);
        await dbContext.Notebooks.ExecuteDeleteAsync(ct).ConfigureAwait(false);
        await dbContext.SyncConflicts.ExecuteDeleteAsync(ct).ConfigureAwait(false);
        dbContext.ChangeTracker.Clear();

        if (dbContext.Database.IsSqlite())
        {
            await dbContext.Database.ExecuteSqlRawAsync("DELETE FROM NotesFts;", ct).ConfigureAwait(false);
        }

        ClearLocalAttachmentDirectories();

        var validNotebookIds = new HashSet<Guid>();
        Guid? fallbackNotebookId = null;
        int notebooksAdded = 0;

        foreach (RemoteNotebookDto rnb in catalog.Notebooks)
        {
            Notebook nb = Notebook.CreateFromRemote(
                rnb.Id,
                rnb.Name,
                rnb.Description,
                rnb.IconKey,
                rnb.IconType,
                rnb.ColorHex,
                rnb.IsArchived,
                rnb.IsDefault,
                rnb.CreatedAt,
                rnb.UpdatedAt,
                rnb.DeletedAt,
                rnb.Version);
            dbContext.Notebooks.Add(nb);
            validNotebookIds.Add(nb.Id);
            if (!nb.IsDeleted)
            {
                if (nb.IsDefault || fallbackNotebookId is null)
                {
                    fallbackNotebookId = nb.Id;
                }
                notebooksAdded++;
            }
        }

        if (fallbackNotebookId is null)
        {
            Notebook fallback = Notebook.Create(
                name: "Geral",
                now: now,
                description: "Caderno padrão para anotações rápidas",
                iconKey: Notebook.DefaultIconKey,
                iconType: IconType.Emoji,
                colorHex: Notebook.DefaultColorHex,
                isDefault: true);
            dbContext.Notebooks.Add(fallback);
            validNotebookIds.Add(fallback.Id);
            fallbackNotebookId = fallback.Id;
        }

        var validTagIds = new HashSet<Guid>();
        var activeNormalizedTags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (RemoteTagDto rtag in catalog.Tags)
        {
            if (!rtag.DeletedAt.HasValue && !activeNormalizedTags.Add(rtag.Name.Trim().ToUpperInvariant()))
            {
                continue;
            }

            Tag tag = Tag.CreateFromRemote(
                rtag.Id,
                rtag.Name,
                rtag.ColorHex,
                rtag.IconKey,
                rtag.IconType,
                rtag.CreatedAt,
                rtag.UpdatedAt,
                rtag.DeletedAt,
                rtag.Version);
            dbContext.Tags.Add(tag);
            validTagIds.Add(tag.Id);
        }

        var validNoteIds = new HashSet<Guid>();
        int notesAdded = 0;

        foreach (RemoteNotePayload rn in snapshot.DownloadedShards.Values)
        {
            Guid targetNotebookId = validNotebookIds.Contains(rn.NotebookId)
                ? rn.NotebookId
                : fallbackNotebookId.Value;

            NoteDocument doc = NoteDocument.FromJson(rn.ContentJson);
            Note note = Note.CreateFromRemote(
                rn.Id,
                targetNotebookId,
                rn.Title,
                doc,
                rn.IconKey,
                rn.IconType,
                rn.IsFavorite,
                rn.IsArchived,
                rn.IsPinned,
                rn.CreatedAt,
                rn.UpdatedAt,
                rn.DeletedAt,
                rn.Version);
            dbContext.Notes.Add(note);
            validNoteIds.Add(note.Id);
            if (!note.IsDeleted)
            {
                notesAdded++;
            }
        }

        var activeLinksSeen = new HashSet<(Guid NoteId, Guid TagId)>();
        foreach (RemoteNoteTagDto link in catalog.NoteTags)
        {
            if (!validNoteIds.Contains(link.NoteId) || !validTagIds.Contains(link.TagId))
            {
                continue;
            }

            if (!link.DeletedAt.HasValue && !activeLinksSeen.Add((link.NoteId, link.TagId)))
            {
                continue;
            }

            dbContext.NoteTags.Add(NoteTag.CreateFromRemote(
                link.Id,
                link.NoteId,
                link.TagId,
                link.CreatedAt,
                link.UpdatedAt,
                link.DeletedAt,
                link.Version));
        }

        int attachmentsSaved = 0;
        foreach (RemoteAttachmentDto ratt in catalog.Attachments)
        {
            if (!validNoteIds.Contains(ratt.NoteId))
            {
                continue;
            }

            string storedFileName = ratt.StoredFileName;
            string sha = ratt.Sha256Hash;
            long size = ratt.SizeBytes;
            string contentType = ratt.ContentType;
            AttachmentKind kind = ratt.Kind;

            if (!ratt.DeletedAt.HasValue && verifiedAttachments.TryGetValue(ratt.Id, out byte[]? bytes))
            {
                await using var ms = new MemoryStream(bytes, writable: false);
                StoredAttachmentResult stored = await _attachmentStorage
                    .SaveAsync(ratt.Id, ratt.OriginalFileName, ms, ct)
                    .ConfigureAwait(false);
                storedFileName = stored.StoredFileName;
                sha = stored.Sha256Hash;
                size = stored.SizeBytes;
                contentType = stored.ContentType;
                kind = stored.Kind;
                attachmentsSaved++;
            }

            dbContext.Attachments.Add(Attachment.CreateFromRemote(
                ratt.Id,
                ratt.NoteId,
                ratt.OriginalFileName,
                storedFileName,
                contentType,
                size,
                sha,
                kind,
                ratt.CreatedAt,
                ratt.UpdatedAt,
                ratt.DeletedAt,
                ratt.Version));
        }

        await dbContext.SaveChangesAsync(ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);

        return new SyncExecutionResultDto(
            Succeeded: true,
            UploadedNotebooks: 0,
            DownloadedNotebooks: notebooksAdded,
            UploadedNotes: 0,
            DownloadedNotes: notesAdded,
            UploadedAttachments: 0,
            DownloadedAttachments: attachmentsSaved,
            ConflictsDetected: 0,
            CompletedAt: now,
            SummaryMessage: $"Estrutura da nuvem aplicada: {notesAdded} nota(s) e {attachmentsSaved} anexo(s) baixados.");
    }

    public async Task<OutgoingSyncPlan> MergeAndPrepareOutgoingPlanAsync(
        FoxyNotesDbContext dbContext,
        ICloudStorageProvider provider,
        DownloadedRemoteSnapshot snapshot,
        string deviceId,
        bool isInitialMerge,
        DateTimeOffset now,
        CancellationToken ct,
        IReadOnlySet<string>? existingRemoteNotebookFileNames = null)
    {
        RemoteCatalogData remoteCatalog = snapshot.Catalog
            ?? new RemoteCatalogData(1, now, deviceId, [], [], [], []);

        List<Notebook> localNotebooks = await dbContext.Notebooks.ToListAsync(ct).ConfigureAwait(false);
        List<Tag> localTags = await dbContext.Tags.ToListAsync(ct).ConfigureAwait(false);
        List<Note> localNotes = await dbContext.Notes.ToListAsync(ct).ConfigureAwait(false);
        List<NoteTag> localNoteTags = await dbContext.NoteTags.ToListAsync(ct).ConfigureAwait(false);
        List<Attachment> localAttachments = await dbContext.Attachments.ToListAsync(ct).ConfigureAwait(false);
        List<SyncConflictRecord> unresolvedConflicts = await dbContext.SyncConflicts
            .Where(c => c.ResolvedAt == null)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        var unresolvedSet = unresolvedConflicts
            .Select(c => (c.EntityType, c.EntityId))
            .ToHashSet();

        // Pre-fetch binaries for any active remote attachment not yet stored locally so DB updates never leave broken refs.
        Dictionary<Guid, Attachment> localAttById = localAttachments.ToDictionary(x => x.Id);
        Dictionary<Guid, byte[]> preDownloadedAttachments = new();
        foreach (RemoteAttachmentDto ratt in remoteCatalog.Attachments)
        {
            if (ratt.DeletedAt.HasValue)
            {
                continue;
            }

            if (!localAttById.TryGetValue(ratt.Id, out Attachment? existingAtt)
                || !File.Exists(_attachmentStorage.ResolveSafeFilePath(existingAtt.Kind, existingAtt.StoredFileName)))
            {
                // Avoid overwriting attachments for notes with pending unresolved conflicts if ID matches differently
                byte[] bytes = await DownloadAndVerifyAttachmentBytesAsync(provider, ratt, ct).ConfigureAwait(false);
                preDownloadedAttachments[ratt.Id] = bytes;
            }
        }

        await using IDbContextTransaction tx = await dbContext.Database.BeginTransactionAsync(ct).ConfigureAwait(false);

        int downloadedNotebooks = 0;
        int downloadedNotes = 0;
        int downloadedAttachments = 0;
        int conflictsDetected = 0;
        var toMarkSynced = new List<SyncableEntity>();
        var targetVersions = new Dictionary<Guid, long>();

        // 1. Clean empty unedited default placeholder on fresh secondary device during initial merge
        if (isInitialMerge && remoteCatalog.Notebooks.Any(n => !n.DeletedAt.HasValue && n.IsDefault))
        {
            foreach (Notebook candidate in localNotebooks
                .Where(nb => nb.IsDefault
                             && nb.Name == "Geral"
                             && nb.Version == 1
                             && nb.LastSyncedVersion == 0
                             && !nb.IsDeleted
                             && remoteCatalog.Notebooks.All(r => r.Id != nb.Id))
                .ToList())
            {
                bool hasNotes = localNotes.Any(n => n.NotebookId == candidate.Id);
                if (!hasNotes)
                {
                    dbContext.Notebooks.Remove(candidate);
                    localNotebooks.Remove(candidate);
                }
            }
        }

        // 2. Merge Notebooks
        Dictionary<Guid, Notebook> localNbMap = localNotebooks.ToDictionary(x => x.Id);
        Dictionary<Guid, RemoteNotebookDto> remoteNbMap = remoteCatalog.Notebooks.ToDictionary(x => x.Id);
        var outgoingNotebooks = new List<RemoteNotebookDto>();
        var notebookShardsToUpload = new List<RemoteNotebookDto>();

        foreach (RemoteNotebookDto rnb in remoteCatalog.Notebooks)
        {
            if (!localNbMap.TryGetValue(rnb.Id, out Notebook? lnb))
            {
                var created = Notebook.CreateFromRemote(
                    rnb.Id, rnb.Name, rnb.Description, rnb.IconKey, rnb.IconType, rnb.ColorHex,
                    rnb.IsArchived, rnb.IsDefault, rnb.CreatedAt, rnb.UpdatedAt, rnb.DeletedAt, rnb.Version);
                dbContext.Notebooks.Add(created);
                localNbMap[created.Id] = created;
                outgoingNotebooks.Add(rnb);
                if (existingRemoteNotebookFileNames is not null &&
                    !existingRemoteNotebookFileNames.Contains($"{rnb.Id:D}.json"))
                {
                    notebookShardsToUpload.Add(rnb);
                }
                if (!created.IsDeleted)
                {
                    downloadedNotebooks++;
                }
                continue;
            }

            string localHash = lnb.ComputeHash();
            bool hasConflict = unresolvedSet.Contains(("Notebook", lnb.Id));
            bool isDirty = IsLocalDirty(lnb);

            if (string.Equals(localHash, rnb.ContentHash, StringComparison.OrdinalIgnoreCase) && !hasConflict)
            {
                if (lnb.SyncStatus != SyncStatus.Synced || lnb.LastSyncedVersion < rnb.Version)
                {
                    lnb.MarkSynced(Math.Max(lnb.LastSyncedVersion, rnb.Version), localHash);
                }
                outgoingNotebooks.Add(rnb);
                if (existingRemoteNotebookFileNames is not null &&
                    !existingRemoteNotebookFileNames.Contains($"{rnb.Id:D}.json"))
                {
                    notebookShardsToUpload.Add(rnb);
                }
            }
            else if (hasConflict)
            {
                lnb.MarkConflict();
                outgoingNotebooks.Add(rnb);
            }
            else if (!isDirty)
            {
                lnb.ApplyRemoteUpdate(
                    rnb.Name, rnb.Description, rnb.IconKey, rnb.IconType, rnb.ColorHex,
                    rnb.IsArchived, rnb.IsDefault, rnb.CreatedAt, rnb.UpdatedAt, rnb.DeletedAt, rnb.Version);
                outgoingNotebooks.Add(rnb);
                if (existingRemoteNotebookFileNames is not null &&
                    !existingRemoteNotebookFileNames.Contains($"{rnb.Id:D}.json"))
                {
                    notebookShardsToUpload.Add(rnb);
                }
                if (!lnb.IsDeleted)
                {
                    downloadedNotebooks++;
                }
            }
            else if (lnb.LastSyncedVersion > 0 && rnb.Version == lnb.LastSyncedVersion)
            {
                long nextVer = Math.Max(lnb.Version, rnb.Version + 1);
                RemoteNotebookDto updatedDto = RemoteNotebookDto.FromEntity(lnb, nextVer);
                outgoingNotebooks.Add(updatedDto);
                notebookShardsToUpload.Add(updatedDto);
                toMarkSynced.Add(lnb);
                targetVersions[lnb.Id] = nextVer;
            }
            else
            {
                AddOrUpdateConflict(
                    dbContext,
                    unresolvedConflicts,
                    "Notebook",
                    lnb.Id,
                    SyncJson.SerializeString(RemoteNotebookDto.FromEntity(lnb)),
                    SyncJson.SerializeString(rnb),
                    lnb.Version,
                    rnb.Version,
                    snapshot.Manifest?.DeviceId,
                    now);
                lnb.MarkConflict();
                unresolvedSet.Add(("Notebook", lnb.Id));
                outgoingNotebooks.Add(rnb);
                conflictsDetected++;
            }
        }

        foreach (Notebook lnb in localNbMap.Values)
        {
            if (remoteNbMap.ContainsKey(lnb.Id))
            {
                continue;
            }

            long nextVer = Math.Max(1, lnb.Version);
            RemoteNotebookDto newDto = RemoteNotebookDto.FromEntity(lnb, nextVer);
            outgoingNotebooks.Add(newDto);
            notebookShardsToUpload.Add(newDto);
            toMarkSynced.Add(lnb);
            targetVersions[lnb.Id] = nextVer;
        }

        Guid? fallbackNotebookId = localNbMap.Values
            .Where(nb => !nb.IsDeleted)
            .OrderByDescending(nb => nb.IsDefault)
            .Select(nb => (Guid?)nb.Id)
            .FirstOrDefault()
            ?? localNbMap.Values.Select(nb => (Guid?)nb.Id).FirstOrDefault();

        // 3. Merge Tags (guarding NormalizedName unique index)
        Dictionary<Guid, Tag> localTagMap = localTags.ToDictionary(x => x.Id);
        Dictionary<Guid, RemoteTagDto> remoteTagMap = remoteCatalog.Tags.ToDictionary(x => x.Id);
        var remappedTagIds = new Dictionary<Guid, Guid>();
        var outgoingTags = new List<RemoteTagDto>();

        foreach (RemoteTagDto rtag in remoteCatalog.Tags)
        {
            if (!localTagMap.TryGetValue(rtag.Id, out Tag? ltag))
            {
                string norm = rtag.Name.Trim().ToUpperInvariant();
                if (!rtag.DeletedAt.HasValue)
                {
                    Tag? collidingLocal = localTagMap.Values.FirstOrDefault(
                        t => !t.IsDeleted && t.Id != rtag.Id && string.Equals(t.NormalizedName, norm, StringComparison.OrdinalIgnoreCase));

                    if (collidingLocal is not null)
                    {
                        if (collidingLocal.LastSyncedVersion == 0)
                        {
                            // Remap un-synced local-only tag references onto the existing remote UUID
                            remappedTagIds[collidingLocal.Id] = rtag.Id;
                            dbContext.Tags.Remove(collidingLocal);
                            localTagMap.Remove(collidingLocal.Id);
                        }
                        else
                        {
                            string suffix = $" ({collidingLocal.Id.ToString("N")[..4]})";
                            int maxBaseLen = Math.Max(1, 60 - suffix.Length);
                            string safeName = collidingLocal.Name.Length > maxBaseLen
                                ? string.Concat(collidingLocal.Name.AsSpan(0, maxBaseLen), suffix)
                                : string.Concat(collidingLocal.Name, suffix);
                            collidingLocal.Update(safeName, collidingLocal.ColorHex, collidingLocal.IconKey, collidingLocal.IconType, now);
                        }
                    }
                }

                var created = Tag.CreateFromRemote(
                    rtag.Id, rtag.Name, rtag.ColorHex, rtag.IconKey, rtag.IconType,
                    rtag.CreatedAt, rtag.UpdatedAt, rtag.DeletedAt, rtag.Version);
                dbContext.Tags.Add(created);
                localTagMap[created.Id] = created;
                outgoingTags.Add(rtag);
                continue;
            }

            string localHash = ltag.ComputeHash();
            bool hasConflict = unresolvedSet.Contains(("Tag", ltag.Id));
            bool isDirty = IsLocalDirty(ltag);

            if (string.Equals(localHash, rtag.ContentHash, StringComparison.OrdinalIgnoreCase) && !hasConflict)
            {
                if (ltag.SyncStatus != SyncStatus.Synced || ltag.LastSyncedVersion < rtag.Version)
                {
                    ltag.MarkSynced(Math.Max(ltag.LastSyncedVersion, rtag.Version), localHash);
                }
                outgoingTags.Add(rtag);
            }
            else if (hasConflict)
            {
                ltag.MarkConflict();
                outgoingTags.Add(rtag);
            }
            else if (!isDirty)
            {
                ltag.ApplyRemoteUpdate(
                    rtag.Name, rtag.ColorHex, rtag.IconKey, rtag.IconType,
                    rtag.CreatedAt, rtag.UpdatedAt, rtag.DeletedAt, rtag.Version);
                outgoingTags.Add(rtag);
            }
            else if (ltag.LastSyncedVersion > 0 && rtag.Version == ltag.LastSyncedVersion)
            {
                long nextVer = Math.Max(ltag.Version, rtag.Version + 1);
                outgoingTags.Add(RemoteTagDto.FromEntity(ltag, nextVer));
                toMarkSynced.Add(ltag);
                targetVersions[ltag.Id] = nextVer;
            }
            else
            {
                AddOrUpdateConflict(
                    dbContext,
                    unresolvedConflicts,
                    "Tag",
                    ltag.Id,
                    SyncJson.SerializeString(RemoteTagDto.FromEntity(ltag)),
                    SyncJson.SerializeString(rtag),
                    ltag.Version,
                    rtag.Version,
                    snapshot.Manifest?.DeviceId,
                    now);
                ltag.MarkConflict();
                unresolvedSet.Add(("Tag", ltag.Id));
                outgoingTags.Add(rtag);
                conflictsDetected++;
            }
        }

        foreach (Tag ltag in localTagMap.Values)
        {
            if (remoteTagMap.ContainsKey(ltag.Id))
            {
                continue;
            }

            long nextVer = Math.Max(1, ltag.Version);
            outgoingTags.Add(RemoteTagDto.FromEntity(ltag, nextVer));
            toMarkSynced.Add(ltag);
            targetVersions[ltag.Id] = nextVer;
        }

        // Apply any local Tag remaps cleanly on NoteTags before merging links
        if (remappedTagIds.Count > 0)
        {
            var remainingNoteTags = new List<NoteTag>(localNoteTags.Count);
            foreach (NoteTag link in localNoteTags)
            {
                if (!remappedTagIds.TryGetValue(link.TagId, out Guid targetTagId))
                {
                    remainingNoteTags.Add(link);
                    continue;
                }

                bool alreadyExists = !link.IsDeleted && localNoteTags.Any(
                    other => other.Id != link.Id && other.NoteId == link.NoteId && other.TagId == targetTagId && !other.IsDeleted);
                dbContext.NoteTags.Remove(link);
                if (!alreadyExists && !link.IsDeleted)
                {
                    var migrated = NoteTag.Create(link.NoteId, targetTagId, now);
                    dbContext.NoteTags.Add(migrated);
                    remainingNoteTags.Add(migrated);
                }
            }

            localNoteTags = remainingNoteTags;
        }

        // 4. Merge Notes (incremental via manifest index + downloaded shards)
        Dictionary<Guid, Note> localNoteMap = localNotes.ToDictionary(x => x.Id);
        var remoteIndex = new Dictionary<Guid, RemoteNoteIndexEntry>();
        if (snapshot.Manifest is not null)
        {
            foreach (RemoteNoteIndexEntry entry in snapshot.Manifest.Notes.Values)
            {
                remoteIndex[entry.NoteId] = entry;
            }
        }
        else
        {
            foreach (RemoteNotePayload shard in snapshot.DownloadedShards.Values)
            {
                remoteIndex[shard.Id] = new RemoteNoteIndexEntry(
                    shard.Id, shard.Version, shard.UpdatedAt, shard.DeletedAt, shard.ContentHash, RemoteSyncPaths.NoteShardPath(shard.Id));
            }
        }

        var shardsToUpload = new List<RemoteNotePayload>();
        var outgoingNoteIndex = new Dictionary<string, RemoteNoteIndexEntry>();

        foreach (RemoteNoteIndexEntry remoteEntry in remoteIndex.Values)
        {
            if (!localNoteMap.TryGetValue(remoteEntry.NoteId, out Note? lnote))
            {
                if (snapshot.DownloadedShards.TryGetValue(remoteEntry.NoteId, out RemoteNotePayload? shard))
                {
                    Guid targetNbId = localNbMap.ContainsKey(shard.NotebookId)
                        ? shard.NotebookId
                        : fallbackNotebookId ?? throw new DomainException("Nenhum caderno disponível para sincronizar nota remota.");

                    var created = Note.CreateFromRemote(
                        shard.Id, targetNbId, shard.Title, NoteDocument.FromJson(shard.ContentJson),
                        shard.IconKey, shard.IconType, shard.IsFavorite, shard.IsArchived, shard.IsPinned,
                        shard.CreatedAt, shard.UpdatedAt, shard.DeletedAt, shard.Version);
                    dbContext.Notes.Add(created);
                    localNoteMap[created.Id] = created;
                    if (!created.IsDeleted)
                    {
                        downloadedNotes++;
                    }
                }

                outgoingNoteIndex[remoteEntry.NoteId.ToString("D")] = remoteEntry;
                continue;
            }

            string localHash = lnote.ComputeHash();
            bool hasConflict = unresolvedSet.Contains(("Note", lnote.Id));
            bool isDirty = IsLocalDirty(lnote);

            if (string.Equals(localHash, remoteEntry.ContentHash, StringComparison.OrdinalIgnoreCase) && !hasConflict)
            {
                if (lnote.SyncStatus != SyncStatus.Synced || lnote.LastSyncedVersion < remoteEntry.Version)
                {
                    lnote.MarkSynced(Math.Max(lnote.LastSyncedVersion, remoteEntry.Version), localHash);
                }
                outgoingNoteIndex[remoteEntry.NoteId.ToString("D")] = remoteEntry;
            }
            else if (hasConflict)
            {
                lnote.MarkConflict();
                outgoingNoteIndex[remoteEntry.NoteId.ToString("D")] = remoteEntry;
            }
            else if (!isDirty)
            {
                if (snapshot.DownloadedShards.TryGetValue(remoteEntry.NoteId, out RemoteNotePayload? shard))
                {
                    Guid targetNbId = localNbMap.ContainsKey(shard.NotebookId)
                        ? shard.NotebookId
                        : fallbackNotebookId ?? lnote.NotebookId;

                    lnote.ApplyRemoteUpdate(
                        targetNbId, shard.Title, NoteDocument.FromJson(shard.ContentJson),
                        shard.IconKey, shard.IconType, shard.IsFavorite, shard.IsArchived, shard.IsPinned,
                        shard.CreatedAt, shard.UpdatedAt, shard.DeletedAt, shard.Version);
                    if (!lnote.IsDeleted)
                    {
                        downloadedNotes++;
                    }
                }

                outgoingNoteIndex[remoteEntry.NoteId.ToString("D")] = remoteEntry;
            }
            else if (lnote.LastSyncedVersion > 0 && remoteEntry.Version == lnote.LastSyncedVersion)
            {
                long nextVer = Math.Max(lnote.Version, remoteEntry.Version + 1);
                var payload = RemoteNotePayload.FromEntity(lnote, nextVer);
                shardsToUpload.Add(payload);
                toMarkSynced.Add(lnote);
                targetVersions[lnote.Id] = nextVer;

                outgoingNoteIndex[lnote.Id.ToString("D")] = new RemoteNoteIndexEntry(
                    lnote.Id, nextVer, lnote.UpdatedAt, lnote.DeletedAt, payload.ContentHash, RemoteSyncPaths.NoteShardPath(lnote.Id));
            }
            else
            {
                // Concurrent modification conflict on Note!
                RemoteNotePayload remotePayload = snapshot.DownloadedShards.TryGetValue(remoteEntry.NoteId, out RemoteNotePayload? shard)
                    ? shard
                    : new RemoteNotePayload(
                        remoteEntry.NoteId,
                        lnote.NotebookId,
                        lnote.Title,
                        lnote.ContentJson,
                        lnote.IconKey,
                        lnote.IconType,
                        lnote.IsFavorite,
                        lnote.IsArchived,
                        lnote.IsPinned,
                        lnote.CreatedAt,
                        remoteEntry.UpdatedAt,
                        remoteEntry.DeletedAt,
                        remoteEntry.Version,
                        remoteEntry.ContentHash);

                AddOrUpdateConflict(
                    dbContext,
                    unresolvedConflicts,
                    "Note",
                    lnote.Id,
                    SyncJson.SerializeString(RemoteNotePayload.FromEntity(lnote)),
                    SyncJson.SerializeString(remotePayload),
                    lnote.Version,
                    remoteEntry.Version,
                    snapshot.Manifest?.DeviceId,
                    now);

                lnote.MarkConflict();
                unresolvedSet.Add(("Note", lnote.Id));
                outgoingNoteIndex[remoteEntry.NoteId.ToString("D")] = remoteEntry;
                conflictsDetected++;
            }
        }

        foreach (Note lnote in localNoteMap.Values)
        {
            if (remoteIndex.ContainsKey(lnote.Id))
            {
                continue;
            }

            long nextVer = Math.Max(1, lnote.Version);
            var payload = RemoteNotePayload.FromEntity(lnote, nextVer);
            shardsToUpload.Add(payload);
            toMarkSynced.Add(lnote);
            targetVersions[lnote.Id] = nextVer;

            outgoingNoteIndex[lnote.Id.ToString("D")] = new RemoteNoteIndexEntry(
                lnote.Id, nextVer, lnote.UpdatedAt, lnote.DeletedAt, payload.ContentHash, RemoteSyncPaths.NoteShardPath(lnote.Id));
        }

        // 5. Merge NoteTags
        Dictionary<Guid, NoteTag> localLinkMap = localNoteTags.ToDictionary(x => x.Id);
        Dictionary<Guid, RemoteNoteTagDto> remoteLinkMap = remoteCatalog.NoteTags.ToDictionary(x => x.Id);
        var activePairs = localLinkMap.Values
            .Where(l => !l.IsDeleted)
            .Select(l => (l.NoteId, l.TagId))
            .ToHashSet();

        var outgoingLinks = new List<RemoteNoteTagDto>();

        foreach (RemoteNoteTagDto rlink in remoteCatalog.NoteTags)
        {
            if (!localNoteMap.ContainsKey(rlink.NoteId) || !localTagMap.ContainsKey(rlink.TagId))
            {
                outgoingLinks.Add(rlink);
                continue;
            }

            if (unresolvedSet.Contains(("Note", rlink.NoteId)))
            {
                outgoingLinks.Add(rlink);
                continue;
            }

            if (!localLinkMap.TryGetValue(rlink.Id, out NoteTag? llink))
            {
                if (!rlink.DeletedAt.HasValue && activePairs.Contains((rlink.NoteId, rlink.TagId)))
                {
                    // Active link already exists under another UUID locally; keep existing local active link and skip colliding insert
                    outgoingLinks.Add(rlink);
                    continue;
                }

                var created = NoteTag.CreateFromRemote(
                    rlink.Id, rlink.NoteId, rlink.TagId, rlink.CreatedAt, rlink.UpdatedAt, rlink.DeletedAt, rlink.Version);
                dbContext.NoteTags.Add(created);
                localLinkMap[created.Id] = created;
                if (!created.IsDeleted)
                {
                    activePairs.Add((created.NoteId, created.TagId));
                }
                outgoingLinks.Add(rlink);
                continue;
            }

            string localHash = llink.ComputeHash();
            if (string.Equals(localHash, rlink.ContentHash, StringComparison.OrdinalIgnoreCase))
            {
                if (llink.SyncStatus != SyncStatus.Synced || llink.LastSyncedVersion < rlink.Version)
                {
                    llink.MarkSynced(Math.Max(llink.LastSyncedVersion, rlink.Version), localHash);
                }
                outgoingLinks.Add(rlink);
            }
            else if (!IsLocalDirty(llink))
            {
                llink.ApplyRemoteUpdate(rlink.NoteId, rlink.TagId, rlink.CreatedAt, rlink.UpdatedAt, rlink.DeletedAt, rlink.Version);
                if (llink.IsDeleted)
                {
                    activePairs.Remove((llink.NoteId, llink.TagId));
                }
                else
                {
                    activePairs.Add((llink.NoteId, llink.TagId));
                }
                outgoingLinks.Add(rlink);
            }
            else if (llink.LastSyncedVersion > 0 && rlink.Version == llink.LastSyncedVersion)
            {
                long nextVer = Math.Max(llink.Version, rlink.Version + 1);
                outgoingLinks.Add(RemoteNoteTagDto.FromEntity(llink, nextVer));
                toMarkSynced.Add(llink);
                targetVersions[llink.Id] = nextVer;
            }
            else
            {
                // Non-destructive join resolution: preserve non-deleted if timestamp newer or equal, else apply remote
                if (rlink.UpdatedAt >= llink.UpdatedAt)
                {
                    llink.ApplyRemoteUpdate(rlink.NoteId, rlink.TagId, rlink.CreatedAt, rlink.UpdatedAt, rlink.DeletedAt, rlink.Version);
                    outgoingLinks.Add(rlink);
                }
                else
                {
                    long nextVer = Math.Max(llink.Version, rlink.Version + 1);
                    outgoingLinks.Add(RemoteNoteTagDto.FromEntity(llink, nextVer));
                    toMarkSynced.Add(llink);
                    targetVersions[llink.Id] = nextVer;
                }
            }
        }

        foreach (NoteTag llink in localLinkMap.Values)
        {
            if (remoteLinkMap.ContainsKey(llink.Id) || unresolvedSet.Contains(("Note", llink.NoteId)))
            {
                continue;
            }

            long nextVer = Math.Max(1, llink.Version);
            outgoingLinks.Add(RemoteNoteTagDto.FromEntity(llink, nextVer));
            toMarkSynced.Add(llink);
            targetVersions[llink.Id] = nextVer;
        }

        // 6. Merge Attachments
        Dictionary<Guid, RemoteAttachmentDto> remoteAttMap = remoteCatalog.Attachments.ToDictionary(x => x.Id);
        var attachmentsToUpload = new List<Attachment>();
        var outgoingAttachments = new List<RemoteAttachmentDto>();

        foreach (RemoteAttachmentDto ratt in remoteCatalog.Attachments)
        {
            if (!localNoteMap.ContainsKey(ratt.NoteId) || unresolvedSet.Contains(("Note", ratt.NoteId)))
            {
                outgoingAttachments.Add(ratt);
                continue;
            }

            if (!localAttById.TryGetValue(ratt.Id, out Attachment? latt))
            {
                string storedFileName = ratt.StoredFileName;
                string sha = ratt.Sha256Hash;
                long size = ratt.SizeBytes;
                string contentType = ratt.ContentType;
                AttachmentKind kind = ratt.Kind;

                if (!ratt.DeletedAt.HasValue && preDownloadedAttachments.TryGetValue(ratt.Id, out byte[]? bytes))
                {
                    await using var ms = new MemoryStream(bytes, writable: false);
                    StoredAttachmentResult stored = await _attachmentStorage
                        .SaveAsync(ratt.Id, ratt.OriginalFileName, ms, ct)
                        .ConfigureAwait(false);
                    storedFileName = stored.StoredFileName;
                    sha = stored.Sha256Hash;
                    size = stored.SizeBytes;
                    contentType = stored.ContentType;
                    kind = stored.Kind;
                    downloadedAttachments++;
                }

                var created = Attachment.CreateFromRemote(
                    ratt.Id, ratt.NoteId, ratt.OriginalFileName, storedFileName, contentType, size, sha, kind,
                    ratt.CreatedAt, ratt.UpdatedAt, ratt.DeletedAt, ratt.Version);
                dbContext.Attachments.Add(created);
                localAttById[created.Id] = created;
                outgoingAttachments.Add(ratt);
                continue;
            }

            string localHash = latt.ComputeHash();
            if (string.Equals(localHash, ratt.ContentHash, StringComparison.OrdinalIgnoreCase))
            {
                if (!latt.IsDeleted && preDownloadedAttachments.TryGetValue(latt.Id, out byte[]? missingLocalBytes))
                {
                    await using var ms = new MemoryStream(missingLocalBytes, writable: false);
                    await _attachmentStorage.SaveAsync(latt.Id, latt.OriginalFileName, ms, ct).ConfigureAwait(false);
                    downloadedAttachments++;
                }

                if (latt.SyncStatus != SyncStatus.Synced || latt.LastSyncedVersion < ratt.Version)
                {
                    latt.MarkSynced(Math.Max(latt.LastSyncedVersion, ratt.Version), localHash);
                }
                outgoingAttachments.Add(ratt);
            }
            else if (!IsLocalDirty(latt))
            {
                string storedFileName = ratt.StoredFileName;
                string sha = ratt.Sha256Hash;
                long size = ratt.SizeBytes;
                string contentType = ratt.ContentType;
                AttachmentKind kind = ratt.Kind;

                if (ratt.DeletedAt.HasValue)
                {
                    _attachmentStorage.DeleteIfExists(latt.Kind, latt.StoredFileName);
                }
                else if (preDownloadedAttachments.TryGetValue(ratt.Id, out byte[]? bytes))
                {
                    await using var ms = new MemoryStream(bytes, writable: false);
                    StoredAttachmentResult stored = await _attachmentStorage
                        .SaveAsync(ratt.Id, ratt.OriginalFileName, ms, ct)
                        .ConfigureAwait(false);
                    storedFileName = stored.StoredFileName;
                    sha = stored.Sha256Hash;
                    size = stored.SizeBytes;
                    contentType = stored.ContentType;
                    kind = stored.Kind;
                    downloadedAttachments++;
                }

                latt.ApplyRemoteUpdate(
                    ratt.NoteId, ratt.OriginalFileName, storedFileName, contentType, size, sha, kind,
                    ratt.CreatedAt, ratt.UpdatedAt, ratt.DeletedAt, ratt.Version);
                outgoingAttachments.Add(ratt);
            }
            else if (latt.LastSyncedVersion > 0 && ratt.Version == latt.LastSyncedVersion)
            {
                long nextVer = Math.Max(latt.Version, ratt.Version + 1);
                outgoingAttachments.Add(RemoteAttachmentDto.FromEntity(latt, nextVer));
                if (!latt.IsDeleted)
                {
                    attachmentsToUpload.Add(latt);
                }
                toMarkSynced.Add(latt);
                targetVersions[latt.Id] = nextVer;
            }
            else
            {
                if (ratt.DeletedAt.HasValue)
                {
                    _attachmentStorage.DeleteIfExists(latt.Kind, latt.StoredFileName);
                }
                latt.ApplyRemoteUpdate(
                    ratt.NoteId, ratt.OriginalFileName, ratt.StoredFileName, ratt.ContentType, ratt.SizeBytes,
                    ratt.Sha256Hash, ratt.Kind, ratt.CreatedAt, ratt.UpdatedAt, ratt.DeletedAt, ratt.Version);
                outgoingAttachments.Add(ratt);
            }
        }

        foreach (Attachment latt in localAttById.Values)
        {
            if (remoteAttMap.ContainsKey(latt.Id) || unresolvedSet.Contains(("Note", latt.NoteId)))
            {
                continue;
            }

            long nextVer = Math.Max(1, latt.Version);
            outgoingAttachments.Add(RemoteAttachmentDto.FromEntity(latt, nextVer));
            if (!latt.IsDeleted)
            {
                attachmentsToUpload.Add(latt);
            }
            toMarkSynced.Add(latt);
            targetVersions[latt.Id] = nextVer;
        }

        // Save pulled remote items & detected conflict records before attempting remote writes
        await dbContext.SaveChangesAsync(ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);

        var outgoingCatalog = new RemoteCatalogData(
            SchemaVersion: 1,
            UpdatedAt: now,
            DeviceId: deviceId,
            Notebooks: outgoingNotebooks,
            Tags: outgoingTags,
            NoteTags: outgoingLinks,
            Attachments: outgoingAttachments);

        return new OutgoingSyncPlan(
            attachmentsToUpload,
            notebookShardsToUpload,
            shardsToUpload,
            outgoingNoteIndex,
            outgoingCatalog,
            toMarkSynced,
            targetVersions,
            downloadedNotebooks,
            downloadedNotes,
            downloadedAttachments,
            conflictsDetected);
    }

    private static async Task<T?> DownloadJsonAsync<T>(
        ICloudStorageProvider provider,
        string path,
        CancellationToken ct)
    {
        await using Stream? stream = await provider.DownloadFileAsync(path, ct).ConfigureAwait(false);
        if (stream is null)
        {
            return default;
        }

        using var ms = new MemoryStream();
        await stream.CopyToAsync(ms, ct).ConfigureAwait(false);
        return SyncJson.DeserializeUtf8<T>(ms.ToArray());
    }

    private async Task<byte[]> DownloadAndVerifyAttachmentBytesAsync(
        ICloudStorageProvider provider,
        RemoteAttachmentDto metadata,
        CancellationToken ct)
    {
        string remotePath = RemoteSyncPaths.AttachmentPath(metadata.Kind, metadata.StoredFileName);
        await using Stream? stream = await provider.DownloadFileAsync(remotePath, ct).ConfigureAwait(false);
        if (stream is null)
        {
            throw new FileNotFoundException($"Anexo remoto '{metadata.OriginalFileName}' não encontrado em '{remotePath}'.");
        }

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
            if (total > Attachment.MaxSizeBytes)
            {
                throw new DomainException($"Anexo remoto '{metadata.OriginalFileName}' excede o limite de 5 MB.");
            }

            ms.Write(buffer, 0, read);
        }

        byte[] bytes = ms.ToArray();
        string actualSha = SyncJson.ComputeSha256Hex(bytes);
        if (!string.IsNullOrWhiteSpace(metadata.Sha256Hash) &&
            !string.Equals(actualSha, metadata.Sha256Hash, StringComparison.OrdinalIgnoreCase))
        {
            _logger.LogError(
                "Attachment integrity check failed for {AttachmentId}. Expected {ExpectedSha}, got {ActualSha}",
                metadata.Id,
                metadata.Sha256Hash,
                actualSha);
            throw new InvalidDataException($"Falha na verificação de integridade SHA-256 do anexo '{metadata.OriginalFileName}'.");
        }

        return bytes;
    }

    private void ClearLocalAttachmentDirectories()
    {
        string[] dirs =
        [
            Path.Combine(_paths.AttachmentsDirectory, "images"),
            Path.Combine(_paths.AttachmentsDirectory, "files")
        ];

        foreach (string dir in dirs)
        {
            if (!Directory.Exists(dir))
            {
                continue;
            }

            foreach (string file in Directory.EnumerateFiles(dir))
            {
                File.Delete(file);
            }
        }
    }

    private static bool IsLocalDirty(SyncableEntity entity) =>
        entity.LastSyncedVersion == 0
        || entity.Version != entity.LastSyncedVersion
        || entity.SyncStatus is SyncStatus.LocalOnly or SyncStatus.PendingUpload or SyncStatus.PendingDelete;

    private static void AddOrUpdateConflict(
        FoxyNotesDbContext dbContext,
        List<SyncConflictRecord> existingUnresolved,
        string entityType,
        Guid entityId,
        string localPayloadJson,
        string remotePayloadJson,
        long localVersion,
        long remoteVersion,
        string? remoteDeviceId,
        DateTimeOffset now)
    {
        SyncConflictRecord? existing = existingUnresolved.FirstOrDefault(
            c => c.ResolvedAt == null
                 && string.Equals(c.EntityType, entityType, StringComparison.Ordinal)
                 && c.EntityId == entityId);

        if (existing is not null)
        {
            if (existing.LocalVersion == localVersion && existing.RemoteVersion == remoteVersion)
            {
                return;
            }

            existing.MarkResolved(now);
        }

        var record = SyncConflictRecord.Create(
            entityType,
            entityId,
            localPayloadJson,
            remotePayloadJson,
            localVersion,
            remoteVersion,
            remoteDeviceId,
            now);

        dbContext.SyncConflicts.Add(record);
        existingUnresolved.Add(record);
    }
}
