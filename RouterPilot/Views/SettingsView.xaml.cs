using System.Windows;
using System.Windows.Controls;
using System.Diagnostics;
using System.ComponentModel;
using RouterPilot.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Win32;
using RouterPilot.Services;

namespace RouterPilot.Views
{
    public partial class SettingsView : UserControl
    {
        private readonly SettingsViewModel _viewModel;
        private bool _isUpdatingPassword;
        private bool _isUpdatingPrivateKeyPassphrase;
        private bool _isUpdatingAdGuardPassword;

        public SettingsView()
        {
            InitializeComponent();

            _viewModel =
                ((App)Application.Current).Services
                    .GetRequiredService<SettingsViewModel>();

            DataContext =
                _viewModel;

            Loaded +=
                SettingsView_Loaded;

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
                NotificationsSettingsSection is null || DashboardSettingsSection is null)
                return;

            string selected = tab.Tag as string ?? "General";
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
            DashboardSettingsSection.Visibility = selected == "Advanced" ? Visibility.Visible : Visibility.Collapsed;
        }

        private void SettingsView_Loaded(
            object sender,
            RoutedEventArgs e)
        {
            ShowAdGuardPasswordCheckBox.IsChecked = false;
            UpdatePasswordBox();
            UpdatePrivateKeyPassphraseBox();
            UpdateAdGuardPasswordBox();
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
