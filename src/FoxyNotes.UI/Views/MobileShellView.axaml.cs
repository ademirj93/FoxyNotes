using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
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
        AvaloniaFileLauncher fileLauncher,
        DesktopShareContentService? desktopShare = null) : this()
    {
        _viewModel = viewModel;
        DataContext = viewModel;

        fileLauncher.AttachTopLevelProvider(() => TopLevel.GetTopLevel(this));
        desktopShare?.AttachTopLevelProvider(() => TopLevel.GetTopLevel(this));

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

        Loaded += async (_, _) => await viewModel.InitializeAsync();
    }

    private async void OnMobileNoteClicked(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is not null &&
            sender is Button { DataContext: NoteListItemViewModel note })
        {
            await _viewModel.OpenNoteCommand.ExecuteAsync(note);
        }
    }

    private async void OnMobileNotebookClicked(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is not null &&
            sender is Button { DataContext: NotebookNavItemViewModel notebook })
        {
            await _viewModel.OpenNotebookFilterCommand.ExecuteAsync(notebook);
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
}
