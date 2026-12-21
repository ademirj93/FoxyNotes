using Avalonia.Controls;
using FoxyNotes.UI.ViewModels;

namespace FoxyNotes.UI.Views;

public partial class LinkDialogWindow : Window
{
    public LinkDialogWindow()
    {
        InitializeComponent();
    }

    public LinkDialogWindow(LinkDialogViewModel viewModel) : this()
    {
        DataContext = viewModel;
        viewModel.CloseRequested += result => Close(result);
    }
}
