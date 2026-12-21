using Avalonia.Controls;
using FoxyNotes.UI.ViewModels;

namespace FoxyNotes.UI.Views;

public partial class DeleteNotebookWindow : Window
{
    public DeleteNotebookWindow()
    {
        InitializeComponent();
    }

    public DeleteNotebookWindow(DeleteNotebookDialogViewModel viewModel) : this()
    {
        DataContext = viewModel;
        viewModel.CloseRequested += decision => Close(decision);
    }
}
