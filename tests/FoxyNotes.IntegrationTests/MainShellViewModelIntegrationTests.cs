using FoxyNotes.Application;
using FoxyNotes.Application.Abstractions;
using FoxyNotes.Application.Models;
using FoxyNotes.Application.Services;
using FoxyNotes.CloudProviders;
using FoxyNotes.Domain.Common;
using FoxyNotes.Domain.Documents;
using FoxyNotes.Infrastructure;
using FoxyNotes.Infrastructure.Storage;
using FoxyNotes.Sync;
using FoxyNotes.UI;
using FoxyNotes.UI.Services;
using FoxyNotes.UI.ViewModels;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace FoxyNotes.IntegrationTests;

public sealed class MainShellViewModelIntegrationTests : IAsyncLifetime
{
    private readonly string _tempRoot;
    private ServiceProvider _serviceProvider = null!;
    private TestThemeManager _themeManager = null!;

    public MainShellViewModelIntegrationTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "FoxyNotesVmTests", Guid.NewGuid().ToString("N"));
    }

    public Task InitializeAsync()
    {
        _themeManager = new TestThemeManager();
        var services = new ServiceCollection();
        services.AddLogging(b => b.SetMinimumLevel(LogLevel.Warning));
        services.AddApplication();
        services.AddInfrastructure(new LocalStorageOptions { CustomRootDirectory = _tempRoot });
        services.AddCloudProviders();
        services.AddSync();
        services.AddUI();
        services.AddSingleton<IThemeManager>(_themeManager);
        services.AddSingleton<IUiDispatcher, ImmediateDispatcher>();

        _serviceProvider = services.BuildServiceProvider();
        return Task.CompletedTask;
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
    public async Task Full_Shell_Workflow_Notebooks_Tags_Filters_And_Blocks_Should_Persist()
    {
        MainShellViewModel vm = _serviceProvider.GetRequiredService<MainShellViewModel>();
        vm.RequestNotebookDialogAsync = existing => Task.FromResult<CreateNotebookRequest?>(
            existing is null
                ? new CreateNotebookRequest("Estudos", "Caderno de estudos", "rocket-takeoff", IconType.BootstrapIcon, "#10B981")
                : new CreateNotebookRequest("Estudos .NET", "Atualizado", "book", IconType.BootstrapIcon, "#0EA5E9"));

        await vm.InitializeAsync();

        Assert.Single(vm.Notebooks);
        Assert.Equal("Geral", vm.Notebooks[0].Name);

        // Create and edit a notebook
        await vm.CreateNewNotebookCommand.ExecuteAsync(null);
        Assert.Equal(2, vm.Notebooks.Count);
        NotebookNavItemViewModel createdNb = vm.Notebooks.First(n => n.Name == "Estudos");
        await vm.EditNotebookCommand.ExecuteAsync(createdNb);
        Assert.Contains(vm.Notebooks, n => n.Name == "Estudos .NET" && n.IconKey == "book");

        // Create two tags via dialog callback
        int tagSeq = 0;
        vm.RequestTagDialogAsync = _ =>
        {
            tagSeq++;
            return Task.FromResult<TagEditorRequest?>(tagSeq == 1
                ? new TagEditorRequest("Avalonia", "#6366F1", "layers", IconType.BootstrapIcon)
                : new TagEditorRequest("Importante", "#EF4444", "flag", IconType.BootstrapIcon));
        };
        await vm.CreateNewTagCommand.ExecuteAsync(null);
        await vm.CreateNewTagCommand.ExecuteAsync(null);
        Assert.Equal(2, vm.Tags.Count);

        // Create note, edit blocks, attach both tags, pin and favorite
        await vm.CreateNewNoteCommand.ExecuteAsync(null);
        Assert.True(vm.Editor.Blocks[0].IsEditing);
        NoteListItemViewModel createdListItem = Assert.Single(vm.Notes);
        Assert.Same(vm.Notes, vm.DetailedNotes);
        Assert.Null(vm.CompactNotes);
        Assert.Null(vm.CardGridNotes);

        vm.Editor.Title = "Guia Avalonia 12";
        vm.Editor.SetActiveBlockTypeCommand.Execute(NoteBlockType.Heading1);
        vm.Editor.Blocks[0].RawMarkupText = "Arquitetura **Sólida**";
        vm.Editor.AddBlockBelowCommand.Execute(null);
        vm.Editor.SetActiveBlockTypeCommand.Execute(NoteBlockType.Checklist);
        vm.Editor.Blocks[1].RawMarkupText = "Validar <u>persistência</u> com [Docs](https://avaloniaui.net)";
        vm.Editor.Blocks[1].IsChecked = true;
        await vm.FlushPendingSaveAsync();
        Assert.Same(createdListItem, vm.Notes[0]);
        Assert.Equal("Guia Avalonia 12", createdListItem.DisplayTitle);

        vm.RequestManageNoteTagsDialogAsync = (allTags, _) =>
            Task.FromResult<IReadOnlyList<Guid>?>(allTags.Select(t => t.Id).ToList());
        await vm.ManageNoteTagsCommand.ExecuteAsync(null);
        Assert.Equal(2, vm.Editor.Tags.Count);

        await vm.ToggleFavoriteCommand.ExecuteAsync(null);
        await vm.TogglePinnedCommand.ExecuteAsync(null);
        Assert.True(vm.Editor.IsPinned);
        Assert.True(vm.Editor.IsFavorite);

        // Attach a valid text file to the active note via Editor and flush auto-save
        await vm.Editor.AttachFilesAsync(
        [
            new FileInputRequest("anotacoes.txt", () => Task.FromResult<Stream>(new MemoryStream("Conteúdo anexo UTF-8"u8.ToArray())))
        ]);
        await vm.FlushPendingSaveAsync();
        Assert.Contains(vm.Editor.Blocks, b => b.IsAttachment && b.AttachmentFileName == "anotacoes.txt");

        // Move note to "Geral" via SelectedNoteNotebook, then delete "Estudos .NET"
        NotebookSummaryDto geralNb = vm.ActiveNotebooksForMove.First(n => n.IsDefault);
        NotebookNavItemViewModel estudosNb = vm.Notebooks.First(n => !n.IsDefault);
        vm.SelectedNoteNotebook = geralNb;
        await Task.Delay(120);

        vm.RequestDeleteNotebookDialogAsync = (_, _) =>
            Task.FromResult<DeleteNotebookDecision?>(new DeleteNotebookDecision(NotebookDeleteMode.DeleteNotesWithNotebook, null));
        await vm.DeleteNotebookCommand.ExecuteAsync(estudosNb);
        Assert.Single(vm.Notebooks);

        // Multi-tag filter in All Notes section
        await vm.SelectSectionCommand.ExecuteAsync(NoteSectionFilter.All);
        foreach (FilterTagChipViewModel chip in vm.FilterTagChips)
        {
            vm.ToggleFilterTagCommand.Execute(chip);
        }

        await Task.Delay(100);
        Assert.Single(vm.Notes);
        Assert.Equal("Guia Avalonia 12", vm.Notes[0].DisplayTitle);
        Assert.Equal(2, vm.Notes[0].Tags.Count);
    }

    [Fact]
    public async Task Desktop_Selection_DeleteIcon_Duplicate_Move_Should_Work_For_Notes_And_Notebooks()
    {
        MainShellViewModel vm = _serviceProvider.GetRequiredService<MainShellViewModel>();
        await vm.InitializeAsync();

        // Create two non-default notebooks
        int nbCounter = 0;
        vm.RequestNotebookDialogAsync = _ =>
        {
            nbCounter++;
            return Task.FromResult<CreateNotebookRequest?>(new CreateNotebookRequest(
                nbCounter == 1 ? "Projetos" : "Arquivo Destino",
                null,
                "folder",
                IconType.BootstrapIcon,
                "#0EA5E9"));
        };
        await vm.CreateNewNotebookCommand.ExecuteAsync(null);
        await vm.CreateNewNotebookCommand.ExecuteAsync(null);

        NotebookNavItemViewModel projetosNb = vm.Notebooks.First(n => n.Name == "Projetos");
        NotebookNavItemViewModel destinoNb = vm.Notebooks.First(n => n.Name == "Arquivo Destino");
        NotebookNavItemViewModel geralNb = vm.Notebooks.First(n => n.IsDefault);

        Assert.False(geralNb.ShowInlineDeleteButton);
        Assert.True(destinoNb.IsSelected);
        Assert.True(destinoNb.ShowInlineDeleteButton);

        // Create note inside "Projetos"
        await vm.SelectNotebookCommand.ExecuteAsync(projetosNb);
        Assert.True(projetosNb.ShowInlineDeleteButton);
        Assert.False(destinoNb.ShowInlineDeleteButton);

        await vm.CreateNewNoteCommand.ExecuteAsync(null);
        vm.Editor.Title = "Especificação Técnica";
        vm.Editor.Blocks[0].RawMarkupText = "Detalhes importantes";
        await vm.FlushPendingSaveAsync();

        NoteListItemViewModel originalItem = Assert.Single(vm.Notes);
        Assert.True(originalItem.IsSelected);

        // Duplicate note item (right-click -> Criar uma cópia)
        await vm.DuplicateNoteItemCommand.ExecuteAsync(originalItem);
        Assert.Equal(2, vm.Notes.Count);
        NoteListItemViewModel copyItem = vm.Notes.First(n => n.DisplayTitle == "Especificação Técnica (Cópia)");
        Assert.True(copyItem.IsSelected);

        // Move copied note to "Arquivo Destino" (right-click -> Mover para...)
        vm.RequestPickTargetNotebookDialogAsync = (_, _, targets) =>
            Task.FromResult<Guid?>(targets.First(t => t.Id == destinoNb.Id).Id);
        await vm.MoveNoteItemCommand.ExecuteAsync(copyItem);
        Assert.Single(vm.Notes);

        // Duplicate "Projetos" notebook (right-click -> Criar uma cópia)
        await vm.DuplicateNotebookCommand.ExecuteAsync(projetosNb);
        NotebookNavItemViewModel copiedNotebook = vm.Notebooks.First(n => n.Name == "Projetos (Cópia)");
        Assert.Equal(1, copiedNotebook.NoteCount);

        // Move all notes from "Projetos (Cópia)" to "Arquivo Destino"
        vm.RequestPickTargetNotebookDialogAsync = (_, _, targets) =>
            Task.FromResult<Guid?>(targets.First(t => t.Id == destinoNb.Id).Id);
        await vm.MoveNotebookNotesCommand.ExecuteAsync(copiedNotebook);
        NotebookNavItemViewModel refreshedDestino = vm.Notebooks.First(n => n.Id == destinoNb.Id);
        Assert.Equal(2, refreshedDestino.NoteCount);

        // Clicking inline delete on a note item triggers confirmation and deletes on confirm
        await vm.SelectNotebookCommand.ExecuteAsync(vm.Notebooks.First(n => n.Id == projetosNb.Id));
        NoteListItemViewModel remainingNote = Assert.Single(vm.Notes);
        await vm.DeleteNoteFromItemCommand.ExecuteAsync(remainingNote);
        Assert.True(vm.IsDeleteConfirmVisible);
        await vm.ConfirmDeleteNoteCommand.ExecuteAsync(null);
        Assert.Empty(vm.Notes);
    }

    [Fact]
    public async Task LazySettingsSlot_ShutdownFlush_And_SyncDispose_Should_Work_Without_Exceptions()
    {
        MainShellViewModel vm = _serviceProvider.GetRequiredService<MainShellViewModel>();
        await vm.InitializeAsync();

        // SettingsView should remain uninstantiated until opened
        Assert.Null(vm.SettingsSlot);

        await vm.OpenSettingsCommand.ExecuteAsync(null);
        Assert.True(vm.IsSettingsOpen);
        Assert.NotNull(vm.SettingsSlot);

        vm.CloseSettingsCommand.Execute(null);
        Assert.False(vm.IsSettingsOpen);
        Assert.Null(vm.SettingsSlot);

        await vm.CreateNewNoteCommand.ExecuteAsync(null);
        vm.Editor.Title = "Persistida no fechamento";
        await vm.ShutdownAsync();

        // Verify note flushed on shutdown and synchronous ServiceProvider.Dispose() no longer throws for SyncEngine
        await using (AsyncServiceScope verifyScope = _serviceProvider.CreateAsyncScope())
        {
            INoteService noteSvc = verifyScope.ServiceProvider.GetRequiredService<INoteService>();
            IReadOnlyList<NoteSummaryDto> saved = await noteSvc.GetNotesAsync(new NoteFilterCriteria(NoteSectionFilter.All));
            Assert.Contains(saved, n => n.Title == "Persistida no fechamento");
        }

        _serviceProvider.Dispose();
    }

    private sealed class TestThemeManager : IThemeManager
    {
        public AppThemeMode LastAppliedTheme { get; private set; } = AppThemeMode.System;
        public void ApplyTheme(AppThemeMode mode) => LastAppliedTheme = mode;
    }

    private sealed class ImmediateDispatcher : IUiDispatcher
    {
        public Task InvokeAsync(Func<Task> action) => action();
    }
}
