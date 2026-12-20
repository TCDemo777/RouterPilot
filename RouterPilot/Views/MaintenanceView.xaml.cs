using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Win32;
using RouterPilot.Configuration;
using RouterPilot.Models;
using RouterPilot.Services;
using RouterPilot.ViewModels;

namespace RouterPilot.Views;

public partial class MaintenanceView : UserControl
{
    private readonly Func<Task> _refreshAll;
    private readonly MaintenanceExternalLauncher _externalLauncher;
    private readonly IMaintenanceInteractiveSessionFactory _interactiveSessionFactory;
    private MaintenanceInteractiveSessionWindow? _interactiveConsole;
    private bool _backupPrivacyWarningAcknowledged;
    private MaintenanceTab _selectedTab = MaintenanceTab.Overview;
    private readonly Func<PassLockArea, string, bool>? _authorizeArea;
    private readonly PassLockService _passLock;
    private MaintenanceTab _lastAllowedTab = MaintenanceTab.Overview;

    public MaintenanceView(MaintenanceViewModel viewModel, DashboardViewModel dashboard, Func<Task> refreshAll,
        MaintenanceExternalLauncher? externalLauncher = null,
        IMaintenanceInteractiveSessionFactory? interactiveSessionFactory = null,
        Func<PassLockArea, string, bool>? authorizeArea = null)
    {
        InitializeComponent();
        _refreshAll = refreshAll;
        _externalLauncher = externalLauncher ?? new MaintenanceExternalLauncher();
        _interactiveSessionFactory = interactiveSessionFactory ?? ((App)Application.Current).Services
            .GetRequiredService<IMaintenanceInteractiveSessionFactory>();
        _authorizeArea = authorizeArea;
        _passLock = ((App)Application.Current).Services.GetRequiredService<PassLockService>();
        _passLock.Locked += PassLock_Locked;
        Unloaded += (_, _) => _passLock.Locked -= PassLock_Locked;
        viewModel.AttachDashboard(dashboard);
        DataContext = viewModel;
        ApplyMaintenanceTab(_selectedTab);
    }

    public MaintenanceTab SelectedMaintenanceTab => _selectedTab;

    private void PassLock_Locked(object? sender, EventArgs e)
    {
        void Conceal()
        {
            Set(AdGuardHomeSection, false);
            Set(TailscaleSection, false);
        }
        if (Dispatcher.CheckAccess()) Conceal();
        else _ = Dispatcher.BeginInvoke(Conceal);
    }

    private async void MaintenanceTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.Source != MaintenanceTabs || MaintenanceTabs.SelectedItem is not TabItem { Tag: string tag } || !Enum.TryParse(tag, out MaintenanceTab tab))
            return;
        PassLockArea? area = tab switch
        {
            MaintenanceTab.AdGuardHome => PassLockArea.MaintenanceAdGuardHome,
            MaintenanceTab.Tailscale => PassLockArea.MaintenanceTailscale,
            _ => null
        };
        if (area is PassLockArea requested && _authorizeArea is not null && !_authorizeArea(requested, tab == MaintenanceTab.AdGuardHome ? "Maintenance AdGuard Home" : "Maintenance Tailscale"))
        {
            MaintenanceTabs.SelectedIndex = (int)_lastAllowedTab;
            return;
        }
        _selectedTab = tab;
        _lastAllowedTab = tab;
        ApplyMaintenanceTab(tab);
        if (tab == MaintenanceTab.Tailscale && DataContext is MaintenanceViewModel viewModel)
            _ = viewModel.CheckTailscaleAutomaticallyAsync();
        else if (tab == MaintenanceTab.AdGuardHome && DataContext is MaintenanceViewModel adGuardViewModel)
            await adGuardViewModel.CheckAdGuardHomeIfStaleAsync();
    }

    private void ApplyMaintenanceTab(MaintenanceTab tab)
    {
        Set(OverviewStatusSection, tab == MaintenanceTab.Health);
        Set(OverviewCurrentSection, tab == MaintenanceTab.Health);
        Set(MaintenanceDesignSection, tab == MaintenanceTab.Overview);
        Set(QuickActionsSection, false);
        Set(ServiceActionsSection, false);
        Set(DiagnosticsSection, false);
        Set(SnapshotsSection, tab == MaintenanceTab.Snapshots);
        Set(AdGuardHomeSection, tab == MaintenanceTab.AdGuardHome);
        Set(TailscaleSection, tab == MaintenanceTab.Tailscale);
        Set(ReportsSection, tab == MaintenanceTab.Reports);
        Set(SupportSection, tab == MaintenanceTab.Support);
        Set(BackupSection, false);
        Set(ServicesSection, tab == MaintenanceTab.Health);
    }

    private static void Set(UIElement element, bool visible) => element.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;

    public void NavigateToTab(MaintenanceTab tab)
    {
        PassLockArea? area = tab switch { MaintenanceTab.AdGuardHome => PassLockArea.MaintenanceAdGuardHome, MaintenanceTab.Tailscale => PassLockArea.MaintenanceTailscale, _ => null };
        if (area is PassLockArea requested && _authorizeArea is not null && !_authorizeArea(requested, tab == MaintenanceTab.AdGuardHome ? "Maintenance AdGuard Home" : "Maintenance Tailscale")) return;
        _selectedTab = tab;
        _lastAllowedTab = tab;
        MaintenanceTabs.SelectedIndex = (int)tab;
        ApplyMaintenanceTab(tab);
    }

    private async void RunAction_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: MaintenanceActionItem action } ||
            DataContext is not MaintenanceViewModel viewModel ||
            !ConfirmAction(action))
        {
            return;
        }

        await viewModel.ExecuteAsync(action, _refreshAll);
    }

    private void CaptureSnapshot_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is MaintenanceViewModel viewModel)
            viewModel.CaptureStateSnapshot();
    }

    private void CopyHomeReport_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MaintenanceViewModel viewModel) return;
        try { Clipboard.SetText(viewModel.HomeNetworkReportText); MessageBox.Show("Privacy-safe home network report copied.", "RouterPilot", MessageBoxButton.OK, MessageBoxImage.Information); }
        catch { MessageBox.Show("The report could not be copied.", "RouterPilot", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private void SaveHomeReport_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MaintenanceViewModel viewModel) return;
        SaveFileDialog dialog = new() { Title = "Save home network report", Filter = "Text file (*.txt)|*.txt", DefaultExt = ".txt", FileName = "RouterPilot-Network-Report-" + DateTime.Now.ToString("yyyy-MM-dd") + ".txt" };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        try { File.WriteAllText(dialog.FileName, viewModel.HomeNetworkReportText); MessageBox.Show("Privacy-safe home network report saved.", "RouterPilot", MessageBoxButton.OK, MessageBoxImage.Information); }
        catch { MessageBox.Show("The report could not be saved.", "RouterPilot", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private async void CompareSnapshot_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is MaintenanceViewModel viewModel)
            await viewModel.CompareLatestWithCurrentAsync(_refreshAll);
    }

    private void DeleteSnapshot_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is MaintenanceViewModel viewModel &&
            MessageBox.Show("Delete the local RouterPilot snapshot? The router will not be changed.", "Delete snapshot", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
            viewModel.DeleteLatestStateSnapshot();
    }

    private void CopyComparison_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MaintenanceViewModel viewModel) return;
        try { Clipboard.SetText(viewModel.BuildComparisonReport()); MessageBox.Show("Privacy-safe comparison copied.", "RouterPilot", MessageBoxButton.OK, MessageBoxImage.Information); }
        catch { MessageBox.Show("The comparison could not be copied.", "RouterPilot", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private void ActionMenu_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { ContextMenu: { } menu } button)
        {
            menu.PlacementTarget = button;
            menu.IsOpen = true;
        }
    }

    private void RunActionMenu_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { DataContext: MaintenanceActionItem action } ||
            DataContext is not MaintenanceViewModel viewModel || !ConfirmAction(action))
            return;
        _ = RunActionAsync(viewModel, action);
    }

    private async Task RunActionAsync(MaintenanceViewModel viewModel, MaintenanceActionItem action) =>
        await viewModel.ExecuteAsync(action, _refreshAll);

    private void ViewActionHistory_Click(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is DashboardWindow window)
            window.NavigateToActivity("All activity", "Maintenance");
    }

    private void CopyLastResult_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { DataContext: MaintenanceActionItem action } &&
            !string.IsNullOrWhiteSpace(action.LastResult))
        {
            Clipboard.SetText(action.LastResult);
        }
    }

    internal static bool ConfirmAction(MaintenanceActionItem action)
    {
        (string message, MessageBoxImage icon)? confirmation = action.Action switch
        {
            MaintenanceAction.RestartWifi =>
                ("Restart Wi-Fi now? Connected wireless devices will disconnect temporarily.", MessageBoxImage.Warning),
            MaintenanceAction.RestartAdGuard =>
                ("Restart AdGuard Home now? DNS filtering may be briefly unavailable.", MessageBoxImage.Warning),
            MaintenanceAction.ReconnectWan =>
                ("Reconnect WAN now? Internet access may pause briefly.", MessageBoxImage.Warning),
            MaintenanceAction.RebootRouter =>
                ("Reboot the router now? Internet and local connectivity will be interrupted while it restarts.", MessageBoxImage.Error),
            _ => null
        };

        return confirmation is null || MessageBox.Show(
            confirmation.Value.message,
            action.Title,
            MessageBoxButton.YesNo,
            confirmation.Value.icon) == MessageBoxResult.Yes;
    }

    private async void CreateBackup_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MaintenanceViewModel viewModel)
            return;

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
            MessageBox.Show(
                "RouterPilot backup files are not encrypted. Passwords remain protected by Windows, but the backup may contain network, device and configuration information. Store backup files securely.",
                "Backup privacy notice",
                MessageBoxButton.OKCancel,
                MessageBoxImage.Warning) != MessageBoxResult.OK)
        {
            return;
        }

        _backupPrivacyWarningAcknowledged = true;

        MaintenanceOperationResult? result = await viewModel.CreateBackupAsync(dialog.FileName);
        if (result is not null)
        {
            MessageBox.Show(result.Message, "RouterPilot Backup", MessageBoxButton.OK,
                result.Outcome == MaintenanceOutcome.Success ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
    }

    private async void RestoreBackup_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MaintenanceViewModel viewModel)
            return;

        OpenFileDialog dialog = new()
        {
            Title = "Restore RouterPilot Backup",
            Filter = "RouterPilot backup (*.rpb)|*.rpb",
            DefaultExt = ".rpb",
            CheckFileExists = true
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true)
            return;

        BackupInspection inspection;
        try
        {
            inspection = await viewModel.InspectBackupAsync(dialog.FileName);
        }
        catch (Exception)
        {
            MessageBox.Show("This backup could not be validated. No files were changed.", "Restore backup",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        BackupRestorePreviewWindow preview = new(inspection) { Owner = Window.GetWindow(this) };
        if (preview.ShowDialog() != true ||
            MessageBox.Show(
                "Restore the selected RouterPilot data? A pre-restore backup will be created first.",
                "Confirm restore",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning) != MessageBoxResult.Yes)
        {
            return;
        }

        MaintenanceOperationResult? result = await viewModel.RestoreBackupAsync(
            inspection,
            preview.ViewModel.SelectedFiles);
        if (result is not null)
        {
            MessageBox.Show(result.Message, "Restore backup", MessageBoxButton.OK,
                result.Outcome == MaintenanceOutcome.Success ? MessageBoxImage.Information : MessageBoxImage.Warning);

            if (result.Outcome == MaintenanceOutcome.Success &&
                preview.ViewModel.SelectedFiles.Contains("client-profiles.json") &&
                MessageBox.Show(
                    "Restart RouterPilot now to apply restored client profiles?",
                    "Restart RouterPilot",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question) == MessageBoxResult.Yes &&
                Application.Current is App app)
            {
                await app.RestartAsync();
            }
        }
    }

    private void OpenBackupFolder_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MaintenanceViewModel viewModel)
            return;

        try
        {
            Directory.CreateDirectory(viewModel.BackupFolder);
            ShowExternalLaunchFailure(_externalLauncher.OpenDirectory(viewModel.BackupFolder), "Open backup folder", "folder");
        }
        catch (Exception ex)
        {
            ShowExternalLaunchFailure(new MaintenanceExternalLaunchResult(MaintenanceExternalLaunchStatus.LaunchFailed, ex), "Open backup folder", "folder");
        }
    }

    private void OpenRouterAdministration_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            SettingsService settingsService = new();
            RouterConnectionOptions options = settingsService.CreateConnectionOptions(settingsService.Load());
            Uri uri = new RouterEndpointProvider(options).RouterBaseUri;
            if (uri.Scheme is not ("http" or "https"))
                return;

            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch
        {
            MessageBox.Show("The configured router administration address is not valid.", "Open router administration",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void CopySupportSnapshot_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MaintenanceViewModel viewModel) return;
        try
        {
            Clipboard.SetText(viewModel.BuildSupportSnapshot());
            MessageBox.Show("Support snapshot copied.", "RouterPilot Support", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch
        {
            MessageBox.Show("Support snapshot could not be copied.", "RouterPilot Support", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void ExportSupportSnapshot_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MaintenanceViewModel viewModel) return;
        SaveFileDialog dialog = new() { Title = "Export support snapshot", Filter = "Text file (*.txt)|*.txt|Markdown file (*.md)|*.md", DefaultExt = ".txt", FileName = "RouterPilot-Support-Snapshot.txt" };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        try
        {
            File.WriteAllText(dialog.FileName, viewModel.BuildSupportSnapshot());
            MessageBox.Show("Support snapshot exported.", "RouterPilot Support", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch
        {
            MessageBox.Show("Support snapshot could not be exported.", "RouterPilot Support", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void CheckFirmware_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MaintenanceViewModel viewModel)
            return;

        await viewModel.CheckFirmwareAsync();
    }

    private async void CheckAdGuardHome_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is MaintenanceViewModel viewModel) await viewModel.CheckAdGuardHomeAsync();
    }

    private async void RefreshAdGuardHomeRecovery_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is MaintenanceViewModel viewModel) await viewModel.RefreshAdGuardHomeRecoveryAsync();
    }

    private async void RemoveAdGuardUpdaterIntegration_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MaintenanceViewModel viewModel || !viewModel.CanRemoveAdGuardUpdaterIntegration) return;
        string message = "This removes only the community updater's startup line, updater helper and exact persistence entries detected by RouterPilot.\n\n" +
            $"Startup integration: {viewModel.AdGuardHomeUpdaterState}\nUpdater helper: {viewModel.AdGuardHomeHelperState}\nPersistence entries: {viewModel.AdGuardHomePersistenceEntries}\nOriginal backup: {viewModel.AdGuardHomeBackupState}\n\n" +
            "It does not replace the installed AdGuard Home binary, reset settings, delete /etc/AdGuardHome or delete the backup archive. Continue?";
        if (MessageBox.Show(message, "Remove updater integration", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        await viewModel.RemoveAdGuardUpdaterIntegrationAsync();
        MessageBox.Show(viewModel.AdGuardHomeCleanupStatus, "Remove updater integration", MessageBoxButton.OK,
            viewModel.AdGuardHomeCleanupStatus.StartsWith("Updater integration removed", StringComparison.Ordinal) ? MessageBoxImage.Information : MessageBoxImage.Warning);
    }

    private void UpdateAdGuardHome_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MaintenanceViewModel viewModel || !viewModel.CanLaunchAdGuardHomeUpdater) return;
        try
        {
            AdGuardHomeUpdateDialog dialog = new(viewModel.AdGuardHomeInstalledVersion, viewModel.AdGuardHomeLatestStableVersion, viewModel.IsAdGuardHomePrerelease) { Owner = Window.GetWindow(this) };
            if (dialog.ShowDialog() != true || !viewModel.CanLaunchAdGuardHomeUpdater) return;
            OpenBuiltInMaintenanceConsole(
                viewModel,
                MaintenanceInteractiveOperation.CreateAdGuardHomeUpdate(dialog.SelectSpecificRelease, dialog.IgnoreFreeSpaceCheck),
                _ => viewModel.CheckAdGuardHomeAsync());
        }
        catch (Exception ex)
        {
            ShowDialogFailure(ex, "Update AdGuard Home");
        }
    }

    private async void CheckTailscale_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is MaintenanceViewModel viewModel) await viewModel.CheckTailscaleAsync();
    }

    private async void RefreshTailscaleRecovery_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is MaintenanceViewModel viewModel) await viewModel.RefreshTailscaleRecoveryAsync();
    }

    private void UpdateTailscale_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MaintenanceViewModel viewModel || !viewModel.CanLaunchTailscaleUpdater) return;
        try
        {
            TailscaleUpdateDialog dialog = new(viewModel.TailscaleInstalledVersion, viewModel.TailscaleCommunityUpdaterVersion) { Owner = Window.GetWindow(this) };
            if (dialog.ShowDialog() == true && viewModel.CanLaunchTailscaleUpdater)
                OpenBuiltInMaintenanceConsole(
                    viewModel,
                    MaintenanceInteractiveOperation.CreateTailscaleUpdate(dialog.Options),
                    viewModel.CheckTailscaleAfterUpdaterAsync);
        }
        catch (Exception ex)
        {
            ShowDialogFailure(ex, "Update Tailscale");
        }
    }

    private void RestoreTailscale_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MaintenanceViewModel viewModel || !viewModel.CanLaunchTailscaleRestore) return;
        try
        {
            TailscaleRestoreDialog dialog = new() { Owner = Window.GetWindow(this) };
            if (dialog.ShowDialog() == true) OpenInteractiveUpdaterTerminal(viewModel, TailscaleUpdaterCommand.RestoreCommand, "Restore firmware Tailscale binaries");
        }
        catch (Exception ex)
        {
            ShowDialogFailure(ex, "Restore firmware Tailscale binaries");
        }
    }

    private void OpenInteractiveUpdaterTerminal(MaintenanceViewModel viewModel, string command, string title)
    {
        if (!viewModel.TryGetInteractiveSshTarget(out string host, out string username, out int port))
        {
            MessageBox.Show("The configured SSH target is not safe to open. Review the router profile.", title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        MaintenanceExternalLaunchResult result = _externalLauncher.LaunchInteractiveSsh(host, username, port, command);
        if (!result.IsLaunched)
        {
            ShowExternalLaunchFailure(result, title, "SSH terminal");
            return;
        }

        string copyMessage = result.ClipboardCopied
            ? "The reviewed updater command was copied to the clipboard."
            : "The terminal opened, but RouterPilot could not copy the command; use the command preview in the confirmation window.";
        if (result.Exception is not null)
            Debug.WriteLine($"{title} clipboard operation failed ({DiagnosticRedactor.FailureCategory(result.Exception)}).");
        MessageBox.Show($"An SSH terminal has opened. Authenticate normally, then paste the reviewed updater command. {copyMessage} RouterPilot will not infer success; refresh status when you return.", title, MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void OpenBuiltInMaintenanceConsole(
        MaintenanceViewModel viewModel,
        MaintenanceInteractiveOperation operation,
        Func<MaintenanceInteractiveSessionStatus, Task> postOperationRefresh)
    {
        if (_interactiveConsole is { IsVisible: true })
        {
            _interactiveConsole.Activate();
            return;
        }

        try
        {
            Window? owner = Application.Current.MainWindow ?? Window.GetWindow(this);
            if (owner is null)
            {
                MessageBox.Show("RouterPilot could not open the Maintenance Console. No action was started.", operation.Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            viewModel.IsCommunityUpdaterOperationRunning = true;
            IMaintenanceInteractiveSession session = _interactiveSessionFactory.Create(operation);
            string routerDisplayName = string.IsNullOrWhiteSpace(viewModel.Dashboard.RouterModel)
                ? "Current router"
                : viewModel.Dashboard.RouterModel;
            _interactiveConsole = new MaintenanceInteractiveSessionWindow(
                owner,
                routerDisplayName,
                session,
                _externalLauncher,
                postOperationRefresh);
            _interactiveConsole.Closed += (_, _) =>
            {
                _interactiveConsole = null;
                viewModel.IsCommunityUpdaterOperationRunning = false;
            };
            _interactiveConsole.Show();
        }
        catch (Exception exception)
        {
            viewModel.IsCommunityUpdaterOperationRunning = false;
            Debug.WriteLine($"{operation.Title} console failed ({DiagnosticRedactor.FailureCategory(exception)}).");
            MessageBox.Show("RouterPilot could not open the Maintenance Console. No action was started.", operation.Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OpenCommunityToolProject_Click(object sender, RoutedEventArgs e)
    {
        Uri? uri = sender switch
        {
            Button { Tag: string link } when Uri.TryCreate(link, UriKind.Absolute, out Uri? buttonUri) => buttonUri,
            Hyperlink { NavigateUri: not null } hyperlink => hyperlink.NavigateUri,
            _ => null
        };
        if (uri is null || uri.Scheme != Uri.UriSchemeHttps ||
            !(uri.Host.Equals("get.admon.me", StringComparison.OrdinalIgnoreCase) || uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) || uri.Host.Equals("admon.me", StringComparison.OrdinalIgnoreCase))) return;
        ShowExternalLaunchFailure(_externalLauncher.OpenUri(uri), "Open community project", "web page");
    }

    private static void ShowDialogFailure(Exception exception, string title)
    {
        Debug.WriteLine($"{title} dialog failed ({DiagnosticRedactor.FailureCategory(exception)}).");
        MessageBox.Show(
            "The update confirmation could not be opened. No action was started.",
            title,
            MessageBoxButton.OK,
            MessageBoxImage.Warning);
    }

    private static void ShowExternalLaunchFailure(MaintenanceExternalLaunchResult result, string title, string target)
    {
        if (result.IsLaunched)
            return;

        if (result.Exception is not null)
            Debug.WriteLine($"{title} external launch failed ({DiagnosticRedactor.FailureCategory(result.Exception)}).");

        string message = result.Status == MaintenanceExternalLaunchStatus.LauncherUnavailable
            ? $"Unable to open the {target} because the required local launcher is unavailable. No action was started."
            : $"Unable to open the {target}. No action was started.";
        MessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private async void RunDiagnostics_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is MaintenanceViewModel viewModel)
            await viewModel.RunDiagnosticsAsync(_refreshAll);
    }

    private async void CollectCapabilityReport_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MaintenanceViewModel viewModel) return;
        CollectCapabilityReportButton.IsEnabled = false;
        await viewModel.CollectCapabilityReportAsync();
        CollectCapabilityReportButton.IsEnabled = !viewModel.IsCapabilityReportRunning;
        CopyCapabilityReportButton.IsEnabled = !string.IsNullOrWhiteSpace(viewModel.CapabilityReportText);
    }

    private void CopyCapabilityReport_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MaintenanceViewModel viewModel || string.IsNullOrWhiteSpace(viewModel.CapabilityReportText)) return;
        try { Clipboard.SetText(viewModel.CapabilityReportText); MessageBox.Show("Sanitized capability report copied.", "RouterPilot", MessageBoxButton.OK, MessageBoxImage.Information); }
        catch { MessageBox.Show("Capability report could not be copied.", "RouterPilot", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private void CancelDiagnostics_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is MaintenanceViewModel viewModel)
            viewModel.CancelDiagnostics();
    }

    private void CopyDiagnosticReport_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MaintenanceViewModel viewModel) return;
        try { Clipboard.SetText(viewModel.BuildDiagnosticReport()); MessageBox.Show("Diagnostic report copied.", "RouterPilot Diagnostics", MessageBoxButton.OK, MessageBoxImage.Information); }
        catch { MessageBox.Show("Diagnostic report could not be copied.", "RouterPilot Diagnostics", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private async void OpenFirmwarePage_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MaintenanceViewModel viewModel)
        {
            return;
        }

        if (sender is Button { Content: string content } && content.Contains("Release Notes", StringComparison.OrdinalIgnoreCase))
        {
            string version = viewModel.FirmwareLatestVersion;
            bool installed = false;
            if (string.IsNullOrWhiteSpace(version) || version is "—" or "Unavailable") return;
            string model = viewModel.Dashboard.RouterModel;
            var window = new FirmwareReleaseNotesWindow(version, installed) { Owner = Window.GetWindow(this) };
            window.Show();
            await window.LoadAsync(ct => viewModel.GetFirmwareReleaseNotesAsync(model, version, ct));
            return;
        }

        string link = viewModel.FirmwareLink!;
        if (!Uri.TryCreate(link, UriKind.Absolute, out Uri? uri) ||
            uri.Scheme != Uri.UriSchemeHttps ||
            !(uri.Host.Equals("gl-inet.com", StringComparison.OrdinalIgnoreCase) ||
              uri.Host.EndsWith(".gl-inet.com", StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        ShowExternalLaunchFailure(_externalLauncher.OpenUri(uri), "Open firmware page", "web page");
    }
}
