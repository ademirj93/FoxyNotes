using Avalonia.Controls;
using FoxyNotes.UI.Services;
using FoxyNotes.UI.ViewModels;

namespace FoxyNotes.UI.Views;

public partial class UpdateDialogWindow : Window
{
    public UpdateDialogWindow()
    {
        InitializeComponent();
    }

    public UpdateDialogWindow(
        UpdateDialogViewModel viewModel,
        IFileLauncher? fileLauncher = null) : this()
    {
        DataContext = viewModel;
        viewModel.CloseRequested += shouldExit => Close(shouldExit);

        viewModel.RequestOpenExternalUriAsync = async url =>
        {
            if (Uri.TryCreate(url, UriKind.Absolute, out Uri? uri))
            {
                await Launcher.LaunchUriAsync(uri);
            }
        };

        viewModel.RequestOpenLocalInstallerAsync = async path =>
            fileLauncher is not null && await fileLauncher.OpenLocalFileAsync(path);
    }
}
