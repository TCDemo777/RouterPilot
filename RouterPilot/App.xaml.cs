using System;
using System.Diagnostics;
using System.Net.Http;
using System.Windows;
using RouterPilot.Models;
using RouterPilot.Services;
using RouterPilot.Tray;
using RouterPilot.Views;
using RouterPilot.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace RouterPilot
{
    public partial class App : Application
    {
        private DashboardWindow? _dashboardWindow;
        private TrayManager? _trayManager;
        private bool _trayNoticeShown;
        private ServiceProvider? _services;
        private SingleInstanceCoordinator? _singleInstance;
        private bool _activationRequestedDuringStartup;

        public IServiceProvider Services => _services
            ?? throw new InvalidOperationException("Application services are not available.");

        public bool IsExitRequested { get; private set; }

        protected override async void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            DispatcherUnhandledException += (_, args) =>
            {
#if DEBUG
                DevelopmentCrashDiagnostics.WriteException("WPF DispatcherUnhandledException (not handled)", args.Exception);
#endif
                StartupDiagnostics.Write($"Unhandled dispatcher exception: {args.Exception.GetType().Name}: {args.Exception.Message}; {args.Exception.StackTrace}");
            };
            AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            {
                if (args.ExceptionObject is Exception exception)
                {
#if DEBUG
                    DevelopmentCrashDiagnostics.WriteException($"AppDomain.UnhandledException terminating={args.IsTerminating}", exception);
#endif
                    StartupDiagnostics.Write($"Unhandled application exception: {exception.GetType().Name}: {exception.Message}; {exception.StackTrace}");
                }
                else
                {
#if DEBUG
                    DevelopmentCrashDiagnostics.Write("AppDomain.UnhandledException", $"Non-Exception object; terminating={args.IsTerminating}; type={args.ExceptionObject?.GetType().FullName ?? "null"}");
#endif
                }
            };
#if DEBUG
            TaskScheduler.UnobservedTaskException += (_, args) =>
                DevelopmentCrashDiagnostics.WriteException("TaskScheduler.UnobservedTaskException (not observed)", args.Exception);
            DevelopmentCrashDiagnostics.Write("AppStartup", $"argsCount={e.Args.Length}; cwd={Environment.CurrentDirectory}");
#endif
            StartupDiagnostics.Write("Application startup entered.");

            try
            {
                string? conflictingPath = GetOtherRouterPilotExecutablePath();
#if DEBUG
                bool avoidActivatingOtherBuild = conflictingPath is not null &&
                    !PathsEqual(conflictingPath, Environment.ProcessPath);
#else
                bool avoidActivatingOtherBuild = false;
#endif
                if (!SingleInstanceCoordinator.TryAcquire(
                        RequestDashboardActivation,
                        out _singleInstance,
                        signalExistingInstance: !avoidActivatingOtherBuild))
                {
                    StartupDiagnostics.Write(avoidActivatingOtherBuild
                        ? "Startup exited intentionally: another RouterPilot executable owns the single-instance mutex; development activation was suppressed."
                        : "Startup exited intentionally: another RouterPilot instance owns the single-instance mutex and was signalled for activation.");
                    if (avoidActivatingOtherBuild)
                    {
                        StartupDiagnostics.Write("The competing executable path differs from this Debug build; displaying the single-instance explanation before exit.");
                        MessageBox.Show(
                            StartupInstanceConflictPresentation.DifferentExecutableMessage,
                            "RouterPilot already running",
                            MessageBoxButton.OK,
                            MessageBoxImage.Information);
                    }
                    Shutdown();
                    return;
                }
            }
            catch (Exception exception)
            {
                StartupDiagnostics.Write($"Startup exited because single-instance verification failed: {exception.GetType().Name}: {exception.Message}; {exception.StackTrace}");
                MessageBox.Show(
                    "RouterPilot could not verify whether another instance is running.",
                    "RouterPilot",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                Shutdown();
                return;
            }

            StartupDiagnostics.Write("Single-instance ownership acquired; continuing startup.");

            var applicationDataPaths = new ApplicationDataPathProvider();
            applicationDataPaths.MigrateLegacyData();

            var serviceCollection = new ServiceCollection();
#if DEBUG
            serviceCollection.AddSingleton(new PassLockDiagnostics(applicationDataPaths.CurrentPath));
#endif
            serviceCollection.AddSingleton<IRouterPilotDevLog, RouterPilotDevLog>();
            serviceCollection.AddSingleton(applicationDataPaths);
            serviceCollection.AddSingleton<IUiDispatcher>(_ => new WpfUiDispatcher(Dispatcher));
            serviceCollection.AddSingleton<SettingsService>();
            serviceCollection.AddSingleton<TemperatureDisplayService>();
            serviceCollection.AddSingleton<IClientDisplayNameService, ClientDisplayNameService>();
            serviceCollection.AddSingleton<IRouterProfileService, RouterProfileService>();
            serviceCollection.AddSingleton<IActiveRouterContext, ActiveRouterContext>();
            serviceCollection.AddSingleton<IRouterSwitchCoordinator, RouterSwitchCoordinator>();
            serviceCollection.AddSingleton<IPublicIpService, PublicIpService>();
            serviceCollection.AddSingleton<DashboardPreferencesService>();
            serviceCollection.AddSingleton<ISshHostKeyTrustService,
                SshHostKeyTrustService>();
            serviceCollection.AddSingleton<ISshConnectionFactory,
                SshConnectionFactory>();
            serviceCollection.AddSingleton<IRouterCertificateTrustService,
                RouterCertificateTrustService>();
            serviceCollection.AddSingleton<AdGuardTransportSecurityService>();
            serviceCollection.AddSingleton<IToastNotificationService, WindowsToastNotificationService>();
            serviceCollection.AddSingleton<IRouterManagerProvider,
                RouterManagerProvider>();
            serviceCollection.AddSingleton<WifiConfigurationDiscoveryService>();
            serviceCollection.AddSingleton<PassLockService>();
            serviceCollection.AddSingleton<PassLockLifecycleService>();
            serviceCollection.AddSingleton<WifiNetworkCredentialService>();
            serviceCollection.AddSingleton<IWifiNetworkMutationTransport, RouterManagerWifiMutationTransport>();
            serviceCollection.AddSingleton<WifiNetworkMutationService>();
            serviceCollection.AddSingleton<RouterCapabilityDiscoveryService>();
            serviceCollection.AddSingleton(
                sp => new NotificationService(
                    Dispatcher,
                    sp.GetRequiredService<ApplicationDataPathProvider>(),
                    settingsService: sp.GetRequiredService<SettingsService>(),
                    toastNotificationService: sp.GetRequiredService<IToastNotificationService>()));
            serviceCollection.AddSingleton(
                sp => new MaintenanceHistoryService(
                    Dispatcher,
                    sp.GetRequiredService<ApplicationDataPathProvider>()));
            serviceCollection.AddSingleton(
                sp => new TimelineService(
                    Dispatcher,
                    sp.GetRequiredService<ApplicationDataPathProvider>()));
            serviceCollection.AddSingleton<IMetricHistoryService, MetricHistoryService>();
            serviceCollection.AddSingleton<IDataFreshnessService, DataFreshnessService>();
            serviceCollection.AddSingleton<IClientPresenceHistoryService, ClientPresenceHistoryService>();
            serviceCollection.AddSingleton<ClientProfileService>();
            serviceCollection.AddSingleton<HttpClient>(_ => new HttpClient { Timeout = TimeSpan.FromSeconds(3) });
            serviceCollection.AddSingleton<Flint4FundService>();
            serviceCollection.AddSingleton<SeasonalExperienceService>();
            serviceCollection.AddSingleton<IDeviceIdentityResolver, DeviceIdentityResolver>();
            serviceCollection.AddSingleton<IMdnsIdentityService, MdnsIdentityService>();
            serviceCollection.AddSingleton<ClientInventoryState>();
            serviceCollection.AddSingleton<ClientInventoryCoordinator>();
            serviceCollection.AddSingleton<KnownDeviceForgetService>();
            serviceCollection.AddSingleton<INetworkHealthService, NetworkHealthService>();
            serviceCollection.AddSingleton<FavouriteDeviceMonitoringService>();
            serviceCollection.AddSingleton(sp => new DiagnosticsHistoryService(Dispatcher));
            serviceCollection.AddSingleton(sp => new ActivityLogService(
                Dispatcher,
                sp.GetRequiredService<TimelineService>(),
                sp.GetRequiredService<NotificationService>(),
                sp.GetRequiredService<MaintenanceHistoryService>(),
                sp.GetRequiredService<DiagnosticsHistoryService>(),
                sp.GetRequiredService<IRouterPilotDevLog>()));
            serviceCollection.AddSingleton<DiagnosticsExecutionService>();
            serviceCollection.AddSingleton<RouterDiagnosticsToolService>();
            serviceCollection.AddSingleton<IBackupRestoreService, BackupRestoreService>();
            serviceCollection.AddSingleton<MaintenanceOperationService>();
            serviceCollection.AddSingleton<IMaintenanceInteractiveSessionFactory,
                MaintenanceInteractiveSessionFactory>();
            serviceCollection.AddSingleton<RouterStateSnapshotService>();
            serviceCollection.AddSingleton<FirmwareUpdateService>();
            serviceCollection.AddSingleton(sp => new AdGuardHomeMaintenanceService(
                sp.GetRequiredService<IRouterManagerProvider>(),
                sp.GetRequiredService<IActiveRouterContext>(),
                new HttpClient { Timeout = TimeSpan.FromSeconds(10) }));
            // Tailscale release checks need their own 10-second HTTP client and
            // GitHub User-Agent. Do not let DI supply the shared 3-second client
            // used by unrelated identity lookups.
            serviceCollection.AddSingleton(sp => new TailscaleMaintenanceService(
                sp.GetRequiredService<ITailscaleStatusService>(),
                developerLog: sp.GetRequiredService<IRouterPilotDevLog>()));
            serviceCollection.AddSingleton<GlInetFirmwareCatalogService>();
            serviceCollection.AddSingleton<IInternetSpeedTestService, InternetSpeedTestService>();
            serviceCollection.AddSingleton<IDataStatisticsReader, RouterManagerDataStatisticsReader>();
            serviceCollection.AddSingleton<DataStatisticsService>();
            serviceCollection.AddSingleton<IApplicationTrafficControlClientFactory, RouterManagerApplicationTrafficControlClientFactory>();
            serviceCollection.AddTransient<ApplicationTrafficDetailsViewModel>();
            serviceCollection.AddSingleton<DhcpReservationValidator>();
            serviceCollection.AddSingleton<IDhcpReservationService, DhcpReservationService>();
            serviceCollection.AddSingleton<IPortForwardService, PortForwardService>();
            serviceCollection.AddSingleton<ILanClientService, LanClientService>();
            serviceCollection.AddSingleton<IVpnService, VpnService>();
            serviceCollection.AddSingleton<ITailscaleStatusService, TailscaleStatusService>();
            serviceCollection.AddSingleton<ITailscaleConfigurationService, TailscaleConfigurationService>();
            serviceCollection.AddSingleton<IVpnLiveStatusService, VpnLiveStatusService>();
            serviceCollection.AddSingleton<VpnOperationIntentService>();
            serviceCollection.AddSingleton<IVpnSummaryService, VpnSummaryService>();
            serviceCollection.AddSingleton(sp => new VpnScheduleService(
                Dispatcher,
                sp.GetRequiredService<IVpnService>(),
                sp.GetRequiredService<IVpnSummaryService>(),
                sp.GetRequiredService<TimelineService>(),
                sp.GetRequiredService<IClock>(),
                sp.GetRequiredService<ApplicationDataPathProvider>()));
            serviceCollection.AddSingleton<VpnViewModel>();
            serviceCollection.AddSingleton<MaintenanceViewModel>();
            serviceCollection.AddSingleton<UpdateService>();
            serviceCollection.AddSingleton<IClock, SystemClock>();
            serviceCollection.AddSingleton<BlockedServiceMutationService>();
            serviceCollection.AddSingleton<IAdGuardServiceCatalogueProvider>(sp =>
                new AdGuardServiceCatalogueProvider(
                    sp.GetRequiredService<IRouterManagerProvider>(), Dispatcher));
            serviceCollection.AddSingleton(sp => new AdGuardServiceScheduleService(
                Dispatcher,
                sp.GetRequiredService<BlockedServiceMutationService>(),
                sp.GetRequiredService<NotificationService>(),
                sp.GetRequiredService<IClock>(),
                sp.GetRequiredService<ApplicationDataPathProvider>()));
            serviceCollection.AddSingleton<AdGuardServiceScheduleViewModel>();
            serviceCollection.AddSingleton<AdGuardProtectionNotificationTracker>();
            serviceCollection.AddSingleton<AdGuardAvailabilityService>();
            serviceCollection.AddSingleton<AdGuardMaintenanceStateService>();
            serviceCollection.AddSingleton<NewDeviceNotificationTracker>();
            serviceCollection.AddSingleton<TimelineViewModel>();
            // The dashboard window and read-only projections share this single
            // application state instance.
            serviceCollection.AddSingleton<DashboardViewModel>();
            serviceCollection.AddSingleton<ClientsViewModel>();
            serviceCollection.AddTransient<KnownDevicesViewModel>();
            serviceCollection.AddSingleton<RouterLogsViewModel>();
            serviceCollection.AddSingleton<ISqmManagementService, SqmManagementService>();
            serviceCollection.AddSingleton<SqmManagementViewModel>();
            serviceCollection.AddSingleton<IPluginPackageService, PluginPackageService>();
            serviceCollection.AddSingleton<IPluginPackageMutationService, PluginPackageMutationService>();
            serviceCollection.AddSingleton<PluginPackagesViewModel>();
            // This is existing Analytics state, retained so read-only surfaces can project it.
            serviceCollection.AddSingleton<DataStatisticsViewModel>();
            // The Overview and Network Health tab project the same read-only state.
            serviceCollection.AddSingleton<NetworkHealthViewModel>();
            serviceCollection.AddSingleton<ProtectionViewModel>();
            serviceCollection.AddTransient<GlobalSearchViewModel>();
            serviceCollection.AddTransient<SettingsViewModel>();
            _services = serviceCollection.BuildServiceProvider();
#if DEBUG
            _services.GetRequiredService<PassLockDiagnostics>().StartDispatcherProbe(Dispatcher);
#endif
            _ = Services.GetRequiredService<ActivityLogService>();
            Services.GetRequiredService<IRouterPilotDevLog>().Write(RouterPilotDevLogCategory.App, "RouterPilot started");

            StartupDiagnostics.Write("Startup phase started: notification history initialization.");
            await Services.GetRequiredService<NotificationService>()
                .InitializeAsync();
            StartupDiagnostics.Write("Startup phase completed: notification history initialization.");
            StartupDiagnostics.Write("Startup phase started: maintenance history initialization.");
            await Services.GetRequiredService<MaintenanceHistoryService>()
                .InitializeAsync();
            StartupDiagnostics.Write("Startup phase completed: maintenance history initialization.");
            StartupDiagnostics.Write("Startup phase started: timeline initialization.");
            _ = Services.GetRequiredService<TimelineService>().InitializeAsync();
            StartupDiagnostics.Write("Startup phase completed: timeline initialization dispatched.");
            Services.GetRequiredService<ActivityLogService>().Refresh();
            StartupDiagnostics.Write("Startup phase started: metric history initialization.");
            await Services.GetRequiredService<IMetricHistoryService>().InitializeAsync();
            StartupDiagnostics.Write("Startup phase completed: metric history initialization.");
            StartupDiagnostics.Write("Startup phase started: client presence service resolution.");
            _ = Services.GetRequiredService<IClientPresenceHistoryService>();
            StartupDiagnostics.Write("Startup phase completed: client presence service resolution.");
            StartupDiagnostics.Write("Startup phase started: internet speed history initialization.");
            _ = Services.GetRequiredService<IInternetSpeedTestService>().InitializeAsync();
            StartupDiagnostics.Write("Startup phase completed: internet speed history initialization dispatched.");
            StartupDiagnostics.Write("Startup phase started: AdGuard schedule initialization.");
            await Services.GetRequiredService<AdGuardServiceScheduleService>()
                .InitializeAsync();
            StartupDiagnostics.Write("Startup phase completed: AdGuard schedule initialization.");
            StartupDiagnostics.Write("Startup phase started: VPN schedule initialization.");
            await Services.GetRequiredService<VpnScheduleService>().InitializeAsync();
            StartupDiagnostics.Write("Startup phase completed: VPN schedule initialization.");

            StartupDiagnostics.Write("Startup phase started: user settings load and theme setup.");
            AppSettings savedSettings = Services
                .GetRequiredService<SettingsService>()
                .Load();
            ThemeService.Initialize(savedSettings.Theme);
            Services.GetRequiredService<TemperatureDisplayService>()
                .SetUnit(savedSettings.TemperatureUnit);
            StartupDiagnostics.Write("Startup phase completed: user settings load and theme setup.");

            if (!HasUsableSavedSettings())
            {
                StartupDiagnostics.Write("Startup selected first-run setup because usable saved router settings were not available.");
                ShutdownMode = ShutdownMode.OnExplicitShutdown;
                StartupDiagnostics.Write("First-run window construction started.");
                Window settingsWindow = CreateFirstRunSettingsWindow();
                settingsWindow.Closed += (_, _) =>
                {
                    if (_dashboardWindow is null && !IsExitRequested)
                    {
                        StartupDiagnostics.Write("First-run setup closed before dashboard creation; shutting down.");
                        Shutdown();
                    }
                };
                StartupDiagnostics.Write("First-run window construction completed.");
                MainWindow = settingsWindow;
                StartupDiagnostics.Write("First-run window display started.");
                settingsWindow.Show();
                StartupDiagnostics.Write("First-run window display completed.");
                return;
            }

            StartupDiagnostics.Write("Startup phase started: main window construction and display.");
            StartMainApplication();
            StartupDiagnostics.Write("Main application window startup completed.");
        }

        public void CompleteFirstRun(Window settingsWindow)
        {
            if (!HasUsableSavedSettings())
            {
                MessageBox.Show(
                    "The router settings are incomplete or the saved password could not be read.",
                    "RouterPilot Setup",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            StartMainApplication();
            settingsWindow.Close();
        }

        private void StartMainApplication()
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;

            if (_dashboardWindow is null)
            {
                StartupDiagnostics.Write("Dashboard construction started.");
                _dashboardWindow = new DashboardWindow();
                StartupDiagnostics.Write("Dashboard construction completed.");
                _dashboardWindow.Closed += (_, _) =>
                {
                    if (IsExitRequested)
                        _dashboardWindow = null;
                };
            }

            _trayManager ??= new TrayManager(
                ShowDashboard,
                RefreshDashboard,
                ExitApplication);

            MainWindow = _dashboardWindow;
            bool activateAfterStartup = _activationRequestedDuringStartup;
            _activationRequestedDuringStartup = false;
            StartupDiagnostics.Write("Dashboard display started.");
            ShowDashboard();
            StartupDiagnostics.Write("Dashboard display completed.");

            if (activateAfterStartup)
                Dispatcher.BeginInvoke(ShowDashboard);
        }

        private void RequestDashboardActivation()
        {
            if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
                return;

            Dispatcher.BeginInvoke(() =>
            {
                if (IsExitRequested)
                    return;

                if (_dashboardWindow is null)
                {
                    _activationRequestedDuringStartup = true;
                    return;
                }

                _activationRequestedDuringStartup = false;
                ShowDashboard();
            });
        }

        public void HideDashboard()
        {
            if (_dashboardWindow is null || IsExitRequested)
                return;

            Services.GetRequiredService<PassLockLifecycleService>().MinimizedToTray();
            _dashboardWindow.Hide();

            if (!_trayNoticeShown)
            {
                _trayManager?.ShowStillRunningMessage();
                _trayNoticeShown = true;
            }
        }

        public void ShowDashboard()
        {
            if (_dashboardWindow is null)
                return;

            if (!_dashboardWindow.IsVisible)
                _dashboardWindow.Show();

            if (_dashboardWindow.WindowState == WindowState.Minimized)
                _dashboardWindow.WindowState = WindowState.Normal;

            _dashboardWindow.Activate();
            _dashboardWindow.Topmost = true;
            _dashboardWindow.Topmost = false;
            _dashboardWindow.Focus();
        }

        private void RefreshDashboard() => _ = RefreshDashboardAsync();

        private async Task RefreshDashboardAsync()
        {
            try
            {
                ShowDashboard();
                if (_dashboardWindow is not null)
                    await _dashboardWindow.RefreshNowAsync();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Tray dashboard refresh failed ({DiagnosticRedactor.FailureCategory(ex)}).");
            }
        }

        private void ExitApplication() => _ = ExitApplicationSafelyAsync();

        private async Task ExitApplicationSafelyAsync()
        {
            try
            {
                await ExitApplicationAsync();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Tray application exit failed ({DiagnosticRedactor.FailureCategory(ex)}).");
            }
        }

        public Task RestartAsync() => ExitApplicationAsync(Environment.ProcessPath);

        private async Task ExitApplicationAsync(string? restartPath = null)
        {
            IsExitRequested = true;
            _trayManager?.Dispose();
            _trayManager = null;

            if (_dashboardWindow is not null)
            {
                await _dashboardWindow.PrepareForShutdownAsync();
                _dashboardWindow.Close();
            }

            _dashboardWindow = null;

            if (_services is not null)
            {
                try
                {
                    await _services.GetRequiredService<AdGuardServiceScheduleService>().DisposeAsync();
                }
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Unable to flush AdGuard service schedules during shutdown ({ex.GetType().Name}).");
                }

                try
                {
                    await _services
                        .GetRequiredService<MaintenanceHistoryService>()
                        .FlushAsync();
                }
                catch (OperationCanceledException)
                {
                }
                catch (Exception ex)
                {
                    Debug.WriteLine(
                        $"Unable to flush maintenance history during shutdown ({ex.GetType().Name}).");
                }

                try
                {
                    await _services.GetRequiredService<TimelineService>().FlushAsync();
                }
                catch (OperationCanceledException)
                {
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Unable to flush Timeline history during shutdown ({ex.GetType().Name}).");
                }

                try
                {
                    await _services.GetRequiredService<VpnScheduleService>().FlushAsync();
                }
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Unable to flush VPN schedules during shutdown ({ex.GetType().Name}).");
                }

                try
                {
                    await _services.GetRequiredService<IMetricHistoryService>().FlushAsync();
                }
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Unable to flush metric history during shutdown ({ex.GetType().Name}).");
                }

                try
                {
                    await _services
                        .GetRequiredService<NotificationService>()
                        .DisposeAsync();
                }
                catch (OperationCanceledException)
                {
                }
                catch (Exception ex)
                {
                    Debug.WriteLine(
                        $"Unable to flush notification history during shutdown ({ex.GetType().Name}).");
                }

                try
                {
                    await _services.DisposeAsync();
                }
                catch (Exception ex)
                {
                    Debug.WriteLine(
                        $"Unable to dispose application services cleanly ({ex.GetType().Name}).");
                }

                _services = null;
            }

            if (_singleInstance is not null)
            {
                await _singleInstance.DisposeAsync();
                _singleInstance = null;
            }

            if (!string.IsNullOrWhiteSpace(restartPath))
            {
                Process.Start(new ProcessStartInfo(restartPath)
                {
                    UseShellExecute = true
                });
            }

            Shutdown();
        }

        protected override void OnExit(ExitEventArgs e)
        {
#if DEBUG
            DevelopmentCrashDiagnostics.Write("AppExit", $"reason={e.ApplicationExitCode} exitCode={Environment.ExitCode}");
#endif
            StartupDiagnostics.Write($"Application shutdown requested; exit code {Environment.ExitCode}.");
            if (_services is not null)
            {
                try
                {
                    Services.GetRequiredService<IClientPresenceHistoryService>().CloseSession();
                }
                catch
                {
                    // Shutdown must continue even if optional local history cannot be flushed.
                }
                try
                {
                    // Cancel app-owned Analytics preloading before application
                    // services begin shutting down; it may be active without an
                    // Analytics view in the visual tree.
                    Services.GetRequiredService<DataStatisticsViewModel>().Dispose();
                }
                catch
                {
                    // Shutdown must continue even if optional Analytics cleanup fails.
                }
            }
            _trayManager?.Dispose();
            _singleInstance?.Dispose();
            _singleInstance = null;
            base.OnExit(e);
        }

        private static string? GetOtherRouterPilotExecutablePath()
        {
            foreach (Process process in Process.GetProcessesByName("RouterPilot"))
            {
                try
                {
                    if (process.Id == Environment.ProcessId)
                        continue;
                    string? path = process.MainModule?.FileName;
                    if (!string.IsNullOrWhiteSpace(path))
                        return path;
                }
                catch (Exception exception) when (
                    exception is InvalidOperationException or System.ComponentModel.Win32Exception or System.NotSupportedException)
                {
                    // The mutex remains authoritative; in Debug, unknown ownership
                    // must not silently activate a possibly installed build.
                    return "<executable path unavailable>";
                }
                finally
                {
                    process.Dispose();
                }
            }
            return null;
        }

        private static bool PathsEqual(string? first, string? second) =>
            !string.IsNullOrWhiteSpace(first) &&
            !string.IsNullOrWhiteSpace(second) &&
            string.Equals(first, second, StringComparison.OrdinalIgnoreCase);

        private bool HasUsableSavedSettings()
        {
            try
            {
                var settingsService = Services.GetRequiredService<SettingsService>();
                AppSettings settings = settingsService.Load();

                if (string.IsNullOrWhiteSpace(settings.RouterHost) ||
                    string.IsNullOrWhiteSpace(settings.Username))
                {
                    StartupDiagnostics.Write("Saved router settings are unusable: host or username is missing.");
                    return false;
                }

                if (!settings.RememberPassword ||
                    string.IsNullOrWhiteSpace(settings.EncryptedPassword))
                {
                    StartupDiagnostics.Write("Saved router settings are unusable: remembered password is unavailable.");
                    return false;
                }

                string password = settingsService.DecryptPassword(
                    settings.EncryptedPassword);

                bool usable = !string.IsNullOrWhiteSpace(password);
                StartupDiagnostics.Write(usable
                    ? "Saved router settings passed credential availability checks."
                    : "Saved router settings are unusable: the remembered password could not be decrypted.");
                return usable;
            }
            catch (Exception exception)
            {
                StartupDiagnostics.Write($"Saved router settings validation failed ({exception.GetType().Name}).");
                return false;
            }
        }

        private static Window CreateFirstRunSettingsWindow()
        {
            StartupDiagnostics.Write("First-run SettingsView construction started.");
            SettingsView settingsView = new();
            StartupDiagnostics.Write("First-run SettingsView construction completed.");
            return new Window
            {
                Title = "RouterPilot Setup",
                Width = 920,
                Height = 700,
                MinWidth = 760,
                MinHeight = 560,
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                Content = settingsView
            };
        }

    }
}
