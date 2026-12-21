using FoxyNotes.Application.Abstractions;
using FoxyNotes.Application.Models;
using FoxyNotes.Application.Services;
using FoxyNotes.Domain.Common;
using FoxyNotes.Domain.Documents;
using FoxyNotes.Domain.Entities;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Xunit;

namespace FoxyNotes.UnitTests;

public sealed class ApplicationServicesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 14, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task CreateNoteAsync_Without_NotebookId_Should_Use_Default_Notebook()
    {
        INoteRepository noteRepo = Substitute.For<INoteRepository>();
        INotebookRepository notebookRepo = Substitute.For<INotebookRepository>();
        ITagRepository tagRepo = Substitute.For<ITagRepository>();
        IDateTimeProvider clock = Substitute.For<IDateTimeProvider>();
        clock.UtcNow.Returns(Now);

        var defaultNotebook = Notebook.Create("Geral", Now, isDefault: true);
        notebookRepo.GetDefaultAsync(Arg.Any<CancellationToken>()).Returns(defaultNotebook);

        var sut = new NoteService(noteRepo, notebookRepo, tagRepo, clock, NullLogger<NoteService>.Instance);

        NoteDetailDto created = await sut.CreateNoteAsync(null, "Minha Nota", NoteDocument.FromPlainText("Olá"));

        Assert.Equal(defaultNotebook.Id, created.NotebookId);
        Assert.Equal("Minha Nota", created.Title);
        await noteRepo.Received(1).AddAsync(Arg.Any<Note>(), Arg.Any<CancellationToken>());
        await noteRepo.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task CreateNoteAsync_Should_Throw_When_No_Notebook_Exists()
    {
        INoteRepository noteRepo = Substitute.For<INoteRepository>();
        INotebookRepository notebookRepo = Substitute.For<INotebookRepository>();
        ITagRepository tagRepo = Substitute.For<ITagRepository>();
        IDateTimeProvider clock = Substitute.For<IDateTimeProvider>();
        clock.UtcNow.Returns(Now);

        var sut = new NoteService(noteRepo, notebookRepo, tagRepo, clock, NullLogger<NoteService>.Instance);

        await Assert.ThrowsAsync<DomainException>(() => sut.CreateNoteAsync(null, "Nota"));
    }

    [Fact]
    public async Task CreateTagAsync_Should_Reject_Duplicate_Tag_Name()
    {
        ITagRepository tagRepo = Substitute.For<ITagRepository>();
        IDateTimeProvider clock = Substitute.For<IDateTimeProvider>();
        clock.UtcNow.Returns(Now);

        tagRepo.GetByNameAsync("trabalho", Arg.Any<CancellationToken>())
            .Returns(Tag.Create("Trabalho", Now));

        var sut = new TagService(tagRepo, clock, NullLogger<TagService>.Instance);

        await Assert.ThrowsAsync<DomainException>(() => sut.CreateTagAsync("trabalho"));
    }

    [Fact]
    public async Task SetIconAsync_Should_Update_Note_Icon_And_Save()
    {
        INoteRepository noteRepo = Substitute.For<INoteRepository>();
        INotebookRepository notebookRepo = Substitute.For<INotebookRepository>();
        ITagRepository tagRepo = Substitute.For<ITagRepository>();
        IDateTimeProvider clock = Substitute.For<IDateTimeProvider>();
        clock.UtcNow.Returns(Now);

        var note = Note.Create(Guid.CreateVersion7(), "Nota", NoteDocument.Empty(), Now);
        noteRepo.GetByIdAsync(note.Id, Arg.Any<CancellationToken>()).Returns(note);

        var sut = new NoteService(noteRepo, notebookRepo, tagRepo, clock, NullLogger<NoteService>.Instance);

        NoteDetailDto updated = await sut.SetIconAsync(note.Id, "rocket-takeoff", IconType.BootstrapIcon);

        Assert.Equal("rocket-takeoff", updated.IconKey);
        Assert.Equal(IconType.BootstrapIcon, updated.IconType);
        await noteRepo.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task DeleteNotebookAsync_With_Notes_Should_Require_Valid_Target_When_Moving()
    {
        INotebookRepository notebookRepo = Substitute.For<INotebookRepository>();
        IDateTimeProvider clock = Substitute.For<IDateTimeProvider>();
        clock.UtcNow.Returns(Now);

        var notebook = Notebook.Create("Trabalho", Now);
        var note = Note.Create(notebook.Id, "Item", NoteDocument.Empty(), Now);
        notebookRepo.GetByIdAsync(notebook.Id, Arg.Any<CancellationToken>()).Returns(notebook);
        notebookRepo.GetActiveNotesInNotebookAsync(notebook.Id, Arg.Any<CancellationToken>()).Returns([note]);

        var sut = new NotebookService(notebookRepo, clock, NullLogger<NotebookService>.Instance);

        await Assert.ThrowsAsync<DomainException>(() =>
            sut.DeleteNotebookAsync(notebook.Id, NotebookDeleteMode.MoveNotesToAnotherNotebook, null));
    }

    [Fact]
    public async Task DeleteNotebookAsync_Default_Should_Throw()
    {
        INotebookRepository notebookRepo = Substitute.For<INotebookRepository>();
        IDateTimeProvider clock = Substitute.For<IDateTimeProvider>();
        clock.UtcNow.Returns(Now);

        var defaultNb = Notebook.Create("Geral", Now, isDefault: true);
        notebookRepo.GetByIdAsync(defaultNb.Id, Arg.Any<CancellationToken>()).Returns(defaultNb);

        var sut = new NotebookService(notebookRepo, clock, NullLogger<NotebookService>.Instance);

        await Assert.ThrowsAsync<DomainException>(() =>
            sut.DeleteNotebookAsync(defaultNb.Id, NotebookDeleteMode.DeleteNotesWithNotebook));
    }

    [Fact]
    public async Task SettingsService_Should_Parse_And_Persist_Preferences()
    {
        IPreferenceRepository prefRepo = Substitute.For<IPreferenceRepository>();
        IStoragePathProvider paths = Substitute.For<IStoragePathProvider>();
        IDateTimeProvider clock = Substitute.For<IDateTimeProvider>();
        clock.UtcNow.Returns(Now);

        prefRepo.GetValueAsync("ui.theme", Arg.Any<CancellationToken>()).Returns("Dark");
        prefRepo.GetValueAsync("ui.notes_view_mode", Arg.Any<CancellationToken>()).Returns("CardGrid");
        prefRepo.GetValueAsync("ui.sidebar_collapsed", Arg.Any<CancellationToken>()).Returns("True");

        var sut = new SettingsService(prefRepo, paths, clock);

        Assert.Equal(AppThemeMode.Dark, await sut.GetThemeModeAsync());
        Assert.Equal(NotesViewMode.CardGrid, await sut.GetNotesViewModeAsync());
        Assert.True(await sut.GetSidebarCollapsedAsync());

        await sut.SetThemeModeAsync(AppThemeMode.Light);
        await prefRepo.Received(1).SetValueAsync("ui.theme", "Light", Now, Arg.Any<CancellationToken>());
    }
}
