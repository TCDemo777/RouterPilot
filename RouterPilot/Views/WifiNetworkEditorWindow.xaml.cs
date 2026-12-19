using System.Windows;
using RouterPilot.Models;
using RouterPilot.Presentation;
using RouterPilot.Services;
using Microsoft.Extensions.DependencyInjection;

namespace RouterPilot.Views;

public partial class WifiNetworkEditorWindow : Window
{
    private readonly WifiConfigurationSnapshot _snapshot;
    private readonly WifiConfiguredInterface _network;
    private readonly WifiNetworkMutationService _mutationService;
    private readonly WifiNetworkCredentialService _credentialService;
    private readonly int _connectedDeviceCount;
    private WifiNetworkEditDraft? _draft;
    private string _passwordBuffer = string.Empty;
    private bool _showPassword;
    private bool _hidden;
    private bool _enabled;
    private string? _currentPassword;
    private bool _showCurrentPassword;
    private readonly PassLockLifecycleService _passLockLifecycle;
    private IDisposable? _protectedDialogRegistration;

    internal WifiNetworkEditorWindow(WifiConfigurationSnapshot snapshot, WifiConfiguredInterface network,
        WifiNetworkMutationService mutationService, WifiNetworkCredentialService credentialService, int connectedDeviceCount)
    {
        InitializeComponent();
        _snapshot = snapshot;
        _network = network;
        _mutationService = mutationService;
        _credentialService = credentialService;
        _passLockLifecycle = ((App)Application.Current).Services.GetRequiredService<PassLockLifecycleService>();
        _connectedDeviceCount = connectedDeviceCount;
        NetworkContextText.Text = $"{network.NetworkType} · {network.BandDisplay} · Configured: {network.Enabled} · Operational: {network.OperationalStatus}";
        SsidTextBox.Text = network.Ssid;

        WifiConfiguredRadio? radio = snapshot.Radios.FirstOrDefault(item => item.Band == network.RadioBand);
        string[] securityValues = (radio?.SupportedSecurityModes ?? []).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (!securityValues.Contains(network.Security, StringComparer.OrdinalIgnoreCase)) securityValues = [network.Security, .. securityValues];
        SecurityComboBox.ItemsSource = WifiConfigurationDisplay.SecurityOptions(securityValues);
        SecurityComboBox.SelectedValue = network.Security;

        _hidden = network.Hidden == "Enabled";
        _enabled = network.Enabled == "Enabled";
        HiddenSwitch.IsEnabled = network.Hidden is "Enabled" or "Disabled";
        EnabledSwitch.IsEnabled = network.Enabled is "Enabled" or "Disabled";
        ToggleSwitchVisual.SetIsOn(HiddenSwitch, _hidden);
        ToggleSwitchVisual.SetIsOn(EnabledSwitch, _enabled);
        ToggleSwitchVisual.SetIsOn(ShowPasswordSwitch, _showPassword);
        Loaded += (_, _) => _protectedDialogRegistration = _passLockLifecycle.RegisterProtectedDialog(SecureForPassLock);
        Closed += (_, _) => { _protectedDialogRegistration?.Dispose(); ClearSensitiveState(); };
        UpdateReviewButton();
    }

    private void DraftField_Changed(object sender, RoutedEventArgs e) => UpdateReviewButton();

    private void PasswordField_Changed(object sender, RoutedEventArgs e)
    {
        _passwordBuffer = _showPassword ? VisiblePasswordBox.Text : PasswordBox.Password;
        UpdatePasswordWatermark();
        UpdateReviewButton();
    }

    private void ShowPassword_Changed(object sender, RoutedEventArgs e)
    {
        if (_showPassword)
        {
            VisiblePasswordBox.Text = _passwordBuffer;
            VisiblePasswordBox.Visibility = Visibility.Visible;
            PasswordBox.Visibility = Visibility.Collapsed;
            VisiblePasswordBox.Focus();
            VisiblePasswordBox.CaretIndex = VisiblePasswordBox.Text.Length;
        }
        else
        {
            PasswordBox.Password = _passwordBuffer;
            PasswordBox.Visibility = Visibility.Visible;
            VisiblePasswordBox.Visibility = Visibility.Collapsed;
            PasswordBox.Focus();
        }
        UpdatePasswordWatermark();
        UpdateReviewButton();
    }

    private void UpdatePasswordWatermark()
    {
        if (NewPasswordWatermark is null || PasswordBox is null || VisiblePasswordBox is null) return;
        bool empty = _showPassword
            ? string.IsNullOrEmpty(VisiblePasswordBox.Text)
            : string.IsNullOrEmpty(PasswordBox.Password);
        NewPasswordWatermark.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
    }

    private WifiNetworkEditDraft CreateDraft() => new()
    {
        RouterProfileId = _snapshot.RouterProfileId,
        ContextVersion = _snapshot.ContextVersion,
        BaselineObservedAt = _snapshot.ObservedAt,
        InterfaceName = _network.Name,
        BaselineSsid = _network.Ssid,
        BaselineSecurity = _network.Security,
        BaselineHidden = _network.Hidden,
        BaselineEnabled = _network.Enabled,
        ProposedSsid = SsidTextBox.Text,
        ProposedSecurity = SecurityComboBox.SelectedValue as string,
        ProposedHidden = HiddenSwitch.IsEnabled ? _hidden : null,
        ProposedEnabled = EnabledSwitch.IsEnabled ? _enabled : null,
        ProposedPassword = string.IsNullOrEmpty(_passwordBuffer) ? null : _passwordBuffer
    };

    private void UpdateReviewButton()
    {
        if (_snapshot is null || ReviewButton is null) return;
        WifiNetworkEditValidation result = WifiNetworkEditPlanner.Validate(_snapshot, CreateDraft());
        ReviewButton.IsEnabled = result.CanApply;
        string[] errors = result.Errors
            .Where(error => !error.Contains("No changes have been staged", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        ValidationText.Text = errors.Length == 0 ? string.Empty : string.Join(" ", errors);
        ValidationText.Visibility = errors.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        NoChangesText.Visibility = errors.Length == 0 && (!result.HasChanges || !_snapshot.CanEditNetworks)
            ? Visibility.Visible : Visibility.Collapsed;
        if (NoChangesText.Visibility == Visibility.Visible)
            NoChangesText.Text = result.HasChanges ? _snapshot.NetworkEditingUserMessage : "No changes have been made yet.";
    }

    private void Review_Click(object sender, RoutedEventArgs e)
    {
        _draft = CreateDraft();
        WifiNetworkEditValidation result = WifiNetworkEditPlanner.Validate(_snapshot, _draft);
        if (!result.IsValid || !result.HasChanges || !result.CanApply)
        {
            ValidationText.Text = result.Errors.FirstOrDefault() ?? _snapshot.NetworkEditingUserMessage;
            ValidationText.Visibility = Visibility.Visible;
            return;
        }

        ReviewNetworkContextText.Text = $"{_network.Ssid} · {_network.NetworkType} · {_network.BandDisplay}";
        ReviewSummaryText.Text = BuildReviewSummary(_draft);
        ImpactText.Text = $"This network may restart. Up to {_connectedDeviceCount} currently associated device(s) may disconnect and need to reconnect; password or security changes may require updated credentials. RouterPilot may temporarily lose management connectivity if this PC uses the affected Wi-Fi network. Recovery time depends on the router and client devices.";
        EditPanel.Visibility = Visibility.Collapsed;
        ReviewPanel.Visibility = Visibility.Visible;
        ReviewButton.Visibility = Visibility.Collapsed;
        ApplyButton.Visibility = Visibility.Visible;
        BackButton.Visibility = Visibility.Visible;
    }

    private async void Apply_Click(object sender, RoutedEventArgs e)
    {
        if (_draft is null) return;
        ApplyButton.IsEnabled = false;
        BackButton.IsEnabled = false;
        CancelButton.IsEnabled = false;
        SetProgress("Applying reviewed changes…");
        WifiNetworkMutationResult result = await _mutationService.ApplyAsync(_snapshot, _draft,
            explicitlyConfirmed: true, new Progress<string>(SetProgress));
        SetProgress(result.Message);
        if (result.Outcome == WifiNetworkMutationOutcome.AppliedAndVerified)
        {
            DialogResult = true;
            return;
        }

        // A dispatched request can have an uncertain result; never reopen Apply.
        ApplyButton.Visibility = Visibility.Collapsed;
        BackButton.Visibility = Visibility.Collapsed;
        CheckStateButton.Visibility = result.Dispatched ? Visibility.Visible : Visibility.Collapsed;
        CancelButton.IsEnabled = true;
    }

    private async void CheckCurrentState_Click(object sender, RoutedEventArgs e)
    {
        if (_draft is null) return;
        CheckStateButton.IsEnabled = false;
        SetProgress("Checking the current router state…");
        WifiNetworkMutationResult result = await _mutationService.VerifyReadOnlyAsync(_snapshot, _draft,
            new Progress<string>(SetProgress));
        SetProgress(result.Message);
        if (result.Outcome == WifiNetworkMutationOutcome.AppliedAndVerified)
        {
            DialogResult = true;
            return;
        }
        CheckStateButton.IsEnabled = true;
    }

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        ReviewPanel.Visibility = Visibility.Collapsed;
        EditPanel.Visibility = Visibility.Visible;
        SetProgress(string.Empty);
        ApplyButton.Visibility = Visibility.Collapsed;
        BackButton.Visibility = Visibility.Collapsed;
        ReviewButton.Visibility = Visibility.Visible;
        UpdateReviewButton();
    }

    private void SetProgress(string message)
    {
        ProgressText.Text = message;
        ProgressText.Visibility = string.IsNullOrWhiteSpace(message) ? Visibility.Collapsed : Visibility.Visible;
    }

    private string BuildReviewSummary(WifiNetworkEditDraft draft)
    {
        var changes = new List<string>();
        if (draft.ProposedSsid is not null && draft.ProposedSsid != _network.Ssid)
            changes.Add($"Network name: {_network.Ssid} → {draft.ProposedSsid}");
        if (draft.ProposedSecurity is not null && draft.ProposedSecurity != _network.Security)
            changes.Add($"Security: {WifiConfigurationDisplay.Security(_network.Security)} → {WifiConfigurationDisplay.Security(draft.ProposedSecurity)}");
        if (!string.IsNullOrEmpty(draft.ProposedPassword)) changes.Add("Password will change");
        if (draft.ProposedHidden.HasValue && (draft.ProposedHidden.Value ? "Enabled" : "Disabled") != _network.Hidden)
            changes.Add($"Visibility: {(_network.Hidden == "Enabled" ? "Hidden" : "Visible")} → {(draft.ProposedHidden.Value ? "Hidden" : "Visible")}");
        if (draft.ProposedEnabled.HasValue && (draft.ProposedEnabled.Value ? "Enabled" : "Disabled") != _network.Enabled)
            changes.Add($"Network enabled: {_network.Enabled} → {(draft.ProposedEnabled.Value ? "Enabled" : "Disabled")}");
        return string.Join(Environment.NewLine, changes);
    }

    private void ShowPassword_Click(object sender, RoutedEventArgs e)
    {
        _showPassword = !_showPassword;
        ToggleSwitchVisual.SetIsOn(ShowPasswordSwitch, _showPassword);
        ShowPasswordLabel.Text = _showPassword ? "Hide" : "Show";
        ShowPassword_Changed(sender, e);
    }

    private void HiddenSwitch_Click(object sender, RoutedEventArgs e)
    {
        if (!HiddenSwitch.IsEnabled) return;
        _hidden = !_hidden;
        ToggleSwitchVisual.SetIsOn(HiddenSwitch, _hidden);
        DraftField_Changed(sender, e);
    }

    private void EnabledSwitch_Click(object sender, RoutedEventArgs e)
    {
        if (!EnabledSwitch.IsEnabled) return;
        _enabled = !_enabled;
        ToggleSwitchVisual.SetIsOn(EnabledSwitch, _enabled);
        DraftField_Changed(sender, e);
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    private async void RetrieveCurrentPassword_Click(object sender, RoutedEventArgs e)
    {
        RetrieveCurrentPasswordButton.IsEnabled = false;
        CurrentPasswordText.Text = "Retrieving from the router…";
        WifiNetworkCredentialResult result = await _credentialService.ReadAsync(_snapshot, _network);
        _currentPassword = result.Password;
        _showCurrentPassword = false;
        CurrentPasswordText.Text = result.IsAvailable ? "••••••••" : result.Message;
        ShowCurrentPasswordButton.IsEnabled = CopyCurrentPasswordButton.IsEnabled = result.IsAvailable;
        RetrieveCurrentPasswordButton.IsEnabled = true;
    }

    private void ShowCurrentPassword_Click(object sender, RoutedEventArgs e)
    {
        if (_currentPassword is null) return;
        _showCurrentPassword = !_showCurrentPassword;
        CurrentPasswordText.Text = _showCurrentPassword ? _currentPassword : "••••••••";
        ShowCurrentPasswordButton.Content = _showCurrentPassword ? "Hide" : "Show";
    }

    private void CopyCurrentPassword_Click(object sender, RoutedEventArgs e)
    {
        if (_currentPassword is null) return;
        Clipboard.SetText(_currentPassword);
        CurrentPasswordText.Text = _showCurrentPassword ? _currentPassword : "Password copied to the clipboard.";
    }

    private void Share_Click(object sender, RoutedEventArgs e)
    {
        var share = new WifiNetworkShareWindow(_snapshot, _network, _credentialService) { Owner = this };
        share.ShowDialog();
    }

    private void ClearSensitiveState()
    {
        _currentPassword = null;
        _passwordBuffer = string.Empty;
        CurrentPasswordText.Text = string.Empty;
    }

    private void SecureForPassLock() => Dispatcher.BeginInvoke(() => { ClearSensitiveState(); Close(); });
}
