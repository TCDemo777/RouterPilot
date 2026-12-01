using System;
using System.Diagnostics;
using System.ComponentModel;
using System.Collections.Specialized;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Win32;
using RouterPilot.Configuration;
using RouterPilot.Models;
using RouterPilot.Presentation;
using RouterPilot.Services;
using RouterPilot.ViewModels;

namespace RouterPilot.Views
{
    public partial class OverviewView : UserControl
    {
        private readonly MaintenanceViewModel _maintenance;
        private readonly Func<Task> _refreshAll;
        private readonly DashboardPreferencesService _dashboardPreferences;
        private readonly DashboardViewModel _dashboard;
        private readonly NotificationCentreViewModel _notificationCentre;
        private readonly DataStatisticsViewModel _dataStatistics;
        private readonly IDataFreshnessService _freshness;
        private readonly List<OverviewAttentionItem> _attentionItems = [];
        private bool _backupPrivacyWarningAcknowledged;

        public OverviewView(MaintenanceViewModel maintenance,
            DashboardViewModel dashboard, Func<Task> refreshAll)
        {
            InitializeComponent();
            _maintenance = maintenance;
            _maintenance.AttachDashboard(dashboard);
            _dashboard = dashboard;
            _notificationCentre = ((App)Application.Current).Services
                .GetRequiredService<NotificationCentreViewModel>();
            _dataStatistics = ((App)Application.Current).Services
                .GetRequiredService<DataStatisticsViewModel>();
            _freshness = ((App)Application.Current).Services
                .GetRequiredService<IDataFreshnessService>();
            _refreshAll = refreshAll;
            _dashboardPreferences = ((App)Application.Current).Services
                .GetRequiredService<DashboardPreferencesService>();
            DataContext = dashboard;
            dashboard.PropertyChanged += Dashboard_PropertyChanged;
            _maintenance.PropertyChanged += Maintenance_PropertyChanged;
            _dashboardPreferences.Changed += DashboardPreferences_Changed;
            Loaded += (_, _) =>
            {
                RefreshQuickActionAvailability();
                ApplyDashboardPreferences();
                RefreshHealthCentre();
                RefreshAttention();
                RefreshRecentActivity();
                RefreshFreshness();
                RefreshTrafficSession();
                RefreshAdGuardSummary();
                RefreshDeviceBreakdown();
                UpdateResponsiveLayout();
                ((INotifyCollectionChanged)_notificationCentre.Notifications).CollectionChanged += Notifications_CollectionChanged;
                _freshness.Changed += Freshness_Changed;
                _dataStatistics.PropertyChanged += DataStatistics_PropertyChanged;
            };
            Unloaded += (_, _) =>
            {
                _maintenance.PropertyChanged -= Maintenance_PropertyChanged;
                _dashboard.PropertyChanged -= Dashboard_PropertyChanged;
                _dashboardPreferences.Changed -= DashboardPreferences_Changed;
                ((INotifyCollectionChanged)_notificationCentre.Notifications).CollectionChanged -= Notifications_CollectionChanged;
                _freshness.Changed -= Freshness_Changed;
                _dataStatistics.PropertyChanged -= DataStatistics_PropertyChanged;
            };
        }

        private void DashboardPreferences_Changed(object? sender, EventArgs e) =>
            Dispatcher.InvokeAsync(ApplyDashboardPreferences);

        private void ApplyDashboardPreferences()
        {
            Dictionary<string, Border> controls = new(StringComparer.OrdinalIgnoreCase)
            {
                ["router"] = RouterDashboardCard,
                ["adguard-home"] = AdGuardDashboardCard,
                ["internet"] = InternetDashboardCard,
                ["network-health"] = NetworkHealthDashboardCard
            };

            HashSet<Border> visibleCards = _dashboardPreferences.Cards
                .Where(card => card.IsVisible && controls.ContainsKey(card.Key))
                .Select(card => controls[card.Key])
                .ToHashSet();

            foreach (Border card in controls.Values)
                card.Visibility = visibleCards.Contains(card) ? Visibility.Visible : Visibility.Collapsed;

            bool hasVisibleCards = visibleCards.Count > 0;
            DashboardDetailsGrid.Visibility = hasVisibleCards ? Visibility.Visible : Visibility.Collapsed;
            SystemDetailsHeading.Visibility = hasVisibleCards ? Visibility.Visible : Visibility.Collapsed;
            SystemDetailsSection.Visibility = hasVisibleCards ? Visibility.Visible : Visibility.Collapsed;
        }

        private void HealthIssueNavigate_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { Tag: string target } || Application.Current.MainWindow is not DashboardWindow dashboard)
                return;

            if (target.Equals("timeline", StringComparison.OrdinalIgnoreCase))
            {
                dashboard.NavigateToHealthTarget("timeline");
                return;
            }

            dashboard.NavigateToHealthTarget(target);
        }

        private void Maintenance_PropertyChanged(object? sender, PropertyChangedEventArgs e) =>
            Dispatcher.InvokeAsync(RefreshQuickActionAvailability);

        private void Dashboard_PropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            string? property = e.PropertyName;
            if (property is nameof(DashboardViewModel.NetworkHealthView)
                or nameof(DashboardViewModel.OverviewCoreConditions)
                or nameof(DashboardViewModel.HasWeakWifiClients)
                or nameof(DashboardViewModel.FirmwareUpdateAvailable))
            {
                Dispatcher.InvokeAsync(() =>
                {
                    if (property is nameof(DashboardViewModel.NetworkHealthView) or nameof(DashboardViewModel.OverviewCoreConditions))
                        RefreshHealthCentre();
                    RefreshAttention();
                });
            }

            if (property is nameof(DashboardViewModel.AdGuardAverageProcessingTimeSeconds)
                or nameof(DashboardViewModel.AdGuardQueriesDisplay)
                or nameof(DashboardViewModel.AdGuardBlockedDisplay)
                or nameof(DashboardViewModel.AdGuardBlockRateDisplay)
                or nameof(DashboardViewModel.IsAdGuardAvailable)
                or nameof(DashboardViewModel.AdGuardQueryHistory))
                Dispatcher.InvokeAsync(RefreshAdGuardSummary);

            if (property is nameof(DashboardViewModel.CurrentDeviceSnapshot)
                or nameof(DashboardViewModel.WifiUniqueClientTotal))
                Dispatcher.InvokeAsync(RefreshDeviceBreakdown);
        }

        private void RefreshHealthCentre() =>
            HealthCentreObservations.ItemsSource = NetworkHealthCentreProjection.Create(_dashboard);

        private void RefreshAttention()
        {
            _attentionItems.Clear();
            foreach (NetworkHealthViewCheck check in _dashboard.NetworkHealthView.Checks
                         .Where(item => item.AffectsOverall && IsActionable(item))
                         .OrderByDescending(item => item.Severity == RouterPilotStatus.Error)
                         .ThenBy(item => item.Title, StringComparer.OrdinalIgnoreCase))
                AddAttention(check.Title, check.Detail, check.NavigationTarget);

            if (_dashboard.HasWeakWifiClients)
                AddAttention("Weak Wi-Fi signal", $"{_dashboard.WeakWifiClients.Count:N0} connected device(s) have a weak observed signal.", "wifi");
            if (_dashboard.FirmwareUpdateAvailable)
                AddAttention("Firmware update available", "RouterPilot has already observed an available firmware update.", "router-firmware");

            AttentionItemsList.ItemsSource = _attentionItems.Take(2).ToList();
            AttentionCountText.Text = _attentionItems.Count == 0 ? string.Empty : $"({_attentionItems.Count:N0})";
            AttentionItemsList.Visibility = _attentionItems.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            AttentionEmptyText.Visibility = _attentionItems.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            AttentionEmptyText.Text = _dashboard.NetworkHealthView.OverallStatus == "Initializing"
                ? "Waiting for current health observations."
                : _dashboard.NetworkHealthView.OverallStatus == "Unavailable"
                    ? "Health coverage is unavailable; no issue count can be confirmed."
                    : "No active actionable issues in the current observations.";
        }

        private static bool IsActionable(NetworkHealthViewCheck check) =>
            check.Severity is RouterPilotStatus.Error or RouterPilotStatus.Pending or RouterPilotStatus.Disabled
            && check.Status is not ("Loading" or "Checking" or "Initializing" or "Not configured" or "Not in use" or "Not loaded" or "Unsupported" or "Unknown");

        private void AddAttention(string title, string detail, string target)
        {
            if (!_attentionItems.Any(item => item.NavigationTarget == target && item.Title == title))
                _attentionItems.Add(new(title, detail, target));
        }

        private void RefreshAdGuardSummary()
        {
            AdGuardAverageProcessingText.Text = _dashboard.AdGuardAverageProcessingTimeSeconds is double seconds && double.IsFinite(seconds)
                ? $"{seconds * 1000d:0.##} ms"
                : "Unavailable";

            if (!_dashboard.IsAdGuardAvailable || !TryReadCount(_dashboard.AdGuardQueriesDisplay, out long queries)
                || !TryReadCount(_dashboard.AdGuardBlockedDisplay, out long blocked) || blocked > queries)
            {
                AdGuardBlockedBar.Value = 0;
                AdGuardBlockedBar.IsEnabled = false;
                AdGuardHistoryEmptyText.Text = "AdGuard statistics unavailable.";
                AdGuardHistoryEmptyText.Visibility = Visibility.Visible;
                AdGuardReportingWindowText.Text = "Current statistics are unavailable.";
            }
            else
            {
                AdGuardBlockedBar.Value = queries == 0 ? 0 : Math.Clamp((double)blocked / queries * 100d, 0d, 100d);
                AdGuardBlockedBar.IsEnabled = true;
                AdGuardHistoryEmptyText.Text = "No DNS history available.";
                AdGuardReportingWindowText.Text = "AdGuard totals; interval not supplied";
                AdGuardHistoryEmptyText.Visibility = _dashboard.AdGuardQueryHistory.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            }

            AdGuardHistoryPeriodText.Text = _dashboard.AdGuardQueryHistory.Count > 1
                ? $"{_dashboard.AdGuardQueryHistory[0].Timestamp:HH:mm}–{_dashboard.AdGuardQueryHistory[^1].Timestamp:HH:mm}"
                : string.Empty;
        }

        private static bool TryReadCount(string value, out long count) =>
            long.TryParse(value, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.CurrentCulture, out count);

        private void RefreshDeviceBreakdown() =>
            DeviceBreakdownPanel.Visibility = _dashboard.CurrentDeviceSnapshot.State == OverviewCurrentDeviceSnapshotState.Populated
                ? Visibility.Visible : Visibility.Collapsed;

        private void OverviewScrollViewer_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateResponsiveLayout();

        private void UpdateResponsiveLayout()
        {
            if (!IsLoaded)
                return;
            double width = OverviewScrollViewer.ViewportWidth > 0 ? OverviewScrollViewer.ViewportWidth : ActualWidth;
            StatusStrip.Columns = width < 860 ? 2 : 4;
            bool compact = width < 920;
            DashboardDetailsGrid.ColumnDefinitions[1].Width = compact ? new GridLength(0) : new GridLength(12);
            DashboardDetailsGrid.ColumnDefinitions[2].Width = compact ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
            if (compact)
            {
                if (DashboardDetailsGrid.RowDefinitions.Count == 3)
                {
                    DashboardDetailsGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(10) });
                    DashboardDetailsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                    DashboardDetailsGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(10) });
                    DashboardDetailsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                }
                DashboardDetailsGrid.RowDefinitions[0].Height = GridLength.Auto;
                DashboardDetailsGrid.RowDefinitions[2].Height = GridLength.Auto;
                Grid.SetRow(AdGuardDashboardCard, 2); Grid.SetColumn(AdGuardDashboardCard, 0);
                Grid.SetRow(NetworkHealthDashboardCard, 4); Grid.SetColumn(NetworkHealthDashboardCard, 0);
                Grid.SetRow(InternetDashboardCard, 6); Grid.SetColumn(InternetDashboardCard, 0);
            }
            else
            {
                if (DashboardDetailsGrid.RowDefinitions.Count > 3)
                    DashboardDetailsGrid.RowDefinitions.RemoveRange(3, DashboardDetailsGrid.RowDefinitions.Count - 3);
                DashboardDetailsGrid.RowDefinitions[0].Height = new GridLength(1, GridUnitType.Star);
                DashboardDetailsGrid.RowDefinitions[2].Height = new GridLength(1, GridUnitType.Star);
                Grid.SetRow(AdGuardDashboardCard, 0); Grid.SetColumn(AdGuardDashboardCard, 2);
                Grid.SetRow(NetworkHealthDashboardCard, 2); Grid.SetColumn(NetworkHealthDashboardCard, 0);
                Grid.SetRow(InternetDashboardCard, 2); Grid.SetColumn(InternetDashboardCard, 2);
            }
        }

        private void Notifications_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
            Dispatcher.InvokeAsync(RefreshRecentActivity);

        private void RefreshRecentActivity()
        {
            var latest = _notificationCentre.Notifications
                .Where(item => item.EventType is not NotificationEventType.General and not NotificationEventType.DiagnosticsCompleted)
                .Take(2).ToList();
            RecentActivityList.ItemsSource = latest;
            RecentActivityEmpty.Visibility = latest.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void Freshness_Changed() => Dispatcher.InvokeAsync(RefreshFreshness);

        private void RefreshFreshness() => FreshnessItems.ItemsSource = _freshness.GetAll()
            .OrderBy(item => item.Source, StringComparer.OrdinalIgnoreCase)
            .ToList();

        private void DataStatistics_PropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(DataStatisticsViewModel.SessionDownloaded) or nameof(DataStatisticsViewModel.SessionUploaded))
                Dispatcher.InvokeAsync(RefreshTrafficSession);
        }

        private void RefreshTrafficSession()
        {
            SessionReceivedValue.Text = _dataStatistics.SessionDownloaded;
            SessionSentValue.Text = _dataStatistics.SessionUploaded;
        }

        private void RefreshQuickActionAvailability()
        {
            bool free = !_maintenance.IsBusy;
            RefreshQuickAction.IsEnabled = free && ActionAvailable(MaintenanceAction.RefreshAll);
            BackupQuickAction.IsEnabled = free;
            RouterUiQuickAction.IsEnabled = !_maintenance.IsBusy && _maintenance.Dashboard.RouterConnected;
            AdGuardUiQuickAction.IsEnabled = !_maintenance.IsBusy && _dashboard.IsAdGuardAvailable;
        }

        private bool ActionAvailable(MaintenanceAction action) =>
            _maintenance.Actions.FirstOrDefault(item => item.Action == action)?.IsAvailable == true;

        private async void QuickAction_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button { Tag: string actionName } || _maintenance.IsBusy)
                return;

            if (actionName == "CreateBackup")
            {
                await CreateBackupAsync();
                return;
            }

            if (actionName == "CheckFirmware")
            {
                await _maintenance.CheckFirmwareAsync();
                return;
            }

            if (actionName == "OpenRouter")
            {
                OpenRouterUi();
                return;
            }

            if (actionName == "OpenAdGuard")
            {
                OpenAdGuardHome();
                return;
            }

            if (!Enum.TryParse(actionName, out MaintenanceAction action))
                return;

            MaintenanceActionItem? item = _maintenance.Actions.FirstOrDefault(x => x.Action == action);
            if (item is null || !item.IsAvailable || !MaintenanceView.ConfirmAction(item))
                return;

            await _maintenance.ExecuteAsync(item, _refreshAll);
        }

        private async Task CreateBackupAsync()
        {
            SaveFileDialog dialog = new()
            {
                Title = "Create RouterPilot Backup",
                Filter = "RouterPilot backup (*.rpb)|*.rpb",
                DefaultExt = ".rpb",
                AddExtension = true,
                FileName = "RouterPilotBackup_" + DateTime.Now.ToString("yyyy-MM-dd_HHmm") + ".rpb"
            };
            if (dialog.ShowDialog(Window.GetWindow(this)) != true)
                return;

            if (!_backupPrivacyWarningAcknowledged &&
                MessageBox.Show("RouterPilot backup files are not encrypted. Passwords remain protected by Windows, but the backup may contain network, device and configuration information. Store backup files securely.",
                    "Backup privacy notice", MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK)
                return;

            _backupPrivacyWarningAcknowledged = true;
            await _maintenance.CreateBackupAsync(dialog.FileName);
        }

        private void OpenRouterUi()
        {
            try
            {
                AppSettings settings = new SettingsService().Load();
                RouterConnectionOptions options = new SettingsService().CreateConnectionOptions(settings);
                Uri uri = new RouterEndpointProvider(options).RouterBaseUri;
                if (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
                    return;
                Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
            }
            catch
            {
                MessageBox.Show("The configured router address is not valid.", "Open Router UI",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void OpenAdGuardHome()
        {
            try
            {
                SettingsService service = new();
                RouterConnectionOptions options = service.CreateConnectionOptions(service.Load());
                Uri uri = options.AdGuardBaseUri;
                if (uri.Scheme is not ("http" or "https"))
                    return;
                Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
            }
            catch
            {
                MessageBox.Show("The configured AdGuard Home address is not valid.", "Open AdGuard Home",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private sealed record OverviewAttentionItem(string Title, string Detail, string NavigationTarget);
    }
}
