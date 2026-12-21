using Avalonia.Controls;
using FoxyNotes.UI.ViewModels;

namespace FoxyNotes.UI.Views;

public partial class IconPickerWindow : Window
{
    public IconPickerWindow()
    {
        InitializeComponent();
    }

    public IconPickerWindow(IconPickerViewModel viewModel) : this()
    {
        DataContext = viewModel;
        viewModel.SelectionCompleted += result => Close(result);
    }
}
