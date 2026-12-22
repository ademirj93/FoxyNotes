using Avalonia.Controls;
using FoxyNotes.UI.ViewModels;

namespace FoxyNotes.UI.Views;

public partial class SelectNotebookWindow : Window
{
    public SelectNotebookWindow()
    {
        InitializeComponent();
    }

    public SelectNotebookWindow(SelectNotebookDialogViewModel viewModel) : this()
    {
        DataContext = viewModel;
        viewModel.CloseRequested += targetId => Close(targetId);
    }
}
