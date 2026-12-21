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
        AvaloniaFileLauncher? fileLauncher = null) : this()
    {
        DataContext = viewModel;
        viewModel.CloseRequested += shouldExit => Close(shouldExit);

        viewModel.OpenExternalUriRequested += async url =>
        {
            if (Uri.TryCreate(url, UriKind.Absolute, out Uri? uri))
            {
                await Launcher.LaunchUriAsync(uri);
            }
        };

        viewModel.OpenLocalInstallerRequested += async path =>
        {
            if (fileLauncher is not null)
            {
                await fileLauncher.OpenLocalFileAsync(path);
            }
        };
    }
}
