using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using RouterPilot.Models;
using RouterPilot.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace RouterPilot.Views;

/// <summary>Reusable presentation and live detail session hosted by the window or a map overlay.</summary>
public partial class ClientDetailsPanel : UserControl
{
    private ClientDetailsViewModel? _viewModel;
    private bool _allowLiveRefresh;
    private bool _isRefreshActive;

    public ClientDetailsPanel()
    {
        InitializeComponent();
        Loaded += Panel_Loaded;
        Unloaded += Panel_Unloaded;
        IsVisibleChanged += Panel_IsVisibleChanged;
    }

    public event EventHandler? CloseRequested;

    public void InitializeClient(ClientInfo client, bool allowLiveRefresh = true)
    {
        ClearClient();
        DashboardViewModel? dashboard = Application.Current.MainWindow?.DataContext as DashboardViewModel;
        ClientDetailsViewModel model = ActivatorUtilities.CreateInstance<ClientDetailsViewModel>(
            ((App)Application.Current).Services,
            client,
            dashboard?.DhcpLeases.ToArray() ?? Array.Empty<DhcpLeaseInfo>(),
            dashboard?.DhcpReservations.ToArray() ?? Array.Empty<DhcpReservationInfo>(),
            dashboard?.PortForwardRules.ToArray() ?? Array.Empty<PortForwardRuleInfo>());
        _viewModel = model;
        _viewModel.DeviceForgotten += ViewModel_DeviceForgotten;
        _allowLiveRefresh = allowLiveRefresh;
        DataContext = _viewModel;
        if (IsLoaded && IsVisible) _ = ActivateRefreshAsync();
    }

    public void ClearClient()
    {
        DeactivateRefresh();
        if (_viewModel is null) return;
        _viewModel.DeviceForgotten -= ViewModel_DeviceForgotten;
        _viewModel.Dispose();
        _viewModel = null;
        DataContext = null;
    }

    private async void Panel_Loaded(object sender, RoutedEventArgs e) => await ActivateRefreshAsync();
    private void Panel_Unloaded(object sender, RoutedEventArgs e) => DeactivateRefresh();

    private async void Panel_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!IsLoaded) return;
        if (IsVisible) await ActivateRefreshAsync();
        else DeactivateRefresh();
    }

    private async Task ActivateRefreshAsync()
    {
        if (!_allowLiveRefresh || _viewModel is null || _isRefreshActive || !IsVisible) return;
        _isRefreshActive = true;
        await _viewModel.StartAsync();
        if (!_isRefreshActive) _viewModel.Stop();
    }

    private void DeactivateRefresh()
    {
        _isRefreshActive = false;
        _viewModel?.Stop();
    }

    private void ViewModel_DeviceForgotten(object? sender, EventArgs e) => CloseRequested?.Invoke(this, EventArgs.Empty);
}
