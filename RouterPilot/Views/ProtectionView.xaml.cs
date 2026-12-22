using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using System.Threading.Tasks;
using System.Diagnostics;
using System.Linq;
using RouterPilot.Configuration;
using RouterPilot.Services;
using RouterPilot.ViewModels;
using RouterPilot.Models;
using Microsoft.Extensions.DependencyInjection;

namespace RouterPilot.Views
{
    public partial class ProtectionView : UserControl
    {
        private readonly ProtectionViewModel _viewModel;
        private bool _isActive;
        private bool _liveQueryFeedEnabled = true;
        private readonly DispatcherTimer _queryFeedTimer;
        private readonly Func<PassLockArea, string, bool>? _authorizeArea;
        private readonly PassLockService _passLock;
        private int _lastAllowedTabIndex;
        public ProtectionView(Func<PassLockArea, string, bool>? authorizeArea = null)
        {
            InitializeComponent();
            _authorizeArea = authorizeArea;
            _passLock = ((App)Application.Current).Services.GetRequiredService<PassLockService>();
            _viewModel = ((App)Application.Current).Services
                .GetRequiredService<ProtectionViewModel>();
            DataContext = _viewModel;
            _queryFeedTimer = new DispatcherTimer { Interval = System.TimeSpan.FromSeconds(3) };
            _queryFeedTimer.Tick += QueryFeedTimer_Tick;
            DashboardViewModel? dashboard = Application.Current.MainWindow?.DataContext as DashboardViewModel;
            InsightsTab.DataContext = dashboard;
            Loaded += ProtectionView_Loaded;
            Unloaded += ProtectionView_Unloaded;
            IsVisibleChanged += ProtectionView_IsVisibleChanged;
            _passLock.Locked += PassLock_Locked;
        }
        private async void ProtectionView_Loaded(object sender, RoutedEventArgs e)
        {
            // The view is constructed before it is attached to DashboardWindow;
            // resolve the shared dashboard context again at load time.
            DashboardViewModel? dashboard = Window.GetWindow(this)?.DataContext as DashboardViewModel;
            if (dashboard is not null)
                InsightsTab.DataContext = dashboard;
            await ActivateAsync();
        }
        private void ProtectionView_Unloaded(object sender, RoutedEventArgs e) => Deactivate();

        private void PassLock_Locked(object? sender, EventArgs e)
        {
            void Conceal() { BlockedServicesScrollViewer.Visibility = SchedulesScrollViewer.Visibility = SettingsScrollViewer.Visibility = Visibility.Collapsed; }
            if (Dispatcher.CheckAccess()) Conceal();
            else _ = Dispatcher.BeginInvoke(Conceal);
        }

        private async void ProtectionView_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (!IsLoaded) return;

            if (IsVisible)
                await ActivateAsync();
            else
                Deactivate();
        }

        private async Task ActivateAsync()
        {
            if (_isActive || !IsVisible) return;

            _isActive = true;
            await _viewModel.StartAsync();

            if (!_isActive)
                _viewModel.Stop();
            else
                UpdateQueryFeedTimer();
        }

        private void Deactivate()
        {
            _isActive = false;
            _queryFeedTimer.Stop();
            _viewModel.Stop();
        }

        private void UpdateQueryFeedTimer()
        {
            if (_isActive && IsVisible && ProtectionTabs.SelectedIndex == 1 &&
                _liveQueryFeedEnabled && _viewModel.QueryLogEnabled)
                _queryFeedTimer.Start();
            else
                _queryFeedTimer.Stop();
        }

        private void QueryFeedTimer_Tick(object? sender, EventArgs e)
        {
            if (_viewModel.IsBusy || !_viewModel.QueryLogEnabled) return;
            _viewModel.RefreshQueryLogCommand.Execute(null);
        }

        private void ToggleQueryFeed_Click(object sender, RoutedEventArgs e)
        {
            _liveQueryFeedEnabled = !_liveQueryFeedEnabled;
            QueryFeedToggleButton.Content = _liveQueryFeedEnabled ? "Pause live" : "Resume live";
            QueryFeedIndicator.Text = _liveQueryFeedEnabled ? "Live" : "Paused";
            QueryFeedIndicator.Foreground = (Brush)FindResource(_liveQueryFeedEnabled ? "Brush.Success" : "Brush.TextMuted");
            QueryFeedStatus.Text = _liveQueryFeedEnabled ? "Live feed · refreshes every 3 seconds" : "Live feed paused · protection is unchanged";
            UpdateQueryFeedTimer();
        }

        private void ProtectionTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!ReferenceEquals(e.Source, ProtectionTabs)) return;
            PassLockArea? area = ProtectionTabs.SelectedIndex switch
            {
                3 => PassLockArea.DnsBlockedServices,
                4 => PassLockArea.DnsSchedules,
                5 => PassLockArea.DnsSettings,
                _ => null
            };
            if (area is not null)
                SetProtectedContentVisible(area.Value, false);
            if (area is PassLockArea requested && _authorizeArea is not null && !_authorizeArea(requested, ProtectionTabs.SelectedItem is TabItem tab ? $"DNS & Protection {tab.Header}" : "DNS & Protection"))
            {
                ProtectionTabs.SelectedIndex = _lastAllowedTabIndex;
                return;
            }
            _lastAllowedTabIndex = ProtectionTabs.SelectedIndex;
            if (area is not null)
                SetProtectedContentVisible(area.Value, true);

            ScrollViewer? selected = ProtectionTabs.SelectedIndex switch
            {
                0 => InsightsScrollViewer,
                1 => null,
                2 => null,
                3 => BlockedServicesScrollViewer,
                4 => SchedulesScrollViewer,
                5 => SettingsScrollViewer,
                _ => null
            };

            if (ProtectionTabs.SelectedIndex == 1 && _viewModel.QueryLogEnabled)
                _viewModel.RefreshQueryLogCommand.Execute(null);
            UpdateQueryFeedTimer();

            // Let the TabControl activate and lay out its new content first;
            // this runs only for a direct tab selection, never for data updates.
            if (selected is not null)
                _ = Dispatcher.BeginInvoke(selected.ScrollToTop, DispatcherPriority.Loaded);
        }

        private void SetProtectedContentVisible(PassLockArea area, bool visible)
        {
            Visibility value = visible ? Visibility.Visible : Visibility.Collapsed;
            switch (area)
            {
                case PassLockArea.DnsBlockedServices: BlockedServicesScrollViewer.Visibility = value; break;
                case PassLockArea.DnsSchedules: SchedulesScrollViewer.Visibility = value; break;
                case PassLockArea.DnsSettings: SettingsScrollViewer.Visibility = value; break;
            }
        }

        private void FilteringTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!ReferenceEquals(e.Source, FilteringTabs)) return;
            if (FilteringTabs.SelectedIndex == 1)
                _ = _viewModel.LoadBlocklistsAsync();

            ScrollViewer? selected = FilteringTabs.SelectedIndex switch
            {
                0 => FiltersScrollViewer,
                1 => BlocklistsScrollViewer,
                _ => null
            };
            if (selected is not null)
                _ = Dispatcher.BeginInvoke(selected.ScrollToTop, DispatcherPriority.Loaded);
        }

        private void ViewTopBlockedQueryLog_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { Tag: string domain }) return;
            _viewModel.QueryLogDomainFilter = domain;
            _viewModel.QueryLogResultFilter = "Blocked";
            ProtectionTabs.SelectedIndex = 1;
        }

        private void ClearQueryLogFilters_Click(object sender, RoutedEventArgs e)
        {
            _viewModel.ApplyQueryLogNavigation();
        }

        public void NavigateToQueryLog(string? domain = null, string? clientAddress = null)
        {
            _viewModel.ApplyQueryLogNavigation(domain, clientAddress);
            ProtectionTabs.SelectedIndex = 1;
        }

        private void ViewInsightsClientActivity_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { Tag: AdGuardRankedItem client }) return;
            _viewModel.ApplyQueryLogNavigation(clientAddress: client.Address);
            ProtectionTabs.SelectedIndex = 1;
        }

        private async void QueryLogGrid_LoadingRow(object sender, DataGridRowEventArgs e)
        {
            if (e.Row.Item is QueryLogEntry entry)
                await _viewModel.EnsureCurrentDomainPolicyAsync(entry);
        }

        private void QueryDetails_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { Tag: QueryLogEntry entry })
                _viewModel.ShowQueryDetails(entry);
        }

        private void QueryLogGrid_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (sender is not DataGrid { SelectedItem: QueryLogEntry entry } grid ||
                e.OriginalSource is not DependencyObject source || IsInsideButton(source, grid))
                return;

            string address = ClientIdentity.NormalizeEndpoint(entry.ClientAddress);
            if (string.IsNullOrWhiteSpace(address)) return;

            ClientInventoryState inventory = ((App)Application.Current).Services
                .GetRequiredService<ClientInventoryState>();
            ClientInfo[] matches = inventory.Snapshot.Values
                .Where(client => string.Equals(ClientIdentity.NormalizeEndpoint(client.IpAddress), address,
                    StringComparison.OrdinalIgnoreCase))
                .ToArray();
            if (matches.Length == 1 && Window.GetWindow(this) is DashboardWindow dashboard)
                dashboard.OpenClientDetailsForDeviceIdentity(matches[0].MacAddress);
        }

        private static bool IsInsideButton(DependencyObject source, DataGrid grid)
        {
            for (DependencyObject? current = source; current is not null && !ReferenceEquals(current, grid);)
            {
                if (current is ButtonBase) return true;
                current = current is Visual or Visual3D
                    ? VisualTreeHelper.GetParent(current)
                    : LogicalTreeHelper.GetParent(current);
            }

            return false;
        }

        private void CloseQueryDetails_Click(object sender, RoutedEventArgs e) => _viewModel.CloseQueryDetails();

        private async void QueryPolicyToggle_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { Tag: QueryLogEntry entry } ||
                !entry.CanChangeCurrentDomainPolicy || _viewModel.IsBusy || string.IsNullOrWhiteSpace(entry.Domain))
                return;
            _viewModel.IsDomainPolicyMutationPending = true;
            try
            {
                DomainPolicyState displayedState = entry.CurrentDomainPolicy;
                if (!await _viewModel.RefreshCurrentDomainPolicyAsync(entry))
                {
                    MessageBox.Show(Window.GetWindow(this), "AdGuard could not establish a safely actionable current policy for this domain. The switch remains unavailable.", "Current policy unavailable", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }
                if (entry.CurrentDomainPolicy != displayedState)
                {
                    MessageBox.Show(Window.GetWindow(this), "The domain policy changed since this row was displayed. The current state has been refreshed; review it before trying again.", "Policy changed", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                bool allow = entry.CurrentDomainPolicy == DomainPolicyState.Blocked;
                _viewModel.NewRuleDomain = entry.Domain;
                if (!_viewModel.TryGetCustomRuleProposal(allow, out string domain, out string rule))
                {
                    MessageBox.Show(Window.GetWindow(this), _viewModel.Message, "DNS domain policy", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                string action = allow ? "allow" : "block";
                string scope = allow
                    ? "This network-wide exception applies to this domain and its subdomains. It does not change historical query results."
                    : "This network-wide rule blocks this domain and its subdomains for DNS requests handled by this AdGuard instance. It may affect every client.";
                if (MessageBox.Show(Window.GetWindow(this), $"Apply this domain policy change to AdGuard Home?\n\nDomain: {domain}\nRule: {rule}\n\n{scope}\nCurrent rules will be checked and the saved configuration will be read back.", $"Confirm {action} domain", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                    return;

                await (allow ? _viewModel.AddAllowRuleCommand : _viewModel.AddDenyRuleCommand).ExecuteAsync(null);
                bool verified = _viewModel.FilteringRules.Any(item => string.Equals(item.Rule, rule, StringComparison.Ordinal));
                if (!verified)
                {
                    MessageBox.Show(Window.GetWindow(this), _viewModel.Message, "Domain policy not verified", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                _viewModel.InvalidateCurrentDomainPolicy(domain);
            }
            finally { _viewModel.IsDomainPolicyMutationPending = false; }
        }

        private void DiscardBlockedServiceChanges_Click(object sender, RoutedEventArgs e)
        {
            foreach (BlockedServiceItem service in _viewModel.BlockedServices)
                service.IsBlocked = service.SavedIsBlocked;
        }

        private void ViewInsightsDomainActivity_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { Tag: string domain }) return;
            _viewModel.QueryLogDomainFilter = domain;
            _viewModel.QueryLogResultFilter = "All results";
            ProtectionTabs.SelectedIndex = 1;
        }

        private void AddBlockRule_Click(object sender, RoutedEventArgs e) => ConfirmAndAddRule(allow: false);

        private void AddAllowRule_Click(object sender, RoutedEventArgs e) => ConfirmAndAddRule(allow: true);

        private void ConfirmAndAddRule(bool allow)
        {
            if (!_viewModel.TryGetCustomRuleProposal(allow, out string domain, out string rule))
            {
                MessageBox.Show(Window.GetWindow(this), _viewModel.Message, "DNS filtering rule", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            string action = allow ? "allow" : "block";
            string scope = allow
                ? "This adds a domain exception for this domain and its subdomains. It can override matching list rules; it does not change the historical request."
                : "This blocks this domain and its subdomains for DNS requests handled by this AdGuard instance.";
            string message = $"Add this {action} rule to AdGuard Home?\n\nDomain: {domain}\nRule: {rule}\n\n{scope}\nExisting rules will be checked before saving, and the resulting configuration will be read back for verification.";
            if (MessageBox.Show(Window.GetWindow(this), message, $"Confirm {action} domain", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                return;

            (allow ? _viewModel.AddAllowRuleCommand : _viewModel.AddDenyRuleCommand).Execute(null);
        }

        private void DeleteCustomRule_Click(object sender, RoutedEventArgs e)
        {
            if (_viewModel.SelectedRule is not { } rule) return;
            string message = $"Remove this custom rule from AdGuard Home?\n\n{rule.Rule}\n\nThe current rule set will be checked before saving, and the result will be read back for verification.";
            if (MessageBox.Show(Window.GetWindow(this), message, "Confirm rule removal", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                return;
            _viewModel.DeleteRuleCommand.Execute(null);
        }

        private void AddBlocklist_Click(object sender, RoutedEventArgs e) =>
            BlocklistEditorDialog.Show(Window.GetWindow(this), "Add blocklist", null, _viewModel.AddBlocklistAsync);

        private void OpenAdGuard_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                SettingsService settingsService = ((App)Application.Current).Services
                    .GetRequiredService<SettingsService>();
                RouterConnectionOptions options = settingsService.CreateConnectionOptions(settingsService.Load());
                Uri uri = options.AdGuardBaseUri;
                if (uri.Scheme is "http" or "https")
                    Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
            }
            catch
            {
                MessageBox.Show(Window.GetWindow(this), "The configured AdGuard Home address is not valid.",
                    "Open AdGuard Home", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void EditBlocklist_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { Tag: AdGuardBlocklist blocklist }) return;
            BlocklistEditorDialog.Show(Window.GetWindow(this), "Edit blocklist", blocklist,
                draft => _viewModel.EditBlocklistAsync(blocklist, draft));
        }

        private void BlocklistToggleSwitch_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { Tag: AdGuardBlocklist blocklist })
                return;

            // The shared switch is bound one-way to the confirmed AdGuard Home state.
            // It therefore cannot write during initial binding or refresh, and a failed
            // operation continues to display the last state the service confirmed.
            if (_viewModel.ControlsEnabled && _viewModel.ToggleBlocklistCommand.CanExecute(blocklist))
                _viewModel.ToggleBlocklistCommand.Execute(blocklist);
        }

        private void BlocklistManagementRow_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (sender is not Grid layout ||
                FindDescendant<StackPanel>(layout, "BlocklistActionGroup") is not { } actions ||
                FindDescendant<Grid>(layout, "BlocklistMetadataGroup") is not { } metadata)
                return;

            // Measure the complete action group, rather than relying on a fixed row width.
            // At compact widths it moves below the metadata as a single unit, so the selector
            // and destructive action remain fully visible together.
            double requiredInlineWidth = actions.DesiredSize.Width + Math.Min(metadata.DesiredSize.Width, 300) + 12;
            bool stackActions = layout.ActualWidth < requiredInlineWidth;
            bool alreadyStacked = Grid.GetRow(actions) == 1;
            if (stackActions == alreadyStacked) return;

            if (stackActions)
            {
                Grid.SetColumnSpan(metadata, 2);
                metadata.Margin = new Thickness(0);
                Grid.SetRow(actions, 1);
                Grid.SetColumn(actions, 0);
                Grid.SetColumnSpan(actions, 2);
                actions.Margin = new Thickness(0, 8, 0, 0);
                actions.HorizontalAlignment = HorizontalAlignment.Right;
            }
            else
            {
                Grid.SetColumnSpan(metadata, 1);
                metadata.Margin = new Thickness(0, 0, 12, 0);
                Grid.SetRow(actions, 0);
                Grid.SetColumn(actions, 1);
                Grid.SetColumnSpan(actions, 1);
                actions.Margin = new Thickness(0);
                actions.HorizontalAlignment = HorizontalAlignment.Left;
            }
        }

        private void CopyBlocklistUrl_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not MenuItem { Tag: string url } || string.IsNullOrWhiteSpace(url)) return;

            try
            {
                Clipboard.SetText(url);
            }
            catch (Exception exception) when (exception is System.Runtime.InteropServices.ExternalException or InvalidOperationException)
            {
                MessageBox.Show("The blocklist URL could not be copied. Try again.", "Copy blocklist URL", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private async void RemoveBlocklist_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { Tag: AdGuardBlocklist blocklist }) return;
            string name = string.IsNullOrWhiteSpace(blocklist.Name) ? blocklist.Url : blocklist.Name;
            if (MessageBox.Show($"Remove blocklist?\n\n{name} will be removed from AdGuard Home.", "Remove blocklist", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                return;

            string? failure = await _viewModel.RemoveBlocklistAsync(blocklist);
            if (failure is not null)
                MessageBox.Show(failure, "Remove blocklist", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        private Expander? ScheduleEditor => FindDescendant<Expander>(this, "ScheduleEditor");
        private Expander? AllowedWindowEditor => FindDescendant<Expander>(this, "AllowedWindowEditor");

        private void OpenScheduleMenu_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button button || button.ContextMenu is null) return;
            button.ContextMenu.PlacementTarget = button;
            button.ContextMenu.IsOpen = true;
        }

        private void NewAllowedWindowMenu_Click(object sender, RoutedEventArgs e)
        {
            _viewModel.Schedules.NewWindowCommand.Execute(null);
            ShowEditor(showAllowedWindow: true);
        }

        private void NewAdvancedScheduleMenu_Click(object sender, RoutedEventArgs e)
        {
            _viewModel.Schedules.NewScheduleCommand.Execute(null);
            ShowEditor(showAllowedWindow: false);
        }

        private void EditWindow_Click(object sender, RoutedEventArgs e)
        {
            ShowEditor(showAllowedWindow: true);
        }

        private void EditSchedule_Click(object sender, RoutedEventArgs e)
        {
            ShowEditor(showAllowedWindow: false);
        }

        private void CancelSchedule_Click(object sender, RoutedEventArgs e)
        {
            if (ScheduleEditor is { } editor) editor.IsExpanded = false;
        }

        private void CancelWindow_Click(object sender, RoutedEventArgs e)
        {
            if (AllowedWindowEditor is { } editor) editor.IsExpanded = false;
        }

        private void ShowEditor(bool showAllowedWindow)
        {
            if (ScheduleEditor is { } scheduleEditor)
                scheduleEditor.IsExpanded = !showAllowedWindow;
            if (AllowedWindowEditor is { } windowEditor)
                windowEditor.IsExpanded = showAllowedWindow;

            (showAllowedWindow ? AllowedWindowEditor : ScheduleEditor)?.Focus();
        }

        private static T? FindDescendant<T>(DependencyObject parent, string name) where T : FrameworkElement
        {
            for (int index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(parent, index);
                if (child is T match && match.Name == name) return match;
                if (FindDescendant<T>(child, name) is { } descendant) return descendant;
            }

            return null;
        }

        private void RunWindowAllowNow_Click(object sender, RoutedEventArgs e) =>
            ConfirmWindowAction(sender, Models.AdGuardServiceScheduleAction.Allow);

        private void RunWindowBlockNow_Click(object sender, RoutedEventArgs e) =>
            ConfirmWindowAction(sender, Models.AdGuardServiceScheduleAction.Block);

        private void WindowMenu_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button button || button.ContextMenu is null) return;
            button.ContextMenu.PlacementTarget = button;
            button.ContextMenu.IsOpen = true;
        }

        private void ScheduleMenu_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button button || button.ContextMenu is null) return;
            button.ContextMenu.PlacementTarget = button;
            button.ContextMenu.IsOpen = true;
        }

        private void DuplicateWindow_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is Models.AdGuardServiceWindow window)
                _viewModel.Schedules.DuplicateWindowCommand.Execute(window);
        }

        private void ConfirmWindowAction(object sender, Models.AdGuardServiceScheduleAction action)
        {
            if ((sender as FrameworkElement)?.DataContext is not Models.AdGuardServiceWindow window) return;
            if (MessageBox.Show($"{action} services in '{window.Name}' now?", "RouterPilot", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            if (action == Models.AdGuardServiceScheduleAction.Allow)
                _viewModel.Schedules.RunAllowNowCommand.Execute(window);
            else
                _viewModel.Schedules.RunBlockNowCommand.Execute(window);
        }

        private void DeleteWindow_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is not Models.AdGuardServiceWindow window) return;
            if (MessageBox.Show($"Delete the complete allowed-time window '{window.Name}'?", "RouterPilot", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
                _viewModel.Schedules.DeleteWindowCommand.Execute(window);
        }

        private void RunScheduleNow_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is not Models.AdGuardServiceSchedule schedule) return;
            if (MessageBox.Show($"Run '{schedule.Name}' now?", "RouterPilot", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
                _viewModel.Schedules.RunNowCommand.Execute(schedule);
        }

        private void DuplicateSchedule_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is Models.AdGuardServiceSchedule schedule)
                _viewModel.Schedules.DuplicateCommand.Execute(schedule);
        }

        private void DeleteSchedule_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is not Models.AdGuardServiceSchedule schedule) return;
            if (MessageBox.Show($"Delete '{schedule.Name}'?", "RouterPilot", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
                _viewModel.Schedules.DeleteCommand.Execute(schedule);
        }
    }
}
