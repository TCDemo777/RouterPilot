using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using RouterPilot.Models;
using RouterPilot.Services;
using RouterPilot.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace RouterPilot.Views
{
    public partial class AnalyticsView : UserControl
    {
        private readonly IInternetSpeedTestService _speedTestService;
        private readonly SettingsService _settingsService;
        private readonly DashboardViewModel _dashboard;
        private readonly DataStatisticsViewModel _dataStatistics;
        private readonly IMetricHistoryService _metricHistoryService;
        private TimeSpan _selectedHistoryRange = TimeSpan.FromHours(1);
        private readonly Func<PassLockArea, string, bool>? _authorizeArea;
        private readonly PassLockService _passLock;
        private int _lastAllowedTabIndex;
        private CancellationTokenSource? _activationCancellation;
        private long _activationGeneration;
        private long _diagnosticOperationSequence;
        private bool _viewActive;

        public AnalyticsView(IInternetSpeedTestService speedTestService, SettingsService settingsService,
            DashboardViewModel dashboard, DataStatisticsViewModel dataStatistics,
            Func<PassLockArea, string, bool>? authorizeArea = null)
        {
            InitializeComponent();
            _speedTestService = speedTestService;
            _settingsService = settingsService;
            _dashboard = dashboard;
            _dataStatistics = dataStatistics;
            _authorizeArea = authorizeArea;
            _passLock = ((App)Application.Current).Services.GetRequiredService<PassLockService>();
            _metricHistoryService = ((App)Application.Current).Services.GetRequiredService<IMetricHistoryService>();
            DataContext = _dashboard;
            DataStatisticsContent.DataContext = _dataStatistics;
            ApplicationsContent.DataContext = _dataStatistics;
            ApplicationTrafficChart.Tooltip = _dataStatistics.TrafficChartTooltip;
            SpeedTestPanel.DataContext = _speedTestService;
            Loaded += AnalyticsView_Loaded;
            Unloaded += AnalyticsView_Unloaded;
            RefreshRecentHistory();
            RefreshReliability();
            AnalyticsTabs.SelectedIndex = 0;
            UpdateAnalyticsTabVisibility();
        }

        private async void AnalyticsTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!ReferenceEquals(e.Source, AnalyticsTabs)) return;
            long operation = Interlocked.Increment(ref _diagnosticOperationSequence);
            DevelopmentCrashDiagnostics.Write("Analytics.TabSelection", $"operation={operation} selectedIndex={AnalyticsTabs.SelectedIndex} active={_viewActive} generation={Interlocked.Read(ref _activationGeneration)}");
            try
            {
                await ActivateSelectedTabAsync();
            }
            catch (Exception exception)
            {
                DevelopmentCrashDiagnostics.WriteException($"Analytics.TabSelection operation={operation} (rethrowing)", exception);
                StartupDiagnostics.Write($"Analytics selection handler failed: {exception.GetType().Name}: {exception.Message}; {exception.StackTrace}");
                throw;
            }
        }

        private async Task ActivateSelectedTabAsync()
        {
            if (AnalyticsTabs.SelectedIndex == 2 && _authorizeArea is not null &&
                !_authorizeArea(PassLockArea.AnalyticsApplications, "Analytics Applications"))
            {
                AnalyticsTabs.SelectedIndex = _lastAllowedTabIndex;
                return;
            }
            _lastAllowedTabIndex = AnalyticsTabs.SelectedIndex;

            UpdateAnalyticsTabVisibility();
            if (!_viewActive)
                return;

            long generation = Interlocked.Increment(ref _activationGeneration);
            CancellationToken token = _activationCancellation?.Token ?? CancellationToken.None;
            DevelopmentCrashDiagnostics.Write("Analytics.Activation.Begin", $"generation={generation} tab={AnalyticsTabs.SelectedIndex} viewActive={_viewActive} tokenCanCancel={token.CanBeCanceled} tokenCanceled={token.IsCancellationRequested}");
            try
            {
                if (AnalyticsTabs.SelectedIndex is 1 or 2)
                {
                    DevelopmentCrashDiagnostics.Write("Analytics.InitialInventory.Begin", $"generation={generation} tab={AnalyticsTabs.SelectedIndex} tokenCanceled={token.IsCancellationRequested}");
                    if (AnalyticsTabs.SelectedIndex == 2)
                        await _dataStatistics.PreloadApplicationDataAsync();
                    else
                        await _dataStatistics.EnsureLoadedAsync(token);
                    DevelopmentCrashDiagnostics.Write("Analytics.InitialInventory.End", $"generation={generation} tab={AnalyticsTabs.SelectedIndex} tokenCanceled={token.IsCancellationRequested} loaded={_dataStatistics.HasLoaded} loading={_dataStatistics.IsLoading} applications={_dataStatistics.AllApplications.Count} status={_dataStatistics.Status}");
                }
                else
                    _dataStatistics.CancelApplicationAccessStateLoad(viewOwnedOnly: true);

                // Navigation can unload the view while initial data retrieval is
                // pending. Never let that stale continuation start a new policy
                // verification after the view has left the visual tree.
                if (!IsCurrentActivation(generation, token))
                {
                    DevelopmentCrashDiagnostics.Write("Analytics.Activation.Stale", $"generation={generation} currentGeneration={Interlocked.Read(ref _activationGeneration)} tab={AnalyticsTabs.SelectedIndex} viewActive={_viewActive} tokenCanceled={token.IsCancellationRequested}");
                    return;
                }

                if (AnalyticsTabs.SelectedIndex == 2)
                {
                    DevelopmentCrashDiagnostics.Write("Analytics.AccessVerification.Begin", $"generation={generation} rows={_dataStatistics.AllApplications.Count} tokenCanceled={token.IsCancellationRequested}");
                    await _dataStatistics.RefreshApplicationAccessStatesOnActivationAsync(token);
                    DevelopmentCrashDiagnostics.Write("Analytics.AccessVerification.End", $"generation={generation} rows={_dataStatistics.AllApplications.Count} loading={_dataStatistics.IsLoadingApplicationAccessStates} tokenCanceled={token.IsCancellationRequested}");
                }
                else
                    _dataStatistics.CancelApplicationAccessStateLoad(viewOwnedOnly: true);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                DevelopmentCrashDiagnostics.Write("Analytics.Activation.Canceled", $"generation={generation} tab={AnalyticsTabs.SelectedIndex} tokenCanceled={token.IsCancellationRequested}");
                // Leaving Analytics or switching the active tab cancels only this
                // view activation. The shared ViewModel remains available to the
                // next activation.
            }
            catch (Exception exception)
            {
                DevelopmentCrashDiagnostics.WriteException($"Analytics.Activation.Failed generation={generation} tab={AnalyticsTabs.SelectedIndex}", exception);
                StartupDiagnostics.Write($"Analytics tab activation failed: {exception.GetType().Name}: {exception.Message}; {exception.StackTrace}");
                throw;
            }
            finally
            {
                DevelopmentCrashDiagnostics.Write("Analytics.Activation.Finish", $"generation={generation} tab={AnalyticsTabs.SelectedIndex} viewActive={_viewActive} tokenCanceled={token.IsCancellationRequested} currentGeneration={Interlocked.Read(ref _activationGeneration)}");
            }
        }

        private async void AnalyticsView_Loaded(object sender, RoutedEventArgs e)
        {
            if (_viewActive)
                return;
            _viewActive = true;
            DevelopmentCrashDiagnostics.Write("Analytics.Loaded", $"tab={AnalyticsTabs.SelectedIndex} generation={Interlocked.Read(ref _activationGeneration)}");
            _speedTestService.PropertyChanged += SpeedTestService_PropertyChanged;
            _passLock.Locked += PassLock_Locked;
            Interlocked.Increment(ref _activationGeneration);
            _activationCancellation = new CancellationTokenSource();
            try
            {
                await ActivateSelectedTabAsync();
            }
            catch (Exception exception)
            {
                DevelopmentCrashDiagnostics.WriteException("Analytics.Loaded.Failed (rethrowing)", exception);
                StartupDiagnostics.Write($"Analytics load activation failed: {exception.GetType().Name}: {exception.Message}; {exception.StackTrace}");
                throw;
            }
        }

        private bool IsCurrentActivation(long generation, CancellationToken token) =>
            _viewActive && !token.IsCancellationRequested && generation == Interlocked.Read(ref _activationGeneration);

        private void UpdateAnalyticsTabVisibility()
        {
            // The content blocks are kept in their existing views and bindings;
            // inactive blocks are removed from layout instead of leaving blank space.
            if (OverviewContent is null || DataStatisticsContent is null || ApplicationsContent is null)
                return;

            OverviewContent.Visibility = AnalyticsTabs.SelectedIndex == 0 ? Visibility.Visible : Visibility.Collapsed;
            DataStatisticsContent.Visibility = AnalyticsTabs.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
            ApplicationsContent.Visibility = AnalyticsTabs.SelectedIndex == 2 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void PassLock_Locked(object? sender, EventArgs e)
        {
            void LockProtectedContent()
            {
                DevelopmentCrashDiagnostics.Write("Analytics.PassLockLocked", $"tab={AnalyticsTabs.SelectedIndex} generation={Interlocked.Read(ref _activationGeneration)} accessVerificationLoading={_dataStatistics.IsLoadingApplicationAccessStates}");
                Interlocked.Increment(ref _activationGeneration);
                _dataStatistics.CancelApplicationAccessStateLoad();
                ApplicationsContent.Visibility = Visibility.Collapsed;
            }
            if (Dispatcher.CheckAccess()) LockProtectedContent();
            else _ = Dispatcher.BeginInvoke(LockProtectedContent);
        }

        private void HistoryRange_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { Tag: string tag }) return;
            _selectedHistoryRange = tag switch { "24H" => TimeSpan.FromDays(1), "7D" => TimeSpan.FromDays(7), "30D" => TimeSpan.FromDays(30), _ => TimeSpan.FromHours(1) };
            RefreshReliability();
        }

        private void RefreshReliability()
        {
            DateTimeOffset now = DateTimeOffset.UtcNow;
            InternetReliabilitySummary summary = _metricHistoryService.GetReliability(_selectedHistoryRange, now);
            _dashboard.InternetReliabilityAvailability = summary.HasSufficientHistory ? $"{summary.AvailabilityPercent:0.##}%" : "Not enough data";
            _dashboard.InternetReliabilityStatus = summary.IsOnline is true ? "Online" : summary.IsOnline is false ? "Offline" : "Checking";
            _dashboard.InternetReliabilityUptime = summary.CurrentStateSince is { } since
                ? (summary.IsOnline is true ? $"At least {FormatDuration(now - since)}" : $"Outage {FormatDuration(now - since)}")
                : "< 1 min";
            _dashboard.InternetReliabilityObserved = summary.ObservedDuration > TimeSpan.Zero ? $"{FormatDuration(summary.ObservedDuration)} of selected {FormatDuration(_selectedHistoryRange)}" : "No observed time yet";
            _dashboard.InternetReliabilityOutages = summary.OutageCount.ToString();
            _dashboard.InternetReliabilityDowntime = summary.OfflineDuration > TimeSpan.Zero ? FormatDuration(summary.OfflineDuration) : "None";
            _dashboard.InternetReliabilityLongestOutage = summary.LongestOutage > TimeSpan.Zero ? FormatDuration(summary.LongestOutage) : "None";
            _dashboard.InternetReliabilityLastOutage = summary.LastOutageStartedAt is { } start && summary.LastOutageDuration is { } duration ? $"{start.LocalDateTime:g} • {duration:h\\:mm\\:ss}" : "No outages observed";
        }

        private static string FormatDuration(TimeSpan duration)
        {
            if (duration < TimeSpan.FromMinutes(1)) return "< 1 min";
            if (duration < TimeSpan.FromHours(1)) return $"{(int)duration.TotalMinutes} min";
            if (duration < TimeSpan.FromDays(1)) return $"{(int)duration.TotalHours}h {duration.Minutes}m";
            return $"{duration.Days}d {duration.Hours}h";
        }

        private async void ClearMetricHistory_Click(object sender, RoutedEventArgs e)
        {
            if (MessageBox.Show("Clear local CPU, memory, WAN, and Internet reliability history? Timeline and speed-test history will not be changed.", "Clear Metric History", MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK)
                return;
            await _metricHistoryService.ClearAsync();
            _dashboard.InternetReliabilityAvailability = "Not enough data";
            _dashboard.InternetReliabilityStatus = "Checking";
            _dashboard.InternetReliabilityUptime = "< 1 min";
            _dashboard.InternetReliabilityOutages = "0";
            _dashboard.InternetReliabilityDowntime = "None";
            _dashboard.InternetReliabilityObserved = "No observed time yet";
            _dashboard.InternetReliabilityLongestOutage = "None";
            _dashboard.InternetReliabilityLastOutage = "No outages observed";
        }

        private async void RunSpeedTestButton_Click(object sender, RoutedEventArgs e)
        {
            Debug.WriteLine("UI-01 RunSpeedTestButton_Click entered");
            if (_speedTestService.IsRunning)
            {
                MessageBox.Show("A speed test is already running.", "Internet Speed Test",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            AppSettings settings = _settingsService.Load();
            if (!settings.SpeedTestBandwidthWarningAcknowledged)
            {
                var warning = new SpeedTestBandwidthWarningDialog
                {
                    Owner = Window.GetWindow(this)
                };
                if (warning.ShowDialog() != true)
                {
                    return;
                }

                // Persist only after an actual confirmed run. Cancelling the
                // dialog must never silently suppress future warnings.
                if (warning.SuppressFutureWarnings)
                {
                    settings.SpeedTestBandwidthWarningAcknowledged = true;
                    _settingsService.Save(settings);
                }
            }

            try
            {
                // These named controls are deliberately updated directly. The
                // speed-test service owns execution; this view owns its immediate
                // visible state so a background notification failure cannot leave
                // the user looking at "Ready" while a test is running.
                RenderPending();
                RunSpeedTestButton.IsEnabled = false;
                await Dispatcher.Yield(DispatcherPriority.Render);
                Debug.WriteLine("UI-02 before RunAsync");
                SpeedTestResult result = await _speedTestService.RunAsync(_dashboard.RouterConnected, _dashboard.InternetConnected);
                Debug.WriteLine("UI-03 RunAsync returned");
                RenderResult(result);
                RefreshRecentHistory();
                if (result.Status == SpeedTestStatus.Error)
                {
                    MessageBox.Show(_speedTestService.FailureMessage ?? "RouterPilot could not complete the speed test.",
                        "Internet Speed Test", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
            catch (Exception exception)
            {
                Debug.WriteLine($"SpeedTest UI failure: {exception.GetType().Name}");
                RenderError("RouterPilot could not start the speed test.");
                MessageBox.Show("RouterPilot could not start the speed test.",
                    "Internet Speed Test", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally
            {
                RunSpeedTestButton.IsEnabled = true;
                Debug.WriteLine("UI-04 handler finally completed");
            }
        }

        private void CancelSpeedTest_Click(object sender, RoutedEventArgs e) => _speedTestService.Cancel();

        private async void ClearSpeedTestHistory_Click(object sender, RoutedEventArgs e)
        {
            Debug.WriteLine("SpeedTest history clear requested");
            if (_speedTestService.History.Count == 0)
            {
                MessageBox.Show("There is no speed test history to clear.", "Clear Speed Test History",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            if (MessageBox.Show("Clear only the Internet Speed Test history? Timeline and Analytics traffic history will be preserved.",
                    "Clear Speed Test History", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
            {
                await _speedTestService.ClearHistoryAsync();
                RefreshRecentHistory();
                Debug.WriteLine("SpeedTest history cleared");
            }
        }

        private void RenderPending()
        {
            SpeedTestStatusText.Text = "Status: Preparing…";
            SpeedTestErrorText.Visibility = Visibility.Collapsed;
            SpeedTestPingText.Text = "N/A";
            SpeedTestDownloadText.Text = "N/A";
            SpeedTestUploadText.Text = "N/A";
            SpeedTestSourceText.Text = "N/A";
            SpeedTestProviderText.Text = "N/A";
            SpeedTestLastTestedText.Text = "N/A";
        }

        private void RenderResult(SpeedTestResult result)
        {
            if (result.Status == SpeedTestStatus.Cancelled)
            {
                SpeedTestStatusText.Text = "Status: Cancelled";
                SpeedTestErrorText.Visibility = Visibility.Collapsed;
                return;
            }

            if (result.Status != SpeedTestStatus.Completed)
            {
                RenderError(_speedTestService.FailureMessage ?? "RouterPilot could not complete the speed test.");
                return;
            }

            SpeedTestStatusText.Text = "Status: Completed";
            SpeedTestErrorText.Visibility = Visibility.Collapsed;
            SpeedTestPingText.Text = result.PingMs is { } ping ? $"{ping:0.#} ms" : "N/A";
            SpeedTestDownloadText.Text = result.DownloadMbps is { } download ? $"{download:0.#} Mbps" : "N/A";
            SpeedTestUploadText.Text = result.UploadMbps is { } upload ? $"{upload:0.#} Mbps" : "N/A";
            SpeedTestSourceText.Text = result.Source == SpeedTestSource.Router ? "Router" : "This PC";
            SpeedTestProviderText.Text = string.IsNullOrWhiteSpace(result.Provider) ? "N/A" : result.Provider;
            SpeedTestLastTestedText.Text = result.Timestamp.LocalDateTime.ToString("g");
        }

        private void RenderError(string message)
        {
            SpeedTestStatusText.Text = "Status: Error";
            SpeedTestErrorText.Text = message;
            SpeedTestErrorText.Visibility = Visibility.Visible;
            SpeedTestPingText.Text = "N/A";
            SpeedTestDownloadText.Text = "N/A";
            SpeedTestUploadText.Text = "N/A";
            SpeedTestSourceText.Text = "N/A";
            SpeedTestProviderText.Text = "N/A";
            SpeedTestLastTestedText.Text = "N/A";
        }

        private void SpeedTestService_PropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (!Dispatcher.CheckAccess())
            {
                _ = Dispatcher.InvokeAsync(() => SpeedTestService_PropertyChanged(sender, e));
                return;
            }

            if (e.PropertyName == nameof(IInternetSpeedTestService.ProgressText) && _speedTestService.IsRunning)
            {
                SpeedTestStatusText.Text = $"Status: {FormatStatus(_speedTestService.ProgressText)}";
            }
            else if (e.PropertyName is nameof(InternetSpeedTestService.RecentHistory) or nameof(IInternetSpeedTestService.History))
            {
                RefreshRecentHistory();
            }
        }

        private void AnalyticsView_Unloaded(object sender, RoutedEventArgs e)
        {
            DevelopmentCrashDiagnostics.Write("Analytics.Unloaded.Begin", $"tab={AnalyticsTabs.SelectedIndex} generation={Interlocked.Read(ref _activationGeneration)} viewActive={_viewActive} tokenCanceled={_activationCancellation?.IsCancellationRequested ?? false} accessVerificationLoading={_dataStatistics.IsLoadingApplicationAccessStates} inventoryLoading={_dataStatistics.IsLoading} rows={_dataStatistics.AllApplications.Count}");
            _viewActive = false;
            Interlocked.Increment(ref _activationGeneration);
            CancellationTokenSource? activation = _activationCancellation;
            _activationCancellation = null;
            activation?.Cancel();
            DevelopmentCrashDiagnostics.Write("Analytics.Unloaded.ActivationCanceled", $"generation={Interlocked.Read(ref _activationGeneration)} hadActivationToken={activation is not null} tokenCanceled={activation?.IsCancellationRequested ?? false}");
            activation?.Dispose();
            _dataStatistics.CancelApplicationAccessStateLoad(viewOwnedOnly: true);
            _speedTestService.PropertyChanged -= SpeedTestService_PropertyChanged;
            _passLock.Locked -= PassLock_Locked;
            DevelopmentCrashDiagnostics.Write("Analytics.Unloaded.End", $"generation={Interlocked.Read(ref _activationGeneration)} inventoryLoading={_dataStatistics.IsLoading} accessVerificationLoading={_dataStatistics.IsLoadingApplicationAccessStates}");
            // Data Statistics is application-owned shared state. The DI
            // container disposes it during application shutdown, not when a
            // transient Analytics view leaves the visual tree.
        }

        private void TopApplication_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { Tag: ApplicationTrafficStat app })
                OpenApplicationTrafficDetails(app.ApplicationId, app.ApplicationName);
        }

        private void AllApplications_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (sender is DataGrid { SelectedItem: ApplicationTrafficRow app })
                OpenApplicationTrafficDetails(app.ApplicationId, app.ApplicationName);
        }

        private async void ApplicationProtectionSwitch_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { DataContext: ApplicationTrafficRow app } ||
                app.IsBlocked is not bool currentBlocked || app.IsProtectionPending)
                return;

            bool block = !currentBlocked;
            string action = block ? "Block" : "Allow";
            string message = block
                ? $"Block {app.DisplayName}?\n\nThis changes the router's DPI application rule. Its enforcement scope depends on the router firmware."
                : $"Allow {app.DisplayName}?\n\nThis removes the router's DPI application block rule. Its enforcement scope depends on the router firmware.";
            if (MessageBox.Show(message, $"{action} application", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                return;

            await _dataStatistics.ChangeApplicationProtectionAsync(app);
        }

        private void OpenApplicationTrafficDetails(string applicationId, string applicationName)
        {
            if (string.IsNullOrWhiteSpace(applicationId) || string.IsNullOrWhiteSpace(applicationName))
                return;

            var window = new ApplicationTrafficDetailsWindow(applicationId, applicationName)
            {
                Owner = Window.GetWindow(this)
            };
            window.ShowDialog();
        }

        private void ApplicationFilter_Checked(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { Tag: string filter } &&
                !string.Equals(_dataStatistics.SelectedApplicationFilter, filter, StringComparison.Ordinal))
                _dataStatistics.SelectedApplicationFilter = filter;
        }

        private async void LoadApplicationAccessStates_Click(object sender, RoutedEventArgs e)
        {
            if (_dataStatistics.IsLoadingApplicationAccessStates)
            {
                _dataStatistics.CancelApplicationAccessStateLoad();
                return;
            }
            await _dataStatistics.LoadApplicationAccessStatesAsync();
        }

        private async void RefreshApplicationDetail_Click(object sender, RoutedEventArgs e)
        {
            if (_dataStatistics.SelectedDetail is { } detail)
                await _dataStatistics.OpenApplicationDetailAsync(detail.ApplicationId, detail.ApplicationName);
        }

        private async void ViewDetailDeviceClient_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { Tag: string mac } && Window.GetWindow(this) is DashboardWindow dashboard)
                await dashboard.OpenClientDetailsForDeviceIdentityAsync(mac);
        }

        private void ViewDomainActivity_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { Tag: string domain } &&
                Window.GetWindow(this) is DashboardWindow dashboard)
            {
                dashboard.NavigateToProtectionQueryLog(domain: domain);
            }
        }

        private void RefreshRecentHistory()
        {
            var recent = _speedTestService.RecentHistory.Take(5).ToList();
            RecentSpeedTestsList.ItemsSource = recent;
            NoSpeedTestsText.Visibility = recent.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private static string FormatStatus(string progress)
        {
            if (progress.StartsWith("Testing download", StringComparison.OrdinalIgnoreCase)) return "Testing download…";
            if (progress.StartsWith("Testing upload", StringComparison.OrdinalIgnoreCase)) return "Testing upload…";
            if (progress.StartsWith("Preparing", StringComparison.OrdinalIgnoreCase) ||
                progress.StartsWith("Checking", StringComparison.OrdinalIgnoreCase) ||
                progress.StartsWith("Router speed test unavailable", StringComparison.OrdinalIgnoreCase)) return "Preparing…";
            return "Running…";
        }
    }
}
