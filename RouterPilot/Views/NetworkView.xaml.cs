using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using System.Windows.Input;
using RouterPilot.Models;
using RouterPilot.Presentation;
using RouterPilot.Services;
using RouterPilot.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace RouterPilot.Views
{
    public partial class NetworkView : UserControl
    {
        private readonly IRouterManagerProvider _routerManagerProvider;
        private readonly WifiConfigurationDiscoveryService _wifiConfigurationDiscovery;
        private readonly WifiNetworkMutationService _wifiNetworkMutationService;
        private readonly WifiNetworkCredentialService _wifiNetworkCredentialService;
        private readonly PassLockService _passLock;
        private readonly ClientInventoryState _clientInventory;
        private readonly IActiveRouterContext _activeRouterContext;
        private readonly IRouterSwitchCoordinator _routerSwitchCoordinator;
        private readonly IDhcpReservationService _dhcpReservationService;
        private readonly DhcpReservationValidator _dhcpReservationValidator;
        private readonly IPortForwardService _portForwardService;
        private readonly PortForwardDetailsExpansion _portForwardDetails = new();
        private readonly PassLockProtectedTabSelection _networkTabProtection = new();
        private readonly PassLockProtectedTabSelection _wifiTabProtection = new();
        private bool _passLockSubscriptionActive;
        private readonly IPublicIpService _publicIpService;
        private DashboardViewModel? _portForwardRulesOwner;
        private DashboardViewModel? _wifiPresentationOwner;
        private bool _wifiInventorySubscribed;
        private int _wifiConfigurationRefreshRunning;
        private bool _maintenanceInProgress;
        private string _portForwardStateFilter = "All rules";
        private string _portForwardSourceFilter = "All sources";
        private bool _advancedRefreshing;
        private bool _portForwardMutationInProgress;
        private bool _dedicatedWifiDestination;
        private bool _mapSelectionFromInput;
        private string? _portForwardDetailsContextId;

        public NetworkView()
        {
            InitializeComponent();
            WifiRadialMapControl.ViewDeviceDetailsRequested += point =>
                ShowMapDeviceDetails(point.MacAddress, new ClientInfo
                {
                    Name = point.Name,
                    MacAddress = point.MacAddress,
                    IpAddress = point.IpAddress,
                    ConnectionType = point.Band,
                    WifiNetwork = point.Ssid,
                    WifiRadio = point.Band,
                    WifiChannel = point.Channel,
                    WifiChannelWidth = point.ChannelWidth,
                    SignalStrength = point.Signal,
                    LiveInterface = point.Band
                });
            _routerManagerProvider = ((App)Application.Current).Services
                .GetRequiredService<IRouterManagerProvider>();
            _wifiConfigurationDiscovery = ((App)Application.Current).Services
                .GetRequiredService<WifiConfigurationDiscoveryService>();
            _wifiNetworkMutationService = ((App)Application.Current).Services
                .GetRequiredService<WifiNetworkMutationService>();
            _wifiNetworkCredentialService = ((App)Application.Current).Services
                .GetRequiredService<WifiNetworkCredentialService>();
            _passLock = ((App)Application.Current).Services.GetRequiredService<PassLockService>();
            _clientInventory = ((App)Application.Current).Services
                .GetRequiredService<ClientInventoryState>();
            _activeRouterContext = ((App)Application.Current).Services
                .GetRequiredService<IActiveRouterContext>();
            _routerSwitchCoordinator = ((App)Application.Current).Services
                .GetRequiredService<IRouterSwitchCoordinator>();
            _dhcpReservationService = ((App)Application.Current).Services
                .GetRequiredService<IDhcpReservationService>();
            _dhcpReservationValidator = ((App)Application.Current).Services
                .GetRequiredService<DhcpReservationValidator>();
            _portForwardService = ((App)Application.Current).Services.GetRequiredService<IPortForwardService>();
            _publicIpService = ((App)Application.Current).Services.GetRequiredService<IPublicIpService>();
            Loaded += NetworkView_Loaded;
            Unloaded += NetworkView_Unloaded;
            DataContextChanged += NetworkView_DataContextChanged;
            UpdateNetworkTabVisibility();
        }

        internal bool IsPortForwardingTabSelected =>
            NetworkTabs?.SelectedIndex == PassLockProtectedTabSelection.PortForwardingTabIndex;

        public void NavigateToSection(string section)
        {
            int previousNetworkTab = NetworkTabs.SelectedIndex;
            _dedicatedWifiDestination = section is "wifi" or "wireless-networks" or "radios";
            if (section is "wireless-networks" or "radios")
            {
                WifiTabs.SelectedIndex = section == "wireless-networks"
                    ? PassLockProtectedTabSelection.WirelessNetworksTabIndex
                    : 2;
            }
            else if (section == "wifi")
            {
                WifiTabs.SelectedIndex = 0;
            }

            int? networkTab = section switch
            {
                "map" => 1,
                "dhcp" => 2,
                "port-forward" => PassLockProtectedTabSelection.PortForwardingTabIndex,
                _ => null
            };
            if (networkTab.HasValue) NetworkTabs.SelectedIndex = networkTab.Value;
            int restoreIndex = previousNetworkTab == PassLockProtectedTabSelection.PortForwardingTabIndex
                ? 0
                : Math.Max(0, previousNetworkTab);
            if (!_dedicatedWifiDestination && !ApplyNetworkTabProtection(restoreIndex)) return;
            UpdateNetworkTabVisibility();
        }

        public void NavigateToDhcpReservation(string? deviceIdentity)
        {
            NavigateToSection("dhcp");
            string macKey = ClientIdentity.NormalizeMac(deviceIdentity);
            if (!ClientIdentity.IsMacKey(macKey)) return;

            SelectAndBringIntoView(
                DhcpReservationsList,
                () => (DataContext as DashboardViewModel)?.DhcpReservations
                    .FirstOrDefault(item => ClientIdentity.MacEquals(item.MacAddress, macKey)));
        }

        public void NavigateToPortForwardRule(string? ruleId)
        {
            NavigateToSection("port-forward");
            ShowAllPortForwardRules();
            if (string.IsNullOrWhiteSpace(ruleId)) return;

            SelectAndBringIntoView(
                PortForwardRulesList,
                () => (DataContext as DashboardViewModel)?.PortForwardRules
                    .FirstOrDefault(item => string.Equals(item.Id, ruleId, StringComparison.Ordinal)));
        }

        private async void NetworkView_Loaded(object sender, RoutedEventArgs e)
        {
            _routerSwitchCoordinator.Switched += RouterSwitchCoordinator_Switched;
            if (!_passLockSubscriptionActive)
            {
                _passLock.Locked += PassLock_Locked;
                _passLockSubscriptionActive = true;
            }
            AttachPortForwardRuleViewUpdates();
            AttachWifiPresentationUpdates();
            RefreshPortForwardRuleFilter();
            UpdateMapSummary();
            await RefreshAdvancedTelemetryAsync();
        }

        private async Task RefreshAdvancedTelemetryAsync()
        {
            if (_advancedRefreshing || DataContext is not DashboardViewModel dashboard) return;
            _advancedRefreshing = true;
            try
            {
                RouterManager manager = await _routerManagerProvider.GetRouterManagerAsync();
                dashboard.AdvancedRouterSnapshot = await manager.GetRouterAdvancedTelemetryAsync();
            }
            catch { dashboard.AdvancedRouterSnapshot = RouterAdvancedSnapshot.Unknown; }
            finally { _advancedRefreshing = false; }
        }

        private void NetworkView_Unloaded(object sender, RoutedEventArgs e)
        {
            _routerSwitchCoordinator.Switched -= RouterSwitchCoordinator_Switched;
            if (_passLockSubscriptionActive)
            {
                _passLock.Locked -= PassLock_Locked;
                _passLockSubscriptionActive = false;
            }
            CloseMapDeviceDetails();
            DetachPortForwardRuleViewUpdates();
            DetachWifiPresentationUpdates();
        }

        private void NetworkView_DataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            DetachPortForwardRuleViewUpdates();
            DetachWifiPresentationUpdates();
            AttachPortForwardRuleViewUpdates();
            if (IsLoaded) AttachWifiPresentationUpdates();
            RefreshPortForwardRuleFilter();
            UpdateMapSummary();
        }

        private void AttachWifiPresentationUpdates()
        {
            if (DataContext is not DashboardViewModel dashboard) return;

            if (!ReferenceEquals(_wifiPresentationOwner, dashboard))
            {
                DetachWifiPresentationUpdates();
                _wifiPresentationOwner = dashboard;
                dashboard.PropertyChanged += WifiPresentationOwner_PropertyChanged;
            }

            if (!_wifiInventorySubscribed)
            {
                _clientInventory.Changed += ClientInventory_Changed;
                _wifiInventorySubscribed = true;
            }

            RefreshWifiPresentation();
        }

        private void DetachWifiPresentationUpdates()
        {
            if (_wifiPresentationOwner is not null)
            {
                _wifiPresentationOwner.PropertyChanged -= WifiPresentationOwner_PropertyChanged;
            }

            _wifiPresentationOwner = null;
            if (_wifiInventorySubscribed)
            {
                _clientInventory.Changed -= ClientInventory_Changed;
                _wifiInventorySubscribed = false;
            }
        }

        private void WifiPresentationOwner_PropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(DashboardViewModel.WifiConfigurationSnapshot))
            {
                QueueWifiConfigurationPresentationRefresh();
                return;
            }

            if (e.PropertyName is nameof(DashboardViewModel.ActiveWifiNetworks))
            {
                _ = Dispatcher.InvokeAsync(UpdateNetworkTabVisibility);
                return;
            }

            if (e.PropertyName is nameof(DashboardViewModel.WifiRefreshError) or nameof(DashboardViewModel.HasWifiNetworks))
            {
                QueueWifiConfigurationPresentationRefresh();
                QueueWifiPresentationRefresh();
            }
        }

        private void QueueWifiConfigurationPresentationRefresh()
        {
            if (Dispatcher.CheckAccess())
            {
                RefreshWifiConfigurationPresentation();
                return;
            }
            _ = Dispatcher.BeginInvoke(DispatcherPriority.DataBind, new Action(RefreshWifiConfigurationPresentation));
        }

        private void RefreshWifiConfigurationPresentation()
        {
            if (DataContext is not DashboardViewModel dashboard) return;
            if (dashboard.WifiConfigurationSnapshot is not { } snapshot ||
                !snapshot.IsForContext(_activeRouterContext.CurrentProfileId, _activeRouterContext.Version))
            {
                foreach (WifiRadioInfo network in dashboard.WifiNetworks)
                    network.NetworkRole = WifiNetworkRole.Unknown;
                dashboard.RefreshWifiClientDistribution();
                return;
            }

            WifiConfigurationTelemetryProjection.ApplyNetworkRoles(snapshot, dashboard.WifiNetworks.ToArray());
            WifiConfigurationSnapshot enriched = WifiConfigurationTelemetryProjection.Apply(snapshot, dashboard.WifiNetworks.ToArray());
            dashboard.RefreshWifiClientDistribution();
            bool changed = snapshot.Interfaces.Count != enriched.Interfaces.Count ||
                snapshot.Interfaces.Zip(enriched.Interfaces).Any(pair =>
                    pair.First.ConnectedDeviceCount != pair.Second.ConnectedDeviceCount ||
                    pair.First.OperationalStatus != pair.Second.OperationalStatus);
            if (changed) dashboard.WifiConfigurationSnapshot = enriched;
        }

        private void ClientInventory_Changed(object? sender, EventArgs e) =>
            QueueWifiPresentationRefresh();

        private void QueueWifiPresentationRefresh()
        {
            if (Dispatcher.CheckAccess())
            {
                RefreshWifiPresentation();
                return;
            }

            _ = Dispatcher.BeginInvoke(DispatcherPriority.DataBind, new Action(RefreshWifiPresentation));
        }

        private void RefreshWifiPresentation()
        {
            if (WifiExperienceHost is null || _wifiPresentationOwner is not DashboardViewModel dashboard) return;

            WifiExperienceSnapshot snapshot = WifiExperienceProjection.Create(
                dashboard.WifiNetworks,
                dashboard.WifiRefreshError,
                dashboard.WifiUniqueClientTotal,
                _clientInventory.DeviceSnapshot,
                _activeRouterContext.CurrentProfileId,
                _activeRouterContext.Version);
            WifiExperienceHost.DataContext = snapshot;
            WifiDevicesHost.DataContext = snapshot;
        }

        private void ViewWifiDevices_Click(object sender, RoutedEventArgs e)
        {
            if (Window.GetWindow(this) is DashboardWindow dashboard)
                dashboard.ShowClients();
        }

        private void AttachPortForwardRuleViewUpdates()
        {
            if (_portForwardRulesOwner is not null || DataContext is not DashboardViewModel viewModel) return;

            _portForwardRulesOwner = viewModel;
            viewModel.PropertyChanged += PortForwardRulesOwner_PropertyChanged;
        }

        private void DetachPortForwardRuleViewUpdates()
        {
            if (_portForwardRulesOwner is not null)
                _portForwardRulesOwner.PropertyChanged -= PortForwardRulesOwner_PropertyChanged;
            _portForwardRulesOwner = null;
        }

        private void PortForwardRulesOwner_PropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(DashboardViewModel.PortForwardRules))
                RefreshPortForwardRuleFilter();
        }

        private void PortForwardFilter_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            _portForwardStateFilter = (PortForwardFilterComboBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "All states";
            RefreshPortForwardRuleFilter();
        }

        private void PortForwardSourceFilter_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            _portForwardSourceFilter = (PortForwardSourceFilterComboBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "All sources";
            RefreshPortForwardRuleFilter();
        }

        private void PortForwardSearch_TextChanged(object sender, TextChangedEventArgs e) => RefreshPortForwardRuleFilter();

        private void ShowAllPortForwardRules()
        {
            if (_portForwardStateFilter is not ("All rules" or "All states")) PortForwardFilterComboBox.SelectedIndex = 0;
            PortForwardSourceFilterComboBox.SelectedIndex = 0;
            PortForwardSearchBox.Clear();
        }

        private void RefreshPortForwardRuleFilter()
        {
            if (PortForwardRulesList is null) return;

            object? selectedRule = PortForwardRulesList.SelectedItem;
            string search = PortForwardSearchBox?.Text.Trim() ?? string.Empty;
            PortForwardRulesList.Items.Filter = item => item is PortForwardRuleInfo rule &&
                PortForwardRuleFilter.Matches(rule, _portForwardStateFilter, _portForwardSourceFilter, search);
            PortForwardRulesList.Items.Refresh();

            if (selectedRule is not null && !PortForwardRulesList.Items.Contains(selectedRule))
                PortForwardRulesList.SelectedItem = null;
            RefreshPortForwardRuleDetailsVisibility();

            bool hasRules = DataContext is DashboardViewModel { PortForwardRules.Count: > 0 };
            NoPortForwardAttentionRulesState.Visibility = _portForwardStateFilter != "All states" && hasRules && PortForwardRulesList.Items.Count == 0
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        private void SelectAndBringIntoView(ListBox list, Func<object?> resolveTarget)
        {
            _ = Dispatcher.BeginInvoke(() =>
            {
                object? target = resolveTarget();
                if (target is null) return;

                list.SelectedItem = target;
                if (list.ItemContainerGenerator.ContainerFromItem(target) is FrameworkElement container)
                    container.BringIntoView();
            }, DispatcherPriority.Loaded);
        }

        private void SelectAndBringIntoView(DataGrid grid, Func<object?> resolveTarget)
        {
            _ = Dispatcher.BeginInvoke(() =>
            {
                object? target = resolveTarget();
                if (target is null) return;
                grid.SelectedItem = target;
                grid.ScrollIntoView(target);
            }, DispatcherPriority.Loaded);
        }

        private void AddDhcpReservation_Click(object sender, RoutedEventArgs e)
        {
            if (!CanManageDhcpReservations()) return;
            ShowDhcpReservationDialog(null);
        }

        private void EditDhcpReservation_Click(object sender, RoutedEventArgs e)
        {
            if (!CanManageDhcpReservations() || sender is not FrameworkElement { Tag: DhcpReservationInfo reservation }) return;
            ShowDhcpReservationDialog(reservation);
        }

        private async void ViewDhcpClient_Click(object sender, RoutedEventArgs e)
        {
            string? macAddress = sender is FrameworkElement
            {
                Tag: DhcpLeaseInfo lease
            }
                ? lease.MacAddress
                : sender is FrameworkElement
                {
                    Tag: DhcpReservationInfo reservation
                }
                    ? reservation.MacAddress
                    : null;

            if (!ClientIdentity.IsMacKey(macAddress)) return;

            if (Window.GetWindow(this) is DashboardWindow dashboard)
                await dashboard.OpenClientDetailsForDeviceIdentityAsync(macAddress);
        }

        private async void DeleteDhcpReservation_Click(object sender, RoutedEventArgs e)
        {
            if (!CanManageDhcpReservations() || sender is not FrameworkElement { Tag: DhcpReservationInfo reservation }) return;
            string device = string.IsNullOrWhiteSpace(reservation.Hostname) ? "Unknown device" : reservation.Hostname;
            if (MessageBox.Show($"Delete DHCP reservation?\n\nDevice: {device}\nReserved IP: {reservation.IpAddress}\n\nThis removes the fixed DHCP reservation from the router.", "Delete DHCP Reservation", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;

            DashboardViewModel? viewModel = DataContext as DashboardViewModel;
            if (viewModel is null) return;
            viewModel.DhcpReservationMutationInProgress = true;
            try
            {
                DhcpReservationOperationResult result = await _dhcpReservationService.DeleteReservationAsync(new DhcpReservationIdentity(reservation.MacAddress, reservation.IpAddress, reservation.Hostname), CancellationToken.None);
                if (!result.Success)
                {
                    MessageBox.Show(ReservationFailureMessage(result.FailureCategory), "DHCP Reservation", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                await RefreshDashboardAsync();
                ClientRefreshNotifier.RequestRefresh();
            }
            catch
            {
                MessageBox.Show("RouterPilot could not apply the DHCP reservation.", "DHCP Reservation", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally
            {
                viewModel.DhcpReservationMutationInProgress = false;
            }
        }

        private void ShowDhcpReservationDialog(DhcpReservationInfo? existing)
        {
            bool isEdit = existing is not null;
            DhcpReservationEditorDialog.Show(Window.GetWindow(this), isEdit ? "Edit DHCP Reservation" : "Add DHCP Reservation", new DhcpReservationRequest { Hostname = existing?.Hostname, MacAddress = existing?.MacAddress ?? string.Empty, IpAddress = existing?.IpAddress ?? string.Empty }, request => ExecuteReservationRequestAsync(existing, request));
        }

        private async Task<string?> ExecuteReservationRequestAsync(DhcpReservationInfo? existing, DhcpReservationRequest request)
        {
            if (!CanManageDhcpReservations()) return "DHCP reservation changes are unavailable while the router connection is not ready.";
            DashboardViewModel? viewModel = DataContext as DashboardViewModel;
            if (viewModel is null) return "RouterPilot could not access the DHCP view.";
            try
            {
                RouterManager router = await _routerManagerProvider.GetRouterManagerAsync();
                DhcpSnapshot snapshot = await router.GetDhcpSnapshotAsync();
                var reservations = existing is null ? snapshot.Reservations : snapshot.Reservations.Where(item => !(string.Equals(item.MacAddress, existing.MacAddress, StringComparison.OrdinalIgnoreCase) && string.Equals(item.IpAddress, existing.IpAddress, StringComparison.OrdinalIgnoreCase))).ToList();
                DhcpReservationValidationResult validation = _dhcpReservationValidator.Validate(request.MacAddress, request.IpAddress, snapshot.Scopes, reservations, snapshot.Leases);
                if (!validation.IsValid) return ReservationFailureMessage(validation.Code.ToString());

                viewModel.DhcpReservationMutationInProgress = true;
                DhcpReservationOperationResult result = existing is null
                    ? await _dhcpReservationService.AddReservationAsync(request, CancellationToken.None)
                    : await _dhcpReservationService.UpdateReservationAsync(new DhcpReservationIdentity(existing.MacAddress, existing.IpAddress), request, CancellationToken.None);
                if (!result.Success) return ReservationFailureMessage(result.FailureCategory);
                await RefreshDashboardAsync();
                ClientRefreshNotifier.RequestRefresh();
                return null;
            }
            catch
            {
                return "RouterPilot could not apply the DHCP reservation.";
            }
            finally
            {
                viewModel.DhcpReservationMutationInProgress = false;
            }
        }

        private bool CanManageDhcpReservations() => DataContext is DashboardViewModel { CanManageDhcpReservations: true };

        private static string ReservationFailureMessage(string category) => category switch
        {
            nameof(DhcpReservationValidationCode.DuplicateExactReservation) => "That reservation already exists.",
            nameof(DhcpReservationValidationCode.ConflictingReservedIp) => "That IP address is reserved for another device.",
            nameof(DhcpReservationValidationCode.ConflictingMacReservation) => "This device already has a reservation for a different IP address.",
            nameof(DhcpReservationValidationCode.OutsideKnownDhcpSubnet) => "The requested IP address is outside a known DHCP network.",
            nameof(DhcpReservationValidationCode.InvalidMac) => "Enter a valid MAC address.",
            nameof(DhcpReservationValidationCode.BroadcastMac) => "The broadcast MAC address cannot be reserved.",
            nameof(DhcpReservationValidationCode.MulticastMac) => "A multicast MAC address cannot be reserved.",
            nameof(DhcpReservationValidationCode.InvalidIp) => "Enter a valid IPv4 address.",
            nameof(DhcpReservationValidationCode.NetworkAddress) => "The network address cannot be reserved.",
            nameof(DhcpReservationValidationCode.BroadcastAddress) => "The broadcast address cannot be reserved.",
            nameof(DhcpReservationValidationCode.RouterAddress) => "The router address cannot be reserved.",
            nameof(DhcpReservationValidationCode.AmbiguousScope) => "The requested IP address maps to more than one DHCP network.",
            "RollbackVerificationFailed" => "RouterPilot could not confirm the DHCP reservation state. Review Network → DHCP before making further changes.",
            "UpdateVerificationFailed" or "DeleteVerificationFailed" or "VerificationFailed" => "RouterPilot could not verify the DHCP reservation after applying it.",
            _ => "RouterPilot could not apply the DHCP reservation."
        };

        private async Task RefreshDashboardAsync()
        {
            if (Application.Current.MainWindow is DashboardWindow dashboard) await dashboard.RefreshNowAsync();
        }

        private void NetworkTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!ReferenceEquals(e.Source, NetworkTabs)) return;
            if (_dedicatedWifiDestination) return;
            int previousIndex = e.RemovedItems.Count > 0
                ? NetworkTabs.Items.IndexOf(e.RemovedItems[0])
                : 0;
            if (previousIndex < 0) previousIndex = 0;
            if (!ApplyNetworkTabProtection(previousIndex)) return;
            UpdateNetworkTabVisibility();
        }

        private bool ApplyNetworkTabProtection(int fallbackIndex)
        {
            if (_passLock is null) return true;
            return _networkTabProtection.TrySelect(
                NetworkTabs.SelectedIndex,
                fallbackIndex,
                index => index == PassLockProtectedTabSelection.PortForwardingTabIndex
                    ? PassLockArea.PortForwarding
                    : null,
                area => EnsurePassLockForNetworkCommand(area),
                _passLock.IsAreaProtected,
                area =>
                {
                    if (Window.GetWindow(this) is DashboardWindow dashboard)
                        dashboard.SetProtectedArea(area);
                },
                index => NetworkTabs.SelectedIndex = index);
        }

        private void WifiTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!ReferenceEquals(e.Source, WifiTabs)) return;
            int previousIndex = e.RemovedItems.Count > 0
                ? WifiTabs.Items.IndexOf(e.RemovedItems[0])
                : 0;
            if (previousIndex < 0) previousIndex = 0;
            bool authorized = _wifiTabProtection.TrySelect(
                WifiTabs.SelectedIndex,
                previousIndex,
                index => index == PassLockProtectedTabSelection.WirelessNetworksTabIndex
                    ? PassLockArea.WirelessNetworks
                    : null,
                area => EnsurePassLockForNetworkCommand(area),
                _passLock.IsAreaProtected,
                area =>
                {
                    if (Window.GetWindow(this) is DashboardWindow dashboard)
                        dashboard.SetProtectedArea(area);
                },
                index => WifiTabs.SelectedIndex = index);
            if (!authorized) return;
            UpdateNetworkTabVisibility();
        }

        private bool EnsurePassLockForNetworkCommand(PassLockArea area) =>
            Window.GetWindow(this) is DashboardWindow dashboard
                ? dashboard.EnsurePassLockForArea(area, area == PassLockArea.PortForwarding
                    ? "Port Forwarding"
                    : "Wireless Networks", navigateToOverviewOnCancel: false)
                : !_passLock.RequiresUnlock(area) ||
                  new PassLockUnlockWindow(_passLock, area == PassLockArea.PortForwarding
                      ? "Port Forwarding"
                      : "Wireless Networks") { Owner = Window.GetWindow(this) }.ShowDialog() == true;

        private void PassLock_Locked(object? sender, EventArgs e)
        {
            if (Dispatcher.CheckAccess())
                UpdateNetworkTabVisibility();
            else
                _ = Dispatcher.BeginInvoke(new Action(UpdateNetworkTabVisibility));
        }

        private void UpdateNetworkTabVisibility()
        {
            // Selection can change while XAML is constructing the tab headers.
            // Apply visibility only after all named content containers exist.
            if (AdvancedNetworkConfigurationContent is null || OverviewSummaryContent is null || OverviewMaintenanceContent is null ||
                OverviewDetailsContent is null || MapContent is null || WifiContent is null || WifiTabs is null || WifiMapBandHost is null ||
                WifiNetworksTabContent is null || WifiRadiosTabContent is null || WifiRadioCards is null || WifiDevicesHost is null ||
                NetworkHeadingContent is null || WifiHeadingContent is null || DhcpContent is null || PortForwardContent is null)
            {
                return;
            }

            bool showWifi = _dedicatedWifiDestination;
            bool showMap = !showWifi && NetworkTabs.SelectedIndex == 1;
            bool showDhcp = !showWifi && NetworkTabs.SelectedIndex == 2;
            bool showPortForward = !showWifi && NetworkTabs.SelectedIndex == PassLockProtectedTabSelection.PortForwardingTabIndex &&
                !_passLock.RequiresUnlock(PassLockArea.PortForwarding);
            bool showWifiOverview = showWifi && WifiTabs.SelectedIndex == 0;
            bool showWifiNetworks = showWifi && WifiTabs.SelectedIndex == PassLockProtectedTabSelection.WirelessNetworksTabIndex &&
                !_passLock.RequiresUnlock(PassLockArea.WirelessNetworks);
            bool showWifiRadios = showWifi && WifiTabs.SelectedIndex == 2;
            bool showNetworkOverview = !showMap && !showWifi && !showDhcp && !showPortForward;

            if (showWifiNetworks || showWifiRadios ||
                (showWifiOverview && NeedsWifiRoleConfiguration(DataContext as DashboardViewModel)))
                _ = RefreshWifiConfigurationAsync();

            if (DataContext is DashboardViewModel wifiDashboard)
            {
                WifiConfigurationSnapshot? configuration = wifiDashboard.WifiConfigurationSnapshot;
                if (configuration is not null && configuration.IsForContext(
                        _activeRouterContext.CurrentProfileId, _activeRouterContext.Version))
                    WifiConfigurationTelemetryProjection.ApplyNetworkRoles(configuration, wifiDashboard.WifiNetworks);
                else
                    foreach (WifiRadioInfo network in wifiDashboard.WifiNetworks)
                        network.NetworkRole = WifiNetworkRole.Unknown;

                wifiDashboard.RefreshWifiClientDistribution();

                WifiRadioCards.ItemsSource = showWifiOverview ? wifiDashboard.ActiveWifiNetworks : wifiDashboard.WifiNetworks;
            }

            NetworkTabs.Visibility = showWifi ? Visibility.Collapsed : Visibility.Visible;
            WifiTabs.Visibility = showWifi ? Visibility.Visible : Visibility.Collapsed;
            NetworkHeadingContent.Visibility = showWifi ? Visibility.Collapsed : Visibility.Visible;
            WifiHeadingContent.Visibility = showWifi ? Visibility.Visible : Visibility.Collapsed;
            OverviewSummaryContent.Visibility = showNetworkOverview ? Visibility.Visible : Visibility.Collapsed;
            OverviewMaintenanceContent.Visibility = showNetworkOverview ? Visibility.Visible : Visibility.Collapsed;
            OverviewDetailsContent.Visibility = showNetworkOverview ? Visibility.Visible : Visibility.Collapsed;
            AdvancedNetworkConfigurationContent.Visibility = showNetworkOverview ? Visibility.Visible : Visibility.Collapsed;
            MapContent.Visibility = showMap ? Visibility.Visible : Visibility.Collapsed;
            WifiContent.Visibility = showWifi ? Visibility.Visible : Visibility.Collapsed;
            WifiMapBandHost.Visibility = showWifiOverview ? Visibility.Visible : Visibility.Collapsed;
            WifiNetworksTabContent.Visibility = showWifiNetworks ? Visibility.Visible : Visibility.Collapsed;
            WifiDevicesHost.Visibility = showWifiOverview ? Visibility.Visible : Visibility.Collapsed;
            WifiRadiosTabContent.Visibility = showWifiOverview || showWifiRadios ? Visibility.Visible : Visibility.Collapsed;
            DhcpContent.Visibility = showDhcp ? Visibility.Visible : Visibility.Collapsed;
            PortForwardContent.Visibility = showPortForward ? Visibility.Visible : Visibility.Collapsed;
            if (showPortForward) _ = RefreshPortForwardAsync();
            if (showMap) UpdateMapSummary();
        }

        private async Task RefreshWifiConfigurationAsync()
        {
            if (DataContext is not DashboardViewModel dashboard) return;
            if (Interlocked.Exchange(ref _wifiConfigurationRefreshRunning, 1) != 0) return;
            try
            {
                WifiConfigurationSnapshot snapshot = await _wifiConfigurationDiscovery.GetSnapshotAsync();
                if (_activeRouterContext.CurrentProfileId == snapshot.RouterProfileId &&
                    _activeRouterContext.Version == snapshot.ContextVersion &&
                    DataContext is DashboardViewModel current)
                    current.WifiConfigurationSnapshot = snapshot;
            }
            catch (OperationCanceledException) { }
            finally { Volatile.Write(ref _wifiConfigurationRefreshRunning, 0); }
        }

        private bool NeedsWifiRoleConfiguration(DashboardViewModel? dashboard)
        {
            if (dashboard?.WifiConfigurationSnapshot is not { } snapshot ||
                !snapshot.IsForContext(_activeRouterContext.CurrentProfileId, _activeRouterContext.Version))
                return true;
            return DateTimeOffset.UtcNow - snapshot.ObservedAt >= TimeSpan.FromMinutes(5);
        }

        private async void EditWifiNetwork_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsureWirelessPassLock()) return;
            if (sender is not FrameworkElement { Tag: WifiConfiguredInterface network } ||
                DataContext is not DashboardViewModel dashboard ||
                dashboard.WifiConfigurationSnapshot is not { CanEditNetworks: true } snapshot ||
                !snapshot.IsForContext(_activeRouterContext.CurrentProfileId, _activeRouterContext.Version))
                return;

            int connectedCount = network.ConnectedDeviceCount ?? 0;
            var editor = new WifiNetworkEditorWindow(snapshot, network, _wifiNetworkMutationService, _wifiNetworkCredentialService, connectedCount)
            {
                Owner = Window.GetWindow(this)
            };
            if (editor.ShowDialog() == true)
                await RefreshWifiConfigurationAsync();
        }

        private void ShareWifiNetwork_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsureWirelessPassLock()) return;
            if (sender is not FrameworkElement { Tag: WifiConfiguredInterface network } ||
                DataContext is not DashboardViewModel { WifiConfigurationSnapshot: { } snapshot } ||
                !snapshot.IsForContext(_activeRouterContext.CurrentProfileId, _activeRouterContext.Version)) return;
            var share = new WifiNetworkShareWindow(snapshot, network, _wifiNetworkCredentialService)
            {
                Owner = Window.GetWindow(this)
            };
            share.ShowDialog();
        }

        private void CopyWifiNetworkField_Click(object sender, RoutedEventArgs e)
        {
            if (_dedicatedWifiDestination && WifiTabs.SelectedIndex == PassLockProtectedTabSelection.WirelessNetworksTabIndex &&
                !EnsureWirelessPassLock()) return;
            if (sender is not MenuItem { Tag: string field, DataContext: WifiNetworkClipboardInfo info }) return;
            string value = info.ValueFor(field);
            if (string.IsNullOrWhiteSpace(value)) return;

            try
            {
                Clipboard.SetText(value);
                string label = field switch
                {
                    "Ssid" => "SSID",
                    "Role" => "Network role",
                    "Band" => "Frequency band",
                    "Security" => "Security type",
                    "Channel" => "Channel",
                    _ => "Wi-Fi network summary"
                };
                WifiClipboardStatusText.Text = $"{label} copied.";
                WifiClipboardStatusText.Visibility = Visibility.Visible;
            }
            catch (Exception exception) when (exception is System.Runtime.InteropServices.ExternalException or InvalidOperationException)
            {
                WifiClipboardStatusText.Text = "Network information could not be copied. Try again.";
                WifiClipboardStatusText.Visibility = Visibility.Visible;
            }
        }

        private void OpenWifiRecommendationClient_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { Tag: string macAddress } ||
                !WifiRecommendationPresentation.CanOpenDetails(macAddress) ||
                Window.GetWindow(this) is not DashboardWindow dashboard) return;

            bool opened = dashboard.OpenClientDetailsForDeviceIdentity(macAddress);
            WifiRecommendationStatusText.Text = opened
                ? string.Empty
                : "This device is no longer available in the current router profile.";
            WifiRecommendationStatusText.Visibility = opened ? Visibility.Collapsed : Visibility.Visible;
        }

        private bool EnsureWirelessPassLock() => EnsurePassLockForNetworkCommand(PassLockArea.WirelessNetworks);
        private bool EnsurePortForwardPassLock() => EnsurePassLockForNetworkCommand(PassLockArea.PortForwarding);

        private void UpdateMapSummary()
        {
            if (DataContext is not DashboardViewModel vm || MapCurrentCountText is null) return;
            int current = vm.LanClients.Count(client => client.IsOnline);
            int wired = vm.LanClients.Count(client => client.IsOnline && client.ConnectionType.Contains("Wired", StringComparison.OrdinalIgnoreCase));
            int wifi = vm.LanClients.Count(client => client.IsOnline && client.ConnectionType.Contains("Wi", StringComparison.OrdinalIgnoreCase));
            int unknown = Math.Max(0, current - wired - wifi);
            MapCurrentCountText.Text = current.ToString();
            MapWiredCountText.Text = wired.ToString();
            MapWirelessCountText.Text = $"{wifi} / {unknown}";
            MapStatusText.Text = vm.LanIsLoading ? "Loading current clients…" : "Current clients grouped by authoritative connection evidence.";
        }

        private void CopyNetworkMapSummary_Click(object sender, RoutedEventArgs e)
        {
            if (DataContext is not DashboardViewModel vm) return;
            int current = vm.LanClients.Count(client => client.IsOnline);
            int wired = vm.LanClients.Count(client => client.IsOnline && client.ConnectionType.Contains("Wired", StringComparison.OrdinalIgnoreCase));
            int wifi = vm.LanClients.Count(client => client.IsOnline && client.ConnectionType.Contains("Wi", StringComparison.OrdinalIgnoreCase));
            int unknown = Math.Max(0, current - wired - wifi);
            string summary = $"RouterPilot Network Map Summary\nCurrent devices: {current}\nWired: {wired}\nWi-Fi: {wifi}\nUnknown attachment: {unknown}\nGenerated: {DateTime.Now:g}";
            try { Clipboard.SetText(summary); MapStatusText.Text = "Network map summary copied."; }
            catch { MapStatusText.Text = "Network map summary could not be copied."; }
        }

        private void OpenMapClientDetails_Click(object sender, RoutedEventArgs e)
        {
            if ((DataContext as DashboardViewModel)?.SelectedMapClient is not LanClientInfo client) return;
            var fallback = new ClientInfo
            {
                Name = client.Name,
                MacAddress = client.MacAddress,
                IpAddress = client.IpAddress,
                ConnectionType = client.ConnectionType,
                LiveInterface = client.Interface,
                IsFavorite = false
            };
            ShowMapDeviceDetails(client.MacAddress, fallback);
        }

        private void ShowMapDeviceDetails(string? identity, ClientInfo? mapObservation = null)
        {
            string macKey = ClientIdentity.NormalizeMac(identity);
            if (!ClientIdentity.IsMacKey(macKey) || DataContext is not DashboardViewModel dashboard)
            {
                MessageBox.Show(Window.GetWindow(this), "This map item does not have a valid device identity.",
                    "Device details unavailable", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            string profileId = _activeRouterContext.CurrentProfileId;
            long contextVersion = _activeRouterContext.Version;
            if (!DeviceIdentity.TryCreate(macKey, out DeviceIdentity deviceIdentity)) return;
            DeviceInventorySnapshot inventory = _clientInventory.DeviceSnapshot;
            ClientInfo? client = null;
            bool snapshotMatches = string.Equals(inventory.RouterProfileId, profileId, StringComparison.Ordinal) &&
                inventory.ContextVersion == contextVersion;
            if (snapshotMatches && inventory.Observations.TryGetValue(deviceIdentity, out DeviceObservation? observation))
                client = observation.Client;

            if (client is null && mapObservation is not null && ClientIdentity.MacEquals(mapObservation.MacAddress, macKey))
                client = mapObservation;
            if (client is null)
            {
                LanClientInfo? liveMapClient = dashboard.LanClients.FirstOrDefault(item => ClientIdentity.MacEquals(item.MacAddress, macKey));
                if (liveMapClient is not null)
                {
                    client = new ClientInfo
                    {
                        Name = liveMapClient.Name,
                        MacAddress = liveMapClient.MacAddress,
                        IpAddress = liveMapClient.IpAddress,
                        ConnectionType = liveMapClient.ConnectionType,
                        LiveInterface = liveMapClient.Interface
                    };
                }
            }

            if (client is null || !ClientIdentity.MacEquals(client.MacAddress, macKey) ||
                _activeRouterContext.Version != contextVersion ||
                !string.Equals(_activeRouterContext.CurrentProfileId, profileId, StringComparison.Ordinal))
            {
                MessageBox.Show(Window.GetWindow(this), "This device is no longer available in the current router context.",
                    "Device details unavailable", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            MapClientDetailsPanel.InitializeClient(client, allowLiveRefresh: true);
            MapClientDetailsPanel.CloseRequested -= MapClientDetailsPanel_CloseRequested;
            MapClientDetailsPanel.CloseRequested += MapClientDetailsPanel_CloseRequested;
            MapDetailsOverlay.Visibility = Visibility.Visible;
            MapDetailsOverlay.Focus();
        }

        private void MapClientDetailsPanel_CloseRequested(object? sender, EventArgs e) => CloseMapDeviceDetails();

        private void CloseMapDeviceDetails()
        {
            if (MapDetailsOverlay is null || MapClientDetailsPanel is null) return;
            MapDetailsOverlay.Visibility = Visibility.Collapsed;
            MapClientDetailsPanel.CloseRequested -= MapClientDetailsPanel_CloseRequested;
            MapClientDetailsPanel.ClearClient();
        }

        private void CloseMapDetails_Click(object sender, RoutedEventArgs e) => CloseMapDeviceDetails();

        private void MapDetailsBackdrop_Click(object sender, MouseButtonEventArgs e)
        {
            CloseMapDeviceDetails();
            e.Handled = true;
        }

        private void MapDetailsOverlay_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape) return;
            CloseMapDeviceDetails();
            e.Handled = true;
        }

        private void RouterSwitchCoordinator_Switched(object? sender, RouterProfile e)
        {
            _wifiConfigurationDiscovery.Invalidate();
            if (DataContext is DashboardViewModel dashboard) dashboard.WifiConfigurationSnapshot = null;
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(CloseMapDeviceDetails), DispatcherPriority.DataBind);
                return;
            }
            CloseMapDeviceDetails();
        }

        private void OpenMapRouterDetails_Click(object sender, RoutedEventArgs e)
        {
            if (Application.Current.MainWindow is DashboardWindow dashboard)
                dashboard.NavigateToRouterOverview();
        }

        private void BackToMap_Click(object sender, RoutedEventArgs e)
        {
            MapClientsList?.BringIntoView();
            MapClientsList?.Focus();
        }

        private void MapClientsList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e) => _mapSelectionFromInput = true;

        private void MapClientsList_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key is Key.Up or Key.Down or Key.Home or Key.End or Key.Enter or Key.Space)
                _mapSelectionFromInput = true;
        }

        private void MapClientsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_mapSelectionFromInput) return;
            _mapSelectionFromInput = false;
            if ((DataContext as DashboardViewModel)?.SelectedMapClient is null) return;
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => MapDetailsCard?.BringIntoView()));
        }
        private async Task<PortForwardDiscoveryResult?> RefreshPortForwardAsync(string? preserveRuleId = null)
        {
            if (DataContext is not DashboardViewModel viewModel || viewModel.PortForwardIsLoading) return null;
            string? selectedRuleId = preserveRuleId ?? (PortForwardRulesList?.SelectedItem as PortForwardRuleInfo)?.Id;
            string contextId = _activeRouterContext.CurrentProfileId;
            long contextVersion = _activeRouterContext.Version;
            if (_portForwardDetailsContextId is not null && _portForwardDetailsContextId != contextId)
                _portForwardDetails.Close();
            _portForwardDetailsContextId = contextId;
            viewModel.PortForwardIsLoading = true;
            try
            {
                PortForwardDiscoveryResult discovery = await _portForwardService.GetDiscoveryAsync(CancellationToken.None);
                if (contextId != _activeRouterContext.CurrentProfileId || contextVersion != _activeRouterContext.Version)
                    return null;
                PortForwardRuleCollectionReconciler.Reconcile(viewModel.PortForwardRules, discovery.Rules);
                _portForwardDetails.Reconcile(discovery.Rules.Select(rule => rule.Id));
                RefreshPortForwardRuleDetailsVisibility();
                viewModel.ReevaluatePortForwardIntelligence();
                viewModel.SetPortForwardingDiscovery(discovery);
                viewModel.PortForwardStatus = discovery.CoverageMessage;
                RefreshPortForwardRuleFilter();
                PortForwardRuleInfo? selected = selectedRuleId is null ? null : viewModel.PortForwardRules.FirstOrDefault(rule => rule.Id == selectedRuleId);
                if (selected is not null && PortForwardRulesList is { } ruleGrid && ruleGrid.Items.Contains(selected))
                {
                    ruleGrid.SelectedItem = selected;
                    ruleGrid.ScrollIntoView(selected);
                }
                return discovery;
            }
            catch
            {
                if (contextId != _activeRouterContext.CurrentProfileId || contextVersion != _activeRouterContext.Version)
                    return null;
                viewModel.PortForwardRules.Clear();
                _portForwardDetails.Close();
                RefreshPortForwardRuleDetailsVisibility();
                viewModel.ReevaluatePortForwardIntelligence();
                viewModel.SetPortForwardingDiscoveryUnavailable();
                viewModel.PortForwardStatus = "Neither GL.iNet nor OpenWrt firewall configuration could be read.";
                RefreshPortForwardRuleFilter();
                return null;
            }
            finally { viewModel.PortForwardIsLoading = false; }
        }

        private async void RefreshPortForward_Click(object sender, RoutedEventArgs e) => await RefreshPortForwardAsync();
        private void PortForwardActionMenu_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button { Tag: PortForwardRuleInfo rule, ContextMenu: { } menu } button)
            {
                _portForwardDetails.ToggleFromAction(rule.Id);
                RefreshPortForwardRuleDetailsVisibility();
                menu.PlacementTarget = button;
                menu.IsOpen = true;
            }
        }

        private void PortForwardRulesList_LoadingRow(object? sender, DataGridRowEventArgs e)
        {
            if (e.Row.Item is PortForwardRuleInfo rule)
                e.Row.DetailsVisibility = _portForwardDetails.IsExpanded(rule.Id) ? Visibility.Visible : Visibility.Collapsed;
        }

        private void PortForwardRulesList_UnloadingRow(object? sender, DataGridRowEventArgs e) =>
            e.Row.DetailsVisibility = Visibility.Collapsed;

        private void PortForwardRulesList_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
            RefreshPortForwardRuleDetailsVisibility();

        private void RefreshPortForwardRuleDetailsVisibility()
        {
            if (PortForwardRulesList is null) return;
            foreach (object item in PortForwardRulesList.Items)
            {
                if (item is not PortForwardRuleInfo rule ||
                    PortForwardRulesList.ItemContainerGenerator.ContainerFromItem(item) is not DataGridRow row) continue;
                row.DetailsVisibility = _portForwardDetails.IsExpanded(rule.Id) ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        private void PortForwardContent_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (_portForwardDetails.ExpandedRuleId is null) return;
            DependencyObject? current = e.OriginalSource as DependencyObject;
            while (current is not null && current is not DataGridRow)
                current = VisualTreeHelper.GetParent(current);
            if (current is not null) return;
            _portForwardDetails.Close();
            RefreshPortForwardRuleDetailsVisibility();
        }

        private void PortForwardContent_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape || _portForwardDetails.ExpandedRuleId is null) return;
            _portForwardDetails.Close();
            RefreshPortForwardRuleDetailsVisibility();
        }
        private void AddPortForward_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsurePortForwardPassLock()) return;
            if (DataContext is not DashboardViewModel { PortForwardingWriteSupported: true }) return;
            ShowPortForwardDialog(null);
        }
        private void EditPortForward_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsurePortForwardPassLock()) return;
            if (DataContext is not DashboardViewModel { PortForwardingWriteSupported: true } || sender is not FrameworkElement { Tag: PortForwardRuleInfo { CanManage: true } rule }) return;
            ShowPortForwardDialog(rule);
        }
        private async void DeletePortForward_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsurePortForwardPassLock()) return;
            if (DataContext is not DashboardViewModel { PortForwardingWriteSupported: true } || sender is not FrameworkElement { Tag: PortForwardRuleInfo { CanManage: true } rule }) return;
            if (MessageBox.Show($"Delete port forward '{rule.Name}'?\n\nThis removes the configured inbound mapping. It does not change the destination device or its service.", "Port Forwarding", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
            PortForwardOperationResult result = await _portForwardService.DeleteAsync(rule.Id, CancellationToken.None);
            if (!result.Success) { MessageBox.Show(PortForwardFailureMessage(result.FailureCategory), "Port Forwarding", MessageBoxButton.OK, MessageBoxImage.Warning); return; }
            await RefreshPortForwardAsync();
        }

        private void ShowPortForwardDialog(PortForwardRuleInfo? existing)
        {
            if (!EnsurePortForwardPassLock()) return;
            if (DataContext is not DashboardViewModel viewModel) return;
            PortForwardEditorDialog.Show(Window.GetWindow(this), existing is null ? "Add Port Forward" : "Edit Port Forward", existing, viewModel, request => ExecutePortForwardAsync(existing, request), CreatePortForwardReservationAsync, RefreshPortForwardDhcpStateAsync,
                ((App)Application.Current).Services.GetRequiredService<PassLockLifecycleService>(),
                _passLock.Options.Enabled && _passLock.Options.PortForwarding);
        }

        private async Task<bool> RefreshPortForwardDhcpStateAsync(bool forceConfigurationRefresh)
        {
            if (Application.Current.MainWindow is not DashboardWindow dashboard) return false;
            return await dashboard.RefreshDhcpStateAsync(forceConfigurationRefresh);
        }

        // This is deliberately a narrow adapter over the established DHCP reservation
        // workflow. It confirms that the editor's selected device still owns the
        // draft IP before handing the write to IDhcpReservationService.
        private async Task<string?> CreatePortForwardReservationAsync(PortForwardReservationTarget target)
        {
            if (!CanManageDhcpReservations()) return "DHCP reservation changes are unavailable while the router connection is not ready.";
            if (DataContext is not DashboardViewModel viewModel) return "RouterPilot could not access the DHCP view.";
            bool reservationMutationStarted = false;
            try
            {
                RouterManager router = await _routerManagerProvider.GetRouterManagerAsync();
                DhcpSnapshot snapshot = await router.GetDhcpSnapshotAsync();
                DhcpReservationValidationResult validation = _dhcpReservationValidator.Validate(target.MacAddress, target.IpAddress, snapshot.Scopes, snapshot.Reservations, snapshot.Leases);
                if (string.IsNullOrWhiteSpace(validation.NormalizedMac)) return ReservationFailureMessage(validation.Code.ToString());

                var deviceLeases = snapshot.Leases.Where(lease => SameMac(lease.MacAddress, validation.NormalizedMac)).ToList();
                if (deviceLeases.Count == 0) return "Cannot create reservation\n\nThe selected device is no longer correlated to this target IP.";
                if (!deviceLeases.Any(lease => string.Equals(lease.IpAddress, validation.IpAddress, StringComparison.OrdinalIgnoreCase)))
                    return $"Target IP changed\n\nRule: {target.IpAddress} • Current device IP: {deviceLeases[0].IpAddress}";

                bool exactReservation = snapshot.Reservations.Any(reservation => SameMac(reservation.MacAddress, validation.NormalizedMac) && string.Equals(reservation.IpAddress, validation.IpAddress, StringComparison.OrdinalIgnoreCase));
                if (exactReservation)
                {
                    await RefreshDashboardAsync();
                    ClientRefreshNotifier.RequestRefresh();
                    return null;
                }
                if (snapshot.Reservations.Any(reservation => SameMac(reservation.MacAddress, validation.NormalizedMac)))
                {
                    await RefreshDashboardAsync();
                    ClientRefreshNotifier.RequestRefresh();
                    return "This device already has a reservation for a different IP address.";
                }
                if (!validation.IsValid) return PortForwardReservationFailureMessage(validation, target.IpAddress);

                viewModel.DhcpReservationMutationInProgress = true;
                reservationMutationStarted = true;
                DhcpReservationOperationResult result = await _dhcpReservationService.AddReservationAsync(new DhcpReservationRequest
                {
                    Hostname = target.DeviceName,
                    MacAddress = validation.NormalizedMac,
                    IpAddress = validation.IpAddress!
                }, CancellationToken.None);
                if (!result.Success)
                {
                    if (result.FailureCategory == nameof(DhcpReservationValidationCode.DuplicateExactReservation))
                    {
                        await RefreshDashboardAsync();
                        ClientRefreshNotifier.RequestRefresh();
                        return null;
                    }
                    return PortForwardReservationFailureMessage(result.FailureCategory, target.IpAddress);
                }
                await RefreshDashboardAsync();
                ClientRefreshNotifier.RequestRefresh();
                return null;
            }
            catch
            {
                return "RouterPilot could not apply the DHCP reservation.";
            }
            finally
            {
                if (reservationMutationStarted) viewModel.DhcpReservationMutationInProgress = false;
            }
        }

        private static bool SameMac(string first, string second) => ClientIdentity.MacEquals(first, second);

        private static string PortForwardReservationFailureMessage(DhcpReservationValidationResult validation, string requestedIp) =>
            PortForwardReservationFailureMessage(validation.Code.ToString(), requestedIp);

        private static string PortForwardReservationFailureMessage(string category, string requestedIp) => category switch
        {
            nameof(DhcpReservationValidationCode.ConflictingReservedIp) => $"Cannot create reservation\n\n{requestedIp} is already reserved for another device.",
            nameof(DhcpReservationValidationCode.DuplicateExactReservation) => "That reservation already exists.",
            _ => ReservationFailureMessage(category)
        };

        private async Task<string?> ExecutePortForwardAsync(PortForwardRuleInfo? existing, PortForwardRuleRequest request)
        {
            if (!EnsurePortForwardPassLock()) return "Unlock PassLock before changing port forwarding.";
            if (DataContext is not DashboardViewModel { PortForwardingWriteSupported: true } viewModel) return "Port forwarding changes are unavailable while the router connection is not ready.";
            viewModel.PortForwardIsLoading = true;
            try
            {
                PortForwardOperationResult result = existing is null
                    ? await _portForwardService.AddAsync(request, CancellationToken.None)
                : await _portForwardService.UpdateAsync(existing.Id, request, CancellationToken.None, existing);
                if (!result.Success) return PortForwardFailureMessage(result.FailureCategory);
                viewModel.PortForwardIsLoading = false;
                await RefreshPortForwardAsync();
                return null;
            }
            catch { return "RouterPilot could not apply the port forward."; }
            finally { viewModel.PortForwardIsLoading = false; }
        }

        private async void PortForwardSwitch_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { Tag: PortForwardRuleInfo { CanManage: true, EnabledStateKnown: true } rule }) return;
            await SetPortForwardEnabledAsync(rule, !rule.Enabled);
        }

        private async Task SetPortForwardEnabledAsync(PortForwardRuleInfo rule, bool enabled)
        {
            if (!EnsurePortForwardPassLock()) return;
            if (_portForwardMutationInProgress ||
                DataContext is not DashboardViewModel { PortForwardingMutationAvailable: true, PortForwardIsLoading: false } viewModel ||
                !rule.CanManage || !rule.EnabledStateKnown)
                return;

            string contextId = _activeRouterContext.CurrentProfileId;
            long contextVersion = _activeRouterContext.Version;
            _portForwardMutationInProgress = true;
            rule.IsMutationPending = true;
            try
            {
                PortForwardRuleRequest request = new()
                {
                    Name = rule.Name, Protocol = rule.Protocol, SourceZone = rule.SourceZone,
                    ExternalPort = rule.ExternalPort, DestinationZone = rule.DestinationZone,
                    DestinationIp = rule.DestinationIp, InternalPort = rule.InternalPort, Enabled = enabled
                };
                PortForwardOperationResult result = await _portForwardService.UpdateAsync(rule.Id, request, CancellationToken.None, rule);
                if (contextId != _activeRouterContext.CurrentProfileId || contextVersion != _activeRouterContext.Version)
                {
                    MessageBox.Show(result.Success
                        ? "The rule change was verified for the previously active router. The selected router has since changed; its rules were not refreshed from the old context."
                        : PortForwardFailureMessage(result.FailureCategory), "Port Forwarding", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                if (!result.Success)
                {
                    await RefreshPortForwardAsync(rule.Id);
                    MessageBox.Show(PortForwardFailureMessage(result.FailureCategory), "Port Forwarding", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                PortForwardDiscoveryResult? discovery = await RefreshPortForwardAsync(rule.Id);
                if (discovery is null)
                {
                    MessageBox.Show("The router verified the rule change, but the refreshed discovery could not be published. Refresh the current forwarding list to confirm its latest state.", "Port Forwarding", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                PortForwardRuleInfo? verified = discovery.Rules.FirstOrDefault(item => item.Id == rule.Id);
                if (verified is null || verified.Enabled != enabled)
                    MessageBox.Show("The refreshed discovery did not confirm the requested state. The list now shows the router's latest observed configuration.", "Port Forwarding", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally
            {
                _portForwardMutationInProgress = false;
                rule.IsMutationPending = false;
            }
        }

        private static string PortForwardFailureMessage(string category) => category switch
        {
            "InvalidName" => "Enter a name of up to 64 characters.",
            "InvalidProtocol" => "Select TCP, UDP, or TCP + UDP.",
            "InvalidPort" => "Enter a single port number from 1 to 65535.",
            "InvalidDestinationIp" => "Enter a valid IPv4 address.",
            "OutsideKnownLanScope" => "The internal IP address is outside a known LAN scope.",
            "PortConflict" => "A port forward with an overlapping protocol already uses that external port.",
            "RuleNotFound" => "This port forward no longer exists. Refresh the list and try again.",
            "ConfigurationConflict" => "This forwarding rule changed on the router. Refresh the list and review the new configuration before changing it.",
            "ContextChanged" => "The active router changed before the update was sent. No change was sent to the newly selected router.",
            "UnknownOutcome" => "The active router changed during verification. Reconnect to the original router and inspect its current rule state before retrying.",
            "VerificationFailed" => "RouterPilot could not verify the router state after this change. Refresh the list before trying again.",
            _ => "RouterPilot could not apply the port forward."
        };

        private async void RestartWifi_Click(object sender, RoutedEventArgs e)
        {
            if (_maintenanceInProgress) return;
            if (MessageBox.Show(
                    "Restart Wi-Fi now? Wireless clients will disconnect briefly.",
                    "Restart Wi-Fi",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning) != MessageBoxResult.Yes)
            {
                return;
            }

            await RunMaintenanceAsync(async router => await router.RestartWifiAsync());
        }

        private async void ReconnectWan_Click(object sender, RoutedEventArgs e)
        {
            if (_maintenanceInProgress) return;
            if (MessageBox.Show(
                    "Reconnect the WAN interface now? Internet access may pause briefly.",
                    "Reconnect WAN",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning) != MessageBoxResult.Yes)
            {
                return;
            }

            if (await RunMaintenanceAsync(async router => await router.RestartWanAsync()))
            {
                RouterManager router = await _routerManagerProvider.GetRouterManagerAsync();
                await _publicIpService.RefreshAsync(router, forceRefresh: true);
            }
        }


        private async System.Threading.Tasks.Task<bool> RunMaintenanceAsync(
            Func<RouterManager, System.Threading.Tasks.Task<string>> operation)
        {
            _maintenanceInProgress = true;
            MaintenanceStatusText.Text = "Working…";
            IsEnabled = false;

            try
            {
                RouterManager routerManager =
                    await _routerManagerProvider.GetRouterManagerAsync();
                MaintenanceStatusText.Text = await operation(routerManager);
                return true;
            }
            catch (Exception ex)
            {
                MaintenanceStatusText.Text = OperationFailurePolicy.UserMessage(
                    ex,
                    "Network maintenance operation",
                    "Operation could not be completed. Check the router connection and try again.");
                return false;
            }
            finally
            {
                IsEnabled = true;
                _maintenanceInProgress = false;
            }
        }
    }
}
