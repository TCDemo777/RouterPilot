using System.Windows;
using System.Windows.Controls;
using Microsoft.Extensions.DependencyInjection;
using RouterPilot.ViewModels;

namespace RouterPilot.Views;

public partial class TimelineView : UserControl
{
    private readonly TimelineViewModel _viewModel;

    public TimelineView()
    {
        InitializeComponent();
        _viewModel = ((App)Application.Current).Services.GetRequiredService<TimelineViewModel>();
        DataContext = _viewModel;
    }

    private void ToggleLive_Click(object sender, RoutedEventArgs e) => _viewModel.IsLive = !_viewModel.IsLive;

    private void QuickFilterOption_Click(object sender, RoutedEventArgs e) =>
        _viewModel.SelectQuickFilter((sender as Button)?.Tag as TimelineChoiceOption);

    private void DateRange_Click(object sender, RoutedEventArgs e) =>
        _viewModel.SelectDateRange((sender as Button)?.Tag as TimelineChoiceOption);

    private void CategorySwitch_Click(object sender, RoutedEventArgs e) =>
        _viewModel.ToggleCategory((sender as Button)?.Tag as TimelineFilterOption);

    private void SeveritySwitch_Click(object sender, RoutedEventArgs e) =>
        _viewModel.ToggleSeverity((sender as Button)?.Tag as TimelineFilterOption);

    private void SelectAllCategories_Click(object sender, RoutedEventArgs e) => _viewModel.SelectAllCategories(true);
    private void ClearCategories_Click(object sender, RoutedEventArgs e) => _viewModel.SelectAllCategories(false);
    private void SelectAllSeverities_Click(object sender, RoutedEventArgs e) => _viewModel.SelectAllSeverities(true);
    private void ClearSeverities_Click(object sender, RoutedEventArgs e) => _viewModel.SelectAllSeverities(false);
    private void IncludeDeveloper_Click(object sender, RoutedEventArgs e) => _viewModel.IncludeDeveloperMessages = !_viewModel.IncludeDeveloperMessages;
    private void ToggleFilters_Click(object sender, RoutedEventArgs e) => _viewModel.ToggleFilterPanel();

    private void JumpToLatest_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.JumpToLatest();
        if (ActivityList.Items.Count > 0) ActivityList.ScrollIntoView(ActivityList.Items[0]);
        _viewModel.SetAtLatest(true);
    }

    private void ActivityList_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.OriginalSource is ScrollViewer scrollViewer)
            _viewModel.SetAtLatest(scrollViewer.VerticalOffset <= 1.0);
    }

    public void ApplyFilters(string? quickFilter = null, string? category = null)
    {
        _viewModel.SetNavigationFilters(quickFilter, category);
    }
}
