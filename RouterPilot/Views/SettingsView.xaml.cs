using System.Windows;
using System.Windows.Controls;
using System.Diagnostics;
using System.ComponentModel;
using System.Windows.Input;
using RouterPilot.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Win32;
using RouterPilot.Services;
using RouterPilot.Models;

namespace RouterPilot.Views
{
    public partial class SettingsView : UserControl
    {
        private readonly SettingsViewModel _viewModel;
        private readonly PassLockService _passLock;
        private readonly PassLockSettingsCommands _passLockCommands;
        private bool _isUpdatingPassword;
        private bool _isUpdatingPrivateKeyPassphrase;
        private bool _isUpdatingAdGuardPassword;
        private bool _editingPassLock;
        private bool _initialPassLockSetup;
        private bool _passLockStateConsistent = true;
        private PassLockDiagnostics? _passLockDiagnostics;
        private bool _passLockSubscriptionActive;

        public SettingsView()
        {
            StartupDiagnostics.Write("SettingsView constructor entered.");
            InitializeComponent();
            StartupDiagnostics.Write("SettingsView XAML initialized.");

            StartupDiagnostics.Write("SettingsViewModel resolution started.");
            _viewModel =
                ((App)Application.Current).Services
                    .GetRequiredService<SettingsViewModel>();
            StartupDiagnostics.Write("SettingsViewModel resolution completed.");
            _passLock = ((App)Application.Current).Services.GetRequiredService<PassLockService>();
            _passLockCommands = new PassLockSettingsCommands(_passLock);
            _passLockDiagnostics = ((App)Application.Current).Services.GetService<PassLockDiagnostics>();

            DataContext =
                _viewModel;

            Loaded +=
                SettingsView_Loaded;
            Loaded += SettingsView_Activated;
            Unloaded += SettingsView_Deactivated;

            _viewModel.SettingsSaved +=
                ViewModel_SettingsSaved;
            _viewModel.PropertyChanged += ViewModel_PropertyChanged;
        }

        private void SettingsTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (e.Source is not TabControl tabs || tabs.SelectedItem is not TabItem tab)
                return;
            if (RouterSettingsSection is null || GeneralSettingsHeader is null || GeneralSettingsSection is null ||
                AdGuardSettingsHeader is null || AdGuardSettingsSection is null || NotificationsSettingsHeader is null ||
                NotificationsSettingsSection is null || DashboardSettingsSection is null || PrivacySettingsSection is null ||
                _passLock is null)
                return;

            string selected = tab.Tag as string ?? "General";
            string previous = e.RemovedItems.OfType<TabItem>().FirstOrDefault()?.Tag as string ?? "unknown";
            _passLockDiagnostics?.Record("settings.navigation.request", source: previous, destination: selected);
            RouterSettingsSection.Visibility = selected == "Router" ? Visibility.Visible : Visibility.Collapsed;
            bool general = selected == "General";
            GeneralSettingsHeader.Visibility = general ? Visibility.Visible : Visibility.Collapsed;
            GeneralSettingsSection.Visibility = general ? Visibility.Visible : Visibility.Collapsed;
            bool adGuard = selected == "AdGuard";
            AdGuardSettingsHeader.Visibility = adGuard ? Visibility.Visible : Visibility.Collapsed;
            AdGuardSettingsSection.Visibility = adGuard ? Visibility.Visible : Visibility.Collapsed;
            bool notifications = selected == "Notifications";
            NotificationsSettingsHeader.Visibility = notifications ? Visibility.Visible : Visibility.Collapsed;
            NotificationsSettingsSection.Visibility = notifications ? Visibility.Visible : Visibility.Collapsed;
            PrivacySettingsSection.Visibility = selected == "Privacy" ? Visibility.Visible : Visibility.Collapsed;
            UpdatePrivacyProtectionPresentation();
            if (selected == "Privacy" && _passLock.RequiresUnlockForSettingsTab(selected))
            {
                bool? authenticationResult = new PassLockUnlockWindow(_passLock, "Privacy & Security settings")
                {
                    Owner = Window.GetWindow(this)
                }.ShowDialog();
                _passLockDiagnostics?.Record("settings.navigation.auth.completed", source: "Privacy", succeeded: authenticationResult == true);
                UpdatePrivacyProtectionPresentation();
            }
            DashboardSettingsSection.Visibility = selected == "Advanced" ? Visibility.Visible : Visibility.Collapsed;
            SyncDashboardProtectedArea();
            _passLockDiagnostics?.Record("settings.navigation.complete", destination: selected, succeeded: true);
        }

        private void SettingsView_Loaded(
            object sender,
            RoutedEventArgs e)
        {
            ShowAdGuardPasswordCheckBox.IsChecked = false;
            UpdatePasswordBox();
            UpdatePrivateKeyPassphraseBox();
            UpdateAdGuardPasswordBox();
            LoadPassLockPresentation();
        }

        private void PassLock_Locked(object? sender, EventArgs e)
        {
            _passLockDiagnostics?.Record("settings.lock.event");
            void Conceal()
            {
                DiscardPassLockDraft("PassLock locked. Authenticate again to edit settings.");
                if (_passLock.RequiresUnlock(PassLockArea.Settings))
                {
                    Keyboard.ClearFocus();
                    SettingsProtectedContent.IsEnabled = false;
                    SettingsProtectedContent.Visibility = Visibility.Collapsed;
                    SettingsLockedPanel.Visibility = Visibility.Visible;
                }
            }
            if (Dispatcher.CheckAccess()) Conceal();
            else _ = Dispatcher.BeginInvoke(Conceal);
        }

        private void UnlockMainSettings_Click(object sender, RoutedEventArgs e)
        {
            if (!AuthenticateForPassLockSettings()) return;
            SettingsLockedPanel.Visibility = Visibility.Collapsed;
            SettingsProtectedContent.IsEnabled = true;
            SettingsProtectedContent.Visibility = Visibility.Visible;
            LoadPassLockPresentation();
        }

        private void SettingsView_Activated(object sender, RoutedEventArgs e)
        {
            if (_passLockSubscriptionActive) return;
            _passLock.Locked += PassLock_Locked;
            _passLockSubscriptionActive = true;
        }

        private void SettingsView_Deactivated(object sender, RoutedEventArgs e)
        {
            if (_passLockSubscriptionActive)
            {
                _passLock.Locked -= PassLock_Locked;
                _passLockSubscriptionActive = false;
            }
            DiscardPassLockDraft(null);
        }

        private void LoadPassLockPresentation(string? statusOverride = null)
        {
            _editingPassLock = false;
            _initialPassLockSetup = false;
            PassLockSettings options = _passLockCommands.Load();
            SetSwitch(PassLockEnabledSwitch, options.Enabled);
            SetPolicyControls(options);
            PassLockManagementActions.Visibility = options.Enabled ? Visibility.Visible : Visibility.Collapsed;
            PassLockEditorPanel.Visibility = Visibility.Collapsed;
            PassLockSetupFields.Visibility = Visibility.Collapsed;
            PassLockRecoveryAcknowledgement.IsChecked = false;
            PassLockPinInput.Clear();
            PassLockConfirmInput.Clear();
            _passLockStateConsistent = true;
            try { _passLock.RequireConsistentState(); }
            catch (InvalidOperationException) { _passLockStateConsistent = false; }
            PassLockEnabledSwitch.IsEnabled = _passLockStateConsistent;
            EditPassLockSettingsButton.IsEnabled = _passLockStateConsistent;
            ChangePassLockPinButton.IsEnabled = _passLockStateConsistent;
            PassLockStatusText.Text = statusOverride ?? (!_passLockStateConsistent ? "PassLock verifier unavailable or inconsistent. Recovery is required." : options.Enabled ? (_passLock.IsLocked ? "PassLock is on - locked" : "PassLock is on") : "PassLock is off.");
            PassLockRepairButton.Visibility = _passLock.HasRecoverableDisabledOrphan ? Visibility.Visible : Visibility.Collapsed;
            if (_passLock.HasRecoverableDisabledOrphan && statusOverride is null)
                PassLockStatusText.Text = "PassLock is off, but a valid verifier remains. Verify your PIN to complete disabling it.";
            PassLockEditStatusText.Text = string.Empty;
            UpdatePrivacyProtectionPresentation();
        }

        private void UpdatePrivacyProtectionPresentation()
        {
            if (_passLock is null || PrivacySettingsUnlockedContent is null || PrivacySettingsLockedPanel is null) return;
            bool locked = _passLock.RequiresUnlockForSettingsTab("Privacy");
            PrivacySettingsUnlockedContent.Visibility = locked ? Visibility.Collapsed : Visibility.Visible;
            PrivacySettingsLockedPanel.Visibility = locked ? Visibility.Visible : Visibility.Collapsed;
            SyncDashboardProtectedArea();
        }

        private void SyncDashboardProtectedArea()
        {
            if (_passLock is null || Window.GetWindow(this) is not DashboardWindow dashboard) return;
            string? selectedTag = (SettingsTabs.SelectedItem as TabItem)?.Tag as string;
            PassLockArea? activeArea = _passLock.IsSettingsTabProtected(selectedTag)
                ? PassLockArea.PrivacyAndSecurity
                : null;
            dashboard.SetProtectedArea(activeArea);
        }

        private void UnlockPrivacySettings_Click(object sender, RoutedEventArgs e)
        {
            if (AuthenticateForPassLockSettings()) UpdatePrivacyProtectionPresentation();
        }

        private static void SetSwitch(Button button, bool enabled) => RouterPilot.Presentation.ToggleSwitchVisual.SetIsOn(button, enabled);
        private static bool IsOn(Button button) => RouterPilot.Presentation.ToggleSwitchVisual.GetIsOn(button);

        private static PassLockSettings CopyPassLockSettings(PassLockSettings value) => new()
        {
            Enabled = value.Enabled,
            WirelessNetworks = value.WirelessNetworks,
            Vpn = value.Vpn,
            PortForwarding = value.PortForwarding,
            AnalyticsApplications = value.AnalyticsApplications,
            DnsBlockedServices = value.DnsBlockedServices,
            DnsSchedules = value.DnsSchedules,
            DnsSettings = value.DnsSettings,
            Sqm = value.Sqm,
            MaintenanceAdGuardHome = value.MaintenanceAdGuardHome,
            MaintenanceTailscale = value.MaintenanceTailscale,
            Devices = value.Devices,
            Settings = value.Settings,
            PrivacyAndSecurity = value.PrivacyAndSecurity,
            TimeoutMinutes = value.TimeoutMinutes,
            LockWhenLeavingProtectedArea = value.LockWhenLeavingProtectedArea,
            LockWhenMinimized = value.LockWhenMinimized
        };

        private void SetPolicyControls(PassLockSettings options)
        {
            SetSwitch(ProtectWirelessNetworks, options.WirelessNetworks);
            SetSwitch(ProtectVpn, options.Vpn);
            SetSwitch(ProtectPortForwarding, options.PortForwarding);
            SetSwitch(ProtectAnalyticsApplications, options.AnalyticsApplications);
            SetSwitch(ProtectDnsBlockedServices, options.DnsBlockedServices);
            SetSwitch(ProtectDnsSchedules, options.DnsSchedules);
            SetSwitch(ProtectDnsSettings, options.DnsSettings);
            SetSwitch(ProtectSqm, options.Sqm);
            SetSwitch(ProtectMaintenanceAdGuardHome, options.MaintenanceAdGuardHome);
            SetSwitch(ProtectMaintenanceTailscale, options.MaintenanceTailscale);
            SetSwitch(ProtectDevices, options.Devices);
            SetSwitch(ProtectSettings, options.Settings);
        }

        private bool AuthenticateForPassLockSettings()
        {
            try { _passLock.RequireConsistentState(); }
            catch (InvalidOperationException)
            {
                PassLockStatusText.Text = "PassLock verifier unavailable or inconsistent. Recovery is required.";
                return false;
            }
            if (!_passLock.Options.Enabled) return true;
            if (!_passLock.IsLocked) return true;
            return new PassLockUnlockWindow(_passLock, "PassLock settings")
            {
                Owner = Window.GetWindow(this)
            }.ShowDialog() == true && !_passLock.IsLocked;
        }

        private void StartPassLockEdit(bool initialSetup)
        {
            _initialPassLockSetup = initialSetup;
            _editingPassLock = true;
            PassLockSettings current = _passLockCommands.Load();
            PassLockSettings draft = CopyPassLockSettings(current);
            if (initialSetup) draft.Enabled = true;
            SetPolicyControls(draft);
            SetSwitch(PassLockEnabledSwitch, draft.Enabled);
            PassLockManagementActions.Visibility = Visibility.Collapsed;
            PassLockEditorPanel.Visibility = Visibility.Visible;
            PassLockSetupFields.Visibility = initialSetup ? Visibility.Visible : Visibility.Collapsed;
            PassLockRecoveryAcknowledgement.IsChecked = false;
            PassLockPinInput.Clear();
            PassLockConfirmInput.Clear();
            PassLockEditStatusText.Text = initialSetup ? "Set a PIN and choose what to protect." : "Changes are staged until you save.";
        }

        private void DiscardPassLockDraft(string? status)
        {
            if (PassLockPinInput is null) return;
            LoadPassLockPresentation(status);
        }

        private void PassLockEnabledSwitch_Click(object sender, RoutedEventArgs e)
        {
            if (!_passLockStateConsistent) return;
            bool requestedEnabled = !IsOn(PassLockEnabledSwitch);
            PassLockSettings current = _passLockCommands.Load();
            if (_editingPassLock)
            {
                SetSwitch(PassLockEnabledSwitch, requestedEnabled);
                return;
            }
            if (!current.Enabled)
            {
                if (!requestedEnabled) return;
                StartPassLockEdit(initialSetup: true);
                return;
            }
            if (requestedEnabled) return;
            if (!AuthenticateForPassLockSettings())
            {
                SetSwitch(PassLockEnabledSwitch, true);
                return;
            }
            StartPassLockEdit(initialSetup: false);
            SetSwitch(PassLockEnabledSwitch, false);
        }

        private void EditPassLockSettings_Click(object sender, RoutedEventArgs e)
        {
            if (!AuthenticateForPassLockSettings()) return;
            StartPassLockEdit(initialSetup: false);
        }

        private void ProtectedPolicy_Click(object sender, RoutedEventArgs e)
        {
            if (!_editingPassLock || sender is not Button changed) return;
            SetSwitch(changed, !IsOn(changed));
        }

        private PassLockSettings BuildPassLockOptions()
        {
            PassLockSettings prior = _passLockCommands.Load();
            return new PassLockSettings
            {
                Enabled = IsOn(PassLockEnabledSwitch),
                WirelessNetworks = IsOn(ProtectWirelessNetworks),
                Vpn = IsOn(ProtectVpn),
                PortForwarding = IsOn(ProtectPortForwarding),
                AnalyticsApplications = IsOn(ProtectAnalyticsApplications),
                DnsBlockedServices = IsOn(ProtectDnsBlockedServices),
                DnsSchedules = IsOn(ProtectDnsSchedules),
                DnsSettings = IsOn(ProtectDnsSettings),
                Sqm = IsOn(ProtectSqm),
                MaintenanceAdGuardHome = IsOn(ProtectMaintenanceAdGuardHome),
                MaintenanceTailscale = IsOn(ProtectMaintenanceTailscale),
                Devices = IsOn(ProtectDevices),
                Settings = IsOn(ProtectSettings),
                PrivacyAndSecurity = prior.PrivacyAndSecurity,
                // Preserve legacy fields on disk without exposing or applying
                // their former configurable behaviour.
                LockWhenLeavingProtectedArea = prior.LockWhenLeavingProtectedArea,
                LockWhenMinimized = prior.LockWhenMinimized,
                TimeoutMinutes = prior.TimeoutMinutes
            };
        }

        private async void ChangePassLockPin_Click(object sender, RoutedEventArgs e)
        {
            if (!AuthenticateForPassLockSettings()) return;
            var dialog = new PassLockChangePinWindow { Owner = Window.GetWindow(this) };
            if (dialog.ShowDialog() != true) return;
            string? newPin = dialog.TakeNewPin();
            if (newPin is null) return;
            try
            {
                PassLockCommandResult result = await _passLockCommands.ChangePinForAuthenticatedSessionAsync(newPin, newPin);
                PassLockStatusText.Text = result.Applied ? "PassLock PIN changed." : result.Message;
            }
            finally { newPin = null; }
        }

        private void RepairPassLockState_Click(object sender, RoutedEventArgs e)
        {
            if (!_passLock.HasRecoverableDisabledOrphan) return;
            var unlock = new PassLockUnlockWindow(_passLock, "PassLock recovery", orphanRecovery: true)
            {
                Owner = Window.GetWindow(this)
            };
            if (unlock.ShowDialog() != true)
            {
                _passLock.Lock();
                return;
            }

            if (MessageBox.Show(
                    "This will complete the interrupted PassLock disable and remove its remaining verifier. PassLock will stay off, and your other RouterPilot settings will be preserved. Continue?",
                    "Repair PassLock state",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning) != MessageBoxResult.Yes)
            {
                _passLock.Lock();
                return;
            }

            PassLockCommandResult result = _passLockCommands.CompleteDisabledOrphanRepair(confirmed: true);
            LoadPassLockPresentation(result.Applied ? "PassLock disable completed." : result.Message);
        }

        private async void SaveSettings_Click(object sender, RoutedEventArgs e)
        {
            if (_editingPassLock)
            {
                if (!_initialPassLockSetup && _passLock.IsLocked)
                {
                    DiscardPassLockDraft("Your PassLock session expired. Authenticate again before saving.");
                    return;
                }
                PassLockSettings proposed = BuildPassLockOptions();
                bool disableConfirmed = proposed.Enabled || MessageBox.Show(
                    "Turn off PassLock and remove protection from all selected areas?",
                    "Disable PassLock", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes;
                if (!disableConfirmed)
                {
                    PassLockEditStatusText.Text = "Disable cancelled. Changes are still staged.";
                    return;
                }

                bool initialSetup = _initialPassLockSetup;
                PassLockCommandResult result = await _passLockCommands.SaveStagedSettingsAsync(
                    initialSetup: initialSetup,
                    newPin: PassLockPinInput.Password,
                    confirmation: PassLockConfirmInput.Password,
                    recoveryAcknowledged: PassLockRecoveryAcknowledgement.IsChecked == true,
                    policy: proposed,
                    authenticatedSession: _initialPassLockSetup || !_passLock.IsLocked,
                    disableConfirmed: disableConfirmed);
                if (!result.Applied)
                {
                    if (!_initialPassLockSetup && _passLock.IsLocked)
                    {
                        DiscardPassLockDraft("Your PassLock session expired. Authenticate again before saving.");
                        return;
                    }
                    PassLockEditStatusText.Text = result.Message;
                    _viewModel.StatusMessage = result.Message;
                    return;
                }

                LoadPassLockPresentation(proposed.Enabled ? null : "PassLock is off.");
            }

            // Ordinary settings persistence is deliberately separate: its
            // stale snapshots preserve the current PassLock policy and cannot
            // enable, disable, or unlock it.
            _viewModel.TrySaveSettings();
        }

        private void CancelPassLockSettings_Click(object sender, RoutedEventArgs e)
        {
            DiscardPassLockDraft(_initialPassLockSetup ? "PassLock setup cancelled." : "Changes discarded.");
        }

        private void PasswordInput_PasswordChanged(
            object sender,
            RoutedEventArgs e)
        {
            if (_isUpdatingPassword)
            {
                return;
            }

            _viewModel.Password =
                PasswordInput.Password;
        }

        private void PrivateKeyPassphraseInput_PasswordChanged(
            object sender,
            RoutedEventArgs e)
        {
            if (_isUpdatingPrivateKeyPassphrase)
            {
                return;
            }

            _viewModel.PrivateKeyPassphrase = PrivateKeyPassphraseInput.Password;
        }

        private void AdGuardPasswordInput_PasswordChanged(object sender, RoutedEventArgs e)
        {
            if (!_isUpdatingAdGuardPassword)
                _viewModel.AdGuardPassword = AdGuardPasswordInput.Password;
        }

        private void ShowAdGuardPasswordCheckBox_Changed(
            object sender,
            RoutedEventArgs e)
        {
            bool show = ShowAdGuardPasswordCheckBox.IsChecked == true;

            if (show)
            {
                AdGuardPasswordTextInput.Text = AdGuardPasswordInput.Password;
                AdGuardPasswordInput.Visibility = Visibility.Collapsed;
                AdGuardPasswordTextInput.Visibility = Visibility.Visible;
                AdGuardPasswordTextInput.Focus();
                AdGuardPasswordTextInput.CaretIndex = AdGuardPasswordTextInput.Text.Length;
            }
            else
            {
                _isUpdatingAdGuardPassword = true;
                AdGuardPasswordInput.Password = AdGuardPasswordTextInput.Text;
                _isUpdatingAdGuardPassword = false;
                AdGuardPasswordTextInput.Visibility = Visibility.Collapsed;
                AdGuardPasswordInput.Visibility = Visibility.Visible;
                AdGuardPasswordInput.Focus();
            }
        }

        private void BrowsePrivateKey_Click(
            object sender,
            RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog
            {
                Title = "Select SSH private key",
                Filter = "All files (*.*)|*.*",
                CheckFileExists = true,
                Multiselect = false
            };

            if (dialog.ShowDialog(Window.GetWindow(this)) == true)
            {
                _viewModel.PrivateKeyPath = dialog.FileName;
            }
        }

        private void ShowPasswordCheckBox_Changed(
            object sender,
            RoutedEventArgs e)
        {
            bool show = ShowPasswordCheckBox.IsChecked == true;

            if (show)
            {
                PasswordTextInput.Text = PasswordInput.Password;
                PasswordInput.Visibility = Visibility.Collapsed;
                PasswordTextInput.Visibility = Visibility.Visible;
                PasswordTextInput.Focus();
                PasswordTextInput.CaretIndex = PasswordTextInput.Text.Length;
            }
            else
            {
                PasswordInput.Password = PasswordTextInput.Text;
                PasswordTextInput.Visibility = Visibility.Collapsed;
                PasswordInput.Visibility = Visibility.Visible;
                PasswordInput.Focus();
            }
        }

        private void ViewModel_SettingsSaved(
            object? sender,
            System.EventArgs e) => _ = HandleSettingsSavedAsync();

        private async Task HandleSettingsSavedAsync()
        {
            Window? host = Window.GetWindow(this);

            // Saving connection settings invalidates the provider's manager.
            // Refresh immediately so the new active profile and effective
            // AdGuard authentication are applied without waiting for the
            // dashboard's normal polling interval.
            if (host is DashboardWindow dashboard)
            {
                try
                {
                    await dashboard.RefreshAfterSettingsSavedAsync();
                }
                catch (Exception exception)
                {
                    Debug.WriteLine($"Settings refresh after save failed ({exception.GetType().Name}).");
                }
                return;
            }

            // On first-run or standalone settings windows, saving should
            // continue directly to the dashboard.
            if (host is not null &&
                host is not DashboardWindow &&
                Application.Current is App app)
            {
                app.CompleteFirstRun(host);
            }
        }

        private void UpdatePasswordBox()
        {
            _isUpdatingPassword =
                true;

            PasswordInput.Password =
                _viewModel.Password;

            _isUpdatingPassword =
                false;
        }

        private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(SettingsViewModel.Password))
                UpdatePasswordBox();
            else if (e.PropertyName == nameof(SettingsViewModel.PrivateKeyPassphrase))
                UpdatePrivateKeyPassphraseBox();
            else if (e.PropertyName == nameof(SettingsViewModel.AdGuardPassword))
                UpdateAdGuardPasswordBox();
            else if (e.PropertyName == nameof(SettingsViewModel.UseRouterCredentialsForAdGuard) &&
                     _viewModel.UseRouterCredentialsForAdGuard)
                ShowAdGuardPasswordCheckBox.IsChecked = false;
        }

        private void UpdatePrivateKeyPassphraseBox()
        {
            _isUpdatingPrivateKeyPassphrase = true;
            PrivateKeyPassphraseInput.Password = _viewModel.PrivateKeyPassphrase;
            _isUpdatingPrivateKeyPassphrase = false;
        }

        private void UpdateAdGuardPasswordBox()
        {
            _isUpdatingAdGuardPassword = true;
            AdGuardPasswordInput.Password = _viewModel.AdGuardPassword;
            AdGuardPasswordTextInput.Text = _viewModel.AdGuardPassword;
            _isUpdatingAdGuardPassword = false;
        }

        private void ResetDashboard_Click(
            object sender,
            RoutedEventArgs e)
        {
            if (MessageBox.Show(
                    "Restore all Overview cards and the default order?",
                    "Reset Dashboard",
                    MessageBoxButton.OKCancel,
                    MessageBoxImage.Question) == MessageBoxResult.OK)
            {
                _viewModel.ResetDashboard();
            }
        }

        private void ManageRouters_Click(object sender, RoutedEventArgs e)
        {
            new RouterProfilesWindow { Owner = Window.GetWindow(this) }.ShowDialog();
        }

        private void OpenFirmwareReleaseNotes_Click(
            object sender,
            RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(_viewModel.FirmwareUpdate.ReleaseNotesUrl))
            {
                MessageBox.Show(
                    _viewModel.FirmwareUpdate.ReleaseNotes,
                    "Firmware release notes",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            if (Uri.TryCreate(_viewModel.FirmwareUpdate.ReleaseNotesUrl,
                    UriKind.Absolute,
                    out Uri? uri) &&
                uri.Scheme == Uri.UriSchemeHttps &&
                (uri.Host.Equals("gl-inet.com", System.StringComparison.OrdinalIgnoreCase) ||
                 uri.Host.EndsWith(".gl-inet.com", System.StringComparison.OrdinalIgnoreCase)))
            {
                Process.Start(new ProcessStartInfo(uri.AbsoluteUri)
                {
                    UseShellExecute = true
                });
            }
        }
    }
}
