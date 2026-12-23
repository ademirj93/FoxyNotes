using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;
using FoxyNotes.UI.Controls;
using FoxyNotes.UI.ViewModels;

namespace FoxyNotes.UI.Views;

public partial class IconPickerWindow : Window
{
    private const double CategoryOverflowReservedWidth = 42.0;

    private readonly Dictionary<Control, double> _categoryNaturalWidths = [];
    private IconPickerViewModel? _viewModel;
    private int _overflowStartIndex;
    private bool _categoryUpdateQueued;

    private Flyout? CategoryOverflowFlyout => CategoryOverflowButton is null
        ? null
        : FlyoutBase.GetAttachedFlyout(CategoryOverflowButton) as Flyout;

    public IconPickerWindow()
    {
        InitializeComponent();
        Loaded += (_, _) => ScheduleCategoryOverflowUpdate();
    }

    public IconPickerWindow(IconPickerViewModel viewModel) : this()
    {
        AttachViewModel(viewModel);
    }

    protected override void OnClosed(EventArgs e)
    {
        if (_viewModel is not null)
        {
            _viewModel.Categories.CollectionChanged -= OnCategoriesCollectionChanged;
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        }

        base.OnClosed(e);
    }

    private void AttachViewModel(IconPickerViewModel viewModel)
    {
        _viewModel = viewModel;
        DataContext = viewModel;
        viewModel.SelectionCompleted += result => Close(result);
        viewModel.Categories.CollectionChanged += OnCategoriesCollectionChanged;
        viewModel.PropertyChanged += OnViewModelPropertyChanged;
        RebuildCategoryButtons();
    }

    private void OnCategoriesCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        RebuildCategoryButtons();

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(IconPickerViewModel.SelectedCategory) or nameof(IconPickerViewModel.ActiveType))
        {
            UpdateCategorySelectionStates();
        }
    }

    private void OnCategoryBarSizeChanged(object? sender, SizeChangedEventArgs e) =>
        UpdateCategoryOverflow();

    private void ScheduleCategoryOverflowUpdate()
    {
        if (_categoryUpdateQueued)
        {
            return;
        }

        _categoryUpdateQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _categoryUpdateQueued = false;
            UpdateCategoryOverflow();
        }, DispatcherPriority.Loaded);
    }

    private void RebuildCategoryButtons()
    {
        if (CategoryPrimaryPanel is null || _viewModel is null)
        {
            return;
        }

        CategoryPrimaryPanel.Children.Clear();
        _categoryNaturalWidths.Clear();

        foreach (CategoryChipViewModel chip in _viewModel.Categories)
        {
            var button = new Button
            {
                Content = chip.Name,
                Tag = chip,
                Command = chip.SelectCommand,
                CommandParameter = chip.Name,
                Focusable = false
            };
            button.Classes.Add("cat-chip");
            button.Classes.Set("active", chip.IsSelected);
            CategoryPrimaryPanel.Children.Add(button);
        }

        UpdateCategoryOverflow();
    }

    internal void UpdateCategoryOverflow(double? overrideWidth = null)
    {
        if (CategoryBarHostGrid is null || CategoryPrimaryPanel is null || CategoryOverflowButton is null)
        {
            return;
        }

        double availableWidth = overrideWidth ?? CategoryBarHostGrid.Bounds.Width;
        if (availableWidth <= 0)
        {
            return;
        }

        IList<Control> children = CategoryPrimaryPanel.Children;
        if (children.Count == 0)
        {
            CategoryOverflowButton.IsVisible = false;
            return;
        }

        var metrics = new List<(double Width, bool IsSeparator)>(children.Count);
        foreach (Control child in children)
        {
            if (!_categoryNaturalWidths.TryGetValue(child, out double width) || width <= 0)
            {
                bool wasVisible = child.IsVisible;
                if (!wasVisible)
                {
                    child.IsVisible = true;
                }

                child.ApplyTemplate();
                child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                width = Math.Ceiling(child.DesiredSize.Width);
                if (width <= 0)
                {
                    width = 78.0;
                }
                else
                {
                    _categoryNaturalWidths[child] = width;
                }

                if (!wasVisible)
                {
                    child.IsVisible = false;
                }
            }

            metrics.Add((width, false));
        }

        int visibleCount = ResponsiveOverflowLayout.ComputeVisibleCount(
            metrics,
            availableWidth,
            CategoryPrimaryPanel.Spacing,
            CategoryOverflowReservedWidth);

        for (int i = 0; i < children.Count; i++)
        {
            children[i].IsVisible = i < visibleCount;
        }

        _overflowStartIndex = visibleCount;
        bool hasOverflow = visibleCount < children.Count;
        CategoryOverflowButton.IsVisible = hasOverflow;

        if (!hasOverflow && CategoryOverflowFlyout?.IsOpen == true)
        {
            CategoryOverflowFlyout.Hide();
        }
        else if (hasOverflow)
        {
            RebuildCategoryOverflowMenu();
        }

        UpdateCategorySelectionStates();
    }

    private void UpdateCategorySelectionStates()
    {
        if (CategoryPrimaryPanel is null || CategoryOverflowButton is null || _viewModel is null)
        {
            return;
        }

        string selectedCategory = _viewModel.SelectedCategory;
        bool selectedInOverflow = false;

        for (int i = 0; i < CategoryPrimaryPanel.Children.Count; i++)
        {
            if (CategoryPrimaryPanel.Children[i] is Button btn && btn.Tag is CategoryChipViewModel chip)
            {
                bool isSelected = string.Equals(chip.Name, selectedCategory, StringComparison.Ordinal);
                btn.Classes.Set("active", isSelected);
                if (isSelected && i >= _overflowStartIndex)
                {
                    selectedInOverflow = true;
                }
            }
        }

        CategoryOverflowButton.Classes.Set("active", selectedInOverflow);
        ToolTip.SetTip(
            CategoryOverflowButton,
            selectedInOverflow
                ? $"Mais categorias (Ativa: {selectedCategory})"
                : "Mais categorias");
    }

    private void OnCategoryOverflowButtonClick(object? sender, RoutedEventArgs e)
    {
        if (CategoryOverflowButton is null || CategoryOverflowFlyout is null)
        {
            return;
        }

        e.Handled = true;

        if (CategoryOverflowFlyout.IsOpen)
        {
            CategoryOverflowFlyout.Hide();
            return;
        }

        RebuildCategoryOverflowMenu();
        if (CategoryOverflowItemsPanel?.Children.Count > 0)
        {
            CategoryOverflowFlyout.ShowAt(CategoryOverflowButton);
        }
    }

    internal void RebuildCategoryOverflowMenu()
    {
        if (CategoryPrimaryPanel is null || CategoryOverflowItemsPanel is null || _viewModel is null)
        {
            return;
        }

        CategoryOverflowItemsPanel.Children.Clear();
        string selectedCategory = _viewModel.SelectedCategory;

        for (int i = Math.Max(0, _overflowStartIndex); i < CategoryPrimaryPanel.Children.Count; i++)
        {
            if (CategoryPrimaryPanel.Children[i] is not Button sourceButton || sourceButton.Tag is not CategoryChipViewModel chip)
            {
                continue;
            }

            bool isSelected = string.Equals(chip.Name, selectedCategory, StringComparison.Ordinal);
            var rowGrid = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                ColumnSpacing = 8
            };

            var nameText = new TextBlock
            {
                Text = chip.Name,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(nameText, 0);
            rowGrid.Children.Add(nameText);

            if (isSelected)
            {
                var checkText = new TextBlock
                {
                    Text = "✓",
                    FontWeight = Avalonia.Media.FontWeight.Bold,
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(checkText, 1);
                rowGrid.Children.Add(checkText);
            }

            var itemButton = new Button
            {
                Content = rowGrid,
                Focusable = false
            };
            itemButton.Classes.Add("cat-overflow-item");
            itemButton.Classes.Set("active", isSelected);
            itemButton.Click += (_, _) =>
            {
                CategoryOverflowFlyout?.Hide();
                if (chip.SelectCommand.CanExecute(chip.Name))
                {
                    chip.SelectCommand.Execute(chip.Name);
                }
            };

            CategoryOverflowItemsPanel.Children.Add(itemButton);
        }
    }
}
