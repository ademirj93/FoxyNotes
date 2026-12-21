using Avalonia.Controls;
using FoxyNotes.UI.ViewModels;

namespace FoxyNotes.UI.Views;

public partial class ManageNoteTagsWindow : Window
{
    public ManageNoteTagsWindow()
    {
        InitializeComponent();
    }

    public ManageNoteTagsWindow(ManageNoteTagsDialogViewModel viewModel) : this()
    {
        DataContext = viewModel;
        viewModel.CloseRequested += ids => Close(ids);
    }
}
