using Avalonia.Controls;
using Avalonia.Platform.Storage;
using FoxyNotes.Application.Models;
using FoxyNotes.Domain.Common;
using FoxyNotes.UI.Services;
using FoxyNotes.UI.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace FoxyNotes.UI.Views;

public partial class MainWindow : Window
{
    private readonly MainShellViewModel? _viewModel;
    private bool _allowCloseAfterFlush;
    private bool _isClosingSequenceStarted;

    public MainWindow()
    {
        InitializeComponent();
    }

    public MainWindow(
        MainShellViewModel viewModel,
        IServiceScopeFactory scopeFactory,
        AvaloniaFileLauncher fileLauncher) : this()
    {
        _viewModel = viewModel;
        DataContext = viewModel;
        fileLauncher.AttachTopLevelProvider(() => this);

        viewModel.RequestNotebookDialogAsync = async existing =>
        {
            var dialogVm = new CreateNotebookDialogViewModel(existing);
            var dialog = new CreateNotebookWindow(dialogVm);
            return await dialog.ShowDialog<CreateNotebookRequest?>(this);
        };

        viewModel.RequestDeleteNotebookDialogAsync = async (target, availableTargets) =>
        {
            var dialogVm = new DeleteNotebookDialogViewModel(target, availableTargets);
            var dialog = new DeleteNotebookWindow(dialogVm);
            return await dialog.ShowDialog<DeleteNotebookDecision?>(this);
        };

        viewModel.RequestPickTargetNotebookDialogAsync = async (title, subtitle, availableTargets) =>
        {
            var dialogVm = new SelectNotebookDialogViewModel(title, subtitle, availableTargets);
            var dialog = new SelectNotebookWindow(dialogVm);
            return await dialog.ShowDialog<Guid?>(this);
        };

        viewModel.RequestTagDialogAsync = async existing =>
        {
            var dialogVm = new TagEditorDialogViewModel(existing);
            var dialog = new TagEditorWindow(dialogVm);
            return await dialog.ShowDialog<TagEditorRequest?>(this);
        };

        viewModel.RequestManageNoteTagsDialogAsync = async (allTags, assignedIds) =>
        {
            var dialogVm = new ManageNoteTagsDialogViewModel(scopeFactory, allTags, assignedIds);
            var dialog = new ManageNoteTagsWindow(dialogVm);
            return await dialog.ShowDialog<IReadOnlyList<Guid>?>(this);
        };

        viewModel.Editor.RequestPickNoteIconAsync = async () =>
        {
            var pickerVm = new IconPickerViewModel(allowBootstrapIcons: true, initialTab: viewModel.Editor.IconType);
            var picker = new IconPickerWindow(pickerVm);
            return await picker.ShowDialog<IconSelectionResult?>(this);
        };

        viewModel.Editor.RequestPickEmojiForTextAsync = async () =>
        {
            var pickerVm = new IconPickerViewModel(allowBootstrapIcons: false, initialTab: IconType.Emoji);
            var picker = new IconPickerWindow(pickerVm);
            return await picker.ShowDialog<IconSelectionResult?>(this);
        };

        viewModel.Editor.RequestLinkDialogAsync = async initialText =>
        {
            var linkVm = new LinkDialogViewModel(initialText);
            var linkWindow = new LinkDialogWindow(linkVm);
            return await linkWindow.ShowDialog<LinkDialogResult?>(this);
        };

        viewModel.Editor.RequestPickFilesAsync = async imagesOnly =>
        {
            FilePickerFileType[] filters = imagesOnly
                ?
                [
                    new FilePickerFileType("Imagens suportadas")
                    {
                        Patterns = ["*.png", "*.jpg", "*.jpeg", "*.webp"]
                    }
                ]
                :
                [
                    new FilePickerFileType("Arquivos permitidos (até 5 MB)")
                    {
                        Patterns = ["*.png", "*.jpg", "*.jpeg", "*.webp", "*.pdf", "*.txt", "*.docx", "*.xlsx", "*.zip"]
                    }
                ];

            IReadOnlyList<IStorageFile> picked = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = imagesOnly ? "Inserir imagem na nota" : "Anexar arquivo à nota",
                AllowMultiple = true,
                FileTypeFilter = filters
            });

            return picked
                .Select(f => new FileInputRequest(f.Name, f.OpenReadAsync))
                .ToList();
        };

        viewModel.Editor.RequestPickPdfFilesAsync = async () =>
        {
            IReadOnlyList<IStorageFile> picked = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Importar PDF para anotações (até 5 MB)",
                AllowMultiple = true,
                FileTypeFilter =
                [
                    new FilePickerFileType("Documentos PDF")
                    {
                        Patterns = ["*.pdf"]
                    }
                ]
            });

            return picked
                .Select(f => new FileInputRequest(f.Name, f.OpenReadAsync))
                .ToList();
        };

        viewModel.Settings.RequestOpenExportDestinationAsync = async () =>
        {
            IStorageFile? file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Exportar dados do FoxyNotes",
                SuggestedFileName = $"foxynotes-export-{DateTime.Now:yyyyMMdd}.zip",
                DefaultExtension = "zip",
                FileTypeChoices =
                [
                    new FilePickerFileType("Arquivo ZIP FoxyNotes") { Patterns = ["*.zip"] }
                ]
            });

            return file is null ? null : await file.OpenWriteAsync();
        };

        viewModel.Settings.RequestOpenImportSourceAsync = async () =>
        {
            IReadOnlyList<IStorageFile> files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Importar dados do FoxyNotes",
                AllowMultiple = false,
                FileTypeFilter =
                [
                    new FilePickerFileType("Arquivo ZIP FoxyNotes") { Patterns = ["*.zip"] }
                ]
            });

            return files.Count == 0 ? null : await files[0].OpenReadAsync();
        };

        viewModel.Settings.RequestOpenOAuthJsonSourceAsync = async () =>
        {
            IReadOnlyList<IStorageFile> files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Importar credencial OAuth Google Cloud (.json)",
                AllowMultiple = false,
                FileTypeFilter =
                [
                    new FilePickerFileType("Arquivo JSON OAuth") { Patterns = ["*.json"] }
                ]
            });

            return files.Count == 0 ? null : await files[0].OpenReadAsync();
        };

        viewModel.Settings.RequestMigrationStrategyAsync = async inspection =>
        {
            var dialogVm = new CloudMigrationDialogViewModel(inspection);
            var dialog = new CloudMigrationWindow(dialogVm);
            return await dialog.ShowDialog<CloudMigrationStrategy?>(this);
        };

        viewModel.Settings.RequestConflictResolutionAsync = async () =>
        {
            var dialogVm = new ConflictResolutionDialogViewModel(scopeFactory);
            var dialog = new ConflictResolutionWindow(dialogVm);
            return await dialog.ShowDialog<bool>(this);
        };

        viewModel.Settings.RequestOpenUpdateDialogAsync = async updateInfo =>
        {
            var dialogVm = new UpdateDialogViewModel(scopeFactory, updateInfo);
            var dialog = new UpdateDialogWindow(dialogVm, fileLauncher);
            return await dialog.ShowDialog<bool>(this);
        };

        viewModel.ApplicationExitRequested += async () =>
        {
            if (_allowCloseAfterFlush || _isClosingSequenceStarted)
            {
                return;
            }

            _isClosingSequenceStarted = true;
            Hide();
            await viewModel.ShutdownAsync();
            _allowCloseAfterFlush = true;
            Close();
        };

        Opened += async (_, _) => await viewModel.InitializeAsync();
        Closing += OnWindowClosing;
    }

    private async void OnWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_allowCloseAfterFlush || _viewModel is null)
        {
            return;
        }

        e.Cancel = true;
        if (_isClosingSequenceStarted)
        {
            return;
        }

        _isClosingSequenceStarted = true;
        Hide();
        await _viewModel.ShutdownAsync();
        _allowCloseAfterFlush = true;
        Close();
    }
}
