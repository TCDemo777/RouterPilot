using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Net.NetworkInformation;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using RouterPilot.Models;
using RouterPilot.Presentation;
using RouterPilot.Services;
using RouterPilot.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Renci.SshNet.Common;

namespace RouterPilot.Views
{
    public partial class DashboardWindow : Window
    {
        private const string DashboardRefreshTask = "DashboardRefresh";
        private const string TrafficRefreshTask = "TrafficRefresh";
        private const string PublicIpRefreshTask = "PublicIpRefresh";
        private const string AdGuardScheduleTask = "AdGuardServiceSchedules";
        private const string VpnScheduleTask = "VpnSchedules";
        private const string RouterFreshnessSource = "Router status";
        private const string InternetFreshnessSource = "Internet / WAN";
        private const string WifiFreshnessSource = "Wi-Fi";
        private const string DhcpFreshnessSource = "DHCP";
        private static readonly TimeSpan PortForwardDhcpFreshnessWindow = TimeSpan.FromSeconds(8);
        private const string AdGuardFreshnessSource = "AdGuard";
        private const string VpnFreshnessSource = "VPN";
        private const string TrafficFreshnessSource = "Network traffic";
        private static readonly TimeSpan InternetInstabilityWindow = TimeSpan.FromHours(1);
        private static readonly TimeSpan StaleWarningDebounce = TimeSpan.FromSeconds(8);
        private const int InternetInstabilityThreshold = 3;

        private readonly DashboardViewModel _viewModel;
        private readonly SettingsService _settingsService;
        private readonly NotificationService _notificationService;
        private readonly MaintenanceViewModel _maintenanceViewModel;
        private readonly AdGuardProtectionNotificationTracker _protectionNotificationTracker;
        private readonly RefreshCoordinator _refreshCoordinator;
        private readonly AdGuardServiceScheduleService _scheduleService;
        private readonly VpnScheduleService _vpnScheduleService;
        private readonly AdGuardAvailabilityService _adGuardAvailabilityService;
        private readonly AdGuardMaintenanceStateService _adGuardMaintenanceStateService;
        private readonly FirmwareUpdateService _firmwareUpdateService;
        private readonly UpdateService _updateService;
        private readonly IVpnSummaryService _vpnSummaryService;
        private readonly IPublicIpService _publicIpService;
        private readonly INetworkHealthService _networkHealthService;
        private readonly NetworkHealthViewModel _networkHealthViewModel;
        private NetworkView? _networkView;
        private ProtectionView? _protectionView;
        private readonly IDataFreshnessService _dataFreshnessService;
        private readonly IMetricHistoryService _metricHistoryService;
        private readonly DataStatisticsViewModel _dataStatistics;
        private readonly TimelineService _timelineService;
        private readonly ClientProfileService _clientProfileService = new();
        private readonly SemaphoreSlim _routerManagerUsageGate = new(1, 1);
        private readonly object _refreshSync = new();
        private readonly object _adGuardRecoverySync = new();
        private bool _refreshInProgress;
        private bool _trafficRefreshInProgress;
        private bool _initialFirmwareCheckScheduled;
        private CancellationTokenSource? _automaticMaintenanceChecksCancellation;
        private readonly IRouterManagerProvider _routerManagerProvider;
        private readonly IRouterPilotDevLog _devLog;
        private readonly ProtectionViewModel _protectionViewModel;
        private readonly IActiveRouterContext _activeRouter;
        private readonly IRouterSwitchCoordinator _routerSwitchCoordinator;
        private readonly PassLockService _passLock;
        private readonly PassLockLifecycleService _passLockLifecycle;
        private readonly PassLockNavigationState _passLockNavigationState = new();
        private readonly PassLockAreaNavigator _passLockAreaNavigator;
        private PassLockDiagnostics? _passLockDiagnostics;
        private bool _routerOnline = true;
        private int _vpnNetworkContextRefreshQueued;
        private CancellationTokenSource? _resumeRecoveryCancellation;
        private CancellationTokenSource? _adGuardRecoveryCancellation;
        private Task? _adGuardRecoveryTask;
        private CancellationTokenSource? _dashboardRefreshCancellation;
        private long _resumeGeneration;
        private int _resumeRecoveryActive;
        private readonly SemaphoreSlim _resumeRecoverySignal = new(0, 1);
        private bool _healthSourcesReady;
        private bool? _observedInternetState;
        private bool _vpnStateObserved;
        private bool _automaticUpdateCheckStarted;
        private CancellationTokenSource? _staleWarningDebounce;
        private bool _staleWarningVisible;
        private bool _adGuardConnectionAttemptLogged;
        private bool _adGuardUnavailableLogged;
        private bool _adGuardAuthenticationFailureLogged;

        private readonly NetworkTrafficAccumulator _trafficAccumulator = new();

        public DashboardWindow()
        {
            StartupDiagnostics.Write("Dashboard constructor entered.");
            InitializeComponent();
#if DEBUG
            Title = "RouterPilot — DEVELOPMENT";
#endif

            _viewModel = ((App)Application.Current).Services
                .GetRequiredService<DashboardViewModel>();
            _dataStatistics = ((App)Application.Current).Services
                .GetRequiredService<DataStatisticsViewModel>();

            DataContext =
                _viewModel;
            var assembly = Assembly.GetExecutingAssembly();
            var informationalVersion = assembly
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
                .InformationalVersion;
            HeaderVersion.Text = "v" + (!string.IsNullOrWhiteSpace(informationalVersion)
                ? informationalVersion.Split('+')[0]
                : assembly.GetName().Version?.ToString(3) ?? "-");

            _notificationService = ((App)Application.Current)
                .Services.GetRequiredService<NotificationService>();
            _maintenanceViewModel = ((App)Application.Current)
                .Services.GetRequiredService<MaintenanceViewModel>();
            _protectionNotificationTracker = ((App)Application.Current)
                .Services.GetRequiredService<AdGuardProtectionNotificationTracker>();
            _routerManagerProvider = ((App)Application.Current).Services
                .GetRequiredService<IRouterManagerProvider>();
            _devLog = ((App)Application.Current).Services
                .GetRequiredService<IRouterPilotDevLog>();
            _protectionViewModel = ((App)Application.Current).Services
                .GetRequiredService<ProtectionViewModel>();
            _activeRouter = ((App)Application.Current).Services
                .GetRequiredService<IActiveRouterContext>();
            _routerSwitchCoordinator = ((App)Application.Current).Services
                .GetRequiredService<IRouterSwitchCoordinator>();
            _passLock = ((App)Application.Current).Services.GetRequiredService<PassLockService>();
            _passLockLifecycle = ((App)Application.Current).Services.GetRequiredService<PassLockLifecycleService>();
            _passLockAreaNavigator = new PassLockAreaNavigator(
                _passLock,
                _passLockLifecycle,
                _passLockNavigationState,
                PrepareLeavingProtectedArea);
            _passLockDiagnostics = ((App)Application.Current).Services.GetService<PassLockDiagnostics>();
            _passLockDiagnostics?.StartDispatcherProbe(Dispatcher);
            _passLock.Locked += PassLock_Locked;
            StartupDiagnostics.Write("Dashboard PassLock lifecycle attached.");
            _routerSwitchCoordinator.Switched += RouterSwitchCoordinator_Switched;
            _scheduleService = ((App)Application.Current).Services
                .GetRequiredService<AdGuardServiceScheduleService>();
            _vpnScheduleService = ((App)Application.Current).Services
                .GetRequiredService<VpnScheduleService>();
            _adGuardAvailabilityService = ((App)Application.Current).Services
                .GetRequiredService<AdGuardAvailabilityService>();
            _adGuardMaintenanceStateService = ((App)Application.Current).Services
                .GetRequiredService<AdGuardMaintenanceStateService>();
            _firmwareUpdateService = ((App)Application.Current).Services
                .GetRequiredService<FirmwareUpdateService>();
            _updateService = ((App)Application.Current).Services
                .GetRequiredService<UpdateService>();
            _vpnSummaryService = ((App)Application.Current).Services
                .GetRequiredService<IVpnSummaryService>();
            _publicIpService = ((App)Application.Current).Services
                .GetRequiredService<IPublicIpService>();
            _networkHealthService = ((App)Application.Current).Services
                .GetRequiredService<INetworkHealthService>();
            _networkHealthViewModel = ((App)Application.Current).Services
                .GetRequiredService<NetworkHealthViewModel>();
            _dataFreshnessService = ((App)Application.Current).Services
                .GetRequiredService<IDataFreshnessService>();
            _metricHistoryService = ((App)Application.Current).Services
                .GetRequiredService<IMetricHistoryService>();
            _timelineService = ((App)Application.Current).Services
                .GetRequiredService<TimelineService>();
            _vpnSummaryService.SummaryChanged += VpnSummaryService_SummaryChanged;
            _publicIpService.ResultChanged += PublicIpService_ResultChanged;
            _publicIpService.PublicIpChanged += PublicIpService_PublicIpChanged;
            _networkHealthService.SnapshotChanged += NetworkHealthService_SnapshotChanged;
            _networkHealthViewModel.PropertyChanged += NetworkHealthViewModel_PropertyChanged;
            _dataFreshnessService.Changed += DataFreshnessService_Changed;
            _metricHistoryService.AvailabilityHistoryChanged += MetricHistoryService_AvailabilityHistoryChanged;
            SystemEvents.PowerModeChanged += SystemEvents_PowerModeChanged;
            SystemEvents.SessionSwitch += SystemEvents_SessionSwitch;
            NetworkChange.NetworkAvailabilityChanged += NetworkAvailabilityChanged;
            _viewModel.VpnSummary = _vpnSummaryService.Current;
            ApplyPublicIpResult(_publicIpService.Current);
            _viewModel.NetworkHealth = _networkHealthService.Current;
            _viewModel.NetworkHealthView = _networkHealthViewModel.Snapshot;
            _viewModel.RouterFirmwareVersion = string.IsNullOrWhiteSpace(
                _firmwareUpdateService.Current.CurrentVersion)
                ? "-"
                : _firmwareUpdateService.Current.CurrentVersion;
            _firmwareUpdateService.PropertyChanged += (_, _) =>
            {
                _viewModel.RouterFirmwareVersion = string.IsNullOrWhiteSpace(
                    _firmwareUpdateService.Current.CurrentVersion)
                    ? "-"
                    : _firmwareUpdateService.Current.CurrentVersion;
                UpdateFirmwareHealthState();
            };
            UpdateFirmwareHealthState();
            _viewModel.AdGuardMaintenanceState = _adGuardMaintenanceStateService.State;
            _adGuardMaintenanceStateService.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(AdGuardMaintenanceStateService.State))
                {
                    _viewModel.AdGuardMaintenanceState = _adGuardMaintenanceStateService.State;
                }
            };
            NotificationButton.DataContext = _notificationService;

            _settingsService =
                new SettingsService();
            _viewModel.IncludeAdGuardHomeInRouterHealth = _settingsService.Load().IncludeAdGuardHomeInRouterHealth ?? false;

            StartupDiagnostics.Write("Dashboard overview view creation started.");
            PageContent.Content = CreateOverviewView();
            StartupDiagnostics.Write("Dashboard overview view creation completed.");

            Loaded +=
                DashboardWindow_Loaded;

            StateChanged +=
                DashboardWindow_StateChanged;

            IsVisibleChanged +=
                DashboardWindow_IsVisibleChanged;

            _refreshCoordinator = new RefreshCoordinator();
            _refreshCoordinator.Register(
                DashboardRefreshTask,
                TimeSpan.FromSeconds(30),
                cancellationToken => RunOnUiThreadAsync(
                    () => RefreshDashboard(cancellationToken)),
                enabled: false);
            _refreshCoordinator.Register(
                TrafficRefreshTask,
                TimeSpan.FromSeconds(2),
                cancellationToken => RunOnUiThreadAsync(
                    () => RefreshNetworkTrafficAsync(cancellationToken)),
                enabled: false);
            _refreshCoordinator.Register(
                PublicIpRefreshTask,
                TimeSpan.FromMinutes(10),
                cancellationToken => RefreshPublicIpAsync(forceRefresh: false, cancellationToken: cancellationToken),
                enabled: false);
            _refreshCoordinator.Register(
                AdGuardScheduleTask,
                TimeSpan.FromMinutes(1),
                cancellationToken => _scheduleService.EvaluateDueAsync(cancellationToken),
                enabled: false);
            _refreshCoordinator.Register(
                VpnScheduleTask,
                TimeSpan.FromMinutes(1),
                cancellationToken => _vpnScheduleService.EvaluateDueAsync(cancellationToken),
                enabled: false);

            ProtectionStateNotifier.StateChanged +=
                ProtectionStateNotifier_StateChanged;
        }

        private async void DashboardWindow_Loaded(
            object sender,
            RoutedEventArgs e)
        {
            await _refreshCoordinator.RunNowAsync(
                DashboardRefreshTask);

            await _refreshCoordinator.SetEnabledAsync(
                DashboardRefreshTask,
                true);

            if (_viewModel.InternetConnected)
            {
                _ = _refreshCoordinator.RunNowAsync(PublicIpRefreshTask);
            }
            await _refreshCoordinator.SetEnabledAsync(PublicIpRefreshTask, true);

            await _refreshCoordinator.RunNowAsync(AdGuardScheduleTask);
            await _refreshCoordinator.SetEnabledAsync(AdGuardScheduleTask, true);
            await _refreshCoordinator.RunNowAsync(VpnScheduleTask);
            await _refreshCoordinator.SetEnabledAsync(VpnScheduleTask, true);

            if (IsVisible)
            {
                await _refreshCoordinator.SetEnabledAsync(
                    TrafficRefreshTask,
                    true);
            }

            // Start the optional Applications preload only after the dashboard's
            // essential initial router refresh has completed. It is app-owned and
            // fire-and-forget so it cannot extend window startup or block navigation.
            if (_viewModel.RouterConnected && _viewModel.HasActiveRouterProfile)
            {
                DevelopmentCrashDiagnostics.Write("Dashboard.ApplicationsPreload.Scheduled", "reason=initial-router-connected");
                _ = _dataStatistics.PreloadApplicationDataAsync();
            }
        }

        private async Task RefreshDashboard(
            CancellationToken cancellationToken = default)
        {
            _devLog.Write(RouterPilotDevLogCategory.UI,
                "Page.Enter page=Dashboard", RouterPilotDevLogLevel.Debug);
            cancellationToken.ThrowIfCancellationRequested();

            if (_refreshInProgress)
            {
                _devLog.Write(RouterPilotDevLogCategory.Dashboard,
                    "Refresh.Skipped reason=OperationAlreadyRunning", RouterPilotDevLogLevel.Debug);
                return;
            }

            using CancellationTokenSource lifecycleCancellation =
                CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            lock (_refreshSync)
            {
                _dashboardRefreshCancellation = lifecycleCancellation;
            }
            cancellationToken = lifecycleCancellation.Token;

            _refreshInProgress = true;
            _viewModel.IsDashboardRefreshing = true;
            DataFreshnessService_Changed();
            string operation = _devLog.CreateOperationId("DASH");
            Stopwatch refreshTiming = Stopwatch.StartNew();
            _devLog.Write(RouterPilotDevLogCategory.Dashboard, operation,
                "Refresh.Start source=Automatic", RouterPilotDevLogLevel.Debug);
            long routerSession = _activeRouter.Version;
            long resumeGeneration = Volatile.Read(ref _resumeGeneration);
            bool routerCommunicationConfirmed = false;
            bool routerManagerGateEntered = false;

            try
            {
                await _routerManagerUsageGate.WaitAsync(cancellationToken);
                routerManagerGateEntered = true;

                AppSettings settings =
                    _settingsService.Load();

                int refreshSeconds =
                    Math.Clamp(
                        settings.RefreshIntervalSeconds,
                        5,
                        3600);

                _refreshCoordinator.UpdateInterval(
                    DashboardRefreshTask,
                    TimeSpan.FromSeconds(
                        refreshSeconds));
                TimeSpan dashboardInterval = TimeSpan.FromSeconds(refreshSeconds);
                foreach (string source in new[] { RouterFreshnessSource, InternetFreshnessSource, WifiFreshnessSource, DhcpFreshnessSource, AdGuardFreshnessSource, VpnFreshnessSource })
                {
                    _dataFreshnessService.Configure(source, dashboardInterval);
                    _dataFreshnessService.MarkAttempt(source);
                }

                if (string.IsNullOrWhiteSpace(
                        settings.RouterHost) ||
                    string.IsNullOrWhiteSpace(
                        settings.Username))
                {
                    await ShowConnectionErrorAsync(
                        "Router settings are incomplete.",
                        notifyConnectivityChange: false);

                    return;
                }

                RouterManager router =
                    await _routerManagerProvider.GetRouterManagerAsync(
                        cancellationToken);
                if (Volatile.Read(ref _resumeRecoveryActive) != 0)
                    ResumeTrace("Router manager acquired; invalidated AdGuard transport/session is active");

                RouterInfo info =
                    await router.GetRouterInfoAsync();
                _devLog.Write(RouterPilotDevLogCategory.Dashboard, operation,
                    "RouterStatus.Read.Result", RouterPilotDevLogLevel.Trace);

                cancellationToken.ThrowIfCancellationRequested();
                ThrowIfRouterSessionChanged(routerSession);
                ThrowIfResumeGenerationChanged(resumeGeneration);
                routerCommunicationConfirmed = true;
                _dataFreshnessService.MarkSuccess(RouterFreshnessSource);

                _viewModel.RouterConnected =
                    true;

                _viewModel.RouterModel =
                    info.Model;

                _viewModel.Hostname =
                    info.Hostname;

                _viewModel.FirmwareVersion =
                    info.Firmware;

                _viewModel.RouterKernelVersion =
                    info.KernelVersion;

                _viewModel.RouterArchitecture =
                    info.Architecture;

                ScheduleAutomaticMaintenanceChecks(routerSession);

                _viewModel.Uptime =
                    info.Uptime;

                _viewModel.CpuUsage =
                    info.CpuUsage;

                _viewModel.CpuUtilisationPending =
                    info.CpuUtilisationPending;

                _viewModel.CpuUtilisationStale =
                    info.CpuUtilisationStale;

                Debug.WriteLine(
                    $"Dashboard CPU assigned: {info.CpuUsage}");

                _viewModel.TemperatureCelsius =
                    info.TemperatureCelsius;

                _viewModel.LoadAverage =
                    info.LoadAverage;

                _viewModel.ApplyMemoryTelemetry(info);

                _viewModel.UpdateStorageUsage(
                    info.StorageUsage);
                _viewModel.UpdateExternalStorage(info.ExternalStorage, info.ExternalStorageInventoryLoaded, info.AttachedStorage, info.SambaShares, info.FileSharingInventoryLoaded);

                // Advanced Network Configuration is one bounded aggregate
                // read. Keep it on the shared dashboard model so Network
                // Overview, snapshots and health projections all consume the
                // same authoritative observation.
                RouterAdvancedSnapshot advancedSnapshot = RouterAdvancedSnapshot.Unknown;
                try
                {
                    advancedSnapshot = await router.GetRouterAdvancedTelemetryAsync(cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    Debug.WriteLine($"Advanced network telemetry unavailable ({exception.GetType().Name}).");
                }
                _viewModel.AdvancedRouterSnapshot = advancedSnapshot;

                // Router and AdGuard work are independent. Start both groups
                // together, then apply each successful result separately.
                Task wifiTask = RefreshWifiNetworksAsync(router, cancellationToken, routerSession);
                Task dhcpTask = RefreshDhcpAsync(router, cancellationToken, forceConfigurationRefresh: false, routerSession: routerSession);
                Task<NetworkInfo> networkTask = router.GetNetworkInfoAsync();
                Task adGuardTask = RefreshAdGuardAsync(router, cancellationToken, routerSession, resumeGeneration);

                NetworkInfo? network = null;
                Exception? networkFailure = null;
                try
                {
                    network = await networkTask;
                }
                catch (Exception ex)
                {
                    networkFailure = ex;
                }

                // Both independent groups are always observed, even when the
                // router network request fails.
                await Task.WhenAll(wifiTask, dhcpTask, adGuardTask);
                ThrowIfRouterSessionChanged(routerSession);
                ThrowIfResumeGenerationChanged(resumeGeneration);
                if (networkFailure is not null)
                {
                    throw networkFailure;
                }

                Debug.Assert(network is not null);

                cancellationToken.ThrowIfCancellationRequested();
                _viewModel.InternetConnected =
                    network!.Connected;
                if (_viewModel.InternetConnected)
                {
                    StartAutomaticUpdateCheck();
                }

                _viewModel.WanIp =
                    network.WanIp;

                _viewModel.Gateway =
                    network.Gateway;

                _viewModel.ExternalDns =
                    network.ExternalDns;

                _viewModel.RouterLanAddress =
                    network.RouterLanAddress;

                _viewModel.Latency =
                    network.Latency;
                _dataFreshnessService.MarkSuccess(InternetFreshnessSource);

                await _vpnSummaryService.RefreshAsync(cancellationToken);
                ThrowIfRouterSessionChanged(routerSession);
                ThrowIfResumeGenerationChanged(resumeGeneration);
                if (_vpnSummaryService.Current.IsAvailable)
                    _dataFreshnessService.MarkSuccess(VpnFreshnessSource);
                else
                    _dataFreshnessService.MarkUnavailable(VpnFreshnessSource);

                _viewModel.StatusMessage = _viewModel.AdGuardAvailability ==
                    AdGuardAvailabilityState.Available
                        ? "Connected"
                        : "Connected - AdGuard Home unavailable";

                await UpdateRouterConnectivityAsync(isOnline: true);

                _healthSourcesReady = true;
                // History is a best-effort sink. It must never participate in
                // the router refresh success/failure path or replace live state.
                _ = RecordMetricAndReliabilityHistoryAsync();
                EvaluateNetworkHealth();

                _viewModel.RefreshStatusIndicators();

                // Connectivity shares the existing dashboard cadence rather than owning a
                // second timer. Its port probe is performed only while that page is visible.
                if (PageContent.Content is RouterView routerView)
                    await routerView.RefreshVisibleTelemetryAsync();
                ThrowIfRouterSessionChanged(routerSession);
                ThrowIfResumeGenerationChanged(resumeGeneration);

                _viewModel.LastRefresh =
                    "Last refresh: " +
                    DateTime.Now.ToString(
                        "dd MMM yyyy HH:mm:ss");
                _devLog.Write(RouterPilotDevLogCategory.Dashboard, operation,
                    "Refresh.Completed", RouterPilotDevLogLevel.Debug,
                    refreshTiming.ElapsedMilliseconds, "Success");
            }
            catch (OperationCanceledException)
                when (cancellationToken.IsCancellationRequested || !IsCurrentRouterSession(routerSession) || resumeGeneration != Volatile.Read(ref _resumeGeneration))
            {
                ResumeTrace("Dashboard refresh cancelled for lifecycle/recovery generation");
                _devLog.Write(RouterPilotDevLogCategory.Dashboard, operation,
                    "Refresh.Cancelled reason=LifecycleOrGenerationChanged", RouterPilotDevLogLevel.Debug,
                    refreshTiming.ElapsedMilliseconds, "Cancelled");
            }
            catch (SshAuthenticationException)
            {
                await ShowConnectionErrorAsync(
                    "SSH authentication failed.");
            }
            catch (SshConnectionException)
            {
                await ShowConnectionErrorAsync(
                    "Unable to connect to router.");
            }
            catch (Exception ex)
            {
                _devLog.Write(RouterPilotDevLogCategory.Dashboard, operation,
                    $"Refresh.Failed reason={DiagnosticRedactor.FailureCategory(ex)}", RouterPilotDevLogLevel.Warn,
                    refreshTiming.ElapsedMilliseconds, "Failed");
                await ShowConnectionErrorAsync(
                    OperationFailurePolicy.UserMessage(
                        ex,
                        "Dashboard router refresh",
                        "Unable to communicate with the router."),
                    notifyConnectivityChange: !routerCommunicationConfirmed);
            }
            finally
            {
                if (routerManagerGateEntered)
                {
                    _routerManagerUsageGate.Release();
                }

                _refreshInProgress = false;
                _viewModel.IsDashboardRefreshing = false;
                DataFreshnessService_Changed();
                _viewModel.IsInitialising = false;
                lock (_refreshSync)
                {
                    if (ReferenceEquals(_dashboardRefreshCancellation, lifecycleCancellation))
                        _dashboardRefreshCancellation = null;
                }
            }
        }

        private void ScheduleAutomaticMaintenanceChecks(long routerSession)
        {
            if (_initialFirmwareCheckScheduled)
                return;

            _initialFirmwareCheckScheduled = true;
            _automaticMaintenanceChecksCancellation?.Cancel();
            _automaticMaintenanceChecksCancellation?.Dispose();
            var cancellation = _automaticMaintenanceChecksCancellation = new CancellationTokenSource();
            _ = RunAutomaticMaintenanceChecksAsync(routerSession, cancellation.Token);
        }

        private async Task RunAutomaticMaintenanceChecksAsync(long routerSession, CancellationToken cancellationToken)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(20));
                while (!cancellationToken.IsCancellationRequested && IsLoaded &&
                    IsCurrentRouterSession(routerSession) && _viewModel.RouterConnected)
                {
                    await _maintenanceViewModel.CheckFirmwareAutomaticallyAsync();
                    await _maintenanceViewModel.CheckTailscaleAutomaticallyAsync();
                    await _maintenanceViewModel.CheckAdGuardHomeAutomaticallyAsync();
                    await Task.Delay(TimeSpan.FromHours(24), cancellationToken);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
            catch (Exception exception)
            {
                Debug.WriteLine($"Automatic maintenance check failed: {exception.GetType().Name}");
            }
        }

        private async Task RunAutomaticAdGuardUpdateCheckAsync(AdGuardStatus status)
        {
            try
            {
                await _maintenanceViewModel.CheckAdGuardHomeAutomaticallyAsync(status);
            }
            catch (Exception exception)
            {
                Debug.WriteLine($"Automatic AdGuard update check failed: {exception.GetType().Name}");
            }
        }

        private void UpdateFirmwareHealthState()
        {
            FirmwareUpdateCheck cached = _firmwareUpdateService.Current;
            _viewModel.UpdateFirmwarePresentation(cached);
        }

        private async Task RefreshAdGuardAsync(
            RouterManager router,
            CancellationToken cancellationToken,
            long routerSession,
            long resumeGeneration)
        {
            try
            {
                if (_adGuardAvailabilityService.State is AdGuardAvailabilityState.Unavailable or AdGuardAvailabilityState.AuthenticationFailed)
                {
                    _viewModel.AdGuardAvailability = AdGuardAvailabilityState.Connecting;
                    _adGuardAvailabilityService.SetState(AdGuardAvailabilityState.Connecting);
                }
                if (!_adGuardConnectionAttemptLogged)
                {
                    _adGuardConnectionAttemptLogged = true;
                    _devLog.Write(RouterPilotDevLogCategory.AdGuard,
                        "Initial connection verification started using the active router profile.",
                        RouterPilotDevLogLevel.Info);
                }
                ResumeTrace("AdGuard recovery started");
                AdGuardStatus serviceStatus = await router.GetAdGuardStatusAsync(cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                ThrowIfRouterSessionChanged(routerSession);
                ThrowIfResumeGenerationChanged(resumeGeneration);
                ResumeTrace("AdGuard endpoint resolved from active router profile");
                ResumeTrace($"AdGuard service probe completed: {(serviceStatus.IsRunning ? "running" : "not running")}");
                _dataFreshnessService.MarkSuccess(AdGuardFreshnessSource);

                _viewModel.AdGuardRunning = serviceStatus.IsRunning;
                _viewModel.AdGuardVersion = serviceStatus.Version;
                _viewModel.AdGuardProcess = serviceStatus.Process;
                _viewModel.AdGuardService = serviceStatus.ServiceStatus;

                if (!serviceStatus.IsRunning)
                {
                    MarkAdGuardUnavailable(AdGuardAvailabilityState.Unavailable);
                    return;
                }

                Task<AdGuardRefreshResult<AdGuardStatistics>> statisticsTask =
                    CaptureAdGuardResultAsync(router.GetAdGuardStatisticsAsync(cancellationToken), cancellationToken);
                Task<AdGuardRefreshResult<List<QueryLogEntry>>> rankingTask =
                    CaptureAdGuardResultAsync(router.GetQueryLogAsync(cancellationToken: cancellationToken), cancellationToken);
                Task<AdGuardRefreshResult<AdGuardProtectionStatus>> protectionTask =
                    CaptureAdGuardResultAsync(router.GetAdGuardProtectionStatusAsync(cancellationToken), cancellationToken);

                await Task.WhenAll(statisticsTask, rankingTask, protectionTask);
                cancellationToken.ThrowIfCancellationRequested();
                ThrowIfRouterSessionChanged(routerSession);
                ThrowIfResumeGenerationChanged(resumeGeneration);

                AdGuardRefreshResult<AdGuardStatistics> statistics = await statisticsTask;
                AdGuardRefreshResult<List<QueryLogEntry>> rankings = await rankingTask;
                AdGuardRefreshResult<AdGuardProtectionStatus> protection = await protectionTask;

                if (protection.Value is { } protectionStatus)
                {
                    ThrowIfResumeGenerationChanged(resumeGeneration);
                    await _protectionNotificationTracker.ProcessProtectionStateAsync(
                        protectionStatus.IsEnabled,
                        ProtectionStateSource.Refresh);
                    cancellationToken.ThrowIfCancellationRequested();
                    _viewModel.AdGuardProtectionEnabled = protectionStatus.IsEnabled;
                    _viewModel.AdGuardProtectionPaused = protectionStatus.IsPaused;
                    _viewModel.AdGuardProtectionStatusKnown = true;
                    _viewModel.AdGuardProtectionRemaining = protectionStatus.IsPaused
                        ? FormatProtectionRemaining(protectionStatus.RemainingPause)
                        : string.Empty;
                }

                if (statistics.Value is { } statisticsValue)
                {
                    ThrowIfResumeGenerationChanged(resumeGeneration);
                    _viewModel.UpdateAdGuardStatistics(statisticsValue);
                    _viewModel.AdGuardQueries = statisticsValue.TotalQueries < 0
                        ? "-"
                        : statisticsValue.TotalQueries.ToString("N0");
                    _viewModel.AdGuardBlocked = statisticsValue.BlockedQueries < 0
                        ? "-"
                        : statisticsValue.BlockedQueries.ToString("N0");
                    _viewModel.AdGuardBlockRate = statisticsValue.TotalQueries < 0 ||
                                                  statisticsValue.BlockedQueries < 0
                        ? "-"
                        : statisticsValue.BlockPercentage.ToString("0.0") + "%";
                }

                if (rankings.Value is { } rankingEntries)
                {
                    ThrowIfResumeGenerationChanged(resumeGeneration);
                    _viewModel.UpdateRankingsFromQueryLog(rankingEntries, onlyWhenEmpty: false);
                }

                Exception? failure = protection.Error ?? statistics.Error ?? rankings.Error;
                if (failure is null)
                {
                    ThrowIfResumeGenerationChanged(resumeGeneration);
                    AdGuardAvailabilityState previousState = _adGuardAvailabilityService.State;
                    _viewModel.AdGuardAvailability = AdGuardAvailabilityState.Available;
                    _adGuardAvailabilityService.SetState(AdGuardAvailabilityState.Available);
                    _ = RunAutomaticAdGuardUpdateCheckAsync(serviceStatus);
                    if (previousState != AdGuardAvailabilityState.Available)
                    {
                        _adGuardUnavailableLogged = false;
                        _adGuardAuthenticationFailureLogged = false;
                        _devLog.Write(RouterPilotDevLogCategory.AdGuard,
                            "Authenticated connection verified; statistics, query log and protection probes succeeded.",
                            RouterPilotDevLogLevel.Info);
                        _ = _timelineService.AddAsync(new TimelineEvent
                        {
                            Category = TimelineCategory.AdGuard,
                            EventType = TimelineEventType.AdGuardConnected,
                            Title = "AdGuard Home connected",
                            Message = "AdGuard Home authentication and service checks succeeded.",
                            Severity = TimelineSeverity.Success,
                            Source = "AdGuard Home",
                        });
                    }
                    ResumeTrace("AdGuard API probes succeeded; canonical state Available");
                    ResolveInitialAdGuardHealthPreference();
                    if (_adGuardMaintenanceStateService.State == AdGuardMaintenanceState.Failed)
                    {
                        _adGuardMaintenanceStateService.CompleteRestart();
                    }
                    return;
                }

                MarkAdGuardUnavailable(ClassifyAdGuardFailure(failure));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested || !IsCurrentRouterSession(routerSession) || resumeGeneration != Volatile.Read(ref _resumeGeneration))
            {
                throw;
            }
            catch (Exception ex)
            {
                ResumeTrace($"AdGuard recovery failed ({ClassifyAdGuardFailure(ex)}; {ex.GetType().Name})");
                _dataFreshnessService.MarkUnavailable(AdGuardFreshnessSource);
                MarkAdGuardUnavailable(ClassifyAdGuardFailure(ex));
            }
        }

        private void MarkAdGuardUnavailable(AdGuardAvailabilityState state)
        {
            AdGuardAvailabilityState previousState = _adGuardAvailabilityService.State;
            ResumeTrace($"AdGuard canonical state changed to {state}");
            _viewModel.AdGuardAvailability = state;
            _adGuardAvailabilityService.SetState(state);
            _viewModel.AdGuardRunning = false;
            if (state == AdGuardAvailabilityState.AuthenticationFailed && !_adGuardAuthenticationFailureLogged)
            {
                _adGuardAuthenticationFailureLogged = true;
                _devLog.Write(RouterPilotDevLogCategory.AdGuard,
                    "Connection verification failed: authentication rejected. Automatic retries stopped to avoid resubmitting rejected credentials.",
                    RouterPilotDevLogLevel.Warn);
            }
            else if (state == AdGuardAvailabilityState.Unavailable && !_adGuardUnavailableLogged)
            {
                _adGuardUnavailableLogged = true;
                _devLog.Write(RouterPilotDevLogCategory.AdGuard,
                    "Connection verification failed: AdGuard Home is temporarily unavailable.",
                    RouterPilotDevLogLevel.Debug);
            }
            if (previousState == AdGuardAvailabilityState.Available)
            {
                _ = _timelineService.AddAsync(new TimelineEvent
                {
                    Category = TimelineCategory.AdGuard,
                    EventType = TimelineEventType.AdGuardDisconnected,
                    Title = "AdGuard Home became unavailable",
                    Message = "The latest authenticated connection check did not succeed.",
                    Severity = TimelineSeverity.Warning,
                    Source = "AdGuard Home"
                });
            }
            if (AdGuardConnectionRecoveryPolicy.ShouldRetry(state))
                StartAdGuardRecovery(Volatile.Read(ref _resumeGeneration));
        }

        private void StartAdGuardRecovery(long resumeGeneration)
        {
            if (!AdGuardConnectionRecoveryPolicy.ShouldRetry(_adGuardAvailabilityService.State) ||
                !_viewModel.RouterConnected ||
                Volatile.Read(ref _resumeRecoveryActive) != 0)
                return;

            lock (_adGuardRecoverySync)
            {
                if (_adGuardRecoveryTask is { IsCompleted: false })
                    return;

                _adGuardRecoveryCancellation?.Dispose();
                _adGuardRecoveryCancellation = new CancellationTokenSource();
                long routerSession = _activeRouter.Version;
                _adGuardRecoveryTask = RecoverAdGuardConnectionAsync(
                    routerSession,
                    resumeGeneration,
                    _adGuardRecoveryCancellation.Token);
            }
        }

        private async Task RecoverAdGuardConnectionAsync(
            long routerSession,
            long resumeGeneration,
            CancellationToken cancellationToken)
        {
            try
            {
                _devLog.Write(RouterPilotDevLogCategory.AdGuard,
                    "Transient connection recovery scheduled with bounded backoff.",
                    RouterPilotDevLogLevel.Info);

                bool recovered = await AdGuardConnectionRecoveryPolicy.RunAsync(async (attempt, token) =>
                {
                    if (token.IsCancellationRequested ||
                        !IsCurrentRouterSession(routerSession) ||
                        resumeGeneration != Volatile.Read(ref _resumeGeneration) ||
                        !IsLoaded)
                        return AdGuardConnectionRecoveryPolicy.AttemptResult.Stop;

                    if (!AdGuardConnectionRecoveryPolicy.ShouldRetry(_adGuardAvailabilityService.State))
                        return AdGuardConnectionRecoveryPolicy.AttemptResult.Stop;

                    _devLog.Write(RouterPilotDevLogCategory.AdGuard,
                        $"Transient connection recovery attempt {attempt}/{AdGuardConnectionRecoveryPolicy.Delays.Count}.",
                        RouterPilotDevLogLevel.Debug);
                    _routerManagerProvider.Invalidate();
                    bool executed = await _refreshCoordinator.RunWhenAvailableAsync(
                        DashboardRefreshTask,
                        token);

                    if (_adGuardAvailabilityService.State == AdGuardAvailabilityState.Available)
                    {
                        _devLog.Write(RouterPilotDevLogCategory.AdGuard,
                            $"Automatic connection recovery succeeded on attempt {attempt}.",
                            RouterPilotDevLogLevel.Info);
                        return AdGuardConnectionRecoveryPolicy.AttemptResult.Recovered;
                    }

                    if (!executed && token.IsCancellationRequested)
                        return AdGuardConnectionRecoveryPolicy.AttemptResult.Stop;
                    if (_adGuardAvailabilityService.State == AdGuardAvailabilityState.AuthenticationFailed ||
                        _adGuardAvailabilityService.State == AdGuardAvailabilityState.NotConfigured)
                        return AdGuardConnectionRecoveryPolicy.AttemptResult.Stop;
                    return AdGuardConnectionRecoveryPolicy.AttemptResult.Retry;
                }, cancellationToken);

                if (!recovered && !cancellationToken.IsCancellationRequested)
                    _devLog.Write(RouterPilotDevLogCategory.AdGuard,
                        "Bounded automatic recovery attempts ended; the regular dashboard refresh will continue to monitor AdGuard Home.",
                        RouterPilotDevLogLevel.Warn);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                _devLog.Write(RouterPilotDevLogCategory.AdGuard,
                    "Automatic connection recovery cancelled because the router context or application lifecycle changed.",
                    RouterPilotDevLogLevel.Debug);
            }
            catch (Exception exception)
            {
                _devLog.Write(RouterPilotDevLogCategory.AdGuard,
                    $"Automatic connection recovery stopped ({DiagnosticRedactor.FailureCategory(exception)}).",
                    RouterPilotDevLogLevel.Warn);
            }
            finally
            {
                lock (_adGuardRecoverySync)
                {
                    if (_adGuardRecoveryCancellation?.Token == cancellationToken)
                    {
                        _adGuardRecoveryCancellation.Dispose();
                        _adGuardRecoveryCancellation = null;
                        _adGuardRecoveryTask = null;
                    }
                }
            }
        }

        private Task CancelAdGuardRecoveryAsync()
        {
            Task? recovery;
            lock (_adGuardRecoverySync)
            {
                _adGuardRecoveryCancellation?.Cancel();
                recovery = _adGuardRecoveryTask;
            }
            return recovery ?? Task.CompletedTask;
        }

        private void RouterSwitchCoordinator_Switched(object? sender, RouterProfile profile)
        {
            _passLockLifecycle.RouterContextChanged();
            _ = CancelAdGuardRecoveryAsync();
            CancelStaleWarningDebounce();
            // Switches may originate from a modal saved-router window. Marshal
            // the UI reset, then wait for any old dashboard operation to leave
            // its usage gate before starting the normal one-shot refresh path.
            _ = Dispatcher.InvokeAsync(async () =>
            {
                _viewModel.NotifyActiveRouterProfileChanged();
                _viewModel.HeaderRouterConnecting = _viewModel.HasActiveRouterProfile;
                try
                {
                    _firmwareUpdateService.ResetForRouterSession();
                    UpdateFirmwareHealthState();
                    _viewModel.ClearMapSelection();
                    _viewModel.ClearWifiRadiosForRouterSwitch();
                    _viewModel.WifiRefreshError = string.Empty;
                    _healthSourcesReady = false;
                    _initialFirmwareCheckScheduled = false;
                    await ShowConnectionErrorAsync("Connecting to the selected router...", notifyConnectivityChange: false, clearPreviousData: true);
                    await _routerManagerUsageGate.WaitAsync();
                    _routerManagerUsageGate.Release();
                    await _refreshCoordinator.RunNowAsync(DashboardRefreshTask);
                    if (_viewModel.RouterConnected && _viewModel.HasActiveRouterProfile)
                    {
                        DevelopmentCrashDiagnostics.Write("Dashboard.ApplicationsPreload.Scheduled", "reason=router-profile-connected");
                        _ = _dataStatistics.PreloadApplicationDataAsync();
                    }
                }
                finally
                {
                    _viewModel.HeaderRouterConnecting = false;
                }
            });
        }

        private void CancelStaleWarningDebounce()
        {
            CancellationTokenSource? debounce = _staleWarningDebounce;
            _staleWarningDebounce = null;
            _staleWarningVisible = false;
            if (debounce is null) return;
            debounce.Cancel();
            debounce.Dispose();
        }

        private bool IsCurrentRouterSession(long routerSession) => _activeRouter.Version == routerSession;

        private void ThrowIfRouterSessionChanged(long routerSession)
        {
            if (!IsCurrentRouterSession(routerSession)) throw new OperationCanceledException("Router session changed.");
        }

        private void StartAutomaticUpdateCheck()
        {
            if (_automaticUpdateCheckStarted)
            {
                return;
            }

            _automaticUpdateCheckStarted = true;
            _ = CheckForUpdatesAutomaticallyAsync();
        }

        private async Task CheckForUpdatesAutomaticallyAsync()
        {
            try
            {
                await _updateService.CheckForUpdatesAsync(manual: false);
            }
            catch (Exception exception)
            {
                // Automatic update checks are intentionally silent on failure.
                Debug.WriteLine($"Automatic update check failed: {exception.GetType().Name}");
            }
        }

        private void ResolveInitialAdGuardHealthPreference()
        {
            AppSettings settings = _settingsService.Load();
            if (settings.IncludeAdGuardHomeInRouterHealth is not null)
            {
                return;
            }

            // Leave the default unset/off until a real, successful AdGuard
            // status proves that it is in use. A transient outage must not
            // become a persisted user preference to exclude it.
            settings.IncludeAdGuardHomeInRouterHealth = true;
            _settingsService.Save(settings);
            _viewModel.IncludeAdGuardHomeInRouterHealth = true;
        }

        private static AdGuardAvailabilityState ClassifyAdGuardFailure(Exception exception)
        {
            if (exception is AdGuardAuthenticationException or GLInetAuthenticationException)
                return AdGuardAvailabilityState.AuthenticationFailed;

            string message = exception.Message;
            return message.Contains("401", StringComparison.OrdinalIgnoreCase) ||
                   message.Contains("403", StringComparison.OrdinalIgnoreCase) ||
                   message.Contains("auth", StringComparison.OrdinalIgnoreCase)
                ? AdGuardAvailabilityState.AuthenticationFailed
                : AdGuardAvailabilityState.Unavailable;
        }

        private static async Task<AdGuardRefreshResult<T>> CaptureAdGuardResultAsync<T>(
            Task<T> task,
            CancellationToken cancellationToken)
        {
            try
            {
                T value = await task;
                cancellationToken.ThrowIfCancellationRequested();
                return new AdGuardRefreshResult<T>(value, null);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                return new AdGuardRefreshResult<T>(default, ex);
            }
        }

        private sealed record AdGuardRefreshResult<T>(T? Value, Exception? Error);

        private async Task RefreshWifiNetworksAsync(
            RouterManager router,
            CancellationToken cancellationToken,
            long routerSession)
        {
            try
            {
                Debug.WriteLine(
                    $"[WiFiRefresh] started manager={router.GetHashCode():X8} " +
                    $"provider={_routerManagerProvider.GetType().Name}");

                List<WifiRadioInfo> wifiRadios =
                    await router.GetWifiRadiosAsync();

                cancellationToken.ThrowIfCancellationRequested();
                ThrowIfRouterSessionChanged(routerSession);
                if (wifiRadios.Count == 0)
                {
                    // An empty discovery result is not an authoritative empty
                    // configuration.  Keep the last successful snapshot.
                    _viewModel.WifiRefreshError =
                        "Wi-Fi discovery returned no interfaces; showing the last successful network data.";
                    Debug.WriteLine(
                        "[WiFiRefresh] failed category=no-interfaces");
                    return;
                }

                Debug.Assert(wifiRadios.Count > 0);
                _viewModel.UpdateWifiRadios(wifiRadios);
                SeedClientInventoryFromWifi(wifiRadios, _activeRouter.CurrentProfileId, routerSession);
                _dataFreshnessService.MarkSuccess(WifiFreshnessSource);
                _viewModel.WifiRefreshError = string.Empty;
                Debug.WriteLine(
                    $"[WiFiRefresh] completed records={wifiRadios.Count} " +
                    $"clients={wifiRadios.Sum(network => network.ClientCount)}");
            }
            catch (OperationCanceledException)
                when (cancellationToken.IsCancellationRequested || !IsCurrentRouterSession(routerSession))
            {
                throw;
            }
            catch (Exception ex)
            {
                _dataFreshnessService.MarkUnavailable(WifiFreshnessSource);
                // Preserve the last successful snapshot during transient
                // firmware, interface or SSH failures.
                string category = ex switch
                {
                    SshAuthenticationException => "authentication",
                    SshConnectionException => "connectivity",
                    FormatException => "parsing",
                    _ => "discovery"
                };
                _viewModel.WifiRefreshError =
                    $"Wi-Fi refresh failed ({category}); showing the last successful network data.";
                Debug.WriteLine(
                    $"[WiFiRefresh] failed category={category}");
            }
        }

        private async Task RefreshNetworkTrafficAsync(
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!IsVisible ||
                _trafficRefreshInProgress)
            {
                return;
            }

            _trafficRefreshInProgress = true;
            bool routerManagerGateEntered = false;
            _dataFreshnessService.Configure(TrafficFreshnessSource, TimeSpan.FromSeconds(2));
            _dataFreshnessService.MarkAttempt(TrafficFreshnessSource);

            try
            {
                await _routerManagerUsageGate.WaitAsync(cancellationToken);
                routerManagerGateEntered = true;

                AppSettings settings = _settingsService.Load();

                if (string.IsNullOrWhiteSpace(settings.RouterHost) ||
                    string.IsNullOrWhiteSpace(settings.Username))
                {
                    return;
                }

                RouterManager router =
                    await _routerManagerProvider.GetRouterManagerAsync(
                        cancellationToken);

                NetworkTrafficSnapshot snapshot =
                    await router.GetNetworkTrafficSnapshotAsync();

                cancellationToken.ThrowIfCancellationRequested();
                if (!IsVisible)
                {
                    return;
                }

                UpdateNetworkTraffic(snapshot);
                _dataFreshnessService.MarkSuccess(TrafficFreshnessSource);
            }
            catch (OperationCanceledException)
                when (cancellationToken.IsCancellationRequested)
            {
            }
            catch
            {
                _dataFreshnessService.MarkUnavailable(TrafficFreshnessSource);
                // The main refresh reports connection errors. A missed live
                // traffic sample should not clear the rest of the dashboard.
            }
            finally
            {
                if (routerManagerGateEntered)
                {
                    _routerManagerUsageGate.Release();
                }

                _trafficRefreshInProgress = false;
            }
        }

        private static async Task ObserveTaskAsync(Task task)
        {
            try
            {
                await task;
            }
            catch
            {
                // The original exception is rethrown by the caller.
            }
        }

        private void ResetTrafficStatistics()
        {
            _trafficAccumulator.Reset();
        }

        private static void SeedClientInventoryFromWifi(
            IEnumerable<WifiRadioInfo> radios,
            string routerProfileId,
            long contextVersion)
        {
            var observedClients = radios.SelectMany(radio => radio.Clients.Select(client => new
            {
                Client = client,
                Ssid = WifiClientInfo.Useful(client.Ssid) ? client.Ssid : radio.Ssid,
                Band = WifiClientInfo.Useful(client.Band) ? client.Band : radio.Band,
                Interface = WifiClientInfo.Useful(client.Interface) ? client.Interface : radio.Interface
            }))
            .Where(item => ClientIdentity.IsMacKey(item.Client.MacAddress))
            .Select(item => new ClientInfo
            {
                Name = WifiClientInfo.Useful(item.Client.Name) ? item.Client.Name : "Unknown device",
                RouterName = WifiClientInfo.Useful(item.Client.Name) ? item.Client.Name : "Unknown device",
                MacAddress = item.Client.MacAddress,
                IpAddress = item.Client.IpAddress,
                ConnectionType = item.Band,
                WifiNetwork = item.Ssid,
                SignalStrength = item.Client.Signal,
                LiveInterface = item.Interface,
                AdGuardDataAvailability = AdGuardAvailabilityState.Unavailable,
                QueryLogAvailable = false
            });

            ((App)Application.Current).Services
                .GetRequiredService<ClientInventoryState>()
                .AddMissing(observedClients, routerProfileId, contextVersion);
        }

        private void UpdateNetworkTraffic(
            NetworkTrafficSnapshot snapshot)
        {
            // Data Statistics is a lazy tab, but its session card represents
            // observations made by the application as a whole.  Feed the
            // existing dashboard traffic stream into that shared accumulator;
            // this avoids a second poller and keeps the card live in-session.
            _dataStatistics.ObserveTrafficSnapshot(snapshot);

            NetworkTrafficSample? traffic = _trafficAccumulator.Add(new NetworkTrafficObservation(
                snapshot.ReceivedBytes,
                snapshot.TransmittedBytes,
                snapshot.CapturedAtUtc));
            if (traffic is null)
            {
                return;
            }

            _viewModel.UpdateNetworkTraffic(
                traffic.Value.DownloadMbps,
                traffic.Value.UploadMbps,
                traffic.Value.PeakDownloadMbps,
                traffic.Value.PeakUploadMbps,
                traffic.Value.AverageDownloadMbps,
                traffic.Value.AverageUploadMbps,
                snapshot.InterfaceName,
                snapshot.CapturedAtUtc);
            _metricHistoryService.RecordMetric(MetricKind.WanDownloadMbps, traffic.Value.DownloadMbps, snapshot.CapturedAtUtc);
            _metricHistoryService.RecordMetric(MetricKind.WanUploadMbps, traffic.Value.UploadMbps, snapshot.CapturedAtUtc);
        }

        public async Task RefreshNowAsync()
        {
            await _refreshCoordinator.RunNowAsync(DashboardRefreshTask);
            if (_viewModel.InternetConnected)
            {
                await RefreshPublicIpAsync(forceRefresh: true, CancellationToken.None);
            }
        }

        public Task RefreshAfterSettingsSavedAsync() =>
            _refreshCoordinator.RunWhenAvailableAsync(DashboardRefreshTask);

        private void DashboardWindow_StateChanged(
            object? sender,
            EventArgs e)
        {
            if (WindowState == WindowState.Minimized &&
                Application.Current is App app)
            {
                Dispatcher.BeginInvoke(
                    new Action(app.HideDashboard));
            }
        }

        private async void DashboardWindow_IsVisibleChanged(
            object sender,
            DependencyPropertyChangedEventArgs e)
        {
            try
            {
                if (IsVisible)
                {
                    _trafficAccumulator.ResetBaseline();

                    if (IsLoaded)
                    {
                        await _refreshCoordinator.SetEnabledAsync(
                            TrafficRefreshTask,
                            true);
                    }

                    return;
                }

                await _refreshCoordinator.SetEnabledAsync(
                    TrafficRefreshTask,
                    false);
            }
            catch (ObjectDisposedException)
            {
                // Visibility can change after shutdown has disposed the refresh
                // coordinator. An async event handler must not crash the app.
            }
        }

        /// <summary>Performs one user-requested DHCP refresh without scheduling work.</summary>
        public async Task<bool> RefreshDhcpStateAsync(bool forceConfigurationRefresh, CancellationToken cancellationToken = default)
        {
            DataFreshnessInfo freshness = _dataFreshnessService.Get(DhcpFreshnessSource);
            if (!forceConfigurationRefresh && freshness.LastSuccessUtc is { } lastSuccess && DateTimeOffset.UtcNow - lastSuccess <= PortForwardDhcpFreshnessWindow)
                return true;

            RouterManager router = await _routerManagerProvider.GetRouterManagerAsync(cancellationToken);
            return await RefreshDhcpAsync(router, cancellationToken, forceConfigurationRefresh: true);
        }

        private async Task<bool> RefreshDhcpAsync(
            RouterManager router,
            CancellationToken cancellationToken,
            bool forceConfigurationRefresh = false,
            long routerSession = -1)
        {
            try
            {
                DhcpSnapshot snapshot = await router.GetDhcpSnapshotAsync(forceConfigurationRefresh);
                cancellationToken.ThrowIfCancellationRequested();
                if (routerSession >= 0) ThrowIfRouterSessionChanged(routerSession);
                _viewModel.UpdateDhcpSnapshot(snapshot, _clientProfileService.Load());
                _dataFreshnessService.MarkSuccess(DhcpFreshnessSource);
                return true;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException) when (routerSession >= 0 && !IsCurrentRouterSession(routerSession))
            {
                return false;
            }
            catch (Exception ex)
            {
                _dataFreshnessService.MarkUnavailable(DhcpFreshnessSource);
                Debug.WriteLine($"[DhcpRefresh] failed category={ex.GetType().Name}");
                return false;
            }
        }

        protected override void OnClosing(
            CancelEventArgs e)
        {
            if (Application.Current is App app &&
                !app.IsExitRequested)
            {
                e.Cancel = true;
                app.HideDashboard();
                return;
            }

            base.OnClosing(e);
        }

        private static string FormatProtectionRemaining(
            TimeSpan duration)
        {
            if (duration <= TimeSpan.Zero)
            {
                return "Less than a minute remaining";
            }

            if (duration.TotalDays >= 1)
            {
                return $"{(int)duration.TotalDays}d {duration.Hours}h {duration.Minutes}m remaining";
            }

            if (duration.TotalHours >= 1)
            {
                return $"{(int)duration.TotalHours}h {duration.Minutes}m remaining";
            }

            return $"{Math.Max(1, duration.Minutes)}m remaining";
        }

        private async Task ShowConnectionErrorAsync(
            string message,
            bool notifyConnectivityChange = true,
            bool clearPreviousData = false)
        {
            // A failed dashboard refresh cannot leave a first-sample baseline
            // labelled Pending indefinitely. Keep a prior measurement as
            // stale, or show unavailable when no measurement has succeeded.
            _viewModel.ResolvePendingCpuTelemetryAfterRefreshFailure();

            foreach (string source in new[] { RouterFreshnessSource, InternetFreshnessSource, WifiFreshnessSource, DhcpFreshnessSource, AdGuardFreshnessSource, VpnFreshnessSource })
                _dataFreshnessService.MarkUnavailable(source);
            bool hasPreviousRouterSample = _dataFreshnessService.Get(RouterFreshnessSource).LastSuccessUtc is not null;
            if (hasPreviousRouterSample && !clearPreviousData)
            {
                _viewModel.StatusMessage = $"Refresh failed: {message} Showing the last successful data.";
                _dataFreshnessService.Refresh();
                EvaluateNetworkHealth();
                return;
            }
            if (notifyConnectivityChange)
                await UpdateRouterConnectivityAsync(isOnline: false);

            _viewModel.RouterConnected =
                false;

            _viewModel.InternetConnected =
                false;

            _viewModel.AdGuardRunning =
                false;

            _viewModel.ClearAdGuardStatistics();

            _viewModel.RouterModel =
                "Connection Failed";

            _viewModel.Hostname =
                "-";

            _viewModel.FirmwareVersion =
                "-";

            _viewModel.RouterFirmwareVersion =
                "-";

            _viewModel.RouterKernelVersion =
                "-";

            _viewModel.RouterArchitecture =
                "-";

            _viewModel.AdvancedRouterSnapshot = RouterAdvancedSnapshot.Unknown;

            _viewModel.Uptime =
                "-";

            _viewModel.TemperatureCelsius =
                null;

            _viewModel.LoadAverage =
                "-";

            _viewModel.CpuUsage =
                "-";

            _viewModel.CpuUtilisationPending =
                false;

            _viewModel.CpuUtilisationStale =
                false;

            _viewModel.ClearMemoryTelemetry();

            _viewModel.UpdateStorageUsage(
                null);
            _viewModel.UpdateExternalStorage(null, false);

            _viewModel.AdGuardVersion =
                "-";

            _viewModel.AdGuardProcess =
                "-";

            _viewModel.AdGuardService =
                "-";

            _viewModel.AdGuardQueries =
                "-";

            _viewModel.AdGuardBlocked =
                "-";

            _viewModel.AdGuardBlockRate =
                "-";

            _viewModel.WanIp =
                "-";

            _viewModel.Gateway =
                "-";

            _viewModel.ExternalDns =
                "-";

            _viewModel.RouterLanAddress =
                "-";

            _viewModel.Latency =
                "-";

            ResetTrafficStatistics();
            _viewModel.ClearNetworkTraffic();
            _vpnSummaryService.MarkUnavailable();

            _viewModel.StatusMessage =
                message;

            _viewModel.RefreshStatusIndicators();

            _viewModel.LastRefresh =
                "Last refresh: " +
                DateTime.Now.ToString(
                    "dd MMM yyyy HH:mm:ss");
        }

        private async Task UpdateRouterConnectivityAsync(bool isOnline)
        {
            if (_routerOnline == isOnline)
                return;

            _routerOnline = isOnline;

            if (!isOnline && _healthSourcesReady)
            {
                _viewModel.RouterConnected = false;
                EvaluateNetworkHealth();
            }

            await _notificationService.AddAsync(new AppNotification
            {
                Title = isOnline
                    ? "Router Online"
                    : "Router Offline",
                Message = isOnline
                    ? "Connection to the router has been restored."
                    : "Unable to communicate with the configured router.",
                Severity = isOnline
                    ? NotificationSeverity.Success
                    : NotificationSeverity.Error,
                Category = NotificationCategory.Router,
                EventType = isOnline
                    ? NotificationEventType.RouterRestored
                    : NotificationEventType.RouterOffline,
                DeduplicationKey = isOnline
                    ? "RouterOnline"
                    : "RouterOffline"
            });

            if (isOnline && _viewModel.InternetConnected)
            {
                _ = RefreshPublicIpAsync(forceRefresh: true, CancellationToken.None);
            }
        }

        public async Task PrepareForShutdownAsync()
        {
            Interlocked.Exchange(ref _resumeRecoveryActive, 0);
            _resumeRecoveryCancellation?.Cancel();
            Task adGuardRecovery = CancelAdGuardRecoveryAsync();
            lock (_refreshSync)
            {
                _dashboardRefreshCancellation?.Cancel();
            }
            try { await adGuardRecovery; }
            catch { /* Recovery is best-effort during shutdown. */ }
            await _refreshCoordinator.DisposeAsync();
        }

        private async void Refresh_Click(
            object sender,
            RoutedEventArgs e)
        {
            if (Volatile.Read(ref _resumeRecoveryActive) != 0)
            {
                ResumeTrace("Manual Refresh nudged active resume recovery");
                try
                {
                    _resumeRecoverySignal.Release();
                }
                catch (SemaphoreFullException)
                {
                }
                catch (ObjectDisposedException)
                {
                }
            }
            _routerManagerProvider.Invalidate();
            ResumeTrace("Manual Refresh invalidated transient router/AdGuard state");
            await _refreshCoordinator.RunNowAsync(
                DashboardRefreshTask);
        }

        private void Overview_Click(
            object sender,
            RoutedEventArgs e)
        {
            SetProtectedArea(null);
            PageContent.Content = CreateOverviewView();

            SelectNavigationButton(
                OverviewButton);
        }

        private OverviewView CreateOverviewView() => new(
            _maintenanceViewModel,
            _viewModel,
            RefreshNowAsync);

        public void NavigateToHealthTarget(string? target)
        {
            switch (target?.Trim().ToLowerInvariant())
            {
                case "overview":
                    Overview_Click(this, new RoutedEventArgs());
                    break;

                case "clients":
                    ShowClients();
                    break;

                case "protection":
                    Protection_Click(this, new RoutedEventArgs());
                    break;

                case "analytics":
                    Analytics_Click(this, new RoutedEventArgs());
                    break;

                case "timeline":
                    Timeline_Click(this, new RoutedEventArgs());
                    break;

                case "network-health":
                    Overview_Click(this, new RoutedEventArgs());
                    break;

                case "notifications":
                    Notification_Click(this, new RoutedEventArgs());
                    break;

                case "maintenance-firmware":
                    NavigateToMaintenanceFirmware();
                    break;

                case "router-firmware":
                    NavigateToRouterFirmware();
                    break;

                case "router":
                    Router_Click(this, new RoutedEventArgs());
                    break;

                case "vpn":
                    Vpn_Click(this, new RoutedEventArgs());
                    break;

                case "wifi":
                case "dhcp":
                    NavigateToNetworkSection(target);
                    break;

                case "port-forward":
                    NavigateToNetworkSection("port-forward");
                    break;

                case "health":
                    Overview_Click(this, new RoutedEventArgs());
                    break;

                case "network":
                default:
                    // Preserve the established safe destination for unknown
                    // legacy targets without misrouting recognised targets.
                    Network_Click(this, new RoutedEventArgs());
                    break;
            }
        }

        public void NavigateToProtectionQueryLog(string? domain = null, string? clientAddress = null)
        {
            SetProtectedArea(null);
            ProtectionView view = _protectionView ??= new ProtectionView((area, name) => EnsurePassLockForArea(area, name, navigateToOverviewOnCancel: false));
            view.NavigateToQueryLog(domain, clientAddress);
            PageContent.Content = view;
            SelectNavigationButton(ProtectionButton);
        }

        public bool NavigateToNetworkSection(string section)
        {
            bool returningToCachedPortForwardTab = section == "network" &&
                _networkView?.IsPortForwardingTabSelected == true;
            if (section == "wireless-networks" && !EnsurePassLock(PassLockArea.WirelessNetworks, "Wireless Networks")) return false;
            if ((section == "port-forward" || returningToCachedPortForwardTab) &&
                !EnsurePassLock(PassLockArea.PortForwarding, "Port Forwarding")) return false;
            PassLockArea? destinationArea = section == "wireless-networks"
                ? PassLockArea.WirelessNetworks
                : (section == "port-forward" || returningToCachedPortForwardTab) &&
                  _passLock.IsAreaProtected(PassLockArea.PortForwarding)
                    ? PassLockArea.PortForwarding
                    : null;
            SetProtectedArea(destinationArea);
            NetworkView network = _networkView ??= new NetworkView();
            PageContent.Content = network;
            bool wifiDestination = section is "wifi" or "wireless-networks" or "radios";
            SelectNavigationButton(wifiDestination ? WifiButton : NetworkButton);
            network.NavigateToSection(section);
            return true;
        }

        public void NavigateToRouterOverview() => Router_Click(this, new RoutedEventArgs());

        public void NavigateToRouterSection(RouterSystemSection section)
        {
            SetProtectedArea(null);
            RouterView router = PageContent.Content as RouterView ?? new RouterView(
                (area, name) => EnsurePassLockForArea(area, name, navigateToOverviewOnCancel: false));
            PageContent.Content = router;
            SelectNavigationButton(RouterButton);
            router.NavigateToSection(section);
        }

        public void NavigateToRouterLogs()
        {
            SetProtectedArea(null);
            RouterView router = PageContent.Content as RouterView ?? new RouterView((area, name) => EnsurePassLockForArea(area, name, navigateToOverviewOnCancel: false));
            PageContent.Content = router;
            SelectNavigationButton(RouterButton);
            router.NavigateToLogs();
        }

        public void NavigateToRouterFirmware()
        {
            SetProtectedArea(null);
            RouterView router = PageContent.Content as RouterView ?? new RouterView((area, name) => EnsurePassLockForArea(area, name, navigateToOverviewOnCancel: false));
            PageContent.Content = router;
            SelectNavigationButton(RouterButton);
            router.NavigateToFirmware();
        }

        internal Task RefreshForFirmwareLifecycleAsync() => RefreshNowAsync();

        private void NavigateToMaintenanceFirmware()
        {
            NavigateToRouterFirmware();
        }

        public void NavigateToMaintenanceTab(MaintenanceTab tab)
        {
            SetProtectedArea(null);
            RouterView router = PageContent.Content as RouterView ?? new RouterView(
                (area, name) => EnsurePassLockForArea(area, name, navigateToOverviewOnCancel: false));
            PageContent.Content = router;
            SelectNavigationButton(RouterButton);
            router.NavigateToMaintenance();
        }

        public void NavigateToGlobalSearchResult(GlobalSearchResult result)
        {
            switch (result.NavigationTarget)
            {
                case "overview": Overview_Click(this, new RoutedEventArgs()); break;
                case "router": Router_Click(this, new RoutedEventArgs()); break;
                case "router-connectivity": NavigateToRouterSection(RouterSystemSection.Connectivity); break;
                case "router-internet-dns": NavigateToRouterSection(RouterSystemSection.InternetAndDns); break;
                case "router-system": NavigateToRouterSection(RouterSystemSection.System); break;
                case "router-packages":
                    {
                        RouterView router = PageContent.Content as RouterView ?? new RouterView((area, name) => EnsurePassLockForArea(area, name, navigateToOverviewOnCancel: false));
                        PageContent.Content = router;
                        SelectNavigationButton(RouterButton);
                        router.NavigateToPackages();
                        break;
                    }
                case "clients":
                    if (string.Equals(result.Category, "Client", StringComparison.OrdinalIgnoreCase))
                    {
                        OpenGlobalSearchClientDetails(result);
                    }
                    else
                    {
                        Clients_Click(this, new RoutedEventArgs());
                    }
                    break;
                case "known-device":
                    var profile = new ClientProfileService().Load().GetValueOrDefault(result.EntityId);
                    if (profile is not null)
                    {
                        var known = new KnownDeviceInfo { Profile = profile };
                        OpenClientDetailsForResolvedClient(known.ToClientInfo(), allowLiveRefresh: false);
                    }
                    else ShowKnownDevices();
                    break;
                case "protection": Protection_Click(this, new RoutedEventArgs()); break;
                case "analytics": Analytics_Click(this, new RoutedEventArgs()); break;
                case "timeline": Timeline_Click(this, new RoutedEventArgs()); break;
                case "activity-notifications": NavigateToActivity("Notifications"); break;
                case "activity-dev": NavigateToActivity("Dev only"); break;
                case "activity-system": NavigateToActivity("All activity", "Router & System"); break;
                case "maintenance":
                case "maintenance-overview":
                case "router-maintenance": NavigateToMaintenanceTab(MaintenanceTab.Overview); break;
                case "maintenance-health":
                case "maintenance-snapshots": NavigateToMaintenanceTab(MaintenanceTab.Overview); break;
                case "maintenance-firmware":
                case "router-firmware": NavigateToRouterFirmware(); break;
                case "maintenance-logs": NavigateToActivity("All activity", "Maintenance"); break;
                case "about": About_Click(this, new RoutedEventArgs()); break;
                case "router-logs": NavigateToRouterLogs(); break;
                case "router-software":
                case "router-adguard-home": NavigateToRouterSection(RouterSystemSection.AdGuardHome); break;
                case "router-tailscale": NavigateToRouterSection(RouterSystemSection.Tailscale); break;
                case "settings": NavigationSettings_Click(this, new RoutedEventArgs()); break;
                case "health": NavigateToHealthTarget("overview"); break;
                case "network": Network_Click(this, new RoutedEventArgs()); break;
                case "network-map": NavigateToNetworkSection("map"); break;
                case "vpn": Vpn_Click(this, new RoutedEventArgs()); break;
                case "wifi": case "wireless-networks": case "radios": case "dhcp": case "port-forward":
                    if (!NavigateToNetworkSection(result.NavigationTarget) || PageContent.Content is not NetworkView network)
                        break;
                    if (result.NavigationTarget == "dhcp" &&
                        string.Equals(result.Category, "DHCP Reservation", StringComparison.Ordinal))
                    {
                        network.NavigateToDhcpReservation(result.EntityId);
                    }
                    else if (result.NavigationTarget == "port-forward" &&
                             string.Equals(result.Category, "Port Forward", StringComparison.Ordinal))
                    {
                        network.NavigateToPortForwardRule(result.EntityId);
                    }
                    break;
            }
        }

        private void OpenGlobalSearchClientDetails(GlobalSearchResult result)
        {
            OpenClientDetailsForDeviceIdentity(result.EntityId);
        }

        /// <summary>
        /// Resolves a durable client identity against current application state
        /// and opens the existing live or historical Client Details flow. It
        /// deliberately performs no router refresh.
        /// </summary>
        public bool OpenClientDetailsForDeviceIdentity(string? deviceIdentity)
        {
            if (!EnsurePassLock(PassLockArea.Devices, "Devices")) return false;
            ClientInventoryState inventory =
                ((App)Application.Current).Services.GetRequiredService<ClientInventoryState>();
            ClientDetailsNavigationTarget? target = ClientDetailsNavigationPreparation.Resolve(
                deviceIdentity,
                inventory.Snapshot,
                _clientProfileService.Load());
            return OpenClientDetailsForNavigationTarget(target);
        }

        /// <summary>Ensures the existing shared client reconciliation once before resolving a deep link.</summary>
        public async Task<bool> OpenClientDetailsForDeviceIdentityAsync(string? deviceIdentity)
        {
            if (!EnsurePassLock(PassLockArea.Devices, "Devices")) return false;
            ClientInventoryState inventory = ((App)Application.Current).Services
                .GetRequiredService<ClientInventoryState>();
            ClientInventoryCoordinator coordinator = ((App)Application.Current).Services
                .GetRequiredService<ClientInventoryCoordinator>();
            ClientDetailsNavigationTarget? target = await ClientDetailsNavigationPreparation.ResolveAsync(
                deviceIdentity,
                inventory,
                coordinator,
                _clientProfileService.Load());
            return OpenClientDetailsForNavigationTarget(target);
        }

        /// <summary>Navigates from a live map observation to the corresponding Clients entry and its details.</summary>
        public async Task<bool> NavigateToClientAndOpenDetailsAsync(string? deviceIdentity)
        {
            if (!EnsurePassLock(PassLockArea.Devices, "Devices")) return false;
            string profileId = _activeRouter.CurrentProfileId;
            long contextVersion = _activeRouter.Version;
            string macKey = ClientIdentity.NormalizeMac(deviceIdentity);
            if (!ClientIdentity.IsMacKey(macKey)) return false;

            // Network Map also contains current DHCP lease observations. Those
            // are authoritative device identities, but they are not necessarily
            // present in the session-level Wi-Fi/client snapshot. Resolve the
            // MAC again against the Clients page's fresh combined inventory.
            if (_activeRouter.Version != contextVersion ||
                !string.Equals(_activeRouter.CurrentProfileId, profileId, StringComparison.Ordinal))
                return false;

            var clientsView = new ClientsView();
            PageContent.Content = clientsView;
            SelectNavigationButton(ClientsButton);
            return await clientsView.SelectDeviceAndOpenDetailsAsync(macKey, profileId, contextVersion);
        }

        private bool OpenClientDetailsForNavigationTarget(ClientDetailsNavigationTarget? target)
        {
            if (target?.LiveClient is ClientInfo liveClient)
            {
                OpenClientDetailsForResolvedClient(liveClient);
                return true;
            }

            if (target?.Profile is ClientProfile profile)
            {
                var known = new KnownDeviceInfo { Profile = profile };
                OpenClientDetailsForResolvedClient(known.ToClientInfo(), allowLiveRefresh: false);
                return true;
            }

            return false;
        }

        /// <summary>Opens Client Details from an already-authoritative client record.</summary>
        public void OpenClientDetailsForResolvedClient(ClientInfo client, bool allowLiveRefresh = true)
        {
            ArgumentNullException.ThrowIfNull(client);
            if (!EnsurePassLock(PassLockArea.Devices, "Devices")) return;
            new ClientDetailsWindow(client, allowLiveRefresh) { Owner = this }.ShowDialog();
        }

        private void Protection_Click(
            object sender,
            RoutedEventArgs e)
        {
            SetProtectedArea(null);
            PageContent.Content = _protectionView ??= new ProtectionView((area, name) => EnsurePassLockForArea(area, name, navigateToOverviewOnCancel: false));

            SelectNavigationButton(
                ProtectionButton);
        }

        private void Analytics_Click(
            object sender,
            RoutedEventArgs e)
        {
            SetProtectedArea(null);
            var analyticsView = new AnalyticsView(
                ((App)Application.Current).Services.GetRequiredService<IInternetSpeedTestService>(),
                ((App)Application.Current).Services.GetRequiredService<SettingsService>(),
                _viewModel,
                ((App)Application.Current).Services.GetRequiredService<DataStatisticsViewModel>(),
                (area, name) => EnsurePassLockForArea(area, name, navigateToOverviewOnCancel: false));
            PageContent.Content = analyticsView;

            SelectNavigationButton(
                AnalyticsButton);
        }

        private void Network_Click(
            object sender,
            RoutedEventArgs e)
        {
            NavigateToNetworkSection("network");
        }

        private void Wifi_Click(object sender, RoutedEventArgs e)
        {
            NavigateToNetworkSection("wifi");
        }

        private void Router_Click(object sender, RoutedEventArgs e)
        {
            SetProtectedArea(null);
            PageContent.Content = new RouterView((area, name) => EnsurePassLockForArea(area, name, navigateToOverviewOnCancel: false));
            SelectNavigationButton(RouterButton);
        }

        private void Vpn_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsurePassLock(PassLockArea.Vpn, "VPN")) return;
            SetProtectedArea(PassLockArea.Vpn);
            PageContent.Content = new VpnView();
            SelectNavigationButton(VpnButton);
        }

        private void Clients_Click(
            object sender,
            RoutedEventArgs e)
        {
            ShowClients();
        }

        public void ShowClients()
        {
            if (!EnsurePassLock(PassLockArea.Devices, "Devices")) return;
            SetProtectedArea(PassLockArea.Devices);
            PageContent.Content = new ClientsView();
            SelectNavigationButton(ClientsButton);
        }

        public void ShowKnownDevices()
        {
            if (!EnsurePassLock(PassLockArea.Devices, "Devices")) return;
            SetProtectedArea(PassLockArea.Devices);
            PageContent.Content = new ClientsView(knownDevicesMode: true);
            SelectNavigationButton(ClientsButton);
        }

        private void Timeline_Click(
            object sender,
            RoutedEventArgs e)
        {
            SetProtectedArea(null);
            PageContent.Content = new TimelineView();
            SelectNavigationButton(TimelineButton);
        }

        public void NavigateToActivity(string? quickFilter = null, string? category = null)
        {
            SetProtectedArea(null);
            TimelineView activity = new();
            activity.ApplyFilters(quickFilter, category);
            PageContent.Content = activity;
            SelectNavigationButton(TimelineButton);
        }

        private void Search_Click(
            object sender,
            RoutedEventArgs e)
        {
            OpenGlobalSearch();
        }

        private void OpenGlobalSearch()
        {
            SetProtectedArea(null);
            var search = new GlobalSearchView();
            PageContent.Content = search;
            SelectNavigationButton(SearchButton);
            _ = Dispatcher.BeginInvoke(search.FocusSearch, System.Windows.Threading.DispatcherPriority.Input);
        }

        public void CloseGlobalSearch()
        {
            if (PageContent.Content is GlobalSearchView)
                Overview_Click(this, new RoutedEventArgs());
        }

        private void DashboardWindow_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.K && Keyboard.Modifiers == ModifierKeys.Control)
            {
                OpenGlobalSearch();
                e.Handled = true;
            }
        }

        private void Notification_Click(
            object sender,
            RoutedEventArgs e)
        {
            NavigateToActivity("Notifications");
        }

        private void NavigationSettings_Click(
            object sender,
            RoutedEventArgs e)
        {
            if (!EnsurePassLock(PassLockArea.Settings, "Settings")) return;
            // Settings is a container with several independent tabs. The
            // Privacy & Security tab applies its own gate inside SettingsView.
            SetProtectedArea(PassLockArea.Settings);
            PageContent.Content =
                new SettingsView();

            SelectNavigationButton(
                NavigationSettingsButton);
        }

        private bool EnsurePassLock(PassLockArea area, string name) =>
            EnsurePassLockForArea(area, name, navigateToOverviewOnCancel: true);

        internal bool EnsurePassLockForArea(
            PassLockArea area,
            string name,
            bool navigateToOverviewOnCancel)
        {
            _passLockDiagnostics?.Record("navigation.request", source: _passLockNavigationState.ActiveArea?.ToString() ?? "unprotected", destination: area.ToString());
            bool leavingDifferentProtectedArea = _passLockNavigationState.ActiveArea is PassLockArea currentArea && currentArea != area;
            bool authenticated;
            try
            {
                authenticated = _passLockAreaNavigator.TryNavigate(
                    area,
                    requestedArea =>
                    {
                        bool result = new PassLockUnlockWindow(_passLock, name) { Owner = this }.ShowDialog() == true &&
                            !_passLock.RequiresUnlock(requestedArea);
                        _passLockDiagnostics?.Record("navigation.authentication.completed", destination: requestedArea.ToString(),
                            reason: result ? null : "authentication-rejected-or-cancelled", succeeded: result);
                        return result;
                    },
                    out _);
            }
            catch (InvalidOperationException exception)
            {
                _passLockDiagnostics?.Record("navigation.cancelled", source: area.ToString(), reason: "inconsistent-state", succeeded: false);
                MessageBox.Show(exception.Message + "\n\nRecovery: close RouterPilot, remove its entire local application profile, then sign in again. This never changes router configuration.", "PassLock recovery", MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }
            _passLockDiagnostics?.Record(authenticated ? "navigation.complete" : "navigation.cancelled", destination: area.ToString(), reason: authenticated ? null : "authentication-rejected-or-cancelled", succeeded: authenticated);
            if (!authenticated && leavingDifferentProtectedArea && navigateToOverviewOnCancel)
                Overview_Click(this, new RoutedEventArgs());
            return authenticated;
        }

        internal void SetProtectedArea(PassLockArea? next)
        {
            PassLockArea? previousArea = _passLockAreaNavigator.ActiveArea;
            bool changed = _passLockAreaNavigator.SetActiveArea(next);
            if (changed)
            {
                _passLockDiagnostics?.Record("navigation.area.transition", source: previousArea?.ToString() ?? "unprotected", destination: _passLockAreaNavigator.ActiveArea?.ToString() ?? "unprotected");
                _passLockDiagnostics?.Record("navigation.complete", destination: next?.ToString() ?? "unprotected", succeeded: true);
            }
        }

        private bool PrepareLeavingProtectedArea(PassLockArea area)
        {
            ConcealLeavingProtectedArea(area);
            return area == PassLockArea.PrivacyAndSecurity && _passLock.PrivacySettingsExited();
        }

        private void ConcealLeavingProtectedArea(PassLockArea area)
        {
            if (area == PassLockArea.Vpn && PageContent.Content is VpnView)
            {
                // VPN has no separate tab content host. Replace the whole view
                // before the old shared authentication session is invalidated.
                PageContent.Content = CreateOverviewView();
                SelectNavigationButton(OverviewButton);
            }
        }

        private void PassLock_Locked(object? sender, EventArgs e)
        {
            PassLockArea? lockedArea = _passLockNavigationState.ActiveArea;
            long transitionVersion = _passLockNavigationState.Version;
            _passLockDiagnostics?.Record("lock.event.received", reason: "dashboard-content-security");
            void ConcealLockedArea()
            {
                if (lockedArea == PassLockArea.Devices)
                    CloseProtectedDeviceDetailWindows();
                // Ignore callbacks queued for an area that the user has since
                // left or re-entered; stale lock events must not redirect a
                // newly authenticated destination.
                if (lockedArea is null ||
                    _passLockNavigationState.Version != transitionVersion ||
                    _passLockNavigationState.ActiveArea != lockedArea)
                    return;
                // Self-protected Settings remains open so safe sibling tabs
                // stay usable. SettingsView conceals the protected tab itself.
                if (lockedArea == PassLockArea.PrivacyAndSecurity &&
                    PageContent.Content is SettingsView)
                    return;
                Overview_Click(this, new RoutedEventArgs());
            }

            if (Dispatcher.CheckAccess())
                ConcealLockedArea();
            else
                _ = Dispatcher.BeginInvoke(new Action(ConcealLockedArea));
        }

        private void CloseProtectedDeviceDetailWindows()
        {
            foreach (ClientDetailsWindow window in Application.Current.Windows.OfType<ClientDetailsWindow>()
                .Where(window => window.Owner == this).ToArray())
                window.Close();
        }

        private void About_Click(
            object sender,
            RoutedEventArgs e)
        {
            SetProtectedArea(null);
            PageContent.Content = new AboutView();
            SelectNavigationButton(AboutButton);
        }

        private void SelectNavigationButton(
            Button selectedButton)
        {
            _passLockDiagnostics?.Record("navigation.page.selected", destination: selectedButton.Name);
            Button[] navigationButtons =
            {
                OverviewButton,
                ProtectionButton,
                AnalyticsButton,
                NetworkButton,
                WifiButton,
                RouterButton,
                VpnButton,
                ClientsButton,
                TimelineButton,
                SearchButton,
                NavigationSettingsButton,
                AboutButton
            };

            foreach (Button button in navigationButtons)
            {
                bool isSelected =
                    button == selectedButton;

                button.Background =
                    isSelected
                        ? TryFindResource("Brush.PrimarySubtle") as Brush ?? Brushes.Transparent
                        : Brushes.Transparent;

                button.Foreground =
                    isSelected
                        ? TryFindResource("Brush.TextPrimary") as Brush ?? Brushes.Black
                        : TryFindResource("Brush.TextSecondary") as Brush ?? Brushes.Gray;
            }

        }

        private void ProtectionStateNotifier_StateChanged(
            object? sender,
            AdGuardProtectionStatus status)
        {
            void ApplyState()
            {
                _viewModel.AdGuardProtectionEnabled =
                    status.IsEnabled;

                _viewModel.AdGuardProtectionPaused =
                    status.IsPaused;

                _viewModel.AdGuardProtectionStatusKnown =
                    true;

                _viewModel.AdGuardProtectionRemaining =
                    status.IsPaused
                        ? FormatProtectionRemaining(
                            status.RemainingPause)
                        : "";

                _viewModel.RefreshStatusIndicators();

                _viewModel.LastRefresh =
                    "Protection updated: " +
                    DateTime.Now.ToString(
                        "dd MMM yyyy HH:mm:ss");
            }

            if (Dispatcher.CheckAccess())
            {
                ApplyState();
            }
            else
            {
                Dispatcher.Invoke(ApplyState);
            }
        }

        protected override async void OnClosed(
            EventArgs e)
        {
            _automaticMaintenanceChecksCancellation?.Cancel();
            _automaticMaintenanceChecksCancellation?.Dispose();
            _automaticMaintenanceChecksCancellation = null;
            CancelStaleWarningDebounce();
            await PrepareForShutdownAsync();

            ProtectionStateNotifier.StateChanged -=
                ProtectionStateNotifier_StateChanged;
            _vpnSummaryService.SummaryChanged -= VpnSummaryService_SummaryChanged;
            _publicIpService.ResultChanged -= PublicIpService_ResultChanged;
            _publicIpService.PublicIpChanged -= PublicIpService_PublicIpChanged;
            _networkHealthService.SnapshotChanged -= NetworkHealthService_SnapshotChanged;
            _networkHealthViewModel.PropertyChanged -= NetworkHealthViewModel_PropertyChanged;
            _dataFreshnessService.Changed -= DataFreshnessService_Changed;
            _metricHistoryService.AvailabilityHistoryChanged -= MetricHistoryService_AvailabilityHistoryChanged;
            SystemEvents.PowerModeChanged -= SystemEvents_PowerModeChanged;
            _passLock.Locked -= PassLock_Locked;
            SystemEvents.SessionSwitch -= SystemEvents_SessionSwitch;
            NetworkChange.NetworkAvailabilityChanged -= NetworkAvailabilityChanged;

            _routerManagerUsageGate.Dispose();
            _resumeRecoverySignal.Dispose();

            base.OnClosed(e);
        }

        private void SystemEvents_PowerModeChanged(object? sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode == PowerModes.Suspend)
            {
                _ = CancelAdGuardRecoveryAsync();
                _protectionViewModel.InvalidateTransientConnectionState();
                Interlocked.Increment(ref _resumeGeneration);
                Interlocked.Exchange(ref _resumeRecoveryActive, 0);
                _resumeRecoveryCancellation?.Cancel();
                lock (_refreshSync)
                {
                    _dashboardRefreshCancellation?.Cancel();
                }
                ResumeTrace("Active dashboard refresh cancellation requested");
                ResumeTrace("Suspend detected");
                _trafficAccumulator.ResetBaseline();
                _routerManagerProvider.Invalidate();
                return;
            }
            if (e.Mode != PowerModes.Resume) return;
            _ = CancelAdGuardRecoveryAsync();
            _protectionViewModel.InvalidateTransientConnectionState();
            long generation = Interlocked.Increment(ref _resumeGeneration);
            _dataFreshnessService.BeginReestablishmentWindow(ResumeRecoveryPolicy.MaximumRecoveryWindow);
            _routerManagerProvider.Invalidate();
            _resumeRecoveryCancellation?.Cancel();
            _resumeRecoveryCancellation?.Dispose();
            _resumeRecoveryCancellation = new CancellationTokenSource();
            Interlocked.Exchange(ref _resumeRecoveryActive, 1);
            ResumeTrace($"Resume detected; recovery generation {generation} started");
            _ = RecoverAfterResumeAsync(generation, _resumeRecoveryCancellation.Token);
        }

        private void SystemEvents_SessionSwitch(object? sender, SessionSwitchEventArgs e)
        {
            if (e.Reason == SessionSwitchReason.SessionLock)
                _passLockLifecycle.WorkstationLocked();
        }

        private void NetworkAvailabilityChanged(object? sender, NetworkAvailabilityEventArgs e)
        {
            if (!e.IsAvailable || Volatile.Read(ref _resumeRecoveryActive) == 0)
                return;

            ResumeTrace("NetworkAvailable event received; nudging resume recovery");
            try
            {
                _resumeRecoverySignal.Release();
            }
            catch (SemaphoreFullException)
            {
                // A signal is already pending; the recovery remains coalesced.
            }
            catch (ObjectDisposedException)
            {
                // Shutdown won the race with the network notification.
            }
        }

        private void ThrowIfResumeGenerationChanged(long generation)
        {
            if (generation != Volatile.Read(ref _resumeGeneration))
                throw new OperationCanceledException("Router refresh superseded by system resume.");
        }

        private async Task RecoverAfterResumeAsync(long generation, CancellationToken cancellationToken)
        {
            using CancellationTokenSource recoveryWindow = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            recoveryWindow.CancelAfter(ResumeRecoveryPolicy.MaximumRecoveryWindow);
            CancellationToken recoveryToken = recoveryWindow.Token;
            try
            {
                for (int attempt = 0; attempt < ResumeRecoveryPolicy.Delays.Length; attempt++)
                {
                    await WaitForResumeRecoverySignalOrDelayAsync(
                        ResumeRecoveryPolicy.Delays[attempt],
                        recoveryToken);

                    if (generation != Volatile.Read(ref _resumeGeneration) || !IsLoaded)
                        return;

                    // The first post-resume attempt may have created a manager
                    // while Windows networking was still unavailable.  Refresh
                    // explicitly invalidates that transient transport before a
                    // retry; do the same here so each bounded resume attempt
                    // can establish a fresh router/AdGuard session.
                    _routerManagerProvider.Invalidate();
                    ResumeTrace($"Resume recovery attempt {attempt + 1} invalidated transient router/AdGuard state");
                    ResumeTrace($"Resume recovery attempt {attempt + 1}/{ResumeRecoveryPolicy.Delays.Length} waiting for the canonical dashboard refresh slot");
                    bool executed = await _refreshCoordinator.RunWhenAvailableAsync(
                        DashboardRefreshTask,
                        recoveryToken);
                    ResumeTrace(executed
                        ? $"Resume recovery attempt {attempt + 1} executed the canonical dashboard/AdGuard refresh"
                        : $"Resume recovery attempt {attempt + 1} did not acquire the canonical refresh slot");

                    if (generation != Volatile.Read(ref _resumeGeneration) || !IsLoaded)
                        return;

                    // Dashboard telemetry proves the router is usable, but
                    // the Protection page owns the full AdGuard snapshot that
                    // the user-facing Refresh All command successfully uses.
                    // Reuse that exact recovery boundary after resume rather
                    // than leaving an already-open Protection view stale.
                    if (_viewModel.RouterConnected)
                    {
                        ResumeTrace($"Resume recovery attempt {attempt + 1} starting canonical Protection Refresh All recovery");
                        bool protectionRecovered = await _protectionViewModel.RecoverAfterResumeAsync(recoveryToken);
                        ResumeTrace(protectionRecovered
                            ? $"Resume recovery attempt {attempt + 1} canonical Protection recovery succeeded"
                            : $"Resume recovery attempt {attempt + 1} canonical Protection recovery did not restore AdGuard");
                    }

                    if (generation != Volatile.Read(ref _resumeGeneration) || !IsLoaded)
                        return;

                    if (ResumeRecoveryPolicy.IsRecovered(
                        _viewModel.RouterConnected,
                        _adGuardAvailabilityService.IsAvailable))
                    {
                        ResumeTrace($"Resume recovery generation {generation} completed");
                        return;
                    }

                    if (!ResumeRecoveryPolicy.ShouldContinue(_adGuardAvailabilityService.State))
                    {
                        ResumeTrace($"Resume recovery generation {generation} stopped because AdGuard Home is not configured");
                        return;
                    }

                    ResumeTrace($"Resume recovery attempt {attempt + 1} did not restore Router/AdGuard");
                }

                ResumeTrace($"Resume recovery generation {generation} exhausted bounded attempts");
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
            catch (OperationCanceledException) when (recoveryWindow.IsCancellationRequested)
            {
                ResumeTrace($"Resume recovery generation {generation} reached its bounded recovery window");
            }
            catch (Exception exception)
            {
                ResumeTrace($"Resume recovery failed ({exception.GetType().Name}); manual Refresh remains available");
            }
            finally
            {
                if (generation == Volatile.Read(ref _resumeGeneration))
                {
                    Interlocked.Exchange(ref _resumeRecoveryActive, 0);
                }
            }
        }

        private async Task WaitForResumeRecoverySignalOrDelayAsync(
            TimeSpan delay,
            CancellationToken cancellationToken)
        {
            Task delayTask = Task.Delay(delay, cancellationToken);
            Task signalTask = _resumeRecoverySignal.WaitAsync(cancellationToken);
            await Task.WhenAny(delayTask, signalTask);
            cancellationToken.ThrowIfCancellationRequested();
        }

        private static void ResumeTrace(string message)
        {
            ResumeRecoveryDiagnostics.Record(message);
            Debug.WriteLine($"[ResumeRecovery {DateTimeOffset.UtcNow:O}] {message}");
        }

        private void VpnSummaryService_SummaryChanged(VpnSummaryState summary)
        {
            // A live VPN summary is an authoritative update even when it did
            // not originate from the dashboard refresh request.
            if (summary.IsAvailable)
                _dataFreshnessService.MarkSuccess(VpnFreshnessSource);
            else
                _dataFreshnessService.MarkUnavailable(VpnFreshnessSource);
            void Apply()
            {
                string previousState = _viewModel.VpnSummary.State;
                _viewModel.VpnSummary = summary;

                if (_vpnStateObserved && IsVpnNetworkContextTransition(previousState, summary.State))
                {
                    bool connected = string.Equals(summary.State, "Connected", StringComparison.Ordinal);
                    _ = _timelineService.AddAsync(new TimelineEvent
                    {
                        Category = TimelineCategory.Router,
                        EventType = connected ? TimelineEventType.VpnConnected : TimelineEventType.VpnDisconnected,
                        Title = connected ? "VPN connected" : "VPN disconnected",
                        Message = summary.ProfileName ?? "VPN tunnel",
                        Severity = connected ? TimelineSeverity.Success : TimelineSeverity.Warning,
                        Source = "VPN"
                    });
                }
                _vpnStateObserved = true;

                if (IsVpnNetworkContextTransition(previousState, summary.State))
                {
                    _ = RefreshNetworkContextForVpnTransitionAsync();
                    _ = RefreshPublicIpAsync(forceRefresh: true, CancellationToken.None);
                }
            }
            if (Dispatcher.CheckAccess()) Apply();
            else _ = Dispatcher.InvokeAsync(Apply);
        }

        private static bool IsVpnNetworkContextTransition(string previousState, string currentState) =>
            (string.Equals(currentState, "Connected", StringComparison.Ordinal) &&
             !string.Equals(previousState, "Connected", StringComparison.Ordinal)) ||
            (string.Equals(previousState, "Connected", StringComparison.Ordinal) &&
             string.Equals(currentState, "Disconnected", StringComparison.Ordinal));

        private async Task RefreshNetworkContextForVpnTransitionAsync()
        {
            if (!IsLoaded || Interlocked.Exchange(ref _vpnNetworkContextRefreshQueued, 1) != 0)
            {
                return;
            }

            try
            {
                // Let the authoritative VPN state settle before re-reading the
                // existing WAN/DNS source once. This is deliberately not polling.
                await Task.Delay(TimeSpan.FromMilliseconds(500));
                await _routerManagerUsageGate.WaitAsync();
                try
                {
                    RouterManager router = await _routerManagerProvider.GetRouterManagerAsync(CancellationToken.None);
                    NetworkInfo network = await router.GetNetworkInfoAsync();
                    _viewModel.InternetConnected = network.Connected;
                    _viewModel.WanIp = network.WanIp;
                    _viewModel.Gateway = network.Gateway;
                    _viewModel.ExternalDns = network.ExternalDns;
                    _viewModel.RouterLanAddress = network.RouterLanAddress;
                    _viewModel.Latency = network.Latency;
                    _viewModel.RefreshStatusIndicators();
                }
                finally
                {
                    _routerManagerUsageGate.Release();
                }
            }
            catch
            {
                // The normal scheduled refresh remains the recovery path.
            }
            finally
            {
                Interlocked.Exchange(ref _vpnNetworkContextRefreshQueued, 0);
            }
        }

        private async Task RefreshPublicIpAsync(bool forceRefresh, CancellationToken cancellationToken)
        {
            if (!_viewModel.InternetConnected)
            {
                return;
            }

            try
            {
                RouterManager router = await _routerManagerProvider.GetRouterManagerAsync(cancellationToken);
                await _publicIpService.RefreshAsync(router, forceRefresh, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
            }
        }

        private void PublicIpService_ResultChanged(PublicIpResult result)
        {
            if (Dispatcher.CheckAccess())
            {
                ApplyPublicIpResult(result);
            }
            else
            {
                _ = Dispatcher.InvokeAsync(() => ApplyPublicIpResult(result));
            }
        }

        private void ApplyPublicIpResult(PublicIpResult result)
        {
            _viewModel.PublicIp = result.PublicIp ?? string.Empty;
            _viewModel.PublicIpStatus = result.Status;
        }

        private async void PublicIpService_PublicIpChanged(string? previousIp, string currentIp)
        {
            if (string.IsNullOrWhiteSpace(previousIp))
            {
                return;
            }

            await _timelineService.AddAsync(new TimelineEvent { Category = TimelineCategory.Router, EventType = TimelineEventType.PublicIpChanged, Title = "Public IP changed", Message = $"{previousIp} → {currentIp}", Severity = TimelineSeverity.Information, DeduplicationKey = $"public-ip:{previousIp}:{currentIp}" });
        }

        private async Task RecordMetricAndReliabilityHistoryAsync()
        {
            try
            {
                DateTimeOffset now = DateTimeOffset.UtcNow;
                if (_viewModel.CpuUsage != "-") _metricHistoryService.RecordMetric(MetricKind.CpuPercent, _viewModel.CpuPercentage, now);
                if (_viewModel.MemoryUsage != "-") _metricHistoryService.RecordMetric(MetricKind.MemoryPercent, _viewModel.MemoryPercentage, now);
                bool online = _viewModel.InternetConnected;
                bool changed = _observedInternetState.HasValue && _observedInternetState.Value != online;
                await _metricHistoryService.RecordInternetStateAsync(online, now);
                if (changed) await _timelineService.AddAsync(new TimelineEvent { Category = TimelineCategory.Router, EventType = online ? TimelineEventType.InternetConnectionRestored : TimelineEventType.InternetConnectionLost, Title = online ? "Internet connection restored" : "Internet connection lost", Message = online ? "Internet connectivity is available again." : "Internet connectivity is unavailable.", Severity = online ? TimelineSeverity.Success : TimelineSeverity.Warning, DeduplicationKey = $"internet:{(online ? "online" : "offline")}:{now:yyyyMMddHHmm}" });
                _observedInternetState = online;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Metric history recording failed without affecting dashboard refresh ({ex.GetType().Name}).");
            }
        }

        private void EvaluateNetworkHealth()
        {
            IReadOnlyList<DataFreshnessInfo> stale = _dataFreshnessService.GetAll()
                .Where(info => info.State == DataFreshnessState.Stale && info.Source != TrafficFreshnessSource)
                .ToList();
            DataFreshnessInfo? oldestStale = stale.MinBy(info => info.LastSuccessUtc);
            DateTimeOffset freshnessDetectedAt = oldestStale?.LastSuccessUtc ?? DateTimeOffset.UtcNow;
            _networkHealthService.SetDataFreshnessIssues(stale.Count == 0
                ? []
                : [new NetworkHealthIssue(
                    "data.refresh_delayed",
                    NetworkHealthSeverity.Warning,
                    "System",
                    "Data refresh delayed",
                    $"{string.Join(", ", stale.Select(info => info.Source))} has not updated for {FormatFreshnessAge(oldestStale?.LastSuccessUtc)}.",
                    NetworkHealthNavigationTarget.ForDataFreshness(stale),
                    freshnessDetectedAt,
                    DateTimeOffset.UtcNow,
                    freshnessDetectedAt.UtcTicks.ToString())]);
            InternetInstabilitySummary instability = _metricHistoryService.GetInternetInstability(
                InternetInstabilityWindow,
                DateTimeOffset.UtcNow,
                InternetInstabilityThreshold);
            _networkHealthService.Evaluate(new NetworkHealthInput(
                _healthSourcesReady, _viewModel.RouterConnected, _viewModel.InternetConnected,
                _viewModel.AdGuardMaintenanceState, _viewModel.CpuHistory.ToList(), _viewModel.MemoryHistory.ToList(),
                instability.OutageCount, instability.ObservedDuration, instability.ThresholdReachedAt));
        }

        private void DataFreshnessService_Changed()
        {
            void Apply()
            {
                IReadOnlyList<DataFreshnessInfo> sources = _dataFreshnessService.GetAll();
                DataFreshnessInfo[] staleSources = sources.Where(source => source.State == DataFreshnessState.Stale).ToArray();
                DataFreshnessState state = staleSources.Length > 0
                    ? DataFreshnessState.Stale
                    : _viewModel.IsDashboardRefreshing
                        ? DataFreshnessState.Loading
                        : sources.Count == 0 || sources.Any(source => source.State is DataFreshnessState.Unavailable or DataFreshnessState.Loading)
                            ? DataFreshnessState.Unavailable
                            : DataFreshnessState.Fresh;

                if (state == DataFreshnessState.Stale)
                {
                    if (!_staleWarningVisible && _staleWarningDebounce is null)
                    {
                        var debounce = new CancellationTokenSource();
                        _staleWarningDebounce = debounce;
                        _ = ShowStaleWarningAfterDebounceAsync(debounce);
                    }
                    if (_staleWarningVisible)
                        state = DataFreshnessState.Stale;
                    else
                        state = _viewModel.IsDashboardRefreshing ? DataFreshnessState.Loading : DataFreshnessState.Fresh;
                }
                else
                {
                    CancellationTokenSource? debounce = _staleWarningDebounce;
                    _staleWarningDebounce = null;
                    _staleWarningVisible = false;
                    if (debounce is not null)
                    {
                        debounce.Cancel();
                        debounce.Dispose();
                    }
                }

                _viewModel.DataFreshnessFooter = state switch
                {
                    DataFreshnessState.Fresh => "Updated " + FormatFreshnessAge(sources.Min(source => source.LastSuccessUtc)) + " ago",
                    DataFreshnessState.Stale => "Some data is stale",
                    DataFreshnessState.Unavailable => sources.Count == 0 ? "Not yet observed" : "Refresh incomplete",
                    _ => "Refreshing…"
                };
                _viewModel.DataFreshnessColour = RouterPilotStatusPresentation.Colour(state switch
                {
                    DataFreshnessState.Fresh => RouterPilotStatus.Active,
                    DataFreshnessState.Stale or DataFreshnessState.Loading => RouterPilotStatus.Pending,
                    _ => RouterPilotStatus.NotAvailable
                });
                _viewModel.DataFreshnessTooltip = sources.Count == 0
                    ? "No subsystem refresh results have been recorded."
                    : string.Join(Environment.NewLine, sources.Select(source =>
                        $"{source.Source}: {source.State}" + (source.LastSuccessUtc is DateTimeOffset success
                            ? $" · last successful refresh {success.ToLocalTime():dd MMM yyyy HH:mm:ss} ({FormatFreshnessAge(success)}{(FormatFreshnessAge(success) == "just now" ? string.Empty : " ago")})"
                            : " · no successful refresh yet")));
                if (_healthSourcesReady) EvaluateNetworkHealth();
            }
            if (Dispatcher.CheckAccess()) Apply(); else _ = Dispatcher.InvokeAsync(Apply);
        }

        private async Task ShowStaleWarningAfterDebounceAsync(CancellationTokenSource debounce)
        {
            try
            {
                await Task.Delay(StaleWarningDebounce, debounce.Token);
                if (Dispatcher.HasShutdownStarted) return;
                await Dispatcher.InvokeAsync(() =>
                {
                    if (!ReferenceEquals(_staleWarningDebounce, debounce)) return;
                    if (!_dataFreshnessService.GetAll().Any(source => source.State == DataFreshnessState.Stale))
                    {
                        DataFreshnessService_Changed();
                        return;
                    }

                    _viewModel.DataFreshnessFooter = "Some data is stale";
                    _viewModel.DataFreshnessColour = RouterPilotStatusPresentation.Colour(RouterPilotStatus.Pending);
                    _staleWarningVisible = true;
                });
            }
            catch (OperationCanceledException) when (debounce.IsCancellationRequested) { }
            finally
            {
                if (ReferenceEquals(_staleWarningDebounce, debounce))
                    _staleWarningDebounce = null;
                debounce.Dispose();
            }
        }
        private static string FormatFreshnessAge(DateTimeOffset? timestamp)
        {
            if (timestamp is null) return "unknown";
            TimeSpan age = DateTimeOffset.UtcNow - timestamp.Value;
            return age < TimeSpan.FromSeconds(5) ? "just now" : age < TimeSpan.FromMinutes(1) ? $"{Math.Max(1, (int)age.TotalSeconds)} sec" : $"{Math.Max(1, (int)age.TotalMinutes)} min";
        }

        private void MetricHistoryService_AvailabilityHistoryChanged(object? sender, EventArgs e)
        {
            if (!_healthSourcesReady || Dispatcher.HasShutdownStarted) return;
            _ = Dispatcher.InvokeAsync(EvaluateNetworkHealth);
        }

        private void NetworkHealthService_SnapshotChanged(NetworkHealthSnapshot snapshot)
        {
            if (Dispatcher.CheckAccess()) _viewModel.NetworkHealth = snapshot;
            else _ = Dispatcher.InvokeAsync(() => _viewModel.NetworkHealth = snapshot);
        }

        private void NetworkHealthViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName != nameof(NetworkHealthViewModel.Snapshot)) return;
            if (Dispatcher.CheckAccess()) _viewModel.NetworkHealthView = _networkHealthViewModel.Snapshot;
            else _ = Dispatcher.InvokeAsync(() => _viewModel.NetworkHealthView = _networkHealthViewModel.Snapshot);
        }

        private Task RunOnUiThreadAsync(Func<Task> callback)
        {
            if (Dispatcher.CheckAccess())
            {
                return callback();
            }

            return Dispatcher
                .InvokeAsync(callback)
                .Task
                .Unwrap();
        }
    }
}
