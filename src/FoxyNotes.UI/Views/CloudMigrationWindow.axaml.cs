using Avalonia.Controls;
using FoxyNotes.Application.Models;
using FoxyNotes.UI.ViewModels;

namespace FoxyNotes.UI.Views;

public partial class CloudMigrationWindow : Window
{
    public CloudMigrationWindow()
    {
        InitializeComponent();
    }

    public CloudMigrationWindow(CloudMigrationDialogViewModel viewModel) : this()
    {
        DataContext = viewModel;
        viewModel.CloseRequested += strategy => Close(strategy);
    }
}
