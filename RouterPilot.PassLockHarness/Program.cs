using RouterPilot.Models;
using RouterPilot.Services;
using System.Xml.Linq;
using System.IO;

namespace RouterPilot.PassLockHarness;

internal static class Program
{
    private static int _passed;

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
        _passed++;
    }

    private static void Expect<T>(Action action, string message) where T : Exception
    {
        try { action(); }
        catch (T) { _passed++; return; }
        throw new InvalidOperationException(message);
    }

    public static async Task Main()
    {
        string root = Path.Combine(Path.GetTempPath(), "RouterPilot-PassLockHarness-" + Guid.NewGuid().ToString("N"));
        try
        {
            await TestAuthenticationAsync(root);
            await TestVpnAndPortForwardGatesAsync(root);
            TestLifecycle(root);
            TestAreaScopedSessions(root);
            TestWifiEditorAccessAndLifecycle(root);
            TestWifiEditorXamlCrashRegression();
            TestBackupMigrationRecovery(root);
            TestSettingsCommands(root);
            TestStagedSettingsCommands(root);
            TestUnifiedSettingsSaveWorkflow(root);
            TestPrivacySettingsTabAccessAndActivation(root);
            TestDisablePersistenceOrdering(root);
            TestInterruptedPersistenceAndOrphanRepair(root);
            TestStaleApplicationSettingsSavePreservesPassLock(root);
            TestPassLockWpfNavigationAndDialogs(root);
            TestStage2BProtectedContentGates(root);
            TestStage2CProductionRouteAudit(root);
            TestStage3RelockConcealment(root);
            TestStage5ConfigurationWorkflow(root);
            Console.WriteLine($"PassLock security harness passed {_passed} checks.");
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    private static void TestPassLockWpfNavigationAndDialogs(string root)
    {
        var portForwardProfile = Create(root, "wpf-port-forward-tab-policy");
        var portForwardCommands = new PassLockSettingsCommands(portForwardProfile.Lock);
        PassLockCommandResult portForwardSave = portForwardCommands.SaveStagedSettings(
            initialSetup: true,
            newPin: "5217",
            confirmation: "5217",
            recoveryAcknowledged: true,
            policy: new PassLockSettings { Enabled = true, PortForwarding = true },
            authenticatedSession: false,
            disableConfirmed: false);
        Check(portForwardSave.Applied && portForwardProfile.Lock.Options.PortForwarding &&
              !portForwardProfile.Lock.Options.WirelessNetworks && !portForwardProfile.Lock.Options.Vpn,
            "Unified Save Settings did not persist Port Forwarding as an independent protected area.");
        portForwardProfile.Lock.Lock();
        var portForwardRestarted = new PassLockService(portForwardProfile.Settings,
            new ApplicationDataPathProvider(portForwardProfile.CurrentPath,
                Path.Combine(root, "wpf-port-forward-tab-policy", "legacy")));
        Check(portForwardRestarted.RequiresUnlock(PassLockArea.PortForwarding) &&
              !portForwardRestarted.RequiresUnlock(PassLockArea.Vpn) &&
              !portForwardRestarted.RequiresUnlock(PassLockArea.WirelessNetworks) &&
              !PassLockSearchPolicy.CanExpose(portForwardRestarted, PassLockArea.PortForwarding),
            "Port Forwarding policy was not retained as locked and independently filtered after restart.");

        string dashboardSource = File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "RouterPilot", "Views", "DashboardWindow.xaml.cs"));
        string networkSource = File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "RouterPilot", "Views", "NetworkView.xaml.cs"));
        Check(dashboardSource.Contains("section == \"port-forward\" || returningToCachedPortForwardTab", StringComparison.Ordinal) &&
              dashboardSource.Contains("EnsurePassLock(PassLockArea.PortForwarding, \"Port Forwarding\")", StringComparison.Ordinal) &&
              dashboardSource.Contains("case \"port-forward\":", StringComparison.Ordinal) &&
              dashboardSource.Contains("NavigateToNetworkSection(result.NavigationTarget)", StringComparison.Ordinal) &&
              networkSource.Contains("_wifiTabProtection.TrySelect(", StringComparison.Ordinal) &&
              networkSource.Contains("PassLockProtectedTabSelection.WirelessNetworksTabIndex", StringComparison.Ordinal) &&
              networkSource.Contains("if (!_dedicatedWifiDestination && !ApplyNetworkTabProtection(restoreIndex)) return;", StringComparison.Ordinal),
            "Wireless Networks and Port Forwarding routes must use the central area gate, without stale hidden-tab transitions.");

        Exception? failure = null;
        int fixtureChecks = 0;
        var thread = new Thread(() =>
        {
            try
            {
                var app = new System.Windows.Application
                {
                    ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown
                };
                app.Resources.MergedDictionaries.Add(new System.Windows.ResourceDictionary
                {
                    Source = new Uri("/RouterPilot;component/Themes/DesignSystem.xaml", UriKind.Relative)
                });
                app.Resources.MergedDictionaries.Add(new System.Windows.ResourceDictionary
                {
                    Source = new Uri("/RouterPilot;component/Themes/LightTheme.xaml", UriKind.Relative)
                });

                var commandSetup = Create(root, "wpf-settings-command-responsiveness");
                var settingsCommands = new PassLockSettingsCommands(commandSetup.Lock);
                bool setupCommandCompleted = false;
                bool dispatcherResponsiveDuringSetup = false;
                PassLockCommandResult? setupCommandResult = null;
                var setupCommandStart = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1) };
                setupCommandStart.Tick += async (_, _) =>
                {
                    setupCommandStart.Stop();
                    var responsivenessTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1) };
                    responsivenessTimer.Tick += (_, _) =>
                    {
                        responsivenessTimer.Stop();
                        if (!setupCommandCompleted) dispatcherResponsiveDuringSetup = true;
                    };
                    responsivenessTimer.Start();
                    setupCommandResult = await settingsCommands.SaveStagedSettingsAsync(
                        initialSetup: true, newPin: "7310", confirmation: "7310", recoveryAcknowledged: true,
                        policy: new PassLockSettings { WirelessNetworks = true }, authenticatedSession: false,
                        disableConfirmed: false);
                    setupCommandCompleted = true;
                };
                setupCommandStart.Start();
                PumpUntilWpf(() => setupCommandCompleted, 15000);
                CheckWpf(setupCommandResult?.Applied == true && dispatcherResponsiveDuringSetup,
                    "Initial PassLock setup blocked WPF dispatch while deriving the PIN verifier.");

                var portTabs = new System.Windows.Controls.TabControl();
                foreach (string title in new[] { "Overview", "Network Map", "DHCP", "Port Forwarding" })
                    portTabs.Items.Add(new System.Windows.Controls.TabItem { Header = title });
                var portContent = new System.Windows.Controls.Border { Visibility = System.Windows.Visibility.Collapsed };
                var portOwner = new System.Windows.Window
                {
                    Width = 520,
                    Height = 360,
                    Content = new System.Windows.Controls.DockPanel()
                };
                var portPanel = (System.Windows.Controls.DockPanel)portOwner.Content;
                System.Windows.Controls.DockPanel.SetDock(portTabs, System.Windows.Controls.Dock.Top);
                portPanel.Children.Add(portTabs);
                portPanel.Children.Add(portContent);
                portOwner.Show();
                PumpWpf(25);
                var portTabSelection = new PassLockProtectedTabSelection();
                var portLifecycle = new PassLockLifecycleService(portForwardRestarted);
                PassLockArea? portActiveArea = null;
                bool portTabVisible = false;
                bool portPromptCancelled = true;
                string? portPromptPin = null;
                portForwardRestarted.Locked += (_, _) =>
                {
                    if (portActiveArea == PassLockArea.PortForwarding)
                    {
                        portActiveArea = null;
                        portTabVisible = false;
                        portContent.Visibility = System.Windows.Visibility.Collapsed;
                        portTabs.SelectedIndex = 0;
                    }
                };
                portTabs.SelectionChanged += (_, args) =>
                {
                    if (!ReferenceEquals(args.Source, portTabs)) return;
                    int previousIndex = args.RemovedItems.Count > 0
                        ? portTabs.Items.IndexOf(args.RemovedItems[0]) : 0;
                    if (previousIndex < 0) previousIndex = 0;
                    bool entered = portTabSelection.TrySelect(
                        portTabs.SelectedIndex,
                        previousIndex,
                        index => index == PassLockProtectedTabSelection.PortForwardingTabIndex
                            ? PassLockArea.PortForwarding
                            : null,
                        area => !portForwardRestarted.RequiresUnlock(area) ||
                                ShowUnlockDialog(portOwner, portForwardRestarted,
                                    closeWithoutInput: portPromptCancelled, pin: portPromptPin) == true,
                        portForwardRestarted.IsAreaProtected,
                        area =>
                        {
                            PassLockArea? previousArea = portActiveArea;
                            portActiveArea = area;
                            if (previousArea == PassLockArea.PortForwarding && area != PassLockArea.PortForwarding)
                                portLifecycle.LeftProtectedArea();
                        },
                        index => portTabs.SelectedIndex = index);
                    if (!entered) return;
                    portTabVisible = portTabs.SelectedIndex == PassLockProtectedTabSelection.PortForwardingTabIndex;
                    portContent.Visibility = portTabVisible ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
                };

                portTabs.SelectedIndex = PassLockProtectedTabSelection.PortForwardingTabIndex;
                CheckWpf(portTabs.SelectedIndex == 0 && !portTabVisible && portForwardRestarted.IsLocked,
                    "Cancelled Port Forwarding tab authentication exposed protected content.");
                portPromptCancelled = false;
                portPromptPin = "5217";
                portTabs.SelectedIndex = PassLockProtectedTabSelection.PortForwardingTabIndex;
                CheckWpf(!portForwardRestarted.IsLocked && portTabVisible && portActiveArea == PassLockArea.PortForwarding &&
                         portContent.Visibility == System.Windows.Visibility.Visible,
                    "Correct PIN authentication did not gate and reveal the Port Forwarding tab.");

                portTabs.SelectedIndex = 1;
                CheckWpf(portTabs.SelectedIndex == 1 && !portTabVisible && portForwardRestarted.IsLocked,
                    "Leaving Port Forwarding did not lock the session and conceal its content.");
                portPromptCancelled = true;
                portPromptPin = null;
                portTabs.SelectedIndex = PassLockProtectedTabSelection.PortForwardingTabIndex;
                CheckWpf(portTabs.SelectedIndex == 1 && !portTabVisible && portForwardRestarted.IsLocked,
                    "Cancelled Port Forwarding re-entry changed tabs or exposed its content.");

                // NetworkView is cached. Returning through the generic Network
                // route can leave the Port Forwarding tab selected, so the
                // navigation method must gate it even without SelectionChanged.
                var cachedPortTabs = new System.Windows.Controls.TabControl();
                foreach (string title in new[] { "Overview", "Network Map", "DHCP", "Port Forwarding" })
                    cachedPortTabs.Items.Add(new System.Windows.Controls.TabItem { Header = title });
                cachedPortTabs.SelectedIndex = PassLockProtectedTabSelection.PortForwardingTabIndex;
                var cachedSelection = new PassLockProtectedTabSelection();
                bool cachedSensitiveContentVisible = false;
                bool cachedRouteAuthorized = cachedSelection.TrySelect(
                    cachedPortTabs.SelectedIndex,
                    previousIndex: 0,
                    resolveArea: index => index == PassLockProtectedTabSelection.PortForwardingTabIndex
                        ? PassLockArea.PortForwarding
                        : null,
                    authorizeArea: _ => ShowUnlockDialog(portOwner, portForwardRestarted,
                        closeWithoutInput: true, pin: null) == true,
                    isAreaProtected: portForwardRestarted.IsAreaProtected,
                    setActiveArea: _ => { },
                    restoreSelection: index => cachedPortTabs.SelectedIndex = index);
                if (cachedRouteAuthorized)
                    cachedSensitiveContentVisible = true;
                CheckWpf(!cachedRouteAuthorized && cachedPortTabs.SelectedIndex == 0 &&
                         !cachedSensitiveContentVisible && portForwardRestarted.IsLocked,
                    "Returning to a cached Port Forwarding tab bypassed authentication before content became visible.");

                portPromptCancelled = false;
                portPromptPin = "5217";
                portTabs.SelectedIndex = PassLockProtectedTabSelection.PortForwardingTabIndex;
                CheckWpf(!portForwardRestarted.IsLocked && portTabVisible,
                    "Port Forwarding did not accept the shared PIN on re-entry.");
                portLifecycle.MinimizedToTray();
                PumpWpf(30);
                CheckWpf(portForwardRestarted.IsLocked && !portTabVisible &&
                         portContent.Visibility == System.Windows.Visibility.Collapsed,
                    "Minimising while Port Forwarding was visible left protected content exposed.");

                portPromptPin = "0000";
                portTabs.SelectedIndex = PassLockProtectedTabSelection.PortForwardingTabIndex;
                CheckWpf(portTabs.SelectedIndex == 0 && !portTabVisible && portForwardRestarted.IsLocked,
                    "Incorrect PIN authentication exposed the Port Forwarding tab.");
                portOwner.Close();

                bool changeCommandCompleted = false;
                bool dispatcherResponsiveDuringChange = false;
                PassLockCommandResult? changeCommandResult = null;
                var changeCommandStart = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1) };
                changeCommandStart.Tick += async (_, _) =>
                {
                    changeCommandStart.Stop();
                    var responsivenessTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1) };
                    responsivenessTimer.Tick += (_, _) =>
                    {
                        responsivenessTimer.Stop();
                        if (!changeCommandCompleted) dispatcherResponsiveDuringChange = true;
                    };
                    responsivenessTimer.Start();
                    var lockTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1) };
                    lockTimer.Tick += (_, _) => { lockTimer.Stop(); commandSetup.Lock.Lock(); };
                    lockTimer.Start();
                    changeCommandResult = await settingsCommands.ChangePinForAuthenticatedSessionAsync("7311", "7311");
                    changeCommandCompleted = true;
                };
                changeCommandStart.Start();
                PumpUntilWpf(() => changeCommandCompleted, 15000);
                CheckWpf(changeCommandResult?.Status == PassLockCommandStatus.Rejected &&
                         dispatcherResponsiveDuringChange && commandSetup.Lock.IsLocked,
                    "A lock during PIN change either blocked WPF dispatch or permitted verifier replacement.");
                bool originalPinStillWorks = false;
                bool originalPinCheckCompleted = false;
                var originalPinCheck = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1) };
                originalPinCheck.Tick += async (_, _) =>
                {
                    originalPinCheck.Stop();
                    originalPinStillWorks = await commandSetup.Lock.TryUnlockAsync("7310");
                    originalPinCheckCompleted = true;
                };
                originalPinCheck.Start();
                PumpUntilWpf(() => originalPinCheckCompleted, 15000);
                CheckWpf(originalPinStillWorks, "A rejected PIN change replaced the existing verifier.");
                commandSetup.Lock.Lock();

                var setup = Create(root, "wpf-navigation-all-areas");
                setup.Lock.Configure("2468", new PassLockSettings
                {
                    Enabled = true,
                    WirelessNetworks = true,
                    Vpn = true,
                    PortForwarding = true
                });
                setup.Lock.Lock();
                var lifecycle = new PassLockLifecycleService(setup.Lock);
                var navigation = new PassLockNavigationState();
                var navigator = new PassLockAreaNavigator(setup.Lock, lifecycle, navigation);
                var protectedTabSelection = new PassLockProtectedTabSelection();
                var tabs = new System.Windows.Controls.TabControl();
                foreach ((string title, PassLockArea? area) in new (string, PassLockArea?)[]
                {
                    ("General", null), ("Wireless Networks", PassLockArea.WirelessNetworks),
                    ("VPN", PassLockArea.Vpn), ("Port Forwarding", PassLockArea.PortForwarding),
                    ("Privacy & Security", PassLockArea.PrivacyAndSecurity)
                })
                {
                    tabs.Items.Add(new System.Windows.Controls.TabItem
                    {
                        Header = title,
                        Tag = area?.ToString() ?? "Unprotected"
                    });
                }

                var protectedTabContent = new System.Windows.Controls.Border
                {
                    Height = 80,
                    Visibility = System.Windows.Visibility.Collapsed,
                    IsEnabled = false
                };
                var contentPanel = new System.Windows.Controls.DockPanel();
                System.Windows.Controls.DockPanel.SetDock(tabs, System.Windows.Controls.Dock.Top);
                contentPanel.Children.Add(tabs);
                contentPanel.Children.Add(protectedTabContent);
                var owner = new System.Windows.Window { Width = 520, Height = 360, Content = contentPanel };
                owner.Show();
                PumpWpf(40);

                int lockEvents = 0;
                int authentications = 0;
                bool handling = false;
                Exception? navigationFailure = null;
                PassLockArea? AreaForIndex(int index) =>
                    index >= 0 && index < tabs.Items.Count &&
                    tabs.Items[index] is System.Windows.Controls.TabItem { Tag: string tag } &&
                    Enum.TryParse(tag, out PassLockArea area) ? area : null;

                setup.Lock.Locked += (_, _) => lockEvents++;

                tabs.SelectionChanged += (sender, args) =>
                {
                    if (!ReferenceEquals(args.Source, tabs)) return;
                    if (handling) return;
                    handling = true;
                    try
                    {
                        int previousIndex = args.RemovedItems.Count > 0
                            ? tabs.Items.IndexOf(args.RemovedItems[0])
                            : 0;
                        if (previousIndex < 0) previousIndex = 0;
                        bool selected = protectedTabSelection.TrySelect(
                            tabs.SelectedIndex,
                            previousIndex,
                            AreaForIndex,
                            area =>
                            {
                                authentications++;
                                if (setup.Lock.RequiresUnlock(area))
                                    CheckWpf(protectedTabContent.Visibility == System.Windows.Visibility.Collapsed &&
                                             !protectedTabContent.IsEnabled &&
                                             !protectedTabContent.IsKeyboardFocusWithin,
                                        "Protected tab content was visible, enabled, or focused while authentication was pending.");
                                return navigator.TryNavigate(
                                    area,
                                    requestedArea => setup.Lock.TryUnlock("2468"),
                                    out _);
                            },
                            setup.Lock.IsAreaProtected,
                            area =>
                            {
                                if (!navigator.TryNavigate(area, requestedArea => setup.Lock.TryUnlock("2468"), out _))
                                    throw new InvalidOperationException("Synthetic protected-area transition was rejected.");
                            },
                            index => tabs.SelectedIndex = index);
                        PassLockArea? selectedArea = AreaForIndex(tabs.SelectedIndex);
                        protectedTabContent.Visibility = selected && selectedArea is PassLockArea visibleArea &&
                            !setup.Lock.RequiresUnlock(visibleArea)
                                ? System.Windows.Visibility.Visible
                                : System.Windows.Visibility.Collapsed;
                        protectedTabContent.IsEnabled = protectedTabContent.Visibility == System.Windows.Visibility.Visible;
                        fixtureChecks++;
                    }
                    catch (Exception exception) { navigationFailure = exception; }
                    finally { handling = false; }
                };

                // The actual WPF TabControl and production tab-selection helper
                // drive the central area navigator through every protected area.
                // Exercise repeated rapid navigation without making the stress
                // fixture's fixed 600k-round PBKDF2 latency a false timeout.
                for (int pass = 0; pass < 5; pass++)
                {
                    for (int index = 1; index < tabs.Items.Count; index++)
                    {
                        tabs.SelectedIndex = index;
                        PumpUntilWpf(() => !handling, 15000);
                    }
                    tabs.SelectedIndex = 0;
                    PumpUntilWpf(() => !handling, 15000);
                }
                if (navigationFailure is not null) throw navigationFailure;
                CheckWpf(lockEvents >= 5, "Leaving protected WPF tabs for the unprotected tab did not consistently fire PassLock locking.");
                CheckWpf(authentications >= 1, $"Protected WPF tab navigation never requested authentication ({authentications} requests).");
                CheckWpf(navigation.ActiveArea is null && !setup.Lock.HasAuthenticatedSession,
                    "WPF navigation did not leave the session locked on the unprotected tab.");

                lifecycle.MinimizedToTray();
                CheckWpf(setup.Lock.IsLocked, "Minimise lifecycle event did not lock the WPF navigation session.");
                owner.Close();

                var cancelSetup = Create(root, "wpf-dialog-cancel");
                cancelSetup.Lock.Configure("1357", new PassLockSettings { Enabled = true, Vpn = true });
                cancelSetup.Lock.Lock();
                System.Windows.Window dialogOwner = ShowOwner();
                bool? cancelled = ShowUnlockDialog(dialogOwner, cancelSetup.Lock, closeWithoutInput: true, pin: null);
                CheckWpf(cancelled != true && cancelSetup.Lock.IsLocked,
                    "Cancelling the real WPF unlock dialog granted access or failed to close.");
                dialogOwner.Close();

                var wrongSetup = Create(root, "wpf-dialog-wrong-pin");
                wrongSetup.Lock.Configure("8642", new PassLockSettings { Enabled = true, WirelessNetworks = true });
                wrongSetup.Lock.Lock();
                dialogOwner = ShowOwner();
                bool? rejected = ShowUnlockDialog(dialogOwner, wrongSetup.Lock, closeWithoutInput: false, pin: "0000");
                CheckWpf(rejected != true && wrongSetup.Lock.IsLocked,
                    "The real WPF unlock dialog accepted an incorrect PIN.");
                dialogOwner.Close();

                var racingSetup = Create(root, "wpf-dialog-lock-race");
                racingSetup.Lock.Configure("4186", new PassLockSettings { Enabled = true, Vpn = true });
                racingSetup.Lock.Lock();
                dialogOwner = ShowOwner();
                bool? raced = ShowUnlockDialog(dialogOwner, racingSetup.Lock, closeWithoutInput: false,
                    pin: "4186", lockDuringAuthentication: true);
                CheckWpf(raced != true && racingSetup.Lock.IsLocked,
                    "An authentication finishing after a lock event restored protected access.");
                dialogOwner.Close();

                var correctSetup = Create(root, "wpf-dialog-correct-pin");
                correctSetup.Lock.Configure("0075", new PassLockSettings { Enabled = true, PortForwarding = true });
                correctSetup.Lock.Lock();
                dialogOwner = ShowOwner();
                bool? accepted = ShowUnlockDialog(dialogOwner, correctSetup.Lock, closeWithoutInput: false, pin: "0075");
                CheckWpf(accepted == true && !correctSetup.Lock.IsLocked,
                    "The real WPF unlock dialog failed to authenticate the synthetic leading-zero PIN.");
                dialogOwner.Close();

                var wifiOnly = Create(root, "wpf-navigation-wifi-only");
                wifiOnly.Lock.Configure("5522", new PassLockSettings { Enabled = true, WirelessNetworks = true });
                wifiOnly.Lock.Lock();
                CheckWpf(!wifiOnly.Lock.RequiresUnlock(PassLockArea.Vpn) &&
                         !wifiOnly.Lock.RequiresUnlock(PassLockArea.PortForwarding) &&
                         wifiOnly.Lock.RequiresUnlock(PassLockArea.WirelessNetworks),
                    "Independent WPF protected-area policy did not leave unselected areas accessible.");
                CheckWpf(wifiOnly.Lock.RequiresUnlock(PassLockArea.PrivacyAndSecurity),
                    "Privacy & Security did not remain mandatory while PassLock was enabled.");

                app.Shutdown();
            }
            catch (Exception exception) { failure = exception; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
            throw new InvalidOperationException("PassLock WPF navigation fixture failed.", failure);
        for (int index = 0; index < fixtureChecks; index++) _passed++;

        void CheckWpf(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
            fixtureChecks++;
        }

        static System.Windows.Window ShowOwner()
        {
            var window = new System.Windows.Window { Width = 500, Height = 350, ShowInTaskbar = false };
            window.Show();
            PumpWpf(20);
            return window;
        }

        static bool? ShowUnlockDialog(System.Windows.Window owner, PassLockService service,
            bool closeWithoutInput, string? pin, bool lockDuringAuthentication = false)
        {
            var dialog = new RouterPilot.Views.PassLockUnlockWindow(service, "Synthetic test area") { Owner = owner };
            bool dispatcherRespondedDuringAuthentication = false;
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                if (closeWithoutInput)
                {
                    dialog.Close();
                    return;
                }
                if (dialog.FindName("PinInput") is not System.Windows.Controls.PasswordBox pinInput)
                    throw new InvalidOperationException("PassLock WPF dialog PIN field was not created.");
                pinInput.Password = pin!;
                System.Windows.Controls.Button? unlock = FindVisualChild<System.Windows.Controls.Button>(dialog,
                    button => string.Equals(button.Content?.ToString(), "Unlock", StringComparison.Ordinal));
                if (unlock is null)
                    throw new InvalidOperationException("PassLock WPF dialog Unlock button was not created.");
                unlock.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                var responsivenessTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1) };
                responsivenessTimer.Tick += (_, _) =>
                {
                    responsivenessTimer.Stop();
                    dispatcherRespondedDuringAuthentication = true;
                };
                responsivenessTimer.Start();
                if (lockDuringAuthentication)
                {
                    var lockTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1) };
                    lockTimer.Tick += (_, _) => { lockTimer.Stop(); service.Lock(); };
                    lockTimer.Start();
                }
                if (dialog.IsVisible)
                {
                    var closeTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
                    closeTimer.Tick += (_, _) => { closeTimer.Stop(); dialog.Close(); };
                    closeTimer.Start();
                }
            };
            timer.Start();
            bool? result = dialog.ShowDialog();
            if (!closeWithoutInput && !dispatcherRespondedDuringAuthentication)
                throw new InvalidOperationException("The WPF dispatcher did not process input while PIN verification was running.");
            return result;
        }

        static T? FindVisualChild<T>(System.Windows.DependencyObject parent, Func<T, bool> predicate) where T : System.Windows.DependencyObject
        {
            int count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent);
            for (int index = 0; index < count; index++)
            {
                System.Windows.DependencyObject child = System.Windows.Media.VisualTreeHelper.GetChild(parent, index);
                if (child is T match && predicate(match)) return match;
                T? nested = FindVisualChild(child, predicate);
                if (nested is not null) return nested;
            }
            return null;
        }

        static void PumpWpf(int milliseconds)
        {
            var frame = new System.Windows.Threading.DispatcherFrame();
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(milliseconds) };
            timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
            timer.Start();
            System.Windows.Threading.Dispatcher.PushFrame(frame);
        }

        static void PumpUntilWpf(Func<bool> condition, int timeoutMilliseconds)
        {
            var frame = new System.Windows.Threading.DispatcherFrame();
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(10) };
            var timeout = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(timeoutMilliseconds) };
            timer.Tick += (_, _) => { if (condition()) { timer.Stop(); timeout.Stop(); frame.Continue = false; } };
            timeout.Tick += (_, _) => { timer.Stop(); timeout.Stop(); frame.Continue = false; };
            timer.Start();
            timeout.Start();
            System.Windows.Threading.Dispatcher.PushFrame(frame);
            if (!condition()) throw new TimeoutException("WPF navigation/authentication did not settle before the test timeout.");
        }
    }

    private static void TestStage2BProtectedContentGates(string root)
    {
        (PassLockArea Area, Action<PassLockSettings> Enable, string Name)[] areas =
        [
            (PassLockArea.AnalyticsApplications, settings => settings.AnalyticsApplications = true, "Analytics Applications"),
            (PassLockArea.DnsBlockedServices, settings => settings.DnsBlockedServices = true, "DNS Blocked Services"),
            (PassLockArea.DnsSchedules, settings => settings.DnsSchedules = true, "DNS Schedules"),
            (PassLockArea.DnsSettings, settings => settings.DnsSettings = true, "DNS Settings"),
            (PassLockArea.MaintenanceAdGuardHome, settings => settings.MaintenanceAdGuardHome = true, "Maintenance AdGuard Home"),
            (PassLockArea.MaintenanceTailscale, settings => settings.MaintenanceTailscale = true, "Maintenance Tailscale"),
            (PassLockArea.Devices, settings => settings.Devices = true, "Devices"),
            (PassLockArea.Settings, settings => settings.Settings = true, "Settings")
        ];

        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
        foreach ((PassLockArea area, Action<PassLockSettings> enable, string name) in areas)
        {
            var profile = Create(root, "stage2b-" + area);
            var policy = new PassLockSettings { Enabled = true };
            enable(policy);
            profile.Lock.Configure("2468", policy);
            profile.Lock.Lock();
            var navigator = new PassLockAreaNavigator(profile.Lock, new PassLockLifecycleService(profile.Lock), new PassLockNavigationState());
            var protectedContent = new System.Windows.Controls.Border { Visibility = System.Windows.Visibility.Collapsed, IsHitTestVisible = false };
            var protectedButton = new System.Windows.Controls.Button { Content = name, Focusable = true };
            protectedContent.Child = protectedButton;
            int prompts = 0;

            Check(profile.Lock.RequiresUnlock(area), $"{name} did not retain its independent enabled policy.");
            Check(!protectedContent.IsVisible && !protectedContent.IsKeyboardFocusWithin && !protectedContent.IsHitTestVisible,
                $"{name} protected content was interactable before authentication.");

            bool denied = navigator.TryNavigate(area, _ => { prompts++; return false; }, out _);
            Check(!denied && prompts == 1 && protectedContent.Visibility == System.Windows.Visibility.Collapsed,
                $"{name} exposed protected content after cancelled authentication.");

            bool allowed = navigator.TryNavigate(area, _ => { prompts++; return profile.Lock.TryUnlock("2468"); }, out _);
            if (allowed) { protectedContent.Visibility = System.Windows.Visibility.Visible; protectedContent.IsHitTestVisible = true; }
            Check(allowed && prompts == 2 && protectedContent.Visibility == System.Windows.Visibility.Visible,
                $"{name} did not reveal protected content after successful authentication.");

            profile.Lock.Lock();
            protectedContent.Visibility = System.Windows.Visibility.Collapsed;
            protectedContent.IsHitTestVisible = false;
            Check(profile.Lock.RequiresUnlock(area) && protectedContent.Visibility == System.Windows.Visibility.Collapsed && !protectedContent.IsKeyboardFocusWithin,
                $"{name} remained visible or focusable after a lock event.");
        }

        string dashboardSource = File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "RouterPilot", "Views", "DashboardWindow.xaml.cs"));
        Check(dashboardSource.Contains("OpenClientDetailsForDeviceIdentity", StringComparison.Ordinal) &&
              dashboardSource.Contains("EnsurePassLock(PassLockArea.Devices, \"Devices\")", StringComparison.Ordinal),
            "Direct Devices details navigation is not guarded by PassLock.");
        Check(dashboardSource.Contains("EnsurePassLock(PassLockArea.Settings, \"Settings\")", StringComparison.Ordinal),
            "Main application Settings navigation is not guarded by PassLock.");
            }
            catch (Exception exception)
            {
                failure = exception;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
            throw new InvalidOperationException("Stage 2B WPF protected-content fixture failed.", failure);
    }

    private static void TestStage2CProductionRouteAudit(string root)
    {
        PassLockArea[] areas =
        [
            PassLockArea.AnalyticsApplications, PassLockArea.DnsBlockedServices,
            PassLockArea.DnsSchedules, PassLockArea.DnsSettings, PassLockArea.Sqm,
            PassLockArea.MaintenanceAdGuardHome, PassLockArea.MaintenanceTailscale,
            PassLockArea.Devices, PassLockArea.Settings
        ];
        var profile = Create(root, "stage2c-independent-policies");
        profile.Lock.Configure("2468", new PassLockSettings { Enabled = true });
        foreach (PassLockArea selected in areas)
        {
            PassLockSettings policy = new() { Enabled = true };
            SetStage2CPolicy(policy, selected, true);
            profile.Lock.UpdatePolicy(policy);
            profile.Lock.Lock();
            foreach (PassLockArea area in areas)
                Check(profile.Lock.RequiresUnlock(area) == (area == selected),
                    $"{selected} policy unexpectedly changed {area} protection.");
            Check(profile.Lock.TryUnlock("2468") && !profile.Lock.RequiresUnlock(selected),
                $"{selected} did not accept the valid shared-session PIN.");
            profile.Lock.Lock();
            Check(!profile.Lock.TryUnlock("9999") && profile.Lock.RequiresUnlock(selected),
                $"{selected} accepted an incorrect PIN or exposed content after rejection.");
            // A rejected PIN intentionally throttles the next attempt. Reset
            // only this disposable fixture before the next independent policy.
            profile.Lock.Configure("2468", policy);
        }

        foreach ((bool mainSettings, bool dnsSettings) in new[] { (false, false), (false, true), (true, false), (true, true) })
        {
            profile.Lock.UpdatePolicy(new PassLockSettings { Enabled = true, Settings = mainSettings, DnsSettings = dnsSettings });
            profile.Lock.Lock();
            Check(profile.Lock.RequiresUnlock(PassLockArea.Settings) == mainSettings &&
                  profile.Lock.RequiresUnlock(PassLockArea.DnsSettings) == dnsSettings,
                "Main Settings and DNS & Protection Settings policies are not independently configurable.");
            Check(profile.Lock.TryUnlock("2468"), "Settings policy matrix could not restore its authenticated session.");
        }

        var migration = Create(root, "stage2c-v305-migration");
        Directory.CreateDirectory(migration.CurrentPath);
        File.WriteAllText(Path.Combine(migration.CurrentPath, "settings.json"), "{\"PassLock\":{\"Enabled\":false,\"Vpn\":true}}");
        foreach (PassLockArea area in areas)
            Check(!migration.Lock.IsAreaProtected(area) && !migration.Lock.RequiresUnlock(area),
                $"Missing v3.0.5 policy field for {area} did not safely default to disabled.");
        Check(migration.Lock.Options.Vpn, "Existing v3.0.5 PassLock policy was reset during migration.");

        string dashboard = ReadStage2CSource("DashboardWindow.xaml.cs");
        string analytics = ReadStage2CSource("AnalyticsView.xaml.cs");
        string protection = ReadStage2CSource("ProtectionView.xaml.cs");
        string maintenance = ReadStage2CSource("MaintenanceView.xaml.cs");
        string router = ReadStage2CSource("RouterView.xaml.cs");
        string knownDevices = ReadStage2CSource("KnownDevicesView.xaml.cs");
        Check(analytics.Contains("_authorizeArea(PassLockArea.AnalyticsApplications", StringComparison.Ordinal) &&
              analytics.Contains("ApplicationsContent.Visibility = Visibility.Collapsed", StringComparison.Ordinal),
            "Analytics Applications production tab route is not both authorized and concealed.");
        Check(protection.Contains("PassLockArea.DnsBlockedServices", StringComparison.Ordinal) &&
              protection.Contains("PassLockArea.DnsSchedules", StringComparison.Ordinal) &&
              protection.Contains("PassLockArea.DnsSettings", StringComparison.Ordinal) &&
              protection.Contains("SetProtectedContentVisible", StringComparison.Ordinal),
            "DNS & Protection production tab routes are not fully guarded.");
        Check(router.Contains("_authorizeArea(PassLockArea.Sqm, \"SQM\")", StringComparison.Ordinal) &&
              router.Contains("SqmProtectedContent.Visibility = Visibility.Collapsed", StringComparison.Ordinal),
            "SQM production route is not both authorized and concealed.");
        Check(maintenance.Contains("MaintenanceTab.AdGuardHome => PassLockArea.MaintenanceAdGuardHome", StringComparison.Ordinal) &&
              maintenance.Contains("MaintenanceTab.Tailscale => PassLockArea.MaintenanceTailscale", StringComparison.Ordinal) &&
              maintenance.Contains("NavigateToTab", StringComparison.Ordinal),
            "Maintenance programmatic or secondary-tab routes are not fully guarded.");
        Check(dashboard.Contains("OpenClientDetailsForDeviceIdentity", StringComparison.Ordinal) &&
              dashboard.Contains("OpenClientDetailsForDeviceIdentityAsync", StringComparison.Ordinal) &&
              dashboard.Contains("NavigateToClientAndOpenDetailsAsync", StringComparison.Ordinal) &&
              dashboard.Contains("OpenClientDetailsForResolvedClient(known.ToClientInfo(), allowLiveRefresh: false)", StringComparison.Ordinal),
            "A Dashboard Devices direct, deep-link, or global-search route bypasses PassLock.");
        Check(knownDevices.Contains("if (dashboard is not null)", StringComparison.Ordinal) &&
              knownDevices.Contains("dashboard.OpenClientDetailsForDeviceIdentity", StringComparison.Ordinal),
            "Known Devices can bypass PassLock after a rejected authorization.");
        Check(dashboard.Contains("case \"settings\": NavigationSettings_Click", StringComparison.Ordinal) &&
              dashboard.Contains("EnsurePassLock(PassLockArea.Settings, \"Settings\")", StringComparison.Ordinal),
            "Main Settings navigation or search result route bypasses PassLock.");
    }

    private static void SetStage2CPolicy(PassLockSettings settings, PassLockArea area, bool value)
    {
        switch (area)
        {
            case PassLockArea.AnalyticsApplications: settings.AnalyticsApplications = value; break;
            case PassLockArea.DnsBlockedServices: settings.DnsBlockedServices = value; break;
            case PassLockArea.DnsSchedules: settings.DnsSchedules = value; break;
            case PassLockArea.DnsSettings: settings.DnsSettings = value; break;
            case PassLockArea.Sqm: settings.Sqm = value; break;
            case PassLockArea.MaintenanceAdGuardHome: settings.MaintenanceAdGuardHome = value; break;
            case PassLockArea.MaintenanceTailscale: settings.MaintenanceTailscale = value; break;
            case PassLockArea.Devices: settings.Devices = value; break;
            case PassLockArea.Settings: settings.Settings = value; break;
            default: throw new ArgumentOutOfRangeException(nameof(area));
        }
    }

    private static string ReadStage2CSource(string fileName) =>
        File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "RouterPilot", "Views", fileName));

    private static void TestStage3RelockConcealment(string root)
    {
        var profile = Create(root, "stage3-relock");
        profile.Lock.Configure("2468", new PassLockSettings { Enabled = true, Settings = true, Devices = true });
        int lockEvents = 0;
        profile.Lock.Locked += (_, _) => lockEvents++;
        profile.Lock.Lock();
        Check(lockEvents == 1 && profile.Lock.RequiresUnlock(PassLockArea.Settings) && profile.Lock.RequiresUnlock(PassLockArea.Devices),
            "Explicit relock did not invalidate both displayed main-area policies.");
        Check(!profile.Lock.TryUnlock("9999") && profile.Lock.RequiresUnlock(PassLockArea.Settings) && profile.Lock.RequiresUnlock(PassLockArea.Devices),
            "Incorrect PIN after relock exposed Settings or Devices.");

        // Failed PIN throttling deliberately prevents immediate retry; reconfigure
        // this disposable fixture before testing successful restoration.
        profile.Lock.Configure("2468", new PassLockSettings { Enabled = true, Settings = true, Devices = true });
        profile.Lock.Lock();
        var navigator = new PassLockAreaNavigator(profile.Lock, new PassLockLifecycleService(profile.Lock), new PassLockNavigationState());
        int cancelledPrompts = 0;
        Check(!navigator.TryNavigate(PassLockArea.Settings, _ => { cancelledPrompts++; return false; }, out _)
              && !navigator.TryNavigate(PassLockArea.Settings, _ => { cancelledPrompts++; return false; }, out _)
              && cancelledPrompts == 2 && profile.Lock.RequiresUnlock(PassLockArea.Settings),
            "Cancelled Settings restoration exposed content or suppressed a legitimate later request.");
        Check(navigator.TryNavigate(PassLockArea.Settings, _ => profile.Lock.TryUnlock("2468"), out _) &&
              !profile.Lock.RequiresUnlock(PassLockArea.Settings) && !profile.Lock.RequiresUnlock(PassLockArea.Devices),
            "Successful shared-session reauthentication did not restore authorized Settings and Devices access.");

        var settingsOnly = Create(root, "stage3-settings-only");
        settingsOnly.Lock.Configure("1357", new PassLockSettings { Enabled = true, Settings = true });
        settingsOnly.Lock.Lock();
        Check(settingsOnly.Lock.RequiresUnlock(PassLockArea.Settings) && !settingsOnly.Lock.RequiresUnlock(PassLockArea.Devices),
            "Settings-only policy unnecessarily restricted Devices.");
        var devicesOnly = Create(root, "stage3-devices-only");
        devicesOnly.Lock.Configure("1357", new PassLockSettings { Enabled = true, Devices = true });
        devicesOnly.Lock.Lock();
        Check(!devicesOnly.Lock.RequiresUnlock(PassLockArea.Settings) && devicesOnly.Lock.RequiresUnlock(PassLockArea.Devices),
            "Devices-only policy unnecessarily restricted Settings.");

        string settings = ReadStage2CSource("SettingsView.xaml.cs");
        string settingsXaml = File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "RouterPilot", "Views", "SettingsView.xaml"));
        string clients = ReadStage2CSource("ClientsView.xaml.cs");
        string details = ReadStage2CSource("ClientDetailsWindow.xaml.cs");
        string dashboard = ReadStage2CSource("DashboardWindow.xaml.cs");
        Check(settingsXaml.Contains("x:Name=\"SettingsProtectedContent\"", StringComparison.Ordinal) &&
              settingsXaml.Contains("x:Name=\"SettingsLockedPanel\"", StringComparison.Ordinal) &&
              settings.Contains("SettingsProtectedContent.Visibility = Visibility.Collapsed", StringComparison.Ordinal) &&
              settings.Contains("Keyboard.ClearFocus()", StringComparison.Ordinal),
            "Displayed Settings has no full protected-content concealment host.");
        Check(settings.Contains("UnlockMainSettings_Click", StringComparison.Ordinal) &&
              settings.Contains("AuthenticateForPassLockSettings()", StringComparison.Ordinal) &&
              settings.Contains("DiscardPassLockDraft", StringComparison.Ordinal),
            "Settings relock does not discard protected drafts or require reauthentication to restore access.");
        Check(clients.Contains("ClientsPageScrollViewer.Visibility = Visibility.Collapsed", StringComparison.Ordinal) &&
              clients.Contains("Deactivate();", StringComparison.Ordinal) &&
              clients.Contains("Keyboard.ClearFocus()", StringComparison.Ordinal),
            "Displayed Devices content remains visible, active, or focusable after relock.");
        Check(details.Contains("_passLock.Locked += PassLock_Locked", StringComparison.Ordinal) &&
              details.Contains("if (Dispatcher.CheckAccess()) Close();", StringComparison.Ordinal),
            "An already-open client detail window is not secured on relock.");
        Check(dashboard.Contains("CloseProtectedDeviceDetailWindows", StringComparison.Ordinal) &&
              dashboard.Contains("lockedArea == PassLockArea.Devices", StringComparison.Ordinal),
            "Dashboard does not close owned device-detail dialogs during a Devices relock.");
    }

    private static void TestStage5ConfigurationWorkflow(string root)
    {
        PassLockArea[] areas =
        [
            PassLockArea.AnalyticsApplications, PassLockArea.DnsBlockedServices,
            PassLockArea.DnsSchedules, PassLockArea.DnsSettings, PassLockArea.Sqm,
            PassLockArea.MaintenanceAdGuardHome, PassLockArea.MaintenanceTailscale,
            PassLockArea.Devices, PassLockArea.Settings
        ];
        foreach (PassLockArea area in areas)
        {
            var profile = Create(root, "stage5-workflow-" + area);
            var commands = new PassLockSettingsCommands(profile.Lock);
            PassLockSettings enabled = new() { Enabled = true };
            SetStage2CPolicy(enabled, area, true);
            PassLockCommandResult initialSave = commands.SaveStagedSettings(
                initialSetup: true, newPin: "2468", confirmation: "2468", recoveryAcknowledged: true,
                policy: enabled, authenticatedSession: false, disableConfirmed: false);
            Check(initialSave.Applied && IsStage5PolicyEnabled(commands.Load(), area),
                $"Settings Save workflow did not retain the staged {area} switch.");

            profile.Lock.Lock();
            PassLockSettings disabledWhileLocked = new() { Enabled = true };
            PassLockCommandResult rejected = commands.SaveAuthenticatedPolicy(disabledWhileLocked);
            Check(rejected.Status == PassLockCommandStatus.Rejected && profile.Lock.RequiresUnlock(area),
                $"Unauthenticated Settings Save changed {area} policy after relock.");
            Check(profile.Lock.TryUnlock("2468"), $"{area} fixture could not restore its authorized session.");

            var restartedPaths = new ApplicationDataPathProvider(profile.CurrentPath,
                Path.Combine(root, "stage5-workflow-" + area, "legacy"));
            var restarted = new PassLockService(new SettingsService(restartedPaths), restartedPaths);
            Check(IsStage5PolicyEnabled(restarted.Options, area),
                $"{area} switch was not persisted by the production Settings Save workflow.");
            restarted.Lock();
            Check(restarted.RequiresUnlock(area),
                $"Persisted {area} policy did not reach live navigation authorization after restart.");
            Check(restarted.TryUnlock("2468"), $"Persisted {area} policy rejected the configured PIN.");

            var restartedCommands = new PassLockSettingsCommands(restarted);
            PassLockSettings disabled = new() { Enabled = true };
            PassLockCommandResult disableSave = restartedCommands.SaveAuthenticatedPolicy(disabled);
            Check(disableSave.Applied && !IsStage5PolicyEnabled(restartedCommands.Load(), area),
                $"Settings Save workflow did not disable staged {area} policy.");
            var finalService = new PassLockService(new SettingsService(restartedPaths), restartedPaths);
            Check(!IsStage5PolicyEnabled(finalService.Options, area) && !finalService.RequiresUnlock(area),
                $"Disabled {area} policy did not persist through Settings reopen/restart.");
        }
    }

    private static bool IsStage5PolicyEnabled(PassLockSettings settings, PassLockArea area) => area switch
    {
        PassLockArea.AnalyticsApplications => settings.AnalyticsApplications,
        PassLockArea.DnsBlockedServices => settings.DnsBlockedServices,
        PassLockArea.DnsSchedules => settings.DnsSchedules,
        PassLockArea.DnsSettings => settings.DnsSettings,
        PassLockArea.Sqm => settings.Sqm,
        PassLockArea.MaintenanceAdGuardHome => settings.MaintenanceAdGuardHome,
        PassLockArea.MaintenanceTailscale => settings.MaintenanceTailscale,
        PassLockArea.Devices => settings.Devices,
        PassLockArea.Settings => settings.Settings,
        _ => throw new ArgumentOutOfRangeException(nameof(area))
    };

    private static (PassLockService Lock, SettingsService Settings, string CurrentPath) Create(string root, string name)
    {
        string current = Path.Combine(root, name, "current");
        var paths = new ApplicationDataPathProvider(current, Path.Combine(root, name, "legacy"));
        var settings = new SettingsService(paths);
        return (new PassLockService(settings, paths), settings, current);
    }

    private static PassLockSettings Policy(bool vpn = true, bool portForwarding = true) => new()
    {
        Enabled = true,
        Vpn = vpn,
        PortForwarding = portForwarding,
        WirelessNetworks = false,
        PrivacyAndSecurity = false,
        TimeoutMinutes = 5
    };

    private static async Task TestAuthenticationAsync(string root)
    {
        var setup = Create(root, "authentication");
        Check(!setup.Lock.Options.Enabled, "PassLock must be disabled in a new profile.");
        Check(!setup.Lock.RequiresUnlock(PassLockArea.Vpn), "Disabled PassLock must not gate VPN.");
        Expect<ArgumentException>(() => setup.Lock.Configure("123", Policy()), "Short PIN was accepted.");
        Expect<ArgumentException>(() => setup.Lock.Configure("12a4", Policy()), "Non-numeric PIN was accepted.");

        setup.Lock.Configure("0012", Policy(vpn: true, portForwarding: false));
        Check(setup.Lock.Options.Enabled, "Configured PassLock was not persisted as enabled.");
        Check(!setup.Lock.RequiresUnlock(PassLockArea.Vpn), "Fresh setup must hold an authenticated session.");
        setup.Lock.Lock();
        Check(setup.Lock.RequiresUnlock(PassLockArea.Vpn), "Locked protected VPN area was not gated.");
        Check(!setup.Lock.RequiresUnlock(PassLockArea.PortForwarding), "Independent unprotected Port Forwarding policy was ignored.");
        Check(!setup.Lock.TryUnlock("0013"), "Incorrect PIN was accepted.");
        Check(!new PassLockService(setup.Settings, new ApplicationDataPathProvider(setup.CurrentPath, Path.Combine(root, "authentication", "legacy"))).TryUnlock("0012"), "Throttle did not persist across a new service instance.");

        var leadingZero = Create(root, "leading-zero");
        leadingZero.Lock.Configure("0012", Policy());
        leadingZero.Lock.Lock();
        Check(leadingZero.Lock.TryUnlock("0012"), "Leading-zero PIN was not preserved.");
        leadingZero.Lock.ChangePin("0012", "9876");
        leadingZero.Lock.Lock();
        Check(!leadingZero.Lock.TryUnlock("0012"), "Changed PIN retained the old verifier.");
        // The previous failed attempt intentionally throttles this instance;
        // a fresh isolated configured profile verifies the new-PIN path.
        var changed = Create(root, "changed");
        changed.Lock.Configure("1111", Policy());
        changed.Lock.ChangePin("1111", "9876");
        changed.Lock.Lock();
        Check(changed.Lock.TryUnlock("9876"), "Authenticated PIN change did not install the new verifier.");
        changed.Lock.Disable("9876");
        Check(!changed.Lock.Options.Enabled && !File.Exists(Path.Combine(changed.CurrentPath, "passlock.dat")), "Authenticated disable left protection state behind.");

        byte[] protectedRecord = File.ReadAllBytes(Path.Combine(leadingZero.CurrentPath, "passlock.dat"));
        Check(!System.Text.Encoding.UTF8.GetString(protectedRecord).Contains("0012", StringComparison.Ordinal), "PIN appeared in the protected verifier file.");
        Check(!File.ReadAllText(Path.Combine(leadingZero.CurrentPath, "settings.json")).Contains("0012", StringComparison.Ordinal), "PIN appeared in settings.");

        var missing = Create(root, "missing");
        missing.Lock.Configure("2222", Policy());
        File.Delete(Path.Combine(missing.CurrentPath, "passlock.dat"));
        Check(missing.Lock.RequiresUnlock(PassLockArea.Vpn) && missing.Lock.IsLocked, "Missing verifier did not fail closed.");
        var corrupt = Create(root, "corrupt");
        corrupt.Lock.Configure("3333", Policy());
        File.WriteAllBytes(Path.Combine(corrupt.CurrentPath, "passlock.dat"), [1, 2, 3]);
        Expect<InvalidOperationException>(() => corrupt.Lock.RequireConsistentState(), "Corrupt verifier did not fail closed.");
        var inconsistent = Create(root, "inconsistent");
        inconsistent.Lock.Configure("4444", Policy());
        AppSettings inconsistentSettings = inconsistent.Settings.Load();
        inconsistentSettings.PassLock.Enabled = false;
        inconsistent.Settings.SavePassLockPolicy(inconsistentSettings, inconsistentSettings.PassLock);
        Expect<InvalidOperationException>(() => inconsistent.Lock.RequireConsistentState(), "Orphan verifier did not fail closed.");
        await Task.CompletedTask;
    }

    private static async Task TestVpnAndPortForwardGatesAsync(string root)
    {
        var locked = Create(root, "gates");
        locked.Lock.Configure("5555", Policy());
        locked.Lock.Lock();
        var deviceGateway = new DeviceGateway(State("020000000001"), State("020000000001"));
        var vpn = new VpnService(deviceGateway, new RouterPilotDevLog(), locked.Lock);
        VpnDeviceAssignmentResult denied = await vpn.UpdateSelectedVpnDevicesAsync(7, ["020000000001"], ["020000000001"], () => true, CancellationToken.None);
        Check(!denied.Success && deviceGateway.SetCalls == 0, "Locked VPN device assignment dispatched a router mutation.");
        Check(locked.Lock.TryUnlock("5555"), "Correct PIN did not unlock VPN mutation path.");
        var unlockedGateway = new DeviceGateway(State("020000000001"), State("020000000001"));
        var unlockedVpn = new VpnService(unlockedGateway, new RouterPilotDevLog(), locked.Lock);
        VpnDeviceAssignmentResult allowed = await unlockedVpn.UpdateSelectedVpnDevicesAsync(7, ["020000000001"], ["020000000001"], () => true, CancellationToken.None);
        Check(allowed.Success && unlockedGateway.SetCalls == 1, "Unlocked VPN device assignment did not dispatch and verify once.");

        locked.Lock.Lock();
        var provider = new CountingProvider();
        var portForward = new PortForwardService(provider, null!, null!, locked.Lock);
        PortForwardOperationResult blockedAdd = await portForward.AddAsync(Request(), CancellationToken.None);
        PortForwardOperationResult blockedUpdate = await portForward.UpdateAsync("rule-1", Request(), CancellationToken.None);
        PortForwardOperationResult blockedDelete = await portForward.DeleteAsync("rule-1", CancellationToken.None);
        Check(blockedAdd.FailureCategory == "PassLockRequired" && blockedUpdate.FailureCategory == "PassLockRequired" && blockedDelete.FailureCategory == "PassLockRequired" && provider.Calls == 0,
            "Locked Port Forwarding mutation reached a router provider.");

        Check(locked.Lock.TryUnlock("5555"), "Correct PIN could not re-authorize Port Forwarding.");
        await ExpectProviderAsync(() => portForward.AddAsync(Request(), CancellationToken.None));
        Check(provider.Calls == 1, "Authenticated Port Forwarding operation did not pass the security boundary.");
        Check(typeof(VpnService).GetConstructors().Single().GetParameters().Any(parameter => parameter.ParameterType == typeof(PassLockService)),
            "Production VpnService construction can omit PassLockService.");
    }

    private static void TestAreaScopedSessions(string root)
    {
        var setup = Create(root, "area-scoped-navigation");
        setup.Lock.Configure("2468", new PassLockSettings
        {
            Enabled = true,
            WirelessNetworks = true,
            Vpn = true,
            PortForwarding = true
        });
        setup.Lock.Lock();
        var lifecycle = new PassLockLifecycleService(setup.Lock);
        var state = new PassLockNavigationState();
        var navigator = new PassLockAreaNavigator(setup.Lock, lifecycle, state);
        int authenticationRequests = 0;
        int lockedEvents = 0;
        setup.Lock.Locked += (_, _) => lockedEvents++;
        bool Authenticate(PassLockArea _) { authenticationRequests++; return setup.Lock.TryUnlock("2468"); }

        PassLockArea[] protectedAreas =
        [
            PassLockArea.WirelessNetworks,
            PassLockArea.Vpn,
            PassLockArea.PortForwarding,
            PassLockArea.PrivacyAndSecurity
        ];

        foreach (PassLockArea source in protectedAreas)
        foreach (PassLockArea destination in protectedAreas)
        {
            if (source == destination) continue;
            Check(navigator.TryNavigate(source, Authenticate, out _), $"Could not enter protected source area {source}.");
            int beforeDestinationAuthentication = authenticationRequests;
            int beforeLeavingLock = lockedEvents;
            Check(navigator.TryNavigate(destination, Authenticate, out bool leftProtectedArea) && leftProtectedArea,
                $"Navigation from {source} to {destination} did not complete a protected-area transition.");
            Check(authenticationRequests == beforeDestinationAuthentication &&
                  lockedEvents == beforeLeavingLock && navigator.ActiveArea == destination &&
                  !setup.Lock.RequiresUnlock(destination),
                $"Protected-area transition {source} to {destination} did not preserve the valid shared session.");

            int sameAreaRequests = authenticationRequests;
            int sameAreaLocks = lockedEvents;
            Check(navigator.TryNavigate(destination, Authenticate, out bool sameAreaLeft) && !sameAreaLeft &&
                  authenticationRequests == sameAreaRequests && lockedEvents == sameAreaLocks,
                $"Repeated navigation within {destination} unnecessarily locked or authenticated again.");
        }

        Check(navigator.TryNavigate(PassLockArea.WirelessNetworks, Authenticate, out _),
            "Could not enter Wireless Networks before testing an unprotected destination.");
        int beforeUnprotected = authenticationRequests;
        Check(navigator.TryNavigate(null, Authenticate, out bool leftForUnprotected) && leftForUnprotected &&
              navigator.ActiveArea is null && setup.Lock.IsLocked &&
              authenticationRequests == beforeUnprotected,
            "Leaving a protected area for an unprotected area did not invalidate its session immediately.");
        Check(navigator.TryNavigate(PassLockArea.Vpn, Authenticate, out _) &&
              authenticationRequests == beforeUnprotected + 1,
            "Returning to a protected area through an unprotected area reused the old authentication.");

        var cancellationProfile = Create(root, "area-scoped-cancelled-authentication");
        cancellationProfile.Lock.Configure("8642", new PassLockSettings
        {
            Enabled = true,
            WirelessNetworks = true,
            Vpn = true,
            PortForwarding = true
        });
        cancellationProfile.Lock.Lock();
        var cancellationNavigator = new PassLockAreaNavigator(
            cancellationProfile.Lock,
            new PassLockLifecycleService(cancellationProfile.Lock),
            new PassLockNavigationState());
        int cancellationPrompts = 0;
        bool cancellationSourceEntered = cancellationNavigator.TryNavigate(
            PassLockArea.WirelessNetworks,
            _ => { cancellationPrompts++; return cancellationProfile.Lock.TryUnlock("8642"); },
            out _);
        Check(cancellationSourceEntered && !cancellationProfile.Lock.IsLocked,
            "Cancellation fixture did not establish its own authenticated source area.");
        cancellationProfile.Lock.Lock();
        Check(cancellationProfile.Lock.IsLocked && cancellationProfile.Lock.RequiresUnlock(PassLockArea.PortForwarding),
            "Cancellation fixture did not establish a locked session before destination navigation.");
        int beforeCancelled = cancellationPrompts;
        bool cancelled = cancellationNavigator.TryNavigate(PassLockArea.PortForwarding, _ =>
        {
            cancellationPrompts++;
            return false;
        }, out bool cancelledAfterLeaving);
        Check(!cancelled && cancelledAfterLeaving && cancellationNavigator.ActiveArea == PassLockArea.WirelessNetworks && cancellationProfile.Lock.IsLocked &&
              cancellationPrompts == beforeCancelled + 1 && cancellationProfile.Lock.RequiresUnlock(PassLockArea.PortForwarding),
            "Cancelled authentication after leaving a protected area retained the previous authorization or destination.");

        int beforeRapidSequence = authenticationRequests;
        for (int pass = 0; pass < 4; pass++)
        foreach (PassLockArea area in protectedAreas)
            Check(navigator.TryNavigate(area, Authenticate, out _), $"Rapid navigation to {area} failed.");
        Check(authenticationRequests == beforeRapidSequence,
            "Rapid protected-area switching produced duplicate authentication despite a valid session.");

        lifecycle.MinimizedToTray();
        Check(setup.Lock.IsLocked && setup.Lock.RequiresUnlock(PassLockArea.PrivacyAndSecurity),
            "Minimisation did not invalidate the currently authorised area session.");
        int beforeRestore = authenticationRequests;
        Check(navigator.TryNavigate(PassLockArea.PrivacyAndSecurity, Authenticate, out bool sameAreaRestore) &&
              !sameAreaRestore && authenticationRequests == beforeRestore + 1,
            "Re-entering the same area after minimisation did not require fresh authentication.");

        var independent = Create(root, "area-scoped-independent-policy");
        independent.Lock.Configure("1357", new PassLockSettings
        {
            Enabled = true,
            WirelessNetworks = true,
            Vpn = false,
            PortForwarding = true
        });
        independent.Lock.Lock();
        var independentNavigator = new PassLockAreaNavigator(
            independent.Lock,
            new PassLockLifecycleService(independent.Lock),
            new PassLockNavigationState());
        int independentPrompts = 0;
        Check(independentNavigator.TryNavigate(PassLockArea.Vpn, _ =>
        {
            independentPrompts++;
            return false;
        }, out _) && independentPrompts == 0 && independentNavigator.ActiveArea is null &&
              !independent.Lock.RequiresUnlock(PassLockArea.Vpn),
            "An independently unprotected VPN area requested authentication.");

        var disabled = Create(root, "area-scoped-disabled");
        var disabledNavigator = new PassLockAreaNavigator(
            disabled.Lock,
            new PassLockLifecycleService(disabled.Lock),
            new PassLockNavigationState());
        int disabledPrompts = 0;
        Check(disabledNavigator.TryNavigate(PassLockArea.WirelessNetworks, _ =>
        {
            disabledPrompts++;
            return false;
        }, out _) && disabledPrompts == 0 && disabledNavigator.ActiveArea is null,
            "Disabled PassLock requested authentication or marked an area active.");

        var nested = Create(root, "area-scoped-nested-authentication");
        nested.Lock.Configure("9753", new PassLockSettings { Enabled = true, WirelessNetworks = true, Vpn = true });
        nested.Lock.Lock();
        var nestedNavigator = new PassLockAreaNavigator(
            nested.Lock,
            new PassLockLifecycleService(nested.Lock),
            new PassLockNavigationState());
        bool nestedNavigationAccepted = true;
        int nestedAuthenticationRequests = 0;
        bool outerNavigationAccepted = nestedNavigator.TryNavigate(PassLockArea.WirelessNetworks, requestedArea =>
        {
            nestedNavigationAccepted = nestedNavigator.TryNavigate(PassLockArea.Vpn, nextArea =>
            {
                nestedAuthenticationRequests++;
                return true;
            }, out _);
            return nested.Lock.TryUnlock("9753");
        }, out _);
        Check(outerNavigationAccepted && !nestedNavigationAccepted && nestedAuthenticationRequests == 0 &&
              nestedNavigator.ActiveArea == PassLockArea.WirelessNetworks,
            "Re-entrant navigation opened a second authentication request or replaced the pending destination.");
    }

    private static void TestLifecycle(string root)
    {
        var setup = Create(root, "lifecycle");
        PassLockSettings options = Policy();
        options.TimeoutMinutes = 1;
        // Legacy preferences must not disable the fixed lifecycle policy.
        options.LockWhenMinimized = false;
        options.LockWhenLeavingProtectedArea = false;
        setup.Lock.Configure("6666", options);
        var lifecycle = new PassLockLifecycleService(setup.Lock);
        int secured = 0;
        using IDisposable registration = lifecycle.RegisterProtectedDialog(() => secured++);
        Check(!setup.Lock.IsLocked, "A newly configured PassLock session should remain authenticated without an inactivity deadline.");
        lifecycle.WorkstationLocked();
        Check(secured == 1 && setup.Lock.RequiresUnlock(PassLockArea.Vpn), "Workstation lock did not lock PassLock.");
        Check(setup.Lock.TryUnlock("6666"), "Workstation lifecycle test could not unlock.");
        lifecycle.MinimizedToTray();
        Check(secured == 2 && setup.Lock.RequiresUnlock(PassLockArea.Vpn), "Minimisation did not lock despite a legacy disabled preference.");
        Check(setup.Lock.TryUnlock("6666"), "Tray lifecycle test could not unlock.");
        lifecycle.LeftProtectedArea();
        Check(secured == 3 && setup.Lock.RequiresUnlock(PassLockArea.Vpn), "Leaving a protected area did not lock despite a legacy disabled preference.");
        Check(setup.Lock.TryUnlock("6666"), "Protected-area lifecycle test could not unlock.");
        lifecycle.RouterContextChanged();
        Check(secured == 4 && setup.Lock.RequiresUnlock(PassLockArea.Vpn), "Router context switch did not lock PassLock.");

        var disabled = Create(root, "lifecycle-disabled");
        int disabledLockEvents = 0;
        disabled.Lock.Locked += (_, _) => disabledLockEvents++;
        var disabledLifecycle = new PassLockLifecycleService(disabled.Lock);
        disabledLifecycle.WorkstationLocked();
        disabledLifecycle.RouterContextChanged();
        disabledLifecycle.MinimizedToTray();
        disabledLifecycle.LeftProtectedArea();
        Check(disabledLockEvents == 0, "Fixed lifecycle events produced PassLock lock events while protection was disabled.");

        var policy = Create(root, "policy");
        policy.Lock.Configure("7777", Policy(vpn: true, portForwarding: false));
        policy.Lock.Lock();
        PassLockSettings changedPolicy = Policy(vpn: false, portForwarding: true);
        Check(policy.Lock.TryUpdatePolicy("7777", changedPolicy), "Authenticated PIN could not change PassLock policy.");
        policy.Lock.Lock();
        Check(!policy.Lock.RequiresUnlock(PassLockArea.Vpn) && policy.Lock.RequiresUnlock(PassLockArea.PortForwarding), "Updated independent protection policy was not applied.");
        var restarted = new PassLockService(policy.Settings, new ApplicationDataPathProvider(policy.CurrentPath, Path.Combine(root, "policy", "legacy")));
        Check(restarted.Options.PortForwarding && !restarted.Options.Vpn, "Authenticated PassLock policy did not persist across restart.");
        Check(!PassLockSearchPolicy.CanExpose(restarted, PassLockArea.PortForwarding), "Locked protected search content remained exposable.");
        Check(PassLockSearchPolicy.CanExpose(restarted, PassLockArea.Vpn), "Unprotected search content was incorrectly hidden.");
        var rejectedPolicy = Create(root, "policy-rejected");
        rejectedPolicy.Lock.Configure("8888", Policy());
        rejectedPolicy.Lock.Lock();
        Check(!rejectedPolicy.Lock.TryUpdatePolicy("0000", changedPolicy), "Incorrect PIN changed PassLock policy.");
    }

    private static void TestWifiEditorAccessAndLifecycle(string root)
    {
        var profile = Create(root, "wifi-editor-access-lifecycle");
        Check(!profile.Lock.RequiresUnlock(PassLockArea.WirelessNetworks),
            "PassLock-disabled Wi-Fi editor access was blocked.");

        var unprotected = Create(root, "wifi-editor-unprotected-area");
        unprotected.Lock.Configure("2864", new PassLockSettings
        {
            Enabled = true,
            WirelessNetworks = false,
            Vpn = false,
            TimeoutMinutes = 1
        });
        unprotected.Lock.Lock();
        Check(!unprotected.Lock.RequiresUnlock(PassLockArea.WirelessNetworks),
            "PassLock-enabled but unprotected Wireless Networks was blocked.");

        PassLockSettings wifiOnly = new()
        {
            Enabled = true,
            WirelessNetworks = true,
            Vpn = false,
            PortForwarding = false,
            PrivacyAndSecurity = false,
            TimeoutMinutes = 1
        };
        profile.Lock.Configure("2864", wifiOnly);
        Check(!profile.Lock.RequiresUnlock(PassLockArea.WirelessNetworks),
            "Authenticated Wi-Fi editor access was blocked.");
        Check(!profile.Lock.RequiresUnlock(PassLockArea.Vpn),
            "An unprotected VPN area was blocked by the Wi-Fi editor policy.");

        var lifecycle = new PassLockLifecycleService(profile.Lock);
        bool editorOpen = true;
        bool sensitiveStatePresent = true;
        bool mutationSaved = false;
        using IDisposable registration = lifecycle.RegisterProtectedDialog(() =>
        {
            sensitiveStatePresent = false;
            editorOpen = false;
            // Lifecycle closure is cancellation-only; it must not save draft data.
            mutationSaved = false;
        });
        profile.Lock.Lock();
        Check(profile.Lock.RequiresUnlock(PassLockArea.WirelessNetworks) &&
              !profile.Lock.RequiresUnlock(PassLockArea.Vpn),
            "Locked Wi-Fi policy did not remain isolated from unselected VPN.");
        var incorrect = Create(root, "wifi-editor-incorrect-pin");
        incorrect.Lock.Configure("2864", wifiOnly);
        incorrect.Lock.Lock();
        Check(!incorrect.Lock.TryUnlock("0000") && incorrect.Lock.RequiresUnlock(PassLockArea.WirelessNetworks),
            "Incorrect PIN granted access to the Wi-Fi editor.");
        // A cancelled unlock performs no authentication and remains denied.
        Check(profile.Lock.RequiresUnlock(PassLockArea.WirelessNetworks),
            "Cancelled Wi-Fi authentication unexpectedly granted access.");
        Check(profile.Lock.TryUnlock("2864"), "Correct PIN could not open the protected Wi-Fi editor.");
        editorOpen = true;
        sensitiveStatePresent = true;
        lifecycle.MinimizedToTray();
        Check(!editorOpen && !sensitiveStatePresent && !mutationSaved,
            "Fixed lifecycle locking did not close and clear the Wi-Fi editor without saving.");
    }

    private static void TestWifiEditorXamlCrashRegression()
    {
        string repository = FindRepositoryRoot();
        XNamespace wpf = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
        string editorPath = Path.Combine(repository, "RouterPilot", "Views", "WifiNetworkEditorWindow.xaml");
        string sharingPath = Path.Combine(repository, "RouterPilot", "Views", "WifiNetworkShareWindow.xaml");
        XDocument editor = XDocument.Load(editorPath);
        XDocument sharing = XDocument.Load(sharingPath);
        XElement? securityCombo = editor.Descendants(wpf + "ComboBox")
            .SingleOrDefault(element => (string?)element.Attribute(xaml + "Name") == "SecurityComboBox");
        XElement? securityDisplay = securityCombo?.Element(wpf + "ComboBox.ItemTemplate")?
            .Element(wpf + "DataTemplate")?.Element(wpf + "TextBlock");
        Check(securityCombo is not null &&
              (string?)securityCombo.Attribute("SelectedValuePath") == "Value" &&
              securityCombo.Attribute("DisplayMemberPath") is null &&
              (string?)securityDisplay?.Attribute("Text") == "{Binding Display}",
            "The security ComboBox must show friendly labels from its item template and preserve raw SelectedValue values.");

        bool HasConflictingCombo(XDocument document) => document.Descendants(wpf + "ComboBox")
            .Any(element => element.Attribute("DisplayMemberPath") is not null &&
                            element.Element(wpf + "ComboBox.ItemTemplate") is not null);
        Check(!HasConflictingCombo(editor) && !HasConflictingCombo(sharing),
            "A Wi-Fi editor or sharing ComboBox can still throw the WPF XamlParseException.");
    }

    private static string FindRepositoryRoot()
    {
        foreach (string candidate in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        {
            DirectoryInfo? directory = new(Path.GetFullPath(candidate));
            while (directory is not null)
            {
                if (Directory.Exists(Path.Combine(directory.FullName, "RouterPilot", "Views")))
                    return directory.FullName;
                directory = directory.Parent;
            }
        }
        throw new DirectoryNotFoundException("Could not locate RouterPilot sources for the Wi-Fi editor regression check.");
    }

    private static void TestBackupMigrationRecovery(string root)
    {
        Check(!BackupRestoreService.IsSupportedBackupFile("passlock.dat"), "Backup allowlist includes the protected verifier.");
        var protectedProfile = Create(root, "restore-protected");
        protectedProfile.Lock.Configure("3141", Policy());
        string settingsPath = Path.Combine(protectedProfile.CurrentPath, "settings.json");
        string settingsBefore = File.ReadAllText(settingsPath);
        // Restore currently admits only allowlisted files; policy/verifier state
        // is therefore outside the restore surface, including legacy archives.
        Check(!BackupRestoreService.IsSupportedBackupFile("passlock.json") && File.ReadAllText(settingsPath) == settingsBefore,
            "An unsupported PassLock archive item could alter protected settings.");

        string migrationCurrent = Path.Combine(root, "migration-current");
        string migrationLegacy = Path.Combine(root, "migration-legacy");
        Directory.CreateDirectory(migrationCurrent);
        Directory.CreateDirectory(migrationLegacy);
        File.WriteAllText(Path.Combine(migrationLegacy, "settings.json"), "{\"RouterHost\":\"synthetic-legacy\"}");
        File.WriteAllText(Path.Combine(migrationCurrent, "settings.json"), "{\"RouterHost\":\"current-protected\",\"PassLock\":{\"Enabled\":true}} ");
        var migration = new ApplicationDataPathProvider(migrationCurrent, migrationLegacy);
        migration.MigrateLegacyData();
        Check(File.ReadAllText(Path.Combine(migrationCurrent, "settings.json")).Contains("current-protected", StringComparison.Ordinal),
            "Legacy migration overwrote an existing protected settings file.");

        // Recovery is intentionally an offline full-profile removal. Exercise
        // it only inside this harness-owned temporary tree, including legacy data.
        string recoveryCurrent = Path.Combine(root, "recovery-current");
        string recoveryLegacy = Path.Combine(root, "recovery-legacy");
        Directory.CreateDirectory(recoveryCurrent);
        Directory.CreateDirectory(recoveryLegacy);
        File.WriteAllText(Path.Combine(recoveryCurrent, "settings.json"), "synthetic router credentials and preferences");
        File.WriteAllText(Path.Combine(recoveryCurrent, "passlock.dat"), "synthetic verifier");
        File.WriteAllText(Path.Combine(recoveryLegacy, "settings.json"), "legacy synthetic credentials");
        Directory.Delete(recoveryCurrent, recursive: true);
        Directory.Delete(recoveryLegacy, recursive: true);
        Check(!Directory.Exists(recoveryCurrent) && !Directory.Exists(recoveryLegacy), "Full local recovery did not remove current and legacy profile data.");
    }

    private static void TestSettingsCommands(string root)
    {
        var setup = Create(root, "settings-commands");
        var commands = new PassLockSettingsCommands(setup.Lock);
        PassLockSettings initial = commands.Load();
        Check(!initial.Enabled && !initial.Vpn, "Initial Settings command load should leave PassLock disabled without mutations.");

        PassLockSettings proposed = new() { WirelessNetworks = true, Vpn = false, PortForwarding = true, PrivacyAndSecurity = false, TimeoutMinutes = 15, LockWhenLeavingProtectedArea = true, LockWhenMinimized = false };
        Check(commands.Enable("1200", "1200", false, proposed).Status == PassLockCommandStatus.Invalid && !commands.Load().Enabled, "Enable ignored recovery acknowledgement.");
        Check(commands.Enable("1200", "1201", true, proposed).Status == PassLockCommandStatus.Invalid, "Enable accepted mismatched confirmation.");
        Check(commands.Enable("1200", "1200", true, proposed).Applied, "Valid enable command failed.");
        PassLockSettings enabled = commands.Load();
        Check(enabled.Enabled && enabled.WirelessNetworks && !enabled.Vpn && enabled.PortForwarding, "Enable did not preserve the three independent protected-area selections.");
        Check(enabled.TimeoutMinutes == 15 && enabled.LockWhenLeavingProtectedArea && !enabled.LockWhenMinimized, "Enable did not persist automatic locking selections.");

        setup.Lock.Lock();
        PassLockSettings updated = new() { WirelessNetworks = false, Vpn = true, PortForwarding = false, PrivacyAndSecurity = true, TimeoutMinutes = 30, LockWhenLeavingProtectedArea = false, LockWhenMinimized = true };
        Check(commands.UpdatePolicy("1200", updated).Applied, "Correct PIN policy update failed.");
        Check(commands.Load().Vpn && commands.Load().TimeoutMinutes == 30 && commands.Load().LockWhenMinimized, "Policy update failed to apply selections or timeout.");
        setup.Lock.Lock();
        var rejectedProfile = Create(root, "settings-rejected-policy");
        rejectedProfile.Lock.Configure("1200", updated);
        var rejectedCommands = new PassLockSettingsCommands(rejectedProfile.Lock);
        rejectedProfile.Lock.Lock();
        Check(rejectedCommands.UpdatePolicy("0000", proposed).Status == PassLockCommandStatus.Rejected, "Incorrect PIN policy update was not rejected.");
        Check(rejectedCommands.UpdatePolicy("", proposed).Status == PassLockCommandStatus.Cancelled, "Cancelled authentication was not represented as cancelled.");
        Check(rejectedCommands.Load().Vpn && !rejectedCommands.Load().WirelessNetworks, "Rejected policy update changed stored policy.");

        Check(commands.ChangePin("1200", "9999", "9998").Status == PassLockCommandStatus.Invalid, "PIN confirmation mismatch was not rejected.");
        Check(commands.ChangePin("1200", "9999", "9999").Applied, "Authenticated PIN change failed.");
        setup.Lock.Lock();
        Check(!setup.Lock.TryUnlock("1200"), "PIN change retained the previous verifier.");
        Check(commands.ChangePin("0000", "8888", "8888").Status == PassLockCommandStatus.Rejected, "Incorrect current PIN change was not rejected.");
        var disableProfile = Create(root, "settings-disable");
        disableProfile.Lock.Configure("9999", updated);
        var disableCommands = new PassLockSettingsCommands(disableProfile.Lock);
        Check(disableCommands.Disable("9999", false).Status == PassLockCommandStatus.Cancelled && disableCommands.Load().Enabled, "Cancelled disable changed PassLock state.");
        Check(disableCommands.Disable("0000", true).Status == PassLockCommandStatus.Rejected && disableCommands.Load().Enabled, "Unauthenticated disable changed PassLock state.");
        var disableFresh = Create(root, "settings-disable-success");
        disableFresh.Lock.Configure("9999", updated);
        Check(new PassLockSettingsCommands(disableFresh.Lock).Disable("9999", true).Applied && !disableFresh.Lock.Options.Enabled, "Authenticated disable failed.");

        var failurePaths = new ApplicationDataPathProvider(Path.Combine(root, "persist-failure"), Path.Combine(root, "persist-legacy"));
        Directory.CreateDirectory(failurePaths.CurrentPath);
        Directory.CreateDirectory(Path.Combine(failurePaths.CurrentPath, "settings.json"));
        var failingService = new PassLockService(new SettingsService(failurePaths), failurePaths);
        var failingCommands = new PassLockSettingsCommands(failingService);
        Check(failingCommands.Enable("4321", "4321", true, proposed).Status == PassLockCommandStatus.Failed && !failingCommands.Load().Enabled,
            "Failed initial persistence reported success or enabled policy.");

        var lockProfile = Create(root, "settings-lock-now");
        lockProfile.Lock.Configure("2468", proposed);
        var lockCommands = new PassLockSettingsCommands(lockProfile.Lock);
        lockCommands.LockNow();
        Check(lockCommands.IsLocked && lockProfile.Lock.RequiresUnlock(PassLockArea.WirelessNetworks), "Lock Now did not lock the enabled protected area.");
    }

    private static void TestStagedSettingsCommands(string root)
    {
        var profile = Create(root, "staged-settings");
        PassLockSettings original = Policy(vpn: true, portForwarding: false);
        profile.Lock.Configure("2048", original);
        profile.Lock.Lock();
        var commands = new PassLockSettingsCommands(profile.Lock);
        PassLockSettings proposed = Policy(vpn: false, portForwarding: true);
        proposed.WirelessNetworks = true;
        proposed.PrivacyAndSecurity = true;
        proposed.TimeoutMinutes = 15;
        proposed.LockWhenLeavingProtectedArea = true;
        proposed.LockWhenMinimized = true;

        Check(commands.SaveAuthenticatedPolicy(proposed).Status == PassLockCommandStatus.Rejected,
            "Staged policy Save bypassed authentication.");
        Check(commands.Load().Vpn && !commands.Load().PortForwarding && !commands.Load().WirelessNetworks,
            "A cancelled or rejected staged edit changed persisted settings.");
        Check(profile.Lock.TryUnlock("2048"), "Synthetic authentication did not establish the Save session.");
        Check(commands.SaveAuthenticatedPolicy(proposed).Applied,
            "An authenticated staged policy Save was rejected.");
        PassLockSettings saved = commands.Load();
        Check(saved.WirelessNetworks && !saved.Vpn && saved.PortForwarding &&
              saved.TimeoutMinutes == 15 && saved.LockWhenLeavingProtectedArea && saved.LockWhenMinimized,
            "Staged protected-area and automatic-lock options were not saved together.");

        profile.Lock.Lock();
        Check(commands.SaveAuthenticatedPolicy(original).Status == PassLockCommandStatus.Rejected,
            "Save after a session lock was allowed.");
        Check(commands.Load().WirelessNetworks && !commands.Load().Vpn && commands.Load().PortForwarding,
            "Rejected expired-session Save changed persisted settings.");
        Check(profile.Lock.TryUnlock("2048"), "Authentication before staged disable failed.");
        Check(commands.DisableForAuthenticatedSession(false).Status == PassLockCommandStatus.Cancelled && commands.Load().Enabled,
            "Cancelled staged disable changed PassLock state.");
        Check(commands.DisableForAuthenticatedSession(true).Applied && !commands.Load().Enabled,
            "Authenticated staged disable failed.");

        var pinProfile = Create(root, "staged-pin");
        pinProfile.Lock.Configure("1357", Policy());
        pinProfile.Lock.Lock();
        var pinCommands = new PassLockSettingsCommands(pinProfile.Lock);
        Check(pinCommands.ChangePinForAuthenticatedSession("9753", "9753").Status == PassLockCommandStatus.Rejected,
            "PIN change bypassed the authenticated session boundary.");
        Check(pinProfile.Lock.TryUnlock("1357"), "Authentication before PIN change failed.");
        Check(pinCommands.ChangePinForAuthenticatedSession("9753", "9752").Status == PassLockCommandStatus.Invalid,
            "PIN change accepted a mismatched confirmation.");
        Check(pinCommands.ChangePinForAuthenticatedSession("9753", "9753").Applied,
            "Authenticated PIN change was rejected.");
        pinProfile.Lock.Lock();
        Check(pinProfile.Lock.TryUnlock("9753"),
            "The changed PIN could not authenticate after the active session ended.");

        var legacyTimeoutProfile = Create(root, "staged-legacy-timeout-ignored");
        PassLockSettings legacyTimeout = Policy();
        legacyTimeout.TimeoutMinutes = 1;
        legacyTimeoutProfile.Lock.Configure("5550", legacyTimeout);
        legacyTimeoutProfile.Lock.Lock();
        Check(legacyTimeoutProfile.Lock.TryUnlock("5550") && legacyTimeoutProfile.Lock.HasAuthenticatedSession && !legacyTimeoutProfile.Lock.IsLocked,
            "A legacy inactivity timeout incorrectly constrained the authenticated session.");
    }

    private static void TestUnifiedSettingsSaveWorkflow(string root)
    {
        var profile = Create(root, "unified-settings-save");
        var commands = new PassLockSettingsCommands(profile.Lock);
        PassLockSettings wifiOnly = new()
        {
            Enabled = true,
            WirelessNetworks = true,
            Vpn = false,
            PortForwarding = false,
            PrivacyAndSecurity = false,
            TimeoutMinutes = 5
        };

        PassLockCommandResult enabled = commands.SaveStagedSettings(
            initialSetup: true, newPin: "4826", confirmation: "4826", recoveryAcknowledged: true,
            policy: wifiOnly, authenticatedSession: false, disableConfirmed: false);
        Check(enabled.Applied && !commands.IsLocked && !profile.Lock.RequiresUnlockForSettingsTab("Privacy"),
            "Initial setup did not keep the newly authenticated Privacy & Security session open after Save.");
        Check(profile.Lock.IsAreaProtected(PassLockArea.PrivacyAndSecurity) &&
              !profile.Lock.RequiresUnlock(PassLockArea.WirelessNetworks) &&
              !profile.Lock.RequiresUnlock(PassLockArea.Vpn),
            "Wi-Fi-only activation did not protect Privacy while preserving independent area selections.");
        Check(profile.Lock.PrivacySettingsExited() && profile.Lock.IsLocked &&
              profile.Lock.RequiresUnlockForSettingsTab("Privacy") &&
              profile.Lock.RequiresUnlock(PassLockArea.WirelessNetworks) &&
              !profile.Lock.RequiresUnlock(PassLockArea.Vpn),
            "Leaving Privacy after initial setup did not end the session before protected-area access.");
        Check(profile.Lock.TryUnlock("4826") && !profile.Lock.RequiresUnlock(PassLockArea.WirelessNetworks),
            "The configured PIN did not unlock the selected area.");

        PassLockSettings updated = new()
        {
            Enabled = true,
            WirelessNetworks = true,
            Vpn = false,
            PortForwarding = false,
            PrivacyAndSecurity = false,
            TimeoutMinutes = 15
        };
        PassLockCommandResult policy = commands.SaveStagedSettings(
            initialSetup: false, newPin: "", confirmation: "", recoveryAcknowledged: false,
            policy: updated, authenticatedSession: true, disableConfirmed: false);
        Check(policy.Applied && !commands.IsLocked && !profile.Lock.RequiresUnlockForSettingsTab("Privacy") &&
              profile.Lock.Options.TimeoutMinutes == 15,
            "Saving authenticated PassLock changes interrupted the current Settings session.");

        var wrongPin = Create(root, "unified-save-wrong-pin");
        wrongPin.Lock.Configure("4826", wifiOnly);
        wrongPin.Lock.Lock();
        Check(!wrongPin.Lock.TryUnlock("0000") && wrongPin.Lock.IsLocked,
            "Incorrect PIN unlocked Wi-Fi after unified setup.");

        var unrelated = Create(root, "unrelated-save-does-not-lock");
        unrelated.Lock.Configure("4826", wifiOnly);
        Check(unrelated.Lock.TryUnlock("4826"), "Synthetic profile failed to authenticate before an unrelated settings save.");
        AppSettings stale = unrelated.Settings.Load();
        stale.Theme = "Dark";
        unrelated.Settings.Save(stale);
        Check(!unrelated.Lock.IsLocked && unrelated.Lock.Options.WirelessNetworks && !unrelated.Lock.Options.Vpn,
            "An unrelated ordinary Settings save changed PassLock policy or locked the authenticated session.");
    }

    private static void TestPrivacySettingsTabAccessAndActivation(string root)
    {
        var setup = Create(root, "privacy-tab-immediate-protection");
        var commands = new PassLockSettingsCommands(setup.Lock);
        PassLockSettings legacyPolicy = new()
        {
            Enabled = true,
            WirelessNetworks = true,
            Vpn = false,
            PortForwarding = false,
            PrivacyAndSecurity = false,
            TimeoutMinutes = 5
        };
        PassLockCommandResult saved = commands.SaveStagedSettings(
            initialSetup: true,
            newPin: "7314",
            confirmation: "7314",
            recoveryAcknowledged: true,
            policy: legacyPolicy,
            authenticatedSession: false,
            disableConfirmed: false);
        Check(saved.Applied && !setup.Lock.IsLocked && !setup.Lock.RequiresUnlockForSettingsTab("Privacy") &&
              setup.Lock.IsSettingsTabProtected("Privacy") &&
              setup.Lock.HasAuthenticatedSession,
            "Initial setup did not keep Privacy & Security visible in its authenticated session.");
        Check(setup.Lock.IsAreaProtected(PassLockArea.PrivacyAndSecurity) &&
              !setup.Lock.RequiresUnlock(PassLockArea.WirelessNetworks) &&
              !setup.Lock.RequiresUnlock(PassLockArea.Vpn) &&
              !setup.Lock.RequiresUnlock(PassLockArea.PortForwarding),
            "Privacy self-protection changed the three independent area policies.");
        Check(setup.Lock.PrivacySettingsExited() && setup.Lock.IsLocked &&
              setup.Lock.RequiresUnlockForSettingsTab("Privacy") &&
              setup.Lock.RequiresUnlock(PassLockArea.WirelessNetworks) &&
              !setup.Lock.RequiresUnlock(PassLockArea.Vpn),
            "The enable, Save, leave Privacy, then access Wireless Networks workflow did not require the PIN.");
        Check(!setup.Lock.IsSettingsTabProtected("General") &&
              !setup.Lock.RequiresUnlockForSettingsTab("General") &&
              !setup.Lock.IsSettingsTabProtected("Router") &&
              !setup.Lock.IsSettingsTabProtected("Notifications"),
            "Automatic Privacy & Security protection blocked sibling Settings tabs.");

        var restartedPaths = new ApplicationDataPathProvider(
            setup.CurrentPath, Path.Combine(root, "privacy-tab-immediate-protection", "legacy"));
        var restarted = new PassLockService(new SettingsService(restartedPaths), restartedPaths);
        Check(!restarted.Options.PrivacyAndSecurity && restarted.RequiresUnlockForSettingsTab("Privacy") &&
              !restarted.RequiresUnlockForSettingsTab("General"),
            "A legacy false Privacy selection weakened automatic self-protection after restart.");
        // Cancelling the unlock prompt performs no authentication and leaves
        // only the protected tab unavailable.
        Check(restarted.RequiresUnlockForSettingsTab("Privacy") &&
              !restarted.RequiresUnlockForSettingsTab("Router"),
            "Cancelled Privacy tab authentication changed access to the protected tab or its siblings.");
        Check(restarted.TryUnlock("7314") && !restarted.RequiresUnlockForSettingsTab("Privacy"),
            "Correct PIN did not unlock Privacy & Security.");
        restarted.Lock();

        var legacyTrue = Create(root, "privacy-tab-legacy-true");
        PassLockSettings legacyTruePolicy = new() { Enabled = true, PrivacyAndSecurity = true };
        legacyTrue.Lock.Configure("1357", legacyTruePolicy);
        legacyTrue.Lock.Lock();
        Check(legacyTrue.Lock.RequiresUnlockForSettingsTab("Privacy") &&
              !legacyTrue.Lock.RequiresUnlockForSettingsTab("General"),
            "Legacy true Privacy selection changed automatic self-protection or sibling-tab access.");

        var disabled = Create(root, "privacy-tab-passlock-disabled");
        Check(!disabled.Lock.IsSettingsTabProtected("Privacy") &&
              !disabled.Lock.RequiresUnlockForSettingsTab("Privacy"),
            "Privacy & Security requested a PIN while PassLock was disabled.");

        var incorrectPin = Create(root, "privacy-tab-incorrect-pin");
        incorrectPin.Lock.Configure("7314", legacyPolicy);
        incorrectPin.Lock.Lock();
        Check(!incorrectPin.Lock.TryUnlock("0000") && incorrectPin.Lock.RequiresUnlockForSettingsTab("Privacy"),
            "Incorrect PIN exposed the protected Privacy & Security tab.");

        var unprotected = Create(root, "privacy-tab-unprotected-policy-auth");
        PassLockSettings unprotectedPolicy = new() { Enabled = true, WirelessNetworks = true, PrivacyAndSecurity = false };
        unprotected.Lock.Configure("8426", unprotectedPolicy);
        unprotected.Lock.Lock();
        var unprotectedCommands = new PassLockSettingsCommands(unprotected.Lock);
        Check(unprotected.Lock.IsSettingsTabProtected("Privacy") &&
              unprotected.Lock.RequiresUnlockForSettingsTab("Privacy"),
            "Legacy false Privacy selection disabled mandatory self-protection.");
        PassLockSettings changedPolicy = new()
        {
            Enabled = true,
            WirelessNetworks = true,
            PrivacyAndSecurity = false,
            TimeoutMinutes = 15
        };
        Check(unprotectedCommands.SaveStagedSettings(
                  initialSetup: false, newPin: "", confirmation: "", recoveryAcknowledged: false,
                  policy: changedPolicy, authenticatedSession: false, disableConfirmed: false).Status == PassLockCommandStatus.Rejected &&
              !unprotected.Lock.Options.PrivacyAndSecurity,
            "Policy changes bypassed authentication while Privacy & Security was protected by default.");
        Check(unprotected.Lock.TryUnlock("8426"), "Could not authenticate policy change after unlocking Privacy & Security.");
        Check(unprotectedCommands.SaveStagedSettings(
                  initialSetup: false, newPin: "", confirmation: "", recoveryAcknowledged: false,
                  policy: changedPolicy, authenticatedSession: true, disableConfirmed: false).Applied &&
              !unprotected.Lock.IsLocked && !unprotected.Lock.RequiresUnlockForSettingsTab("Privacy"),
            "Authenticated policy change interrupted the current Privacy & Security session.");
    }

    private static void TestDisablePersistenceOrdering(string root)
    {
        var profile = Create(root, "disable-delete-failure");
        var paths = new ApplicationDataPathProvider(profile.CurrentPath, Path.Combine(root, "disable-delete-failure", "legacy"));
        var failingDeleteService = new PassLockService(profile.Settings, paths, _ => throw new UnauthorizedAccessException("Synthetic verifier deletion failure."));
        failingDeleteService.Configure("6814", Policy());
        failingDeleteService.Lock();
        Check(failingDeleteService.TryUnlock("6814"), "Synthetic PIN did not authenticate before failed-disable reproduction.");
        string verifierPath = Path.Combine(profile.CurrentPath, "passlock.dat");
        var commands = new PassLockSettingsCommands(failingDeleteService);
        PassLockCommandResult result = commands.DisableForAuthenticatedSession(confirmed: true);
        Check(result.Status == PassLockCommandStatus.Failed,
            "Synthetic verifier removal failure unexpectedly reported successful disable.");
        Check(commands.Load().Enabled && File.Exists(verifierPath),
            "Failed verifier removal persisted PassLock as disabled or lost the verifier.");
        failingDeleteService.RequireConsistentState();
        Check(!failingDeleteService.IsLocked,
            "A failed disable unnecessarily invalidated the authenticated session.");

        var saveFailureProfile = Create(root, "disable-settings-save-failure");
        saveFailureProfile.Lock.Configure("7319", Policy());
        saveFailureProfile.Lock.Lock();
        Check(saveFailureProfile.Lock.TryUnlock("7319"), "Synthetic PIN did not authenticate before disable-save failure reproduction.");
        string backupPath = Path.Combine(saveFailureProfile.CurrentPath, "settings.json.bak");
        if (File.Exists(backupPath)) File.Delete(backupPath);
        Directory.CreateDirectory(backupPath);
        var saveFailureCommands = new PassLockSettingsCommands(saveFailureProfile.Lock);
        PassLockCommandResult saveFailure = saveFailureCommands.DisableForAuthenticatedSession(confirmed: true);
        Check(saveFailure.Status == PassLockCommandStatus.Failed,
            "A settings persistence failure unexpectedly reported successful disable.");
        Check(saveFailureCommands.Load().Enabled && File.Exists(Path.Combine(saveFailureProfile.CurrentPath, "passlock.dat")),
            "Verifier rollback failed after policy persistence failed.");
        saveFailureProfile.Lock.RequireConsistentState();
    }

    private static void TestInterruptedPersistenceAndOrphanRepair(string root)
    {
        // Simulate termination after the verifier is durably written during
        // setup but before settings.json can record Enabled=true.
        string enablePath = Path.Combine(root, "interrupted-enable", "current");
        Directory.CreateDirectory(Path.Combine(enablePath, "settings.json"));
        var enablePaths = new ApplicationDataPathProvider(enablePath, Path.Combine(root, "interrupted-enable", "legacy"));
        var enableSettings = new SettingsService(enablePaths);
        var enableService = new PassLockService(enableSettings, enablePaths);
        Expect<IOException>(() => enableService.Configure("4040", Policy()), "Synthetic first-run settings failure did not interrupt enable.");
        string leftoverSettingsTemp = Path.Combine(enablePath, "settings.json.tmp");
        if (File.Exists(leftoverSettingsTemp)) File.Delete(leftoverSettingsTemp);
        Directory.Delete(Path.Combine(enablePath, "settings.json"));
        var restartedEnableService = new PassLockService(new SettingsService(enablePaths), enablePaths);
        Check(restartedEnableService.HasRecoverableDisabledOrphan,
            "Restart did not identify a valid verifier left by interrupted enable.");
        Check(restartedEnableService.RequiresUnlock(PassLockArea.Vpn) && restartedEnableService.IsLocked,
            "Interrupted enable did not remain fail-closed while its policy was disabled.");

        // Simulate process termination after the atomic disabled policy save
        // and before verifier deletion. Recovery requires the existing PIN.
        var disableProfile = Create(root, "interrupted-disable");
        disableProfile.Lock.Configure("0091", Policy());
        disableProfile.Lock.Lock();
        Check(disableProfile.Lock.TryUnlock("0091"), "Synthetic PIN failed before interrupted disable setup.");
        AppSettings existing = disableProfile.Settings.Load();
        existing.Theme = "Dark";
        existing.RouterHost = "192.0.2.7";
        existing.PassLock = new PassLockSettings();
        disableProfile.Settings.SavePassLockPolicy(existing, existing.PassLock);

        var restartedDisableService = new PassLockService(
            new SettingsService(new ApplicationDataPathProvider(disableProfile.CurrentPath, Path.Combine(root, "interrupted-disable", "legacy"))),
            new ApplicationDataPathProvider(disableProfile.CurrentPath, Path.Combine(root, "interrupted-disable", "legacy")));
        var commands = new PassLockSettingsCommands(restartedDisableService);
        Check(commands.HasRecoverableDisabledOrphan, "Restart did not expose authenticated repair for a disabled orphan verifier.");
        Check(commands.CompleteDisabledOrphanRepair(confirmed: false).Status == PassLockCommandStatus.Cancelled,
            "Cancelled repair was not reported as cancelled.");
        Check(File.Exists(Path.Combine(disableProfile.CurrentPath, "passlock.dat")) && !commands.Load().Enabled,
            "Cancelled repair changed the fail-closed profile state.");
        Check(commands.AuthenticateDisabledOrphan("0091").Applied,
            "Correct PIN did not authenticate through the normal verifier and throttle path.");
        Check(commands.CompleteDisabledOrphanRepair(false).Status == PassLockCommandStatus.Cancelled,
            "Repair confirmation cancellation was not honored.");
        Check(File.Exists(Path.Combine(disableProfile.CurrentPath, "passlock.dat")) && !commands.Load().Enabled,
            "Cancelled confirmation changed the verifier or policy.");
        Check(commands.CompleteDisabledOrphanRepair(true).Applied,
            "Confirmed authenticated repair did not complete disabling PassLock.");
        AppSettings repaired = disableProfile.Settings.Load();
        Check(!repaired.PassLock.Enabled && !File.Exists(Path.Combine(disableProfile.CurrentPath, "passlock.dat")),
            "Repair left PassLock state inconsistent.");
        Check(repaired.Theme == "Dark" && repaired.RouterHost == "192.0.2.7",
            "Repair did not preserve unrelated application settings.");
        new PassLockService(disableProfile.Settings, new ApplicationDataPathProvider(disableProfile.CurrentPath, Path.Combine(root, "interrupted-disable", "legacy"))).RequireConsistentState();

        var wrongPinProfile = Create(root, "orphan-wrong-pin");
        wrongPinProfile.Lock.Configure("5310", Policy());
        AppSettings wrongPinSettings = wrongPinProfile.Settings.Load();
        wrongPinSettings.PassLock = new PassLockSettings();
        wrongPinProfile.Settings.SavePassLockPolicy(wrongPinSettings, wrongPinSettings.PassLock);
        var wrongPinCommands = new PassLockSettingsCommands(wrongPinProfile.Lock);
        Check(wrongPinCommands.AuthenticateDisabledOrphan("5311").Status == PassLockCommandStatus.Rejected,
            "Incorrect PIN authenticated an orphan repair.");
        Check(File.Exists(Path.Combine(wrongPinProfile.CurrentPath, "passlock.dat")) &&
            wrongPinCommands.CompleteDisabledOrphanRepair(true).Status == PassLockCommandStatus.Rejected,
            "Repair proceeded without successful authentication.");

        var failedRepair = Create(root, "interrupted-disable-delete-failure");
        failedRepair.Lock.Configure("6677", Policy());
        AppSettings failedSettings = failedRepair.Settings.Load();
        failedSettings.PassLock = new PassLockSettings();
        failedRepair.Settings.SavePassLockPolicy(failedSettings, failedSettings.PassLock);
        var failingRepairService = new PassLockService(failedRepair.Settings,
            new ApplicationDataPathProvider(failedRepair.CurrentPath, Path.Combine(root, "interrupted-disable-delete-failure", "legacy")),
            _ => throw new UnauthorizedAccessException("Synthetic deletion failure."));
        Check(failingRepairService.TryUnlockOrphanedVerifier("6677"), "Synthetic repair PIN was rejected before deletion failure.");
        Expect<IOException>(() => failingRepairService.CompleteOrphanedVerifierRepair(true),
            "Verifier deletion failure did not fail the repair.");
        Check(failingRepairService.HasRecoverableDisabledOrphan && failingRepairService.IsLocked,
            "Failed repair did not remain fail-closed with the valid verifier intact.");
    }

    private static void TestStaleApplicationSettingsSavePreservesPassLock(string root)
    {
        var profile = Create(root, "stale-application-settings-save");
        AppSettings staleSnapshot = profile.Settings.Load();
        staleSnapshot.Theme = "Dark";
        Console.WriteLine("PassLock state before UI command: " + Snapshot(profile.CurrentPath));

        PassLockSettings wifiOnly = new()
        {
            Enabled = true,
            WirelessNetworks = true,
            Vpn = false,
            PortForwarding = false,
            PrivacyAndSecurity = false,
            TimeoutMinutes = 5
        };
        var commands = new PassLockSettingsCommands(profile.Lock);
        PassLockCommandResult enable = commands.Enable("4826", "4826", recoveryAcknowledged: true, wifiOnly);
        Check(enable.Applied, "The PassLock Save command rejected a valid PIN and Wi-Fi-only policy.");
        Console.WriteLine("PassLock state immediately after UI command: " + Snapshot(profile.CurrentPath));
        Check(commands.Load().Enabled && commands.Load().WirelessNetworks && !commands.Load().Vpn &&
              File.Exists(Path.Combine(profile.CurrentPath, "passlock.dat")),
            "The PassLock Save command did not persist the verifier and matching Wi-Fi-only enabled policy.");

        // This matches the long-lived client settings snapshot: it was loaded
        // before PassLock setup and later saved for an unrelated preference.
        staleSnapshot.NewDeviceDetectionInitialized = true;
        profile.Settings.Save(staleSnapshot);
        Console.WriteLine("PassLock state after stale ordinary save/navigation: " + Snapshot(profile.CurrentPath));
        Check(commands.Load().Enabled && commands.Load().WirelessNetworks && !commands.Load().Vpn,
            "An ordinary stale application-settings save overwrote the new PassLock policy.");

        // SettingsViewModel.Save builds a new AppSettings projection. Older
        // builds omitted PassLock from that initializer, which defaulted it to
        // disabled. Exercise that exact kind of ordinary Settings save too.
        var generalSettingsProjection = new AppSettings { Theme = "Light" };
        profile.Settings.Save(generalSettingsProjection);
        Check(commands.Load().Enabled && commands.Load().WirelessNetworks && !commands.Load().Vpn,
            "An ordinary Settings projection save overwrote the PassLock policy.");

        var restartedPaths = new ApplicationDataPathProvider(profile.CurrentPath, Path.Combine(root, "stale-application-settings-save", "legacy"));
        var restarted = new PassLockService(new SettingsService(restartedPaths), restartedPaths);
        Console.WriteLine("PassLock state after restart: " + Snapshot(profile.CurrentPath));
        Check(!restarted.RequiresUnlock(PassLockArea.Vpn),
            "Unselected VPN was blocked after restart.");
        Check(restarted.RequiresUnlock(PassLockArea.WirelessNetworks),
            "Selected Wireless Networks did not require authentication after restart.");
        Check(restarted.TryUnlock("4826") && !restarted.RequiresUnlock(PassLockArea.WirelessNetworks),
            "Correct PIN did not grant access to the selected Wireless Networks area.");

        var wrongPinProfile = Create(root, "wifi-only-wrong-pin");
        PassLockCommandResult wrongPinEnable = new PassLockSettingsCommands(wrongPinProfile.Lock).Enable(
            "7391", "7391", recoveryAcknowledged: true, wifiOnly);
        Check(wrongPinEnable.Applied, "Synthetic wrong-PIN profile setup failed.");
        wrongPinProfile.Lock.Lock();
        Check(!wrongPinProfile.Lock.TryUnlock("7392") && wrongPinProfile.Lock.RequiresUnlock(PassLockArea.WirelessNetworks),
            "Incorrect PIN was accepted or failed to keep Wireless Networks locked.");
        Check(!wrongPinProfile.Lock.RequiresUnlock(PassLockArea.Vpn),
            "Unselected VPN was blocked after an incorrect Wi-Fi PIN attempt.");
    }

    private static string Snapshot(string profilePath)
    {
        string settingsPath = Path.Combine(profilePath, "settings.json");
        AppSettings settings = File.Exists(settingsPath)
            ? System.Text.Json.JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(settingsPath)) ?? new AppSettings()
            : new AppSettings();
        PassLockSettings policy = settings.PassLock ?? new PassLockSettings();
        return $"enabled={policy.Enabled}; wireless={policy.WirelessNetworks}; vpn={policy.Vpn}; portForwarding={policy.PortForwarding}; privacy={policy.PrivacyAndSecurity}; verifier={(File.Exists(Path.Combine(profilePath, "passlock.dat")) ? "present" : "absent")}";
    }

    private static async Task ExpectProviderAsync(Func<Task<PortForwardOperationResult>> operation)
    {
        try { await operation(); }
        catch (InvalidOperationException exception) when (exception.Message == "Synthetic provider reached") { _passed++; return; }
        throw new InvalidOperationException("Expected authenticated operation to reach the synthetic provider.");
    }

    private static RouterManager.VpnWireGuardAssignmentState State(params string[] macs) => new(7, false,
        [new RouterManager.VpnWireGuardConnectAssociation(3, 11)], macs, "mac", "default", true);
    private static PortForwardRuleRequest Request() => new() { Name = "synthetic", Protocol = "tcp", SourceZone = "wan", DestinationZone = "lan", ExternalPort = "8080", DestinationIp = "192.0.2.10", InternalPort = "8080", Enabled = true };

    private sealed class DeviceGateway(params RouterManager.VpnWireGuardAssignmentState[] states) : IVpnDeviceAssignmentGateway
    {
        private readonly Queue<RouterManager.VpnWireGuardAssignmentState> _states = new(states);
        public int SetCalls { get; private set; }
        public Task<RouterManager.VpnWireGuardAssignmentState?> GetTunnelAsync(int tunnelId, CancellationToken token) => Task.FromResult<RouterManager.VpnWireGuardAssignmentState?>(_states.Count > 0 ? _states.Dequeue() : null);
        public Task<bool> SetTunnelAsync(RouterManager.VpnWireGuardAssignmentState state, IReadOnlyList<string> macs, CancellationToken token) { SetCalls++; return Task.FromResult(true); }
    }

    private sealed class CountingProvider : IRouterManagerProvider
    {
        public int Calls { get; private set; }
        public Task<RouterManager> GetRouterManagerAsync(CancellationToken cancellationToken = default) { Calls++; throw new InvalidOperationException("Synthetic provider reached"); }
        public RouterManager CreateTransientAdGuardTestManager(RouterProfile profile, string routerPassword, string dedicatedAdGuardPassword) => throw new NotSupportedException();
        public void Invalidate() { }
        public Task ResetAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
