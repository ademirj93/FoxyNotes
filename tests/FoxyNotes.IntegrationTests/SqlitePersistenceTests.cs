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
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace FoxyNotes.IntegrationTests;

public sealed class SqlitePersistenceTests : IAsyncLifetime
{
    private readonly string _tempRoot;
    private ServiceProvider _serviceProvider = null!;

    public SqlitePersistenceTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "FoxyNotesTests", Guid.NewGuid().ToString("N"));
    }

    public async Task InitializeAsync()
    {
        var services = new ServiceCollection();
        services.AddLogging(b => b.SetMinimumLevel(LogLevel.Warning));
        services.AddApplication();
        services.AddInfrastructure(new LocalStorageOptions { CustomRootDirectory = _tempRoot });

        _serviceProvider = services.BuildServiceProvider();
        IAppInitializer initializer = _serviceProvider.GetRequiredService<IAppInitializer>();
        await initializer.InitializeAsync();
    }

    public async Task DisposeAsync()
    {
        await _serviceProvider.DisposeAsync();
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task Database_Should_Have_No_Pending_Model_Changes_And_Seed_Default_Notebook_Idempotently()
    {
        IAppInitializer initializer = _serviceProvider.GetRequiredService<IAppInitializer>();
        await initializer.InitializeAsync();

        await using AsyncServiceScope scope = _serviceProvider.CreateAsyncScope();
        FoxyNotesDbContext db = scope.ServiceProvider.GetRequiredService<FoxyNotesDbContext>();
        INotebookService notebooks = scope.ServiceProvider.GetRequiredService<INotebookService>();

        Assert.False(db.Database.HasPendingModelChanges());

        IReadOnlyList<NotebookSummaryDto> list = await notebooks.GetNotebooksAsync();
        Assert.Single(list);
        Assert.True(list[0].IsDefault);
        Assert.Equal("Geral", list[0].Name);
    }

    [Fact]
    public async Task Notes_CRUD_Fts5_Search_And_SoftDelete_Should_Persist_In_Sqlite()
    {
        Guid notebookId;
        Guid note1Id;
        Guid note2Id;
        string longPadding = new string('x', 400);

        await using (AsyncServiceScope scope = _serviceProvider.CreateAsyncScope())
        {
            INotebookService notebookService = scope.ServiceProvider.GetRequiredService<INotebookService>();
            INoteService noteService = scope.ServiceProvider.GetRequiredService<INoteService>();

            NotebookSummaryDto workNb = await notebookService.CreateNotebookAsync("Projetos", "Notas de trabalho", "🚀", colorHex: "#0EA5E9");
            notebookId = workNb.Id;

            NoteDetailDto n1 = await noteService.CreateNoteAsync(
                notebookId,
                "Arquitetura 100% Modular",
                NoteDocument.FromPlainText($"{longPadding}\nTrecho final sobre sincronização criptografada"));
            note1Id = n1.Id;
            await noteService.SetFavoriteAsync(note1Id, true);

            NoteDetailDto n2 = await noteService.CreateNoteAsync(
                notebookId,
                "Checklist de compras",
                NoteDocument.FromPlainText("Café, teclado e monitor"));
            note2Id = n2.Id;
            await noteService.SetArchivedAsync(note2Id, true);
        }

        await using (AsyncServiceScope readScope = _serviceProvider.CreateAsyncScope())
        {
            INoteService noteService = readScope.ServiceProvider.GetRequiredService<INoteService>();

            NoteSectionCountsDto counts = await noteService.GetSectionCountsAsync();
            Assert.Equal(1, counts.AllCount);
            Assert.Equal(1, counts.FavoritesCount);
            Assert.Equal(1, counts.ArchivedCount);

            // Search beyond 180-char preview via FTS5 with diacritic folding ('sincronizacao' -> 'sincronização')
            IReadOnlyList<NoteSummaryDto> ftsMatch = await noteService.GetNotesAsync(
                new NoteFilterCriteria(NoteSectionFilter.All, SearchQuery: "sincronizacao criptografada"));
            Assert.Single(ftsMatch);
            Assert.Equal(note1Id, ftsMatch[0].Id);

            // Search including LIKE wildcard character '%' treated literally
            IReadOnlyList<NoteSummaryDto> wildcardMatch = await noteService.GetNotesAsync(
                new NoteFilterCriteria(NoteSectionFilter.All, SearchQuery: "100%"));
            Assert.Single(wildcardMatch);
            Assert.Equal(note1Id, wildcardMatch[0].Id);

            // Notebook filter
            IReadOnlyList<NoteSummaryDto> byNotebook = await noteService.GetNotesAsync(
                new NoteFilterCriteria(NoteSectionFilter.Notebook, NotebookId: notebookId));
            Assert.Single(byNotebook);

            // Archived filter
            IReadOnlyList<NoteSummaryDto> archived = await noteService.GetNotesAsync(
                new NoteFilterCriteria(NoteSectionFilter.Archived));
            Assert.Single(archived);
            Assert.Equal(note2Id, archived[0].Id);

            // Soft-delete note1 -> FTS5 entry removed and tombstone preserved
            await noteService.DeleteNoteAsync(note1Id);
            IReadOnlyList<NoteSummaryDto> afterDelete = await noteService.GetNotesAsync(
                new NoteFilterCriteria(NoteSectionFilter.All, SearchQuery: "criptografada"));
            Assert.Empty(afterDelete);

            FoxyNotesDbContext db = readScope.ServiceProvider.GetRequiredService<FoxyNotesDbContext>();
            Note? tombstone = await db.Notes.FirstOrDefaultAsync(n => n.Id == note1Id);
            Assert.NotNull(tombstone);
            Assert.NotNull(tombstone.DeletedAt);
        }
    }

    [Fact]
    public async Task MultiTag_Filter_Tag_Update_Delete_And_Notebook_Move_Delete_Should_Be_Atomic()
    {
        Guid defaultNbId;
        Guid projectNbId;
        Guid tempNbId;
        Guid tagAId;
        Guid tagBId;
        Guid noteAId;
        Guid noteBId;

        await using (AsyncServiceScope scope = _serviceProvider.CreateAsyncScope())
        {
            INotebookService notebookService = scope.ServiceProvider.GetRequiredService<INotebookService>();
            ITagService tagService = scope.ServiceProvider.GetRequiredService<ITagService>();
            INoteService noteService = scope.ServiceProvider.GetRequiredService<INoteService>();

            IReadOnlyList<NotebookSummaryDto> initial = await notebookService.GetNotebooksAsync();
            defaultNbId = initial[0].Id;

            projectNbId = (await notebookService.CreateNotebookAsync("Projetos")).Id;
            tempNbId = (await notebookService.CreateNotebookAsync("Temporário")).Id;

            tagAId = (await tagService.CreateTagAsync("Urgente", "#EF4444", "flag", IconType.BootstrapIcon)).Id;
            tagBId = (await tagService.CreateTagAsync("Backend", "#6366F1", "database", IconType.BootstrapIcon)).Id;

            noteAId = (await noteService.CreateNoteAsync(tempNbId, "Nota A", NoteDocument.FromPlainText("Ambas tags"))).Id;
            noteBId = (await noteService.CreateNoteAsync(projectNbId, "Nota B", NoteDocument.FromPlainText("Só tag A"))).Id;

            await noteService.SetNoteTagsAsync(noteAId, [tagAId, tagBId]);
            await noteService.SetNoteTagsAsync(noteBId, [tagAId]);
        }

        await using (AsyncServiceScope verifyScope = _serviceProvider.CreateAsyncScope())
        {
            INoteService noteService = verifyScope.ServiceProvider.GetRequiredService<INoteService>();
            INotebookService notebookService = verifyScope.ServiceProvider.GetRequiredService<INotebookService>();
            ITagService tagService = verifyScope.ServiceProvider.GetRequiredService<ITagService>();

            // Multi-tag AND filter returns only Note A
            IReadOnlyList<NoteSummaryDto> bothTags = await noteService.GetNotesAsync(
                new NoteFilterCriteria(NoteSectionFilter.Tag, TagIds: [tagAId, tagBId]));
            Assert.Single(bothTags);
            Assert.Equal(noteAId, bothTags[0].Id);

            // Single tag returns both Note A and Note B
            IReadOnlyList<NoteSummaryDto> singleTag = await noteService.GetNotesAsync(
                new NoteFilterCriteria(NoteSectionFilter.Tag, TagIds: [tagAId]));
            Assert.Equal(2, singleTag.Count);

            // Delete Temporário notebook moving Note A to Geral
            await notebookService.DeleteNotebookAsync(tempNbId, NotebookDeleteMode.MoveNotesToAnotherNotebook, defaultNbId);
            NoteDetailDto? movedNoteA = await noteService.GetNoteByIdAsync(noteAId);
            Assert.NotNull(movedNoteA);
            Assert.Equal(defaultNbId, movedNoteA.NotebookId);

            // Delete tagB -> cascades soft-delete to NoteTag links while keeping Note A
            await tagService.DeleteTagAsync(tagBId);
            NoteDetailDto? afterTagDelete = await noteService.GetNoteByIdAsync(noteAId);
            Assert.NotNull(afterTagDelete);
            Assert.Single(afterTagDelete.Tags);
            Assert.Equal(tagAId, afterTagDelete.Tags[0].Id);

            // Rename remaining tag
            TagSummaryDto renamed = await tagService.UpdateTagAsync(tagAId, "Prioridade", "#F59E0B", "star-fill", IconType.BootstrapIcon);
            Assert.Equal("Prioridade", renamed.Name);
        }
    }

    [Fact]
    public async Task AppInitializer_FastPath_On_Existing_Database_Should_Preserve_Schema_And_Queries()
    {
        var services2 = new ServiceCollection();
        services2.AddLogging(b => b.SetMinimumLevel(LogLevel.Warning));
        services2.AddApplication();
        services2.AddInfrastructure(new LocalStorageOptions { CustomRootDirectory = _tempRoot });

        await using ServiceProvider sp2 = services2.BuildServiceProvider();
        await sp2.GetRequiredService<IAppInitializer>().InitializeAsync();

        await using AsyncServiceScope scope = sp2.CreateAsyncScope();
        INotebookService notebooks = scope.ServiceProvider.GetRequiredService<INotebookService>();
        IReadOnlyList<NotebookSummaryDto> list = await notebooks.GetNotebooksAsync();
        Assert.Single(list);
        Assert.True(list[0].IsDefault);
    }
}
