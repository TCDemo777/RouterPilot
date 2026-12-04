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

    private void QuickFilter_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string filter })
            _viewModel.SelectedQuickFilter = filter;
    }

    private void ToggleLive_Click(object sender, RoutedEventArgs e) => _viewModel.IsLive = !_viewModel.IsLive;

    public void ApplyFilters(string? quickFilter = null, string? category = null)
    {
        _viewModel.SetNavigationFilters(quickFilter, category);
    }
}
