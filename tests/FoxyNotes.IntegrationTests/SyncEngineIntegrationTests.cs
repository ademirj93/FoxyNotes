using System.Collections.Concurrent;
using System.Text;
using FoxyNotes.Application;
using FoxyNotes.Application.Abstractions;
using FoxyNotes.Application.Models;
using FoxyNotes.Application.Services;
using FoxyNotes.Domain.Common;
using FoxyNotes.Domain.Documents;
using FoxyNotes.Domain.Entities;
using FoxyNotes.Infrastructure;
using FoxyNotes.Infrastructure.Persistence;
using FoxyNotes.Infrastructure.Storage;
using FoxyNotes.Sync;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace FoxyNotes.IntegrationTests;

public sealed class SyncEngineIntegrationTests : IAsyncLifetime
{
    private static readonly byte[] MinimalValidPng =
    [
        0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A,
        0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52,
        0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x01,
        0x08, 0x06, 0x00, 0x00, 0x00, 0x1F, 0x15, 0xC4,
        0x89, 0x00, 0x00, 0x00, 0x0A, 0x49, 0x44, 0x41,
        0x54, 0x78, 0x9C, 0x63, 0x00, 0x01, 0x00, 0x00,
        0x05, 0x00, 0x01, 0x0D, 0x0A, 0x2D, 0xB4, 0x00,
        0x00, 0x00, 0x00, 0x49, 0x45, 0x4E, 0x44, 0xAE,
        0x42, 0x60, 0x82
    ];

    private readonly string _deviceARoot;
    private readonly string _deviceBRoot;
    private readonly InMemorySharedCloudStore _cloudStore = new();
    private ServiceProvider _deviceA = null!;
    private ServiceProvider _deviceB = null!;

    public SyncEngineIntegrationTests()
    {
        string suffix = Guid.NewGuid().ToString("N");
        _deviceARoot = Path.Combine(Path.GetTempPath(), $"FoxySyncTestA_{suffix}");
        _deviceBRoot = Path.Combine(Path.GetTempPath(), $"FoxySyncTestB_{suffix}");
    }

    public async Task InitializeAsync()
    {
        _deviceA = BuildDevice(_deviceARoot, _cloudStore);
        _deviceB = BuildDevice(_deviceBRoot, _cloudStore);

        await _deviceA.GetRequiredService<IAppInitializer>().InitializeAsync();
        await _deviceB.GetRequiredService<IAppInitializer>().InitializeAsync();
    }

    public async Task DisposeAsync()
    {
        await _deviceA.DisposeAsync();
        await _deviceB.DisposeAsync();
        SqliteConnection.ClearAllPools();

        if (Directory.Exists(_deviceARoot))
        {
            Directory.Delete(_deviceARoot, recursive: true);
        }

        if (Directory.Exists(_deviceBRoot))
        {
            Directory.Delete(_deviceBRoot, recursive: true);
        }
    }

    [Fact]
    public async Task ScenarioA_MigrateLocalToEmptyCloud_Should_UploadAttachmentsAndShardsBeforeManifest()
    {
        await ConnectDeviceAccountAsync(_deviceA);

        ISyncService syncA = _deviceA.GetRequiredService<ISyncService>();
        CloudMigrationInspectionDto inspection = await syncA.InspectMigrationNeedAsync(CloudProviderKind.GoogleDrive);
        Assert.False(inspection.HasRemoteWorkspace);

        Guid nbId;
        Guid noteId;
        await using (AsyncServiceScope scope = _deviceA.CreateAsyncScope())
        {
            INotebookService nbSvc = scope.ServiceProvider.GetRequiredService<INotebookService>();
            INoteService noteSvc = scope.ServiceProvider.GetRequiredService<INoteService>();
            ITagService tagSvc = scope.ServiceProvider.GetRequiredService<ITagService>();
            IAttachmentService attSvc = scope.ServiceProvider.GetRequiredService<IAttachmentService>();

            NotebookSummaryDto nb = await nbSvc.CreateNotebookAsync("Trabalho");
            nbId = nb.Id;

            TagSummaryDto tag = await tagSvc.CreateTagAsync("Urgente");
            NoteDetailDto note = await noteSvc.CreateNoteAsync(nbId, "Planejamento Q1", NoteDocument.FromPlainText("Conteúdo offline importante"));
            noteId = note.Id;

            await noteSvc.SetNoteTagsAsync(noteId, [tag.Id]);
            await using var pngStream = new MemoryStream(MinimalValidPng);
            await attSvc.AddAttachmentAsync(noteId, "diagrama.png", pngStream);
        }

        SyncExecutionResultDto result = await syncA.MigrateOrConnectWorkspaceAsync(
            CloudProviderKind.GoogleDrive,
            CloudMigrationStrategy.MigrateLocalToEmptyCloud);

        Assert.True(result.Succeeded);
        Assert.Equal(1, result.UploadedNotes);
        Assert.Equal(1, result.UploadedAttachments);

        List<string> uploadLog = _cloudStore.GetUploadLogSnapshot();
        int idxAtt = uploadLog.FindIndex(p => p.StartsWith("attachments/images/", StringComparison.Ordinal));
        int idxNotebook = uploadLog.FindIndex(p => p.Equals($"notebooks/{nbId:D}.json", StringComparison.Ordinal));
        int idxShard = uploadLog.FindIndex(p => p.Equals($"notes/{noteId:D}.json", StringComparison.Ordinal));
        int idxCatalog = uploadLog.FindIndex(p => p.Equals("database/notes-data.json", StringComparison.Ordinal));
        int idxManifest = uploadLog.FindIndex(p => p.Equals("sync/manifest.json", StringComparison.Ordinal));

        Assert.True(idxAtt >= 0 && idxAtt < idxNotebook);
        Assert.True(idxNotebook >= 0 && idxNotebook < idxShard);
        Assert.True(idxShard < idxCatalog);
        Assert.True(idxCatalog < idxManifest);
        Assert.Equal(uploadLog.Count - 1, idxManifest);

        string notebookJson = Encoding.UTF8.GetString(_cloudStore.Download($"notebooks/{nbId:D}.json"));
        Assert.Contains("Trabalho", notebookJson, StringComparison.Ordinal);

        await using (AsyncServiceScope verifyScope = _deviceA.CreateAsyncScope())
        {
            FoxyNotesDbContext db = verifyScope.ServiceProvider.GetRequiredService<FoxyNotesDbContext>();
            Note dbNote = await db.Notes.SingleAsync(n => n.Id == noteId);
            Assert.Equal(SyncStatus.Synced, dbNote.SyncStatus);
            Assert.True(dbNote.LastSyncedVersion > 0);
        }

        IReadOnlyList<SyncOperationHistoryDto> history = await syncA.GetRecentHistoryAsync();
        Assert.NotEmpty(history);
        Assert.Equal(SyncOperationResult.Succeeded, history[0].Result);
    }

    [Fact]
    public async Task ScenarioB_Option1_AdditiveMerge_Should_PreserveDistinctUuidsWithSameTitleAndTags()
    {
        // Device A pushes initial cloud data
        await ConnectDeviceAccountAsync(_deviceA);
        await using (AsyncServiceScope scopeA = _deviceA.CreateAsyncScope())
        {
            INotebookService nbA = scopeA.ServiceProvider.GetRequiredService<INotebookService>();
            INoteService noteA = scopeA.ServiceProvider.GetRequiredService<INoteService>();
            ITagService tagA = scopeA.ServiceProvider.GetRequiredService<ITagService>();

            NotebookSummaryDto nb = await nbA.CreateNotebookAsync("Projetos");
            TagSummaryDto tag = await tagA.CreateTagAsync("Importante");
            NoteDetailDto note = await noteA.CreateNoteAsync(nb.Id, "Checklist", NoteDocument.FromPlainText("Versão da Nuvem"));
            await noteA.SetNoteTagsAsync(note.Id, [tag.Id]);
        }

        await _deviceA.GetRequiredService<ISyncService>()
            .MigrateOrConnectWorkspaceAsync(CloudProviderKind.GoogleDrive, CloudMigrationStrategy.MigrateLocalToEmptyCloud);

        // Device B works locally offline with IDENTICAL titles/names but DISTINCT UUIDs + colliding NormalizedName tag
        await using (AsyncServiceScope scopeB = _deviceB.CreateAsyncScope())
        {
            INotebookService nbB = scopeB.ServiceProvider.GetRequiredService<INotebookService>();
            INoteService noteB = scopeB.ServiceProvider.GetRequiredService<INoteService>();
            ITagService tagB = scopeB.ServiceProvider.GetRequiredService<ITagService>();
            IAttachmentService attB = scopeB.ServiceProvider.GetRequiredService<IAttachmentService>();

            NotebookSummaryDto localNb = await nbB.CreateNotebookAsync("Projetos");
            TagSummaryDto sameNameTag = await tagB.CreateTagAsync("importante"); // colliding NormalizedName
            TagSummaryDto uniqueTag = await tagB.CreateTagAsync("Pessoal");
            NoteDetailDto localNote = await noteB.CreateNoteAsync(localNb.Id, "Checklist", NoteDocument.FromPlainText("Versão Local"));
            await noteB.SetNoteTagsAsync(localNote.Id, [sameNameTag.Id, uniqueTag.Id]);

            await using var txtStream = new MemoryStream(Encoding.UTF8.GetBytes("anexo local b"));
            await attB.AddAttachmentAsync(localNote.Id, "detalhes.txt", txtStream);
        }

        await ConnectDeviceAccountAsync(_deviceB);
        ISyncService syncB = _deviceB.GetRequiredService<ISyncService>();
        CloudMigrationInspectionDto inspectionB = await syncB.InspectMigrationNeedAsync(CloudProviderKind.GoogleDrive);
        Assert.True(inspectionB.HasRemoteWorkspace);

        SyncExecutionResultDto mergeResult = await syncB.MigrateOrConnectWorkspaceAsync(
            CloudProviderKind.GoogleDrive,
            CloudMigrationStrategy.MergeLocalAndRemote);

        Assert.True(mergeResult.Succeeded);
        Assert.Equal(0, mergeResult.ConflictsDetected);

        await using (AsyncServiceScope verifyB = _deviceB.CreateAsyncScope())
        {
            INotebookService nbB = verifyB.ServiceProvider.GetRequiredService<INotebookService>();
            INoteService noteB = verifyB.ServiceProvider.GetRequiredService<INoteService>();
            ITagService tagB = verifyB.ServiceProvider.GetRequiredService<ITagService>();

            IReadOnlyList<NotebookSummaryDto> allNbs = await nbB.GetNotebooksAsync();
            Assert.Equal(2, allNbs.Count(nb => nb.Name == "Projetos"));

            IReadOnlyList<NoteSummaryDto> allNotes = await noteB.GetNotesAsync(new NoteFilterCriteria());
            Assert.Equal(2, allNotes.Count(n => n.Title == "Checklist"));
            Assert.Contains(allNotes, n => n.PlainTextPreview.Contains("Nuvem", StringComparison.Ordinal));
            Assert.Contains(allNotes, n => n.PlainTextPreview.Contains("Local", StringComparison.Ordinal));

            IReadOnlyList<TagSummaryDto> tags = await tagB.GetTagsAsync();
            Assert.Single(tags, t => t.Name.Equals("Importante", StringComparison.OrdinalIgnoreCase));
            Assert.Single(tags, t => t.Name == "Pessoal");
        }

        // Device A syncs and receives Device B's distinct records + attachment
        SyncExecutionResultDto pullA = await _deviceA.GetRequiredService<ISyncService>().SynchronizeNowAsync();
        Assert.True(pullA.Succeeded);
        Assert.Equal(1, pullA.DownloadedNotes);
        Assert.Equal(1, pullA.DownloadedAttachments);
    }

    [Fact]
    public async Task ScenarioB_Option2_ReplaceLocalWithCloud_Should_CreateBackupAndRestoreRemoteStructure()
    {
        // Cloud has Device A's data + PNG attachment
        await ConnectDeviceAccountAsync(_deviceA);
        await using (AsyncServiceScope scopeA = _deviceA.CreateAsyncScope())
        {
            INoteService noteA = scopeA.ServiceProvider.GetRequiredService<INoteService>();
            IAttachmentService attA = scopeA.ServiceProvider.GetRequiredService<IAttachmentService>();

            NoteDetailDto cloudNote = await noteA.CreateNoteAsync(null, "Nota Oficial Cloud", NoteDocument.FromPlainText("Conteúdo remoto oficial"));
            await using var png = new MemoryStream(MinimalValidPng);
            await attA.AddAttachmentAsync(cloudNote.Id, "foto.png", png);
        }

        await _deviceA.GetRequiredService<ISyncService>()
            .MigrateOrConnectWorkspaceAsync(CloudProviderKind.GoogleDrive, CloudMigrationStrategy.MigrateLocalToEmptyCloud);

        // Device B creates local note that will be backed up and replaced
        await using (AsyncServiceScope scopeB = _deviceB.CreateAsyncScope())
        {
            INoteService noteB = scopeB.ServiceProvider.GetRequiredService<INoteService>();
            await noteB.CreateNoteAsync(null, "Rascunho Local Descartável", NoteDocument.FromPlainText("Local antes do backup"));
        }

        await ConnectDeviceAccountAsync(_deviceB);
        ISyncService syncB = _deviceB.GetRequiredService<ISyncService>();
        SyncExecutionResultDto replaceResult = await syncB.MigrateOrConnectWorkspaceAsync(
            CloudProviderKind.GoogleDrive,
            CloudMigrationStrategy.ReplaceLocalWithCloud);

        Assert.True(replaceResult.Succeeded);
        Assert.Equal(1, replaceResult.DownloadedNotes);
        Assert.Equal(1, replaceResult.DownloadedAttachments);

        string backupsDir = Path.Combine(_deviceBRoot, "backups");
        Assert.True(Directory.Exists(backupsDir));
        string[] backupFolders = Directory.GetDirectories(backupsDir, "backup-*");
        Assert.NotEmpty(backupFolders);
        Assert.True(File.Exists(Path.Combine(backupFolders[0], "foxynotes.db")));

        await using (AsyncServiceScope verifyB = _deviceB.CreateAsyncScope())
        {
            INoteService noteB = verifyB.ServiceProvider.GetRequiredService<INoteService>();
            IAttachmentService attB = verifyB.ServiceProvider.GetRequiredService<IAttachmentService>();
            IReadOnlyList<NoteSummaryDto> notes = await noteB.GetNotesAsync(new NoteFilterCriteria());
            NoteSummaryDto only = Assert.Single(notes);
            Assert.Equal("Nota Oficial Cloud", only.Title);

            IReadOnlyList<AttachmentDto> atts = await attB.GetAttachmentsForNoteAsync(only.Id);
            AttachmentDto att = Assert.Single(atts);
            Assert.True(File.Exists(att.LocalFilePath));
        }
    }

    [Fact]
    public async Task BidirectionalSync_SoftDeleteTombstones_Should_PropagateAndNotResurrect()
    {
        await ConnectDeviceAccountAsync(_deviceA);

        Guid deletedNoteId;
        Guid editedNoteId;

        await using (AsyncServiceScope scopeA = _deviceA.CreateAsyncScope())
        {
            INoteService noteA = scopeA.ServiceProvider.GetRequiredService<INoteService>();
            NoteDetailDto n1 = await noteA.CreateNoteAsync(null, "Será Excluída", NoteDocument.FromPlainText("Apagar"));
            NoteDetailDto n2 = await noteA.CreateNoteAsync(null, "Será Editada", NoteDocument.FromPlainText("Inicial"));
            deletedNoteId = n1.Id;
            editedNoteId = n2.Id;
        }

        await _deviceA.GetRequiredService<ISyncService>()
            .MigrateOrConnectWorkspaceAsync(CloudProviderKind.GoogleDrive, CloudMigrationStrategy.MigrateLocalToEmptyCloud);

        // Device B pulls initial baseline
        await ConnectDeviceAccountAsync(_deviceB);
        await _deviceB.GetRequiredService<ISyncService>()
            .MigrateOrConnectWorkspaceAsync(CloudProviderKind.GoogleDrive, CloudMigrationStrategy.ReplaceLocalWithCloud);

        // Device A deletes Note 1 and pushes
        await using (AsyncServiceScope scopeA = _deviceA.CreateAsyncScope())
        {
            await scopeA.ServiceProvider.GetRequiredService<INoteService>().DeleteNoteAsync(deletedNoteId);
        }
        await _deviceA.GetRequiredService<ISyncService>().SynchronizeNowAsync();

        // Device B edits Note 2 and creates Note 3, then syncs
        await using (AsyncServiceScope scopeB = _deviceB.CreateAsyncScope())
        {
            INoteService noteB = scopeB.ServiceProvider.GetRequiredService<INoteService>();
            await noteB.UpdateNoteContentAsync(editedNoteId, "Editada no B", NoteDocument.FromPlainText("Atualizado em B"));
            await noteB.CreateNoteAsync(null, "Criada no B", NoteDocument.FromPlainText("Nova do B"));
        }

        SyncExecutionResultDto syncB = await _deviceB.GetRequiredService<ISyncService>().SynchronizeNowAsync();
        Assert.True(syncB.Succeeded);

        // Verify Note 1 is soft-deleted on Device B and NOT resurrected
        await using (AsyncServiceScope verifyB = _deviceB.CreateAsyncScope())
        {
            INoteService noteB = verifyB.ServiceProvider.GetRequiredService<INoteService>();
            IReadOnlyList<NoteSummaryDto> active = await noteB.GetNotesAsync(new NoteFilterCriteria());
            Assert.DoesNotContain(active, n => n.Id == deletedNoteId);
            Assert.Contains(active, n => n.Id == editedNoteId && n.Title == "Editada no B");
            Assert.Contains(active, n => n.Title == "Criada no B");
        }

        // Device A syncs and still must not resurrect Note 1
        await _deviceA.GetRequiredService<ISyncService>().SynchronizeNowAsync();
        await using (AsyncServiceScope verifyA = _deviceA.CreateAsyncScope())
        {
            INoteService noteA = verifyA.ServiceProvider.GetRequiredService<INoteService>();
            IReadOnlyList<NoteSummaryDto> active = await noteA.GetNotesAsync(new NoteFilterCriteria());
            Assert.DoesNotContain(active, n => n.Id == deletedNoteId);
            Assert.Contains(active, n => n.Id == editedNoteId && n.Title == "Editada no B");
            Assert.Contains(active, n => n.Title == "Criada no B");
        }
    }

    [Fact]
    public async Task ConflictDetection_And_AllThreeResolutions_Should_PreserveVersionsAndConverge()
    {
        await ConnectDeviceAccountAsync(_deviceA);

        Guid idX;
        Guid idY;
        Guid idZ;

        await using (AsyncServiceScope scopeA = _deviceA.CreateAsyncScope())
        {
            INoteService noteA = scopeA.ServiceProvider.GetRequiredService<INoteService>();
            idX = (await noteA.CreateNoteAsync(null, "Nota X", NoteDocument.FromPlainText("Base X"))).Id;
            idY = (await noteA.CreateNoteAsync(null, "Nota Y", NoteDocument.FromPlainText("Base Y"))).Id;
            idZ = (await noteA.CreateNoteAsync(null, "Nota Z", NoteDocument.FromPlainText("Base Z"))).Id;
        }

        await _deviceA.GetRequiredService<ISyncService>()
            .MigrateOrConnectWorkspaceAsync(CloudProviderKind.GoogleDrive, CloudMigrationStrategy.MigrateLocalToEmptyCloud);

        await ConnectDeviceAccountAsync(_deviceB);
        await _deviceB.GetRequiredService<ISyncService>()
            .MigrateOrConnectWorkspaceAsync(CloudProviderKind.GoogleDrive, CloudMigrationStrategy.ReplaceLocalWithCloud);

        // Concurrent edits on BOTH devices
        await using (AsyncServiceScope scopeA = _deviceA.CreateAsyncScope())
        {
            INoteService noteA = scopeA.ServiceProvider.GetRequiredService<INoteService>();
            await noteA.UpdateNoteContentAsync(idX, "Nota X (A)", NoteDocument.FromPlainText("A editou X"));
            await noteA.UpdateNoteContentAsync(idY, "Nota Y (A)", NoteDocument.FromPlainText("A editou Y"));
            await noteA.UpdateNoteContentAsync(idZ, "Nota Z (A)", NoteDocument.FromPlainText("A editou Z"));
        }
        await _deviceA.GetRequiredService<ISyncService>().SynchronizeNowAsync();

        await using (AsyncServiceScope scopeB = _deviceB.CreateAsyncScope())
        {
            INoteService noteB = scopeB.ServiceProvider.GetRequiredService<INoteService>();
            IAttachmentService attB = scopeB.ServiceProvider.GetRequiredService<IAttachmentService>();

            await noteB.UpdateNoteContentAsync(idX, "Nota X (B)", NoteDocument.FromPlainText("B editou X"));
            await noteB.UpdateNoteContentAsync(idY, "Nota Y (B)", NoteDocument.FromPlainText("B editou Y"));

            await using var png = new MemoryStream(MinimalValidPng);
            AttachmentDto att = await attB.AddAttachmentAsync(idZ, "conflito.png", png);
            NoteDocument docZ = new(NoteDocument.CurrentSchemaVersion, [NoteBlock.Paragraph("B editou Z"), NoteBlock.Image(att.Id, "conflito")]);
            await noteB.UpdateNoteContentAsync(idZ, "Nota Z (B)", docZ);
        }

        ISyncService syncB = _deviceB.GetRequiredService<ISyncService>();
        SyncExecutionResultDto conflictSync = await syncB.SynchronizeNowAsync();
        Assert.True(conflictSync.Succeeded);
        Assert.Equal(3, conflictSync.ConflictsDetected);

        IReadOnlyList<SyncConflictDetailDto> conflicts = await syncB.GetPendingConflictsAsync();
        Assert.Equal(3, conflicts.Count);

        SyncConflictDetailDto cX = conflicts.Single(c => c.EntityId == idX);
        SyncConflictDetailDto cY = conflicts.Single(c => c.EntityId == idY);
        SyncConflictDetailDto cZ = conflicts.Single(c => c.EntityId == idZ);

        await syncB.ResolveConflictAsync(cX.ConflictId, ConflictResolutionChoice.KeepLocal);
        await syncB.ResolveConflictAsync(cY.ConflictId, ConflictResolutionChoice.KeepRemote);
        await syncB.ResolveConflictAsync(cZ.ConflictId, ConflictResolutionChoice.KeepBothDuplicateLocal);

        Assert.Empty(await syncB.GetPendingConflictsAsync());

        // Push resolved changes from B, then pull on A
        SyncExecutionResultDto pushB = await syncB.SynchronizeNowAsync();
        Assert.True(pushB.Succeeded);
        SyncExecutionResultDto pullA = await _deviceA.GetRequiredService<ISyncService>().SynchronizeNowAsync();
        Assert.True(pullA.Succeeded);

        await using (AsyncServiceScope verifyA = _deviceA.CreateAsyncScope())
        {
            INoteService noteA = verifyA.ServiceProvider.GetRequiredService<INoteService>();
            IAttachmentService attA = verifyA.ServiceProvider.GetRequiredService<IAttachmentService>();
            IReadOnlyList<NoteSummaryDto> notesA = await noteA.GetNotesAsync(new NoteFilterCriteria());

            Assert.Equal("Nota X (B)", notesA.Single(n => n.Id == idX).Title);
            Assert.Equal("Nota Y (A)", notesA.Single(n => n.Id == idY).Title);
            Assert.Equal("Nota Z (A)", notesA.Single(n => n.Id == idZ).Title);

            NoteSummaryDto duplicated = notesA.Single(n => n.Title == "Nota Z (B) (Cópia de conflito)");
            IReadOnlyList<AttachmentDto> dupAtts = await attA.GetAttachmentsForNoteAsync(duplicated.Id);
            AttachmentDto dupAtt = Assert.Single(dupAtts);
            Assert.True(File.Exists(dupAtt.LocalFilePath));
        }
    }

    [Fact]
    public async Task OptimisticConcurrencyConflict_Should_RetryAndMergeConcurrentEditsWithoutDataLoss()
    {
        // Baseline on both devices
        await ConnectDeviceAccountAsync(_deviceA);
        await _deviceA.GetRequiredService<ISyncService>()
            .MigrateOrConnectWorkspaceAsync(CloudProviderKind.GoogleDrive, CloudMigrationStrategy.MigrateLocalToEmptyCloud);

        await ConnectDeviceAccountAsync(_deviceB);
        await _deviceB.GetRequiredService<ISyncService>()
            .MigrateOrConnectWorkspaceAsync(CloudProviderKind.GoogleDrive, CloudMigrationStrategy.ReplaceLocalWithCloud);

        // Create Note A in A, Note B in B
        Guid noteAId;
        await using (AsyncServiceScope scopeA = _deviceA.CreateAsyncScope())
        {
            NoteDetailDto na = await scopeA.ServiceProvider.GetRequiredService<INoteService>()
                .CreateNoteAsync(null, "Concorrente A", NoteDocument.FromPlainText("Texto A"));
            noteAId = na.Id;
        }

        await using (AsyncServiceScope scopeB = _deviceB.CreateAsyncScope())
        {
            await scopeB.ServiceProvider.GetRequiredService<INoteService>()
                .CreateNoteAsync(null, "Concorrente B", NoteDocument.FromPlainText("Texto B"));
        }

        // Right before Device B tries to publish sync/manifest.json on attempt #1, force Device A to sync first!
        bool injectedRace = false;
        _cloudStore.BeforeUploadHook = relativePath =>
        {
            if (!injectedRace && string.Equals(relativePath, "database/notes-data.json", StringComparison.Ordinal))
            {
                injectedRace = true;
                _deviceA.GetRequiredService<ISyncService>().SynchronizeNowAsync().GetAwaiter().GetResult();
            }
        };

        SyncExecutionResultDto resB = await _deviceB.GetRequiredService<ISyncService>().SynchronizeNowAsync();
        Assert.True(resB.Succeeded);
        Assert.True(injectedRace);

        await using (AsyncServiceScope verifyB = _deviceB.CreateAsyncScope())
        {
            IReadOnlyList<NoteSummaryDto> notesB = await verifyB.ServiceProvider.GetRequiredService<INoteService>()
                .GetNotesAsync(new NoteFilterCriteria());
            Assert.Contains(notesB, n => n.Id == noteAId && n.Title == "Concorrente A");
            Assert.Contains(notesB, n => n.Title == "Concorrente B");
        }
    }

    [Fact]
    public async Task PartialFailureRecovery_And_CorruptedRemoteAttachmentIntegrityCheck_Should_ProtectData()
    {
        // Part 1: Interrupted upload leaves entities pending and recovers cleanly on retry
        await ConnectDeviceAccountAsync(_deviceA);
        Guid noteId;
        await using (AsyncServiceScope scopeA = _deviceA.CreateAsyncScope())
        {
            noteId = (await scopeA.ServiceProvider.GetRequiredService<INoteService>()
                .CreateNoteAsync(null, "Recuperação após queda", NoteDocument.FromPlainText("Seguro"))).Id;
        }

        await _deviceA.GetRequiredService<ISyncService>()
            .MigrateOrConnectWorkspaceAsync(CloudProviderKind.GoogleDrive, CloudMigrationStrategy.MigrateLocalToEmptyCloud);

        await using (AsyncServiceScope scopeA = _deviceA.CreateAsyncScope())
        {
            await scopeA.ServiceProvider.GetRequiredService<INoteService>()
                .UpdateNoteContentAsync(noteId, "Editada antes da falha", NoteDocument.FromPlainText("Pendente"));
        }

        _cloudStore.BeforeUploadHook = relativePath =>
        {
            if (string.Equals(relativePath, "sync/manifest.json", StringComparison.Ordinal))
            {
                _cloudStore.BeforeUploadHook = null;
                throw new HttpRequestException("Simulated transient network drop before manifest commit");
            }
        };

        ISyncService syncA = _deviceA.GetRequiredService<ISyncService>();
        SyncExecutionResultDto failed = await syncA.SynchronizeNowAsync();
        Assert.False(failed.Succeeded);

        // Retry succeeds cleanly and commits
        SyncExecutionResultDto recovered = await syncA.SynchronizeNowAsync();
        Assert.True(recovered.Succeeded);
        Assert.Equal(1, recovered.UploadedNotes);

        // Part 2: Tampered remote attachment blob is rejected BEFORE wiping local DB in ReplaceLocalWithCloud
        await using (AsyncServiceScope scopeA = _deviceA.CreateAsyncScope())
        {
            IAttachmentService attA = scopeA.ServiceProvider.GetRequiredService<IAttachmentService>();
            await using var png = new MemoryStream(MinimalValidPng);
            await attA.AddAttachmentAsync(noteId, "integridade.png", png);
        }
        await syncA.SynchronizeNowAsync();

        // Tamper the PNG bytes directly in the cloud blob store without updating SHA-256 metadata
        string? imageBlobPath = _cloudStore.FindFirstPath(p => p.StartsWith("attachments/images/", StringComparison.Ordinal));
        Assert.NotNull(imageBlobPath);
        _cloudStore.OverwriteCorruptedBytes(imageBlobPath!, [0x89, 0x50, 0x4E, 0x47, 0x00, 0x01, 0x02, 0x03]);

        await using (AsyncServiceScope scopeB = _deviceB.CreateAsyncScope())
        {
            await scopeB.ServiceProvider.GetRequiredService<INoteService>()
                .CreateNoteAsync(null, "Nota Protegida B", NoteDocument.FromPlainText("Não deve ser perdida"));
        }

        await ConnectDeviceAccountAsync(_deviceB);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            _deviceB.GetRequiredService<ISyncService>()
                .MigrateOrConnectWorkspaceAsync(CloudProviderKind.GoogleDrive, CloudMigrationStrategy.ReplaceLocalWithCloud));

        await using (AsyncServiceScope verifyB = _deviceB.CreateAsyncScope())
        {
            IReadOnlyList<NoteSummaryDto> surviving = await verifyB.ServiceProvider.GetRequiredService<INoteService>()
                .GetNotesAsync(new NoteFilterCriteria());
            Assert.Contains(surviving, n => n.Title == "Nota Protegida B");
        }
    }

    private static ServiceProvider BuildDevice(string customRoot, InMemorySharedCloudStore store)
    {
        var services = new ServiceCollection();
        services.AddLogging(b => b.SetMinimumLevel(LogLevel.Warning));
        services.AddApplication();
        services.AddInfrastructure(new LocalStorageOptions { CustomRootDirectory = customRoot });
        services.AddSingleton(store);
        services.AddSingleton<ICloudStorageProvider, InMemoryCloudStorageProvider>();
        services.AddScoped<ICloudAccountService, FakeCloudAccountService>();
        services.AddSync();
        return services.BuildServiceProvider();
    }

    private static async Task ConnectDeviceAccountAsync(ServiceProvider sp)
    {
        await using AsyncServiceScope scope = sp.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ICloudAccountService>()
            .ConnectAsync(CloudProviderKind.GoogleDrive);
    }

    private sealed class InMemorySharedCloudStore
    {
        private readonly object _gate = new();
        private readonly Dictionary<string, CloudBlob> _blobs = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> _uploadLog = [];
        private long _etagCounter;

        public Action<string>? BeforeUploadHook { get; set; }

        public bool ExistsAnyWorkspaceFile()
        {
            lock (_gate)
            {
                return _blobs.ContainsKey("sync/manifest.json") || _blobs.ContainsKey("database/notes-data.json");
            }
        }

        public List<string> GetUploadLogSnapshot()
        {
            lock (_gate)
            {
                return [.. _uploadLog];
            }
        }

        public string? FindFirstPath(Func<string, bool> predicate)
        {
            lock (_gate)
            {
                return _blobs.Keys.FirstOrDefault(predicate);
            }
        }

        public void OverwriteCorruptedBytes(string relativePath, byte[] bytes)
        {
            lock (_gate)
            {
                if (_blobs.TryGetValue(relativePath, out CloudBlob? blob))
                {
                    _blobs[relativePath] = blob with { Bytes = bytes };
                }
            }
        }

        public CloudRemoteFile? GetMetadata(string path)
        {
            lock (_gate)
            {
                return _blobs.TryGetValue(path, out CloudBlob? blob)
                    ? new CloudRemoteFile(path, blob.ETag, blob.ETag, blob.Bytes.LongLength, blob.ModifiedAt)
                    : null;
            }
        }

        public IReadOnlyList<CloudRemoteFile> List(string dir)
        {
            string prefix = string.IsNullOrWhiteSpace(dir) ? string.Empty : dir.TrimEnd('/') + "/";
            lock (_gate)
            {
                return _blobs
                    .Where(kv => kv.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    .Select(kv => new CloudRemoteFile(kv.Key, kv.Value.ETag, kv.Value.ETag, kv.Value.Bytes.LongLength, kv.Value.ModifiedAt))
                    .ToList();
            }
        }

        public byte[] Download(string path)
        {
            lock (_gate)
            {
                if (!_blobs.TryGetValue(path, out CloudBlob? blob))
                {
                    throw new FileNotFoundException($"Remote file not found: {path}");
                }

                return [.. blob.Bytes];
            }
        }

        public CloudUploadResult Upload(string path, byte[] bytes, string? expectedETagOrRev)
        {
            BeforeUploadHook?.Invoke(path);

            lock (_gate)
            {
                if (!string.IsNullOrWhiteSpace(expectedETagOrRev))
                {
                    if (!_blobs.TryGetValue(path, out CloudBlob? current) ||
                        !string.Equals(current.ETag, expectedETagOrRev, StringComparison.Ordinal))
                    {
                        throw new CloudConcurrencyException($"ETag mismatch on {path}");
                    }
                }

                string nextEtag = $"etag-{Interlocked.Increment(ref _etagCounter)}";
                _blobs[path] = new CloudBlob(bytes, nextEtag, DateTimeOffset.UtcNow);
                _uploadLog.Add(path);
                return new CloudUploadResult(path, nextEtag, nextEtag, bytes.LongLength);
            }
        }

        public void Delete(string path, string? expectedETagOrRev)
        {
            lock (_gate)
            {
                if (!string.IsNullOrWhiteSpace(expectedETagOrRev) &&
                    _blobs.TryGetValue(path, out CloudBlob? current) &&
                    !string.Equals(current.ETag, expectedETagOrRev, StringComparison.Ordinal))
                {
                    throw new CloudConcurrencyException($"ETag mismatch deleting {path}");
                }

                _blobs.Remove(path);
            }
        }

        private sealed record CloudBlob(byte[] Bytes, string ETag, DateTimeOffset ModifiedAt);
    }

    private sealed class InMemoryCloudStorageProvider : ICloudStorageProvider
    {
        private readonly InMemorySharedCloudStore _store;

        public InMemoryCloudStorageProvider(InMemorySharedCloudStore store)
        {
            _store = store;
        }

        public CloudProviderKind ProviderKind => CloudProviderKind.GoogleDrive;
        public string DisplayName => "Google Drive (Teste)";

        public Task<CloudAccountStatus> GetAccountStatusAsync(CancellationToken ct = default) =>
            Task.FromResult(new CloudAccountStatus(CloudProviderKind.GoogleDrive, true, "teste@foxynotes.local", "Teste", DateTimeOffset.UtcNow));

        public Task<CloudAccountStatus> ConnectAsync(CancellationToken ct = default) =>
            GetAccountStatusAsync(ct);

        public Task DisconnectAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task EnsureFolderStructureAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task<bool> RemoteWorkspaceExistsAsync(CancellationToken ct = default) =>
            Task.FromResult(_store.ExistsAnyWorkspaceFile());

        public Task<IReadOnlyList<CloudRemoteFile>> ListFilesAsync(string relativeDirectory, CancellationToken ct = default) =>
            Task.FromResult(_store.List(relativeDirectory));

        public Task<CloudRemoteFile?> GetFileMetadataAsync(string relativePath, CancellationToken ct = default) =>
            Task.FromResult(_store.GetMetadata(relativePath));

        public Task<Stream?> DownloadFileAsync(string relativePath, CancellationToken ct = default)
        {
            byte[] bytes = _store.Download(relativePath);
            return Task.FromResult<Stream?>(new MemoryStream(bytes, writable: false));
        }

        public async Task<CloudUploadResult> UploadFileAsync(
            string relativePath,
            Stream content,
            string contentType,
            string? expectedETagOrRev = null,
            CancellationToken ct = default)
        {
            using var ms = new MemoryStream();
            await content.CopyToAsync(ms, ct).ConfigureAwait(false);
            return _store.Upload(relativePath, ms.ToArray(), expectedETagOrRev);
        }

        public Task DeleteFileAsync(string relativePath, string? expectedETagOrRev = null, CancellationToken ct = default)
        {
            _store.Delete(relativePath, expectedETagOrRev);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeCloudAccountService : ICloudAccountService
    {
        private readonly ICloudStorageProvider _provider;
        private readonly IPreferenceRepository _prefs;
        private readonly IDateTimeProvider _clock;

        public FakeCloudAccountService(
            ICloudStorageProvider provider,
            IPreferenceRepository prefs,
            IDateTimeProvider clock)
        {
            _provider = provider;
            _prefs = prefs;
            _clock = clock;
        }

        public async Task<CloudProviderKind> GetActiveProviderKindAsync(CancellationToken ct = default)
        {
            string? raw = await _prefs.GetValueAsync("cloud.active_provider", ct).ConfigureAwait(false);
            return Enum.TryParse<CloudProviderKind>(raw, out CloudProviderKind kind) ? kind : CloudProviderKind.None;
        }

        public async Task<IReadOnlyList<CloudAccountStatus>> GetAllStatusesAsync(CancellationToken ct = default) =>
            [await _provider.GetAccountStatusAsync(ct).ConfigureAwait(false)];

        public async Task<CloudAccountStatus> ConnectAsync(CloudProviderKind provider, CancellationToken ct = default)
        {
            await _prefs.SetValueAsync("cloud.active_provider", provider.ToString(), _clock.UtcNow, ct).ConfigureAwait(false);
            return await _provider.GetAccountStatusAsync(ct).ConfigureAwait(false);
        }

        public async Task DisconnectAsync(CloudProviderKind provider, CancellationToken ct = default) =>
            await _prefs.SetValueAsync("cloud.active_provider", CloudProviderKind.None.ToString(), _clock.UtcNow, ct).ConfigureAwait(false);

        public ICloudStorageProvider? GetProvider(CloudProviderKind provider) =>
            provider == _provider.ProviderKind ? _provider : null;

        public async Task<ICloudStorageProvider?> GetActiveProviderAsync(CancellationToken ct = default)
        {
            CloudProviderKind active = await GetActiveProviderKindAsync(ct).ConfigureAwait(false);
            return active == _provider.ProviderKind ? _provider : null;
        }

        public Task<CloudOAuthOptions> GetOAuthConfigurationAsync(CancellationToken ct = default) =>
            Task.FromResult(new CloudOAuthOptions());

        public Task SaveOAuthConfigurationAsync(CloudOAuthOptions options, CancellationToken ct = default) =>
            Task.CompletedTask;
    }
}
