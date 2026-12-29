using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using FoxyNotes.Application.Models;
using FoxyNotes.UI.Controls;
using FoxyNotes.UI.Services;
using FoxyNotes.UI.ViewModels;

namespace FoxyNotes.UI.Views;

public partial class MobileShellView : UserControl
{
    private readonly MobileShellViewModel? _viewModel;

    public MobileShellView()
    {
        InitializeComponent();
    }

    public MobileShellView(
        MobileShellViewModel viewModel,
        IFileLauncher fileLauncher,
        DesktopShareContentService? desktopShare = null) : this()
    {
        _viewModel = viewModel;
        DataContext = viewModel;

        (fileLauncher as AvaloniaFileLauncher)?.AttachTopLevelProvider(() => TopLevel.GetTopLevel(this));
        desktopShare?.AttachTopLevelProvider(() => TopLevel.GetTopLevel(this));

        viewModel.RequestOpenExternalUriAsync = async url =>
        {
            TopLevel? topLevel = TopLevel.GetTopLevel(this);
            if (topLevel is not null && Uri.TryCreate(url, UriKind.Absolute, out Uri? uri))
            {
                await topLevel.Launcher.LaunchUriAsync(uri);
            }
        };

        viewModel.Shell.Editor.RequestPickFilesAsync = async imagesOnly =>
        {
            TopLevel? topLevel = TopLevel.GetTopLevel(this);
            if (topLevel is null)
            {
                return [];
            }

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

            IReadOnlyList<IStorageFile> picked = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = imagesOnly ? "Selecionar imagem da galeria" : "Selecionar arquivo do dispositivo",
                AllowMultiple = true,
                FileTypeFilter = filters
            });

            return picked.Select(f => new FileInputRequest(f.Name, f.OpenReadAsync)).ToList();
        };

        viewModel.Shell.Editor.RequestPickPdfFilesAsync = async () =>
        {
            TopLevel? topLevel = TopLevel.GetTopLevel(this);
            if (topLevel is null)
            {
                return [];
            }

            IReadOnlyList<IStorageFile> picked = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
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

            return picked.Select(f => new FileInputRequest(f.Name, f.OpenReadAsync)).ToList();
        };

        Loaded += async (_, _) => await viewModel.InitializeAsync();
    }

    private async void OnMobileNoteTapped(object? sender, EventArgs e)
    {
        if (_viewModel is not null &&
            sender is SwipeHoldActionCard { DataContext: NoteListItemViewModel note })
        {
            await _viewModel.OpenNoteCommand.ExecuteAsync(note);
        }
    }

    private void OnMobileNoteDeleteRequested(object? sender, EventArgs e)
    {
        if (_viewModel is not null &&
            sender is SwipeHoldActionCard { DataContext: NoteListItemViewModel note })
        {
            _viewModel.RequestDeleteNoteMobileCommand.Execute(note);
        }
    }

    private void OnMobileNoteLongPressed(object? sender, EventArgs e)
    {
        if (_viewModel is not null &&
            sender is SwipeHoldActionCard { DataContext: NoteListItemViewModel note })
        {
            _viewModel.OpenNoteActionsCommand.Execute(note);
        }
    }

    private void OnMobileNoteMenuClicked(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is not null &&
            sender is Button { DataContext: NoteListItemViewModel note })
        {
            e.Handled = true;
            _viewModel.OpenNoteActionsCommand.Execute(note);
        }
    }

    private async void OnMobileNotebookTapped(object? sender, EventArgs e)
    {
        if (_viewModel is not null &&
            sender is SwipeHoldActionCard { DataContext: NotebookNavItemViewModel notebook })
        {
            await _viewModel.OpenNotebookFilterCommand.ExecuteAsync(notebook);
        }
    }

    private async void OnMobileNotebookDeleteRequested(object? sender, EventArgs e)
    {
        if (_viewModel is not null &&
            sender is SwipeHoldActionCard { DataContext: NotebookNavItemViewModel notebook })
        {
            await _viewModel.RequestDeleteNotebookMobileCommand.ExecuteAsync(notebook);
        }
    }

    private void OnMobileNotebookLongPressed(object? sender, EventArgs e)
    {
        if (_viewModel is not null &&
            sender is SwipeHoldActionCard { DataContext: NotebookNavItemViewModel notebook })
        {
            _viewModel.OpenNotebookActionsCommand.Execute(notebook);
        }
    }

    private void OnMobileNotebookMenuClicked(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is not null &&
            sender is Button { DataContext: NotebookNavItemViewModel notebook })
        {
            e.Handled = true;
            _viewModel.OpenNotebookActionsCommand.Execute(notebook);
        }
    }

    private async void OnMobileTagClicked(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is not null &&
            sender is Button { DataContext: TagNavItemViewModel tag })
        {
            await _viewModel.OpenTagFilterCommand.ExecuteAsync(tag);
        }
    }

    private async void OnMobileMoveTargetClicked(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is not null &&
            sender is Button { DataContext: NotebookSummaryDto targetNotebook })
        {
            await _viewModel.ConfirmMoveToTargetCommand.ExecuteAsync(targetNotebook);
        }
    }
}
