using Avalonia.Controls;
using FoxyNotes.UI.ViewModels;

namespace FoxyNotes.UI.Views;

public partial class CreateNotebookWindow : Window
{
    public CreateNotebookWindow()
    {
        InitializeComponent();
    }

    public CreateNotebookWindow(CreateNotebookDialogViewModel viewModel) : this()
    {
        DataContext = viewModel;
        viewModel.RequestPickIconAsync = async () =>
        {
            var pickerVm = new IconPickerViewModel(allowBootstrapIcons: true);
            var pickerWindow = new IconPickerWindow(pickerVm);
            return await pickerWindow.ShowDialog<IconSelectionResult?>(this);
        };
        viewModel.CloseRequested += result => Close(result);
    }
}
