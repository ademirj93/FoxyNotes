using Avalonia.Controls;
using FoxyNotes.UI.ViewModels;

namespace FoxyNotes.UI.Views;

public partial class ConflictResolutionWindow : Window
{
    public ConflictResolutionWindow()
    {
        InitializeComponent();
    }

    public ConflictResolutionWindow(ConflictResolutionDialogViewModel viewModel) : this()
    {
        DataContext = viewModel;
        viewModel.CloseRequested += hasResolvedAny => Close(hasResolvedAny);
        Opened += async (_, _) => await viewModel.LoadAsync();
    }
}
