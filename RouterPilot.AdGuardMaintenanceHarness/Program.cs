using RouterPilot.Services;
using RouterPilot.Models;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.IO;
using System.Xml.Linq;
using System.Text;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using RouterPilot.Views;
using RouterPilot.ViewModels;
using RouterPilot.Configuration;

static class Program
{
    static async Task<int> Main(string[] args)
    {
        await VerifyAdGuardAuthenticationRecoveryStateAsync();
        await VerifyIndependentCredentialsAcrossBackgroundReadsAsync();
        await VerifyRouterSessionCoordinationAsync();
        VerifyAdGuardStatisticsCompatibilityFixtures();
        VerifyBlocklistPresentation();
        VerifyFlint4FundPresentation();
        await VerifyFlint4FundRefreshAsync();
        VerifyStartupInstanceConflictPresentation();
        VerifyVersionPreparation();
        VerifyCustomAdGuardEndpointResolution();
        if (args.Contains("--live-pty-input", StringComparer.Ordinal))
            return await RunLivePtyInputAsync();
        if (args.Contains("--live-tailscale-version", StringComparer.Ordinal))
            return await RunLiveTailscaleVersionAsync();
        if (args.Contains("--live-maintenance-update-state", StringComparer.Ordinal))
            return await RunLiveMaintenanceUpdateStateAsync();
        if (args.Contains("--wpf-close-probe", StringComparer.Ordinal))
            return await RunWpfConsoleCloseProbeAsync(useLiveSession: false);
        if (args.Contains("--live-wpf-close-probe", StringComparer.Ordinal))
            return await RunWpfConsoleCloseProbeAsync(useLiveSession: true);

        Assert(AdGuardHomeMaintenanceService.Compare("v0.107.75", "v0.107.79", out int older) && older < 0, "older stable comparison");
        Assert(AdGuardHomeMaintenanceService.Compare("v0.107.79", "0.107.79", out int equal) && equal == 0, "equal stable comparison");
        Assert(AdGuardHomeMaintenanceService.Compare("v0.107.80", "v0.107.79", out int newer) && newer > 0, "newer stable comparison");
        Assert(AdGuardHomeMaintenanceService.Compare("AdGuard Home, version v0.107.75", "v0.107.79", out int binaryOutput) && binaryOutput < 0, "installed binary version parsing");
        Assert(AdGuardHomeMaintenanceService.TryParseVersion("AdGuard Home, version v1.1.0-b.1", out AdGuardHomeVersion? beta) && beta!.ToString() == "v1.1.0-b.1", "beta binary version is preserved");
        Assert(AdGuardHomeMaintenanceService.Compare("v1.0.0-b.2", "v1.0.0-b.10", out int betaOrder) && betaOrder < 0, "beta numeric identifiers compare semantically");
        Assert(AdGuardHomeMaintenanceService.Compare("v1.0.0-b.2", "v1.0.0", out int prereleaseBeforeStable) && prereleaseBeforeStable < 0, "prerelease precedes matching stable");
        Assert(AdGuardHomeMaintenanceService.Compare("v1.1.0-b.1", "v1.0.0", out int newerBeta) && newerBeta > 0, "higher beta core version exceeds older stable");
        Assert(AdGuardHomeMaintenanceService.Compare("v0.107.80", "v0.107.80", out int establishedStable) && establishedStable == 0, "stable version remains supported");
        Assert(!AdGuardHomeMaintenanceService.Compare("unknown", "v0.107.79", out _), "malformed installed version");
        Assert(!AdGuardHomeMaintenanceService.Compare("v0.107.79", "preview", out _), "malformed latest version");
        using JsonDocument releases = JsonDocument.Parse("[{\"tag_name\":\"v0.108.0-b.1\",\"draft\":false,\"prerelease\":true},{\"tag_name\":\"v0.107.80\",\"draft\":true,\"prerelease\":false},{\"tag_name\":\"v0.107.79\",\"draft\":false,\"prerelease\":false}]");
        Assert(AdGuardHomeMaintenanceService.SelectLatestStableVersion(releases.RootElement) == "v0.107.79", "draft and prerelease ignored");
        Assert(AdGuardHomeMaintenanceService.SelectLatestVersion(releases.RootElement, AdGuardHomeReleaseChannel.Beta) == "v0.108.0-b.1", "beta feed selects official prerelease");
        using JsonDocument malformed = JsonDocument.Parse("{}");
        Assert(AdGuardHomeMaintenanceService.SelectLatestStableVersion(malformed.RootElement) is null, "malformed release response");
        foreach (AdGuardHomeUpdateStatus status in Enum.GetValues<AdGuardHomeUpdateStatus>())
        {
            bool expected = status == AdGuardHomeUpdateStatus.UpdateAvailable;
            Assert(AdGuardHomeMaintenanceService.CanLaunchUpdater(status, routerConnected: true, operationRunning: false) == expected, $"AdGuard updater eligibility for {status}");
            Assert(!AdGuardHomeMaintenanceService.CanLaunchUpdater(status, routerConnected: false, operationRunning: false), $"AdGuard updater disabled while disconnected for {status}");
            Assert(!AdGuardHomeMaintenanceService.CanLaunchUpdater(status, routerConnected: true, operationRunning: true), $"AdGuard updater disabled while running for {status}");
        }
        Assert(!AdGuardHomeMaintenanceService.CanLaunchUpdater(AdGuardHomeUpdateStatus.UpToDate, routerConnected: true, operationRunning: false), "AdGuard stale update click rejected after refresh");
        Assert(MaintenanceTabSelection.Normalize((MaintenanceTab)4) == MaintenanceTab.Overview &&
               MaintenanceTabSelection.Normalize((MaintenanceTab)5) == MaintenanceTab.Overview &&
               MaintenanceTabSelection.Normalize(MaintenanceTab.Firmware) == MaintenanceTab.Overview &&
               MaintenanceTabSelection.Normalize(MaintenanceTab.AdGuardHome) == MaintenanceTab.AdGuardHome,
            "removed Maintenance tab selections safely return to a valid tab");
        string maintenanceTabXaml = File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "RouterPilot", "Views", "MaintenanceView.xaml"));
        string maintenanceNavigation = File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "RouterPilot", "Views", "DashboardWindow.xaml.cs"));
        string globalSearch = File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "RouterPilot", "ViewModels", "GlobalSearchViewModel.cs"));
        Assert(!maintenanceTabXaml.Contains("ReportsSection", StringComparison.Ordinal) && !maintenanceTabXaml.Contains("SupportSection", StringComparison.Ordinal) &&
               !maintenanceNavigation.Contains("maintenance-reports", StringComparison.Ordinal) && !maintenanceNavigation.Contains("maintenance-support", StringComparison.Ordinal) &&
               !globalSearch.Contains("maintenance-reports", StringComparison.Ordinal) && !globalSearch.Contains("maintenance-support", StringComparison.Ordinal),
            "removed Maintenance tabs have no visible section, route, or search destination");
        string routerViewXaml = File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "RouterPilot", "Views", "RouterView.xaml"));
        string routerViewCode = File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "RouterPilot", "Views", "RouterView.xaml.cs"));
        Assert(routerViewXaml.Contains("<TabItem Header=\"Connectivity\">", StringComparison.Ordinal) &&
               routerViewXaml.Contains("<TabItem Header=\"Internet &amp; DNS\">", StringComparison.Ordinal) &&
               routerViewXaml.Contains("<TabItem Header=\"System\">", StringComparison.Ordinal) &&
               !routerViewXaml.Contains("<TabItem Header=\"Ports\">", StringComparison.Ordinal) &&
               !routerViewXaml.Contains("<TabItem Header=\"Wi-Fi\">", StringComparison.Ordinal) &&
               !routerViewXaml.Contains("<TabItem Header=\"Multi-WAN\">", StringComparison.Ordinal) &&
               !routerViewXaml.Contains("<TabItem Header=\"DNS\">", StringComparison.Ordinal) &&
               !routerViewXaml.Contains("<TabItem Header=\"System Monitor\">", StringComparison.Ordinal) &&
               !routerViewXaml.Contains("<TabItem Header=\"Advanced\">", StringComparison.Ordinal),
            "Router & System uses the three consolidated outer pages without nested tabs");
        Assert(routerViewXaml.Contains("x:Name=\"PortsList\"", StringComparison.Ordinal) &&
               routerViewXaml.Contains("x:Name=\"WifiRadiosList\"", StringComparison.Ordinal) &&
               routerViewXaml.Contains("x:Name=\"MultiWanList\"", StringComparison.Ordinal) &&
               routerViewXaml.Contains("x:Name=\"DnsResolversList\"", StringComparison.Ordinal) &&
               routerViewXaml.Contains("x:Name=\"PerformanceHistoryList\"", StringComparison.Ordinal) &&
               !routerViewXaml.Contains("RouterLogsExpander", StringComparison.Ordinal) &&
               !routerViewXaml.Contains("PackageInventoryExpander", StringComparison.Ordinal) &&
               routerViewXaml.Contains("Header=\"Packages\"", StringComparison.Ordinal) &&
               routerViewCode.Contains("Connected Ethernet ports: {_ports.Count}", StringComparison.Ordinal) &&
               routerViewCode.Contains("Ethernet telemetry unavailable", StringComparison.Ordinal) &&
               routerViewCode.Contains("await RefreshPortsAsync();", StringComparison.Ordinal) &&
               routerViewCode.Contains("await RefreshMultiWanAsync();", StringComparison.Ordinal) &&
               routerViewCode.Contains("await RefreshDnsAsync();", StringComparison.Ordinal),
            "consolidated Router & System pages retain the production controls and sequential refresh paths");
        Assert(maintenanceNavigation.Contains("router-connectivity", StringComparison.Ordinal) &&
               maintenanceNavigation.Contains("router-internet-dns", StringComparison.Ordinal) &&
               maintenanceNavigation.Contains("router-system", StringComparison.Ordinal) &&
               globalSearch.Contains("Router & System · Connectivity", StringComparison.Ordinal) &&
               globalSearch.Contains("Router & System · Internet & DNS", StringComparison.Ordinal) &&
               globalSearch.Contains("Router & System · System", StringComparison.Ordinal),
            "global search routes Router & System destinations to their consolidated pages");
        Assert(AdGuardHomeUpdaterCommand.BuildStable(false) == AdGuardHomeUpdaterCommand.BaseCommand, "stable default command");
        Assert(AdGuardHomeUpdaterCommand.BuildStable(true).EndsWith(" --select-release", StringComparison.Ordinal), "stable release selection");
        string testingHash = new string('a', 64);
        string testingCommand = AdGuardHomeUpdaterCommand.BuildTesting(testingHash);
        Assert(testingCommand.Contains("https://app.gl-i.net/adguard", StringComparison.Ordinal) && testingCommand.EndsWith(" --testing", StringComparison.Ordinal), "beta uses testing endpoint and flag");
        Assert(testingCommand.Contains(testingHash, StringComparison.Ordinal) && testingCommand.Contains("sha256sum", StringComparison.Ordinal) && testingCommand.Contains("--help", StringComparison.Ordinal), "testing script pinned and flag verified");
        Assert(!testingCommand.Contains("--select-release", StringComparison.Ordinal) && !testingCommand.Contains("--ignore-free-space", StringComparison.Ordinal) && !testingCommand.Contains("--force", StringComparison.Ordinal), "testing command preserves updater safeguards");
        Assert(AdGuardHomeUpdaterCommand.IsApproved(testingCommand), "approved pinned testing command");
        Assert(!AdGuardHomeUpdaterCommand.IsApproved(testingCommand.Replace("--testing", "--force", StringComparison.Ordinal)), "unsafe testing command rejected");
        string adGuardDialogXaml = File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "RouterPilot", "Views", "AdGuardHomeUpdateDialog.xaml"));
        Assert(adGuardDialogXaml.Contains("BetaRiskAcknowledgement", StringComparison.Ordinal) && !adGuardDialogXaml.Contains("IgnoreFreeSpace", StringComparison.Ordinal), "beta confirmation is explicit and free-space bypass is unavailable");
        AdGuardCommunityUpdaterPreflight compatiblePreflight = new("aarch64", 4, 64, true, true, true, true);
        string checksum = new string('b', 64);
        Assert(AdGuardCommunityUpdatePolicy.Evaluate("v1.1.0-b.2", AdGuardHomeBuildKind.Beta, AdGuardCommunityUpdateChannel.Testing,
            "v1.1.0-b.3", compatiblePreflight, "AdGuardHome-linux-arm64", checksum, testingHash, true).IsCompatible, "beta testing candidate is eligible only with complete evidence");
        Assert(!AdGuardCommunityUpdatePolicy.Evaluate("v1.1.0-b.2", AdGuardHomeBuildKind.Beta, AdGuardCommunityUpdateChannel.Stable,
            "v1.1.0-b.3", compatiblePreflight, "AdGuardHome-linux-arm64", checksum, null, true).IsCompatible, "beta cannot silently change to stable channel");
        Assert(!AdGuardCommunityUpdatePolicy.Evaluate("v1.1.0", AdGuardHomeBuildKind.UpstreamStable, AdGuardCommunityUpdateChannel.Testing,
            "v1.1.0-b.3", compatiblePreflight, "AdGuardHome-linux-arm64", checksum, testingHash, true).IsCompatible, "stable cannot silently change to testing channel");
        Assert(!AdGuardCommunityUpdatePolicy.Evaluate("v1.1.0-b.3", AdGuardHomeBuildKind.Beta, AdGuardCommunityUpdateChannel.Testing,
            "v1.1.0-b.2", compatiblePreflight, "AdGuardHome-linux-arm64", checksum, testingHash, true).IsCompatible, "downgrade prevented");
        Assert(!AdGuardCommunityUpdatePolicy.Evaluate("v1.1.0-b.2", AdGuardHomeBuildKind.Beta, AdGuardCommunityUpdateChannel.Testing,
            "v1.1.0-b.3", compatiblePreflight, null, checksum, testingHash, true).IsCompatible, "absent architecture asset prevented");
        Assert(!AdGuardCommunityUpdatePolicy.Evaluate("v1.1.0-b.2", AdGuardHomeBuildKind.Beta, AdGuardCommunityUpdateChannel.Testing,
            "v1.1.0-b.3", compatiblePreflight, "AdGuardHome-linux-arm64", null, testingHash, true).IsCompatible, "missing checksum prevented");
        Assert(!AdGuardCommunityUpdatePolicy.Evaluate("v1.1.0-b.2", AdGuardHomeBuildKind.Beta, AdGuardCommunityUpdateChannel.Testing,
            "v1.1.0-b.3", compatiblePreflight, "AdGuardHome-linux-arm64", checksum, testingHash, false).IsCompatible, "stale metadata prevented");
        Assert(!AdGuardCommunityUpdatePolicy.Evaluate("v1.1.0-b.2", AdGuardHomeBuildKind.Beta, AdGuardCommunityUpdateChannel.Testing,
            "v1.1.0-b.3", new("aarch64", 4, 14, true, true, true, true), "AdGuardHome-linux-arm64", checksum, testingHash, true).IsCompatible, "insufficient storage prevented");
        Assert(!AdGuardCommunityUpdatePolicy.Evaluate("unknown", AdGuardHomeBuildKind.Unknown, AdGuardCommunityUpdateChannel.Testing,
            "v1.1.0-b.3", compatiblePreflight, "AdGuardHome-linux-arm64", checksum, testingHash, true).IsCompatible, "unknown installation prevented");
        Assert(TailscaleMaintenanceService.Compare("v1.82.0", "v1.84.1", out int tailscaleOlder) && tailscaleOlder < 0, "tailscale older stable comparison");
        Assert(TailscaleMaintenanceService.Compare("1.84.1", "v1.84.1", out int tailscaleEqual) && tailscaleEqual == 0, "tailscale equal stable comparison");
        Assert(TailscaleMaintenanceService.Compare("1.102.3-tiny.by.admon.1389", "v1.102.3", out int tinyAgainstOfficial) && tinyAgainstOfficial > 0, "community build identifier remains meaningful against the official base version");
        Assert(TailscaleMaintenanceService.Compare("1.100.3-tiny.by.admon.1200", "v1.102.3", out int tinyOlder) && tinyOlder < 0, "older community tiny version");
        Assert(TailscaleMaintenanceService.Compare("1.104.0-tiny.by.admon.1400", "v1.102.3", out int tinyNewer) && tinyNewer > 0, "newer community tiny version");
        Assert(!TailscaleMaintenanceService.Compare(null, "v1.102.3", out _), "unavailable Tailscale version remains unavailable");
        Assert(!TailscaleMaintenanceService.Compare("1.102.3-tiny.by.admon.invalid", "v1.102.3", out _), "malformed community suffix remains unknown");
        using JsonDocument tailscaleReleases = JsonDocument.Parse("[{\"tag_name\":\"v1.85.0-rc1\",\"draft\":false,\"prerelease\":true},{\"tag_name\":\"v1.84.2\",\"draft\":true,\"prerelease\":false},{\"tag_name\":\"v1.84.1\",\"draft\":false,\"prerelease\":false}]");
        Assert(TailscaleMaintenanceService.SelectLatestStableVersion(tailscaleReleases.RootElement) == "v1.84.1", "tailscale draft and prerelease ignored");
        foreach (TailscaleUpdateStatus status in Enum.GetValues<TailscaleUpdateStatus>())
        {
            bool expected = status == TailscaleUpdateStatus.UpdateAvailable;
            Assert(TailscaleMaintenanceService.CanLaunchUpdater(status, routerConnected: true, operationRunning: false) == expected, $"Tailscale updater eligibility for {status}");
            Assert(!TailscaleMaintenanceService.CanLaunchUpdater(status, routerConnected: false, operationRunning: false), $"Tailscale updater disabled while disconnected for {status}");
            Assert(!TailscaleMaintenanceService.CanLaunchUpdater(status, routerConnected: true, operationRunning: true), $"Tailscale updater disabled while running for {status}");
        }
        Assert(!TailscaleMaintenanceService.CanLaunchUpdater(TailscaleUpdateStatus.UpToDate, routerConnected: true, operationRunning: false), "Tailscale stale update click rejected after refresh");
        TailscaleUpdaterOptions noOptions = new(false, false, false, false, false, false);
        Assert(TailscaleUpdaterCommand.Build(noOptions) == TailscaleUpdaterCommand.BaseCommand, "tailscale no options");
        TailscaleUpdaterOptions allOptions = new(true, true, true, true, true, true);
        Assert(TailscaleUpdaterCommand.Build(allOptions).EndsWith(" --select-release --ssh --no-tiny --no-upx --skip-config --ignore-free-space", StringComparison.Ordinal), "tailscale deterministic option order");
        Assert(!TailscaleUpdaterCommand.Build(allOptions).Contains("--force", StringComparison.Ordinal), "tailscale force never generated");
        Assert(!TailscaleUpdaterCommand.Build(allOptions).Contains("--testing", StringComparison.Ordinal), "tailscale testing never generated");
        Assert(!TailscaleUpdaterCommand.Build(allOptions).Contains("--no-download", StringComparison.Ordinal), "tailscale no-download never generated");
        Assert(TailscaleUpdaterCommand.CanOpenTerminal(noOptions, false), "tailscale normal confirmation");
        Assert(!TailscaleUpdaterCommand.CanOpenTerminal(allOptions, false), "tailscale high-risk acknowledgement required");
        Assert(TailscaleUpdaterCommand.CanOpenTerminal(allOptions, true), "tailscale high-risk acknowledgement accepted");
        Assert(TailscaleUpdaterCommand.RestoreCommand.EndsWith(" --restore", StringComparison.Ordinal), "tailscale restore isolated");
        Assert(!TailscaleUpdaterCommand.CanOpenRestoreTerminal(false) && TailscaleUpdaterCommand.CanOpenRestoreTerminal(true), "tailscale restore acknowledgement required");
        Assert(!TailscaleUpdaterCommand.RestoreCommand.Contains("--select-release", StringComparison.Ordinal) && !TailscaleUpdaterCommand.RestoreCommand.Contains("--ssh", StringComparison.Ordinal), "tailscale restore excludes update options");
        Assert(!TailscaleUpdaterCommand.RestoreCommand.Contains("--force", StringComparison.Ordinal) && !TailscaleUpdaterCommand.RestoreCommand.Contains("--testing", StringComparison.Ordinal) && !TailscaleUpdaterCommand.RestoreCommand.Contains("--no-download", StringComparison.Ordinal), "tailscale restore excludes unsafe options");
        MaintenanceInteractiveOperation consoleOperation = MaintenanceInteractiveOperation.CreateTailscaleUpdate(allOptions);
        Assert(consoleOperation.Command == TailscaleUpdaterCommand.Build(allOptions), "console uses predetermined tailscale command");
        string wrapper = MaintenanceInteractiveCommandWrapper.Build(consoleOperation.Command, "0123456789abcdef0123456789abcdef");
        Assert(wrapper.Contains(consoleOperation.Command, StringComparison.Ordinal) && wrapper.Contains("__ROUTERPILOT_MAINTENANCE_EXIT_", StringComparison.Ordinal) && wrapper.Contains("exit \"$__routerpilot_status\"", StringComparison.Ordinal), "console wrapper emits exit sentinel and closes shell");
        Assert(!wrapper.Contains("password", StringComparison.OrdinalIgnoreCase) && !wrapper.Contains("--force", StringComparison.Ordinal) && !wrapper.Contains("--testing", StringComparison.Ordinal) && !wrapper.Contains("--no-download", StringComparison.Ordinal), "console wrapper contains no credentials or prohibited flags");
        Assert(MaintenanceInteractiveCommandWrapper.TryFindExitCode("output\n__ROUTERPILOT_MAINTENANCE_EXIT_0123456789abcdef0123456789abcdef:7\n", "0123456789abcdef0123456789abcdef", out int parsedExit) && parsedExit == 7, "console exit sentinel parsed");
        MaintenanceInteractiveOperation safeProbe = MaintenanceInteractiveOperation.CreateDevelopmentProbe();
        Assert(safeProbe.Command.Contains("Continue? [y/N]", StringComparison.Ordinal) && safeProbe.Command.Contains("read -r", StringComparison.Ordinal) && safeProbe.Command.Contains("ANSWER=<%s>", StringComparison.Ordinal) && !safeProbe.Command.Contains("opkg", StringComparison.Ordinal) && !safeProbe.Command.Contains("uci", StringComparison.Ordinal), "safe console probe is read-only and exercises input");
        Assert(MaintenanceInteractiveInput.BuildLine("y") == "y\r" && MaintenanceInteractiveInput.BuildLine("N") == "N\r", "interactive answers use terminal carriage return");
        Assert(Encoding.UTF8.GetBytes(MaintenanceInteractiveInput.BuildLine("y")).SequenceEqual(new byte[] { 0x79, 0x0d }), "interactive answer bytes are ASCII response plus carriage return");
        AssertThrows<ArgumentException>(() => MaintenanceInteractiveInput.BuildLine("y\n"), "multiline input rejected");
        AssertThrows<ArgumentOutOfRangeException>(() => MaintenanceInteractiveInput.BuildLine(new string('x', MaintenanceInteractiveInput.MaximumCharacters + 1)), "oversized input rejected");
        var transcript = new MaintenanceInteractiveTranscript();
        transcript.Append("\u001b[31mcoloured\u001b[0m\n");
        transcript.Append(new string('x', 300_000));
        Assert(!transcript.Text.Contains("\u001b", StringComparison.Ordinal) && transcript.Text.Length <= 262_144, "console transcript strips ANSI and remains bounded");
        ProcessStartInfo? capturedStartInfo = null;
        MaintenanceExternalLauncher terminalLauncher = new(
            () => "C:\\Windows\\System32\\cmd.exe",
            _ => { },
            startInfo => { capturedStartInfo = startInfo; return null; });
        MaintenanceExternalLaunchResult terminalLaunched = terminalLauncher.LaunchInteractiveSsh("router.example", "root", 22, TailscaleUpdaterCommand.BaseCommand);
        Assert(terminalLaunched.Status == MaintenanceExternalLaunchStatus.Launched, "terminal launch success is structured");
        Assert(capturedStartInfo is not null && capturedStartInfo.FileName.EndsWith("cmd.exe", StringComparison.OrdinalIgnoreCase), "terminal command shell selected");
        Assert(capturedStartInfo is not null && string.Join(" ", capturedStartInfo.ArgumentList).Contains("ssh.exe -p 22 root@router.example", StringComparison.Ordinal), "ssh target passed without credentials");
        Assert(capturedStartInfo is not null && !string.Join(" ", capturedStartInfo.ArgumentList).Contains("password", StringComparison.OrdinalIgnoreCase), "terminal arguments contain no credentials");
        Assert(capturedStartInfo is not null && !string.Join(" ", capturedStartInfo.ArgumentList).Contains("wget", StringComparison.Ordinal), "updater command stays out of terminal arguments");
        MaintenanceExternalLauncher missingLauncher = new(() => null, _ => { }, _ => null);
        Assert(missingLauncher.LaunchInteractiveSsh("router.example", "root", 22, TailscaleUpdaterCommand.BaseCommand).Status == MaintenanceExternalLaunchStatus.LauncherUnavailable, "terminal executable unavailable");
        MaintenanceExternalLauncher missingFile = new(() => "cmd.exe", _ => { }, _ => throw new FileNotFoundException("missing"));
        Assert(missingFile.LaunchInteractiveSsh("router.example", "root", 22, TailscaleUpdaterCommand.BaseCommand).Status == MaintenanceExternalLaunchStatus.LauncherUnavailable, "missing terminal executable contained");
        MaintenanceExternalLauncher win32Failure = new(() => "cmd.exe", _ => { }, _ => throw new Win32Exception("unavailable"));
        Assert(win32Failure.LaunchInteractiveSsh("router.example", "root", 22, TailscaleUpdaterCommand.BaseCommand).Status == MaintenanceExternalLaunchStatus.LaunchFailed, "Win32 launch failure contained");
        MaintenanceExternalLauncher invalidFailure = new(() => "cmd.exe", _ => { }, _ => throw new InvalidOperationException("invalid"));
        Assert(invalidFailure.LaunchInteractiveSsh("router.example", "root", 22, AdGuardHomeUpdaterCommand.BaseCommand).Status == MaintenanceExternalLaunchStatus.LaunchFailed, "invalid launch failure contained");
        MaintenanceExternalLauncher accessFailure = new(() => "cmd.exe", _ => { }, _ => throw new UnauthorizedAccessException("denied"));
        Assert(accessFailure.LaunchInteractiveSsh("router.example", "root", 22, TailscaleUpdaterCommand.BaseCommand).Status == MaintenanceExternalLaunchStatus.LaunchFailed, "access launch failure contained");
        MaintenanceExternalLauncher clipboardFailure = new(() => "cmd.exe", _ => throw new ExternalException("clipboard unavailable"), _ => null);
        MaintenanceExternalLaunchResult launchedWithoutClipboard = clipboardFailure.LaunchInteractiveSsh("router.example", "root", 22, TailscaleUpdaterCommand.BaseCommand);
        Assert(launchedWithoutClipboard.Status == MaintenanceExternalLaunchStatus.LaunchedWithoutClipboard && !launchedWithoutClipboard.ClipboardCopied, "clipboard failure remains non-fatal");
        MaintenanceExternalLauncher linkFailure = new(() => "cmd.exe", _ => { }, _ => throw new Win32Exception("browser unavailable"));
        Assert(linkFailure.OpenUri(new Uri("https://admon.me")).Status == MaintenanceExternalLaunchStatus.LaunchFailed, "credit link launch failure contained");
        string rcLocal = "#!/bin/sh\n. /usr/bin/enable-adguardhome-update-check\necho keep\nexit 0\n";
        string sysupgrade = "/etc/AdGuardHome\n/custom/preserve\n/usr/bin/enable-adguardhome-update-check\n";
        Assert(AdGuardUpdaterIntegrationCleanup.RemoveRcLocalIntegration(rcLocal) == "#!/bin/sh\necho keep\nexit 0\n", "targeted rc.local cleanup");
        Assert(AdGuardUpdaterIntegrationCleanup.RemoveSysupgradeEntries(sysupgrade) == "/custom/preserve\n", "targeted sysupgrade cleanup");
        Assert(AdGuardUpdaterIntegrationCleanup.RemoveRcLocalIntegration("echo keep\n") == "echo keep\n", "missing startup line safe");
        Assert(!AdGuardUpdaterIntegrationCleanup.RouterCommand.Contains("rm -rf /etc/AdGuardHome", StringComparison.Ordinal) && !AdGuardUpdaterIntegrationCleanup.RouterCommand.Contains("/etc/init.d/adguardhome", StringComparison.Ordinal), "cleanup preserves AdGuard configuration and service");
        Assert(!AdGuardUpdaterIntegrationCleanup.RouterCommand.Contains("rm -f /root/AdGuardHome_backup.tar.gz", StringComparison.Ordinal) && AdGuardUpdaterIntegrationCleanup.RouterCommand.Contains("rm -f /usr/bin/enable-adguardhome-update-check", StringComparison.Ordinal), "cleanup preserves backup and removes only helper");
        string notices = File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "RouterPilot", "THIRD_PARTY_NOTICES.txt"));
        Assert(notices.Contains("GL.iNet Tailscale Updater", StringComparison.Ordinal) && notices.Contains("Aaron Viehl", StringComparison.Ordinal) && notices.Contains("runtime-downloaded", StringComparison.Ordinal), "tailscale updater attribution retained");
        XDocument maintenance = XDocument.Load(Path.Combine(Directory.GetCurrentDirectory(), "RouterPilot", "Views", "MaintenanceView.xaml"));
        XElement contentHost = maintenance.Descendants().Single(element => element.Name.LocalName == "StackPanel" && (string?)element.Attribute(XName.Get("Name", "http://schemas.microsoft.com/winfx/2006/xaml")) == "MaintenanceContent");
        string[] directSections = contentHost.Elements().Where(element => element.Name.LocalName == "Border")
            .Select(element => (string?)element.Attribute(XName.Get("Name", "http://schemas.microsoft.com/winfx/2006/xaml")) ?? string.Empty).ToArray();
        Assert(!directSections.Contains("CommunityToolsSection", StringComparer.Ordinal), "community overview card removed");
        Assert(directSections.Contains("AdGuardHomeSection", StringComparer.Ordinal), "adguard hosted directly");
        Assert(directSections.Contains("TailscaleSection", StringComparer.Ordinal), "tailscale hosted directly");
        string maintenanceXaml = File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "RouterPilot", "Views", "MaintenanceView.xaml"));
        Assert(maintenanceXaml.Contains("Official AdGuard Home availability is informational", StringComparison.Ordinal) && maintenanceXaml.Contains("checks the Admon community build and official Tailscale releases independently", StringComparison.Ordinal) && maintenanceXaml.Contains("<Hyperlink NavigateUri=\"https://admon.me\" Click=\"OpenCommunityToolProject_Click\"", StringComparison.Ordinal), "component explanations credit Admon inline and in Tailscale version help");
        Assert(!maintenanceXaml.Contains("Community project by Admon", StringComparison.Ordinal) && !maintenanceXaml.Contains("Text=\"COMMUNITY PROJECT\"", StringComparison.Ordinal), "standalone component credit cards removed");
        Assert(maintenanceXaml.Split("https://admon.me", StringSplitOptions.None).Length - 1 == 1, "the inline AdGuard component credit targets Admon");
        Assert(!maintenanceXaml.Contains("github.com/admonstrator/glinet-adguard-updater", StringComparison.Ordinal) && !maintenanceXaml.Contains("github.com/admonstrator/glinet-tailscale-updater", StringComparison.Ordinal), "component credit areas no longer use repository links");
        string aboutXaml = File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "RouterPilot", "Views", "AboutView.xaml"));
        string readme = File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "README.md"));
        Assert(aboutXaml.Contains("https://admon.me", StringComparison.Ordinal) && aboutXaml.Contains(">Admon<", StringComparison.Ordinal) && aboutXaml.Contains("AdGuard Home updater and Tailscale updater are MIT licensed", StringComparison.Ordinal), "About displays Admon credit and both updater licences");
        string aboutCode = File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "RouterPilot", "Views", "AboutView.xaml.cs"));
        Assert(aboutXaml.Contains("Make home-network management understandable.", StringComparison.Ordinal) &&
               aboutXaml.Contains("Text=\"About\"", StringComparison.Ordinal) &&
               aboutXaml.Contains("Text=\"GNU GPL-3.0-only\"", StringComparison.Ordinal) &&
               aboutCode.Contains("AssemblyInformationalVersionAttribute", StringComparison.Ordinal),
            "About uses the mission, repository licence and authoritative application version");
        Assert(aboutXaml.Contains("Support RouterPilot", StringComparison.Ordinal) &&
               aboutXaml.Contains("Entirely optional. Always appreciated.", StringComparison.Ordinal) &&
               aboutXaml.Contains("About.CoffeeButton", StringComparison.Ordinal) &&
               aboutCode.Contains("https://buymeacoffee.com/tcdemo777", StringComparison.Ordinal),
            "About offers the verified optional Buy Me a Coffee support link");
        Assert(aboutXaml.Contains("Flint 4 Development Fund", StringComparison.Ordinal) &&
               aboutXaml.Contains("Support the Flint 4 Fund", StringComparison.Ordinal) &&
               aboutXaml.Contains("Help me bring dedicated Flint 4 hardware testing", StringComparison.Ordinal) &&
               aboutXaml.Contains("As a solo developer, I genuinely appreciate", StringComparison.Ordinal) &&
               aboutCode.Contains("LoadFlint4FundAsync", StringComparison.Ordinal),
            "About presents the optional Flint 4 fund without replacing existing support links");
        Assert(aboutXaml.Contains("@gfondeur", StringComparison.Ordinal) &&
               aboutXaml.Contains("Thank you for your project contribution and for supporting RouterPilot.", StringComparison.Ordinal) &&
               aboutXaml.Contains("NavigateUri=\"https://forum.gl-inet.com/u/gfondeur\" RequestNavigate=\"GitHubLink_RequestNavigate\">@gfondeur", StringComparison.Ordinal) &&
               aboutXaml.Contains("@pokeefe0001", StringComparison.Ordinal) &&
               aboutXaml.Contains("Thank you for your valuable feedback, testing and for supporting RouterPilot.", StringComparison.Ordinal) &&
               aboutXaml.Contains("NavigateUri=\"https://forum.gl-inet.com/u/pokeefe0001\" RequestNavigate=\"GitHubLink_RequestNavigate\">@pokeefe0001", StringComparison.Ordinal) &&
               aboutXaml.Contains("And thank you to the wider GL.iNet community for its feedback, suggestions and support.", StringComparison.Ordinal) &&
               aboutXaml.Contains("https://forum.gl-inet.com/t/routerpilot-2-0-windows-desktop-companion-for-gl-inet-flint-2-gl-mt6000/70869", StringComparison.Ordinal) &&
               !aboutXaml.Contains("<TabItem Header=\"Supporters\">", StringComparison.Ordinal),
            "About acknowledges both supporters and the wider community");
        Assert(aboutXaml.Contains("https://github.com/TCDemo777/RouterPilot\"", StringComparison.Ordinal) &&
               aboutXaml.Contains("https://github.com/TCDemo777/RouterPilot/issues/new", StringComparison.Ordinal) &&
               aboutXaml.Contains("https://github.com/TCDemo777/RouterPilot/releases", StringComparison.Ordinal) &&
               aboutXaml.Contains("BuildDateTextBlock", StringComparison.Ordinal) &&
               aboutXaml.Contains("OpenThirdPartyNotices_Click", StringComparison.Ordinal),
            "About retains verified project resources, build information and third-party notices");
        Assert(readme.Contains("[Admon](https://admon.me)", StringComparison.Ordinal) && readme.Contains("Both updater projects are MIT licensed", StringComparison.Ordinal), "README displays Admon credit and both updater licences");
        string tailscaleUpdateDialogXaml = File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "RouterPilot", "Views", "TailscaleUpdateDialog.xaml"));
        string adGuardUpdateDialogXaml = File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "RouterPilot", "Views", "AdGuardHomeUpdateDialog.xaml"));
        Assert(tailscaleUpdateDialogXaml.Contains("Text=\"{Binding CommandPreview, Mode=OneWay}\"", StringComparison.Ordinal) &&
               adGuardUpdateDialogXaml.Contains("Text=\"{Binding CommandPreview, Mode=OneWay}\"", StringComparison.Ordinal),
            "read-only updater previews use OneWay bindings");
        string consoleXaml = File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "RouterPilot", "Views", "MaintenanceInteractiveSessionWindow.xaml"));
        string consoleCode = File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "RouterPilot", "Views", "MaintenanceInteractiveSessionWindow.xaml.cs"));
        string maintenanceCode = File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "RouterPilot", "Views", "MaintenanceView.xaml.cs"));
        Assert(consoleXaml.Contains("WindowStartupLocation=\"CenterOwner\"", StringComparison.Ordinal), "console opens centered over its owner");
        Assert(consoleXaml.Contains("IsReadOnly=\"True\"", StringComparison.Ordinal) && consoleXaml.Contains("Community updater by", StringComparison.Ordinal) && !consoleXaml.Contains("COMMUNITY PROJECT", StringComparison.Ordinal) && consoleCode.Contains("https://admon.me", StringComparison.Ordinal), "console command is read-only and has compact Admon credit");
        Assert(consoleCode.Contains("Owner = owner", StringComparison.Ordinal) && !consoleCode.Contains("Application.Current.MainWindow =", StringComparison.Ordinal), "console preserves canonical MainWindow");
        Assert(maintenanceCode.Contains("MaintenanceInteractiveOperation.CreateTailscaleUpdate", StringComparison.Ordinal) && !maintenanceCode.Substring(maintenanceCode.IndexOf("private void UpdateTailscale_Click", StringComparison.Ordinal), maintenanceCode.IndexOf("private void RestoreTailscale_Click", StringComparison.Ordinal) - maintenanceCode.IndexOf("private void UpdateTailscale_Click", StringComparison.Ordinal)).Contains("OpenInteractiveUpdaterTerminal", StringComparison.Ordinal), "tailscale update no longer uses external terminal handoff");
        await VerifyAdGuardUpdateSchedulingAsync();
        Console.WriteLine("AdGuard Home maintenance harness: PASS");
        return 0;
    }

    private static void VerifyCustomAdGuardEndpointResolution()
    {
        var settings = new SettingsService();
        AppSettings profile = new() { RouterHost = "192.0.2.1", AdGuardPort = 3000 };
        RouterConnectionOptions options = settings.CreateConnectionOptions(profile);
        Assert(options.AdGuardBaseUri.ToString() == "http://192.0.2.1:3000/", "legacy AdGuard endpoint remains router:3000 by default");

        profile.UseCustomAdGuardAddress = true;
        profile.CustomAdGuardHost = "dns.example.test";
        profile.CustomAdGuardPort = 8443;
        profile.UseAdGuardHttps = true;
        options = settings.CreateConnectionOptions(profile);
        Assert(options.AdGuardBaseUri.ToString() == "https://dns.example.test:8443/", "custom HTTPS host and port resolve centrally");

        profile.CustomAdGuardHost = "2001:db8::1";
        profile.CustomAdGuardPort = 3000;
        options = settings.CreateConnectionOptions(profile);
        Assert(options.AdGuardBaseUri.ToString() == "https://[2001:db8::1]:3000/", "custom IPv6 address is bracketed in endpoint URI");

        profile.CustomAdGuardHost = "not a host";
        bool invalidAddressRejected = false;
        try { settings.CreateConnectionOptions(profile); } catch (InvalidOperationException) { invalidAddressRejected = true; }
        Assert(invalidAddressRejected, "invalid custom AdGuard address is rejected");

        profile.CustomAdGuardHost = "dns.example.test";
        profile.CustomAdGuardPort = 65536;
        bool invalidPortRejected = false;
        try { settings.CreateConnectionOptions(profile); } catch (InvalidOperationException) { invalidPortRejected = true; }
        Assert(invalidPortRejected, "invalid custom AdGuard port is rejected");

        string folder = Path.Combine(Path.GetTempPath(), "RouterPilot-AdGuardEndpoint-" + Guid.NewGuid().ToString("N"));
        try
        {
            var profileSettings = new SettingsService(folder);
            RouterProfile first = new() { Id = "first", RouterHost = "192.0.2.1", UseCustomAdGuardAddress = true, CustomAdGuardHost = "one.example.test", CustomAdGuardPort = 8081 };
            RouterProfile second = new() { Id = "second", RouterHost = "192.0.2.2", UseCustomAdGuardAddress = true, CustomAdGuardHost = "two.example.test", CustomAdGuardPort = 8082 };
            AppSettings stored = new() { RouterProfiles = [first, second], ActiveRouterProfileId = first.Id };
            profileSettings.Save(stored);
            AppSettings loaded = profileSettings.Load();
            Assert(profileSettings.CreateConnectionOptions(loaded).AdGuardBaseUri.Host == "one.example.test" && profileSettings.CreateConnectionOptions(loaded).AdGuardPort == 8081, "custom endpoint persists for first router profile");
            loaded.ActiveRouterProfileId = second.Id;
            profileSettings.Save(loaded);
            loaded = profileSettings.Load();
            Assert(profileSettings.CreateConnectionOptions(loaded).AdGuardBaseUri.Host == "two.example.test" && profileSettings.CreateConnectionOptions(loaded).AdGuardPort == 8082, "router profile switch selects isolated custom endpoint");
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
        Console.WriteLine("Custom AdGuard endpoint fixtures: PASS");
    }

    private static void VerifyBlocklistPresentation()
    {
        var enabled = new AdGuardBlocklist
        {
            Enabled = true,
            RuleCount = 1234,
            LastUpdated = "2026-12-20T10:30:00Z"
        };
        Assert(enabled.ToggleActionDisplay == "Disable", "enabled blocklist has disable action");
        Assert(enabled.RuleCountLabel == "Rules: 1,234", "blocklist rule count remains formatted");
        Assert(enabled.LastUpdatedDisplay != enabled.LastUpdated && !enabled.LastUpdatedDisplay.Contains('T'),
            "blocklist timestamp is formatted for display");

        var zoneUnspecified = new AdGuardBlocklist { LastUpdated = "2026-12-20T10:30:00" };
        Assert(zoneUnspecified.LastUpdatedDisplay == new DateTime(2026, 12, 20, 10, 30, 0, DateTimeKind.Unspecified)
            .ToString("g", CultureInfo.CurrentCulture), "blocklist timestamp without a zone is not converted");

        var disabled = new AdGuardBlocklist { Enabled = false, LastUpdated = "not-a-timestamp" };
        Assert(disabled.ToggleActionDisplay == "Enable", "disabled blocklist has enable action");
        Assert(disabled.LastUpdatedDisplay == "Update time unavailable", "invalid blocklist timestamp is handled");
    }

    private static void VerifyFlint4FundPresentation()
    {
        const string partial = """{"schemaVersion":1,"campaignId":"flint4-development-fund","campaignTitle":"Flint 4 Development Fund","currency":"USD","targetAmount":425,"confirmedAmount":125,"lastUpdated":"2026-12-20T10:30:00Z","campaignStatus":"fundraising-in-progress"}""";
        Assert(Flint4FundService.TryParse(partial, out Flint4FundSnapshot fund), "valid Flint 4 fund document parses");
        Assert(fund.AmountDisplay == "$125.00" && fund.FillPercent > 29.4m && fund.FillPercent < 29.5m && fund.RemainingAmount == 300m && fund.PercentageDisplay == "29.4% funded", "USD Flint 4 progress is calculated");
        Assert(Flint4FundService.TryParse(partial.Replace("125", "425", StringComparison.Ordinal), out Flint4FundSnapshot reached) && reached.IsGoalReached && reached.RemainingAmount == 0m, "Flint 4 target is recognised");
        Assert(Flint4FundService.TryParse(partial.Replace("125", "500", StringComparison.Ordinal), out Flint4FundSnapshot exceeded) && exceeded.FillPercent == 100m && exceeded.AmountDisplay == "$500.00", "Flint 4 over-target amount remains visible");
        Assert(!Flint4FundService.TryParse(partial.Replace("USD", "GBP", StringComparison.Ordinal), out _), "previous GBP fund document is rejected rather than reinterpreted");
        Assert(!Flint4FundService.TryParse(partial.Replace("125", "-1", StringComparison.Ordinal), out _), "negative fund amount is rejected");
        Assert(Flint4FundService.TryParse(partial.Replace("125", "null", StringComparison.Ordinal), out Flint4FundSnapshot pending) && !pending.IsAvailable, "unknown historical total remains unavailable");
        Assert(Flint4FundService.TryParse(File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "docs", "community", "flint4-fund.json")), out Flint4FundSnapshot bundled) &&
               bundled.IsAvailable && bundled.TargetAmount == Flint4FundSnapshot.Target && bundled.ConfirmedAmount >= 0 &&
               bundled.LastUpdated is not null && bundled.CampaignStatus == "fundraising-in-progress", "canonical bundled fund data satisfies campaign rules");
        string canonicalJson = File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "docs", "community", "flint4-fund.json"));
        Assert(Flint4FundService.TryParse(canonicalJson, out Flint4FundSnapshot canonical) && canonical.LastUpdated is not null,
            "canonical timestamp is valid");
        string olderJson = canonicalJson.Replace(canonical.LastUpdated!.Value.ToString("O"), canonical.LastUpdated.Value.AddMinutes(-1).ToString("O"), StringComparison.Ordinal);
        Assert(Flint4FundService.TryParse(olderJson, out Flint4FundSnapshot older) &&
               Flint4FundService.ChooseLatestConfirmed(bundled, older) == bundled, "older remote data cannot replace a newer confirmed balance");
        string newerJson = canonicalJson.Replace(canonical.LastUpdated.Value.ToString("O"), canonical.LastUpdated.Value.AddMinutes(1).ToString("O"), StringComparison.Ordinal)
            .Replace(canonical.ConfirmedAmount!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture), "999.99", StringComparison.Ordinal);
        Assert(Flint4FundService.TryParse(newerJson, out Flint4FundSnapshot newer) &&
               Flint4FundService.ChooseLatestConfirmed(bundled, newer) == newer, "newer confirmed data supersedes the bundled balance without addition");
    }

    private static async Task VerifyFlint4FundRefreshAsync()
    {
        static string Document(decimal amount, DateTimeOffset updated) =>
            $$"""{"schemaVersion":1,"campaignId":"flint4-development-fund","campaignTitle":"Flint 4 Development Fund","currency":"USD","targetAmount":425,"confirmedAmount":{{amount.ToString(CultureInfo.InvariantCulture)}},"lastUpdated":"{{updated:O}}","campaignStatus":"fundraising-in-progress"}""";

        DateTimeOffset start = new(2026, 12, 21, 10, 0, 0, TimeSpan.Zero);
        var clock = new ManualTimeProvider(start);
        string fixtureRoot = Path.Combine(Path.GetTempPath(), "RouterPilot-Flint4Fund-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(fixtureRoot);
        try
        {
            var paths = new ApplicationDataPathProvider(fixtureRoot, Path.Combine(fixtureRoot, "legacy"));
            var handler = new TestReleaseHandler((call, _) => Task.FromResult(call switch
            {
                1 => JsonResponse(Document(140m, start.AddMinutes(1))),
                2 => JsonResponse(Document(125m, start)),
                3 => JsonResponse(Document(120m, start.AddMinutes(2))), // legitimate correction/refund
                4 => JsonResponse("{ malformed"),
                _ => new HttpResponseMessage(HttpStatusCode.NotModified)
            }));
            using var client = new HttpClient(handler);
            var service = new Flint4FundService(client, paths, clock);

            Flint4FundSnapshot newer = await service.GetCurrentAsync();
            Assert(handler.CallCount == 1 && newer.ConfirmedAmount == 140m && !newer.IsStale,
                "initial About activation retrieves and applies the newer confirmed aggregate");
            await service.GetCurrentAsync();
            Assert(handler.CallCount == 1, "cached About return observes the five-minute automatic refresh cooldown");
            Flint4FundSnapshot older = await service.GetCurrentAsync(forceRefresh: true);
            Assert(handler.CallCount == 2 && older.ConfirmedAmount == 140m,
                "manual refresh bypasses cooldown but older confirmed data cannot replace newer data");
            clock.Advance(TimeSpan.FromMinutes(6));
            Flint4FundSnapshot corrected = await service.GetCurrentAsync();
            Assert(handler.CallCount == 3 && corrected.ConfirmedAmount == 120m && !corrected.IsStale,
                "newer confirmed refund or correction replaces the older aggregate without addition");
            Flint4FundSnapshot fallback = await service.GetCurrentAsync(forceRefresh: true);
            Assert(handler.CallCount == 4 && fallback.ConfirmedAmount == 120m && fallback.IsStale,
                "invalid remote data preserves the last confirmed aggregate as cached fallback");
        }
        finally
        {
            if (Directory.Exists(fixtureRoot)) Directory.Delete(fixtureRoot, recursive: true);
        }
    }

    private static void VerifyStartupInstanceConflictPresentation()
    {
        string message = StartupInstanceConflictPresentation.DifferentExecutableMessage;
        Assert(message.Contains("only one RouterPilot instance", StringComparison.Ordinal) &&
               message.Contains("tray menu", StringComparison.Ordinal),
            "different-executable startup conflict gives a safe, actionable explanation");
    }

    private static void VerifyVersionPreparation()
    {
        string root = Directory.GetCurrentDirectory();
        string project = File.ReadAllText(Path.Combine(root, "RouterPilot", "RouterPilot.csproj"));
        string installer = File.ReadAllText(Path.Combine(root, "RouterPilot.Installer", "Package.wxs"));
        Assert(project.Contains("<Version>3.0.6</Version>", StringComparison.Ordinal) &&
               project.Contains("<InformationalVersion>3.0.6</InformationalVersion>", StringComparison.Ordinal) &&
               installer.Contains("Version=\"3.0.6\"", StringComparison.Ordinal),
            "v3.0.6 application and installer metadata remain aligned");
    }

    static async Task VerifyAdGuardUpdateSchedulingAsync()
    {
        Assert(AdGuardHomeMaintenanceService.ClassifyInstalledBuild("AdGuard Home, version v0.107.80", out string? stable) == AdGuardHomeBuildKind.UpstreamStable && stable == "v0.107.80", "stable installed build classification");
        Assert(AdGuardHomeMaintenanceService.ClassifyInstalledBuild("AdGuard Home, version v1.1.0-b.2", out string? beta) == AdGuardHomeBuildKind.Beta && beta == "v1.1.0-b.2", "official beta build classification");
        Assert(AdGuardHomeMaintenanceService.ClassifyInstalledBuild("AdGuard Home, version v1.1.0-rc.2", out string? rc) == AdGuardHomeBuildKind.Prerelease && rc == "v1.1.0-rc.2", "official release candidate classification");
        Assert(AdGuardHomeMaintenanceService.ClassifyInstalledBuild("AdGuard Home, version v0.107.80-glinet1", out string? vendor) == AdGuardHomeBuildKind.VendorSpecific && vendor == "v0.107.80-glinet1", "vendor build distinguished from official beta");
        Assert(AdGuardHomeMaintenanceService.ResolveUpdateStatus("v0.107.79-glinet1", "v0.107.80", AdGuardHomeBuildKind.VendorSpecific) == AdGuardHomeUpdateStatus.NewerUpstreamVersionAvailable, "vendor build reports upstream version without asserting update safety");
        Assert(AdGuardHomeMaintenanceService.ResolveUpdateStatus("v0.107.80-glinet1", "v0.107.80", AdGuardHomeBuildKind.VendorSpecific) == AdGuardHomeUpdateStatus.CompatibilityUnknown, "same-core vendor build does not receive a false update recommendation");
        Assert(AdGuardHomeMaintenanceService.ResolveUpdateStatus("v0.107.81", "v0.107.80", AdGuardHomeBuildKind.UpstreamStable) == AdGuardHomeUpdateStatus.InstalledVersionNewerThanLatest, "newer installed version is not called up to date");
        Assert(!AdGuardHomeMaintenanceService.CanLaunchUpdater(AdGuardHomeUpdateStatus.NewerUpstreamVersionAvailable, true, false), "vendor upstream notice cannot launch updater");

        string dashboardCode = File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "RouterPilot", "Views", "DashboardWindow.xaml.cs"));
        string maintenanceCode = File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "RouterPilot", "Views", "MaintenanceView.xaml.cs"));
        Assert(dashboardCode.Contains("RunAutomaticAdGuardUpdateCheckAsync(serviceStatus)", StringComparison.Ordinal) &&
               dashboardCode.Contains("CheckAdGuardHomeAutomaticallyAsync();", StringComparison.Ordinal) &&
               dashboardCode.Contains("Task.Delay(TimeSpan.FromHours(24), cancellationToken)", StringComparison.Ordinal),
            "successful connection and daily scheduler start automatic AdGuard checks");
        Assert(maintenanceCode.Contains("CheckAdGuardHomeIfStaleAsync()", StringComparison.Ordinal), "AdGuard page entry invokes five-minute freshness check");

        DateTimeOffset start = new(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);
        var clock = new ManualTimeProvider(start);
        var active = new TestActiveRouterContext(new RouterProfile
        {
            Id = "profile-a",
            RouterHost = "192.0.2.10",
            AdGuardPort = 3000,
            UseRouterCredentialsForAdGuard = true
        });
        const string stableReleases = "[{\"tag_name\":\"v1.1.0-b.2\",\"draft\":false,\"prerelease\":true},{\"tag_name\":\"v0.107.80\",\"draft\":false,\"prerelease\":false},{\"tag_name\":\"v0.107.79\",\"draft\":false,\"prerelease\":false}]";
        var handler = new TestReleaseHandler((_, _) => Task.FromResult(JsonResponse(stableReleases)));
        using var client = new HttpClient(handler);
        var service = new AdGuardHomeMaintenanceService(null, active, client, clock);
        var status = new AdGuardStatus { IsRunning = true, Version = "AdGuard Home, version v0.107.79" };

        await service.CheckAutomaticallyAsync(status);
        Assert(handler.CallCount == 1 && service.Current.LatestStableVersion == "v0.107.80" && service.Current.UpdateStatus == AdGuardHomeUpdateStatus.UpdateAvailable,
            "startup automatic check reads highest applicable official stable release");
        Assert(service.Current.CheckedAt == start && service.Current.LastSuccessfulCheckAt == start, "successful check timestamps are recorded");
        await service.CheckAutomaticallyAsync(status);
        Assert(handler.CallCount == 1, "24-hour scheduler suppresses duplicate fresh check");
        clock.Advance(TimeSpan.FromMinutes(4));
        await service.CheckIfStaleAsync(status, TimeSpan.FromMinutes(5));
        Assert(handler.CallCount == 1, "page entry keeps cache younger than five minutes");
        clock.Advance(TimeSpan.FromMinutes(2));
        await service.CheckIfStaleAsync(status, TimeSpan.FromMinutes(5));
        Assert(handler.CallCount == 2, "page entry refreshes cache older than five minutes");
        await service.CheckAutomaticallyAsync(status);
        Assert(handler.CallCount == 2, "daily automatic check remains cached inside 24 hours");
        clock.Advance(TimeSpan.FromHours(24));
        await service.CheckAutomaticallyAsync(status);
        Assert(handler.CallCount == 3, "daily automatic check refreshes at 24 hours");
        await service.CheckAsync(status);
        Assert(handler.CallCount == 4, "manual request bypasses cache age");

        DateTimeOffset lastSuccess = service.Current.LastSuccessfulCheckAt!.Value;
        handler.Responder = (_, _) => Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.TooManyRequests));
        clock.Advance(TimeSpan.FromMinutes(6));
        await service.CheckIfStaleAsync(status, TimeSpan.FromMinutes(5));
        Assert(service.Current.UpdateStatus == AdGuardHomeUpdateStatus.Unavailable &&
               service.Current.LatestStableVersion == "v0.107.80" &&
               service.Current.LastSuccessfulCheckAt == lastSuccess &&
               service.Current.HasCachedVerifiedRelease,
            "rate limit preserves verified version and never reports up to date");

        var betaHandler = new TestReleaseHandler((_, _) => Task.FromResult(JsonResponse("[{\"tag_name\":\"v1.2.0-b.2\",\"draft\":false,\"prerelease\":true},{\"tag_name\":\"v1.3.0\",\"draft\":false,\"prerelease\":false}]")));
        using var betaClient = new HttpClient(betaHandler);
        var betaService = new AdGuardHomeMaintenanceService(null, active, betaClient, clock);
        await betaService.CheckAutomaticallyAsync(new AdGuardStatus { IsRunning = true, Version = "AdGuard Home, version v1.2.0-b.1" });
        Assert(betaService.Current.ReleaseChannel == AdGuardHomeReleaseChannel.Beta && betaService.Current.LatestStableVersion == "v1.2.0-b.2" &&
               betaService.Current.UpdateStatus == AdGuardHomeUpdateStatus.UpdateAvailable,
            "beta installation is compared with beta feed, not newer stable feed");

        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var unblock = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var concurrentHandler = new TestReleaseHandler(async (_, token) =>
        {
            entered.TrySetResult();
            await unblock.Task.WaitAsync(token);
            return JsonResponse(stableReleases);
        });
        using var concurrentClient = new HttpClient(concurrentHandler);
        var concurrentService = new AdGuardHomeMaintenanceService(null, active, concurrentClient, clock);
        Task first = concurrentService.CheckIfStaleAsync(status, TimeSpan.FromMinutes(5));
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Task second = concurrentService.CheckIfStaleAsync(status, TimeSpan.FromMinutes(5));
        unblock.TrySetResult();
        await Task.WhenAll(first, second);
        Assert(concurrentHandler.CallCount == 1, "overlapping page-entry requests share one source request");

        var contextEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var contextHandler = new TestReleaseHandler(async (call, token) =>
        {
            if (call == 1)
            {
                contextEntered.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
            }
            return JsonResponse(stableReleases);
        });
        using var contextClient = new HttpClient(contextHandler);
        var contextService = new AdGuardHomeMaintenanceService(null, active, contextClient, clock);
        Task obsoleteCheck = contextService.CheckAutomaticallyAsync(status);
        await contextEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Task queuedOldContextCheck = contextService.CheckAutomaticallyAsync(status);
        active.SetProfile(new RouterProfile { Id = "profile-b", RouterHost = "192.0.2.11", AdGuardPort = 3000 });
        contextService.ResetForRouterSession();
        await Task.WhenAll(obsoleteCheck, queuedOldContextCheck).WaitAsync(TimeSpan.FromSeconds(5));
        Assert(contextService.Current.UpdateStatus == AdGuardHomeUpdateStatus.NotChecked && contextHandler.CallCount == 1,
            "router context reset cancels active request and prevents queued old-context status from being relabelled");
        await contextService.CheckAutomaticallyAsync(new AdGuardStatus { IsRunning = true, Version = "v0.107.80" });
        Assert(contextService.Current.InstalledVersion == "v0.107.80" && contextHandler.CallCount == 2,
            "new router context receives an independent update result");
        active.SetProfile(new RouterProfile { Id = "profile-b", RouterHost = "192.0.2.11", AdGuardPort = 3001 });
        await contextService.CheckAutomaticallyAsync(new AdGuardStatus { IsRunning = true, Version = "v0.107.79" });
        Assert(contextService.Current.InstalledVersion == "v0.107.79" && contextHandler.CallCount == 3,
            "AdGuard endpoint changes invalidate cached connection-context results");
    }

    private static HttpResponseMessage JsonResponse(string json) => new(System.Net.HttpStatusCode.OK)
    {
        Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json")
    };

    static async Task VerifyIndependentCredentialsAcrossBackgroundReadsAsync()
    {
        const string routerUser = "router-fixture-user";
        const string routerPassword = "router-only-fixture-secret";
        const string adGuardUser = "adguard-fixture-user";
        const string adGuardPassword = "adguard-only-fixture-secret";
        using var fixture = new IndependentAdGuardHttpFixture(adGuardUser, adGuardPassword);
        fixture.Start();

        AdGuardConnectionTestResult wrongCredentialResult =
            await AdGuardNativeSessionAuthenticator.TestConnectionAsync(
                fixture.BaseUri, routerUser, routerPassword, CancellationToken.None);
        Assert(wrongCredentialResult == AdGuardConnectionTestResult.AuthenticationFailed &&
               fixture.StatusRequests == 0,
            "AdGuard endpoint rejects the router's distinct credentials");

        string profilePath = Path.Combine(Path.GetTempPath(), $"RouterPilot-AdGuardEndToEnd-{Guid.NewGuid():N}");
        try
        {
            var settingsService = new SettingsService(profilePath);
            string profileId = Guid.NewGuid().ToString("N");
            var profile = new RouterProfile
            {
                Id = profileId,
                DisplayName = "Synthetic Router",
                RouterHost = "127.0.0.1",
                Username = routerUser,
                EncryptedPassword = settingsService.EncryptPassword(routerPassword),
                UseRouterCredentialsForAdGuard = false,
                UseAdGuardHttps = false,
                AdGuardPort = fixture.Port,
                DedicatedAdGuardHttpCredentialsAcknowledged = true,
                AdGuardUsername = adGuardUser,
                EncryptedAdGuardPassword = string.Empty,
                RememberAdGuardPassword = false
            };
            settingsService.Save(new AppSettings
            {
                RouterProfiles = [profile],
                ActiveRouterProfileId = profileId,
                UseRouterCredentialsForAdGuard = false,
                UseAdGuardHttps = false,
                AdGuardPort = fixture.Port,
                DedicatedAdGuardHttpCredentialsAcknowledged = true,
                AdGuardUsername = adGuardUser,
                EncryptedAdGuardPassword = string.Empty,
                RememberAdGuardPassword = false
            });

            var provider = new RouterManagerProvider(
                settingsService,
                new ActiveRouterContext(new RouterProfileService(settingsService)),
                new SshHostKeyTrustService(settingsService),
                new RouterCertificateTrustService(settingsService),
                new AdGuardTransportSecurityService(),
                new SshConnectionFactory());
            provider.SetEphemeralAdGuardPassword(profileId, adGuardUser, adGuardPassword);
            try
            {
                RouterManager manager = await provider.GetRouterManagerAsync();
                Assert(await manager.TestAdGuardConnectionAsync() == AdGuardConnectionTestResult.Connected,
                    "the manager connection test authenticates with the independent AdGuard account");
                AdGuardStatistics statistics = await manager.GetAdGuardStatisticsAsync();
                Assert(statistics.TotalQueries == 17 && statistics.BlockedQueries == 4 &&
                       statistics.QueryHistory.Count == 2 && statistics.TopClients.Count == 1,
                    "background statistics authenticate with the same AdGuard session and populate graph data");
                List<QueryLogEntry> queryLog = await manager.GetQueryLogAsync(20);
                Assert(queryLog.Count == 1 && queryLog[0].Domain == "synthetic.example.",
                    "background query-log retrieval uses the independent AdGuard session");
                Assert(fixture.LoginRequests == 2 && fixture.StatusRequests == 1 &&
                       fixture.StatisticsRequests == 1 && fixture.QueryLogRequests == 1 &&
                       fixture.RejectedCredentials == 1 && fixture.UnprotectedRequests == 0,
                    "connection test, statistics and query log share the native session; router credentials are rejected and never accepted as fallback");

                RouterProfile secondProfile = profile.Clone();
                secondProfile.Id = Guid.NewGuid().ToString("N");
                secondProfile.DisplayName = "Other Synthetic Router";
                AppSettings withSecondProfile = settingsService.Load();
                withSecondProfile.RouterProfiles.Add(secondProfile);
                settingsService.Save(withSecondProfile);
                // The provider's ephemeral credential is profile-scoped and is
                // discarded as soon as the active profile changes.
                new RouterProfileService(settingsService).SetActiveProfile(secondProfile.Id);
                RouterManager secondManager = await provider.GetRouterManagerAsync();
                bool secondProfileAuthenticationRejected = false;
                try { _ = await secondManager.GetAdGuardStatisticsAsync(); }
                catch (AdGuardAuthenticationException) { secondProfileAuthenticationRejected = true; }
                Assert(secondProfileAuthenticationRejected && fixture.LoginRequests == 2,
                    "unremembered AdGuard credentials do not leak into another router profile");
            }
            finally
            {
                await provider.DisposeAsync();
            }
        }
        finally
        {
            if (Directory.Exists(profilePath)) Directory.Delete(profilePath, recursive: true);
        }

        string settingsSource = File.ReadAllText(Path.Combine(
            Directory.GetCurrentDirectory(), "RouterPilot", "ViewModels", "SettingsViewModel.cs"));
        Assert(settingsSource.Contains("SetEphemeralAdGuardPassword(", StringComparison.Ordinal) &&
               settingsSource.IndexOf("_settingsService.Save(", StringComparison.Ordinal) <
               settingsSource.IndexOf("SetEphemeralAdGuardPassword(", StringComparison.Ordinal),
            "the Save workflow hands an unremembered password to the process-only provider only after persistence succeeds");
    }

    static async Task VerifyAdGuardAuthenticationRecoveryStateAsync()
    {
        AdGuardAuthenticationConfiguration routerCredentials =
            AdGuardAuthenticationConfiguration.RouterCredentials;
        AdGuardAuthenticationConfiguration dedicatedCredentials =
            new(false, "fixture-user", "fixture-password");
        Assert(routerCredentials.UseRouterCredentials,
            "built-in AdGuard router-credential mode remains explicit");
        Assert(!dedicatedCredentials.UseRouterCredentials,
            "built-in AdGuard dedicated-credential mode remains explicit");

        string routerManagerSource = File.ReadAllText(Path.Combine(
            Directory.GetCurrentDirectory(), "RouterPilot", "Services", "RouterManager.AdGuard.cs"));
        string routerManagerCoreSource = File.ReadAllText(Path.Combine(
            Directory.GetCurrentDirectory(), "RouterPilot", "Services", "RouterManager.cs"));
        Assert(routerManagerSource.Contains("_adGuardAuthentication.UseRouterCredentials", StringComparison.Ordinal) &&
               routerManagerSource.Contains("AdGuardNativeSessionAuthenticator.LoginAsync", StringComparison.Ordinal) &&
               routerManagerSource.Contains("Admin-Token={token}; Path=/", StringComparison.Ordinal) &&
               routerManagerCoreSource.Contains("? _sessionService", StringComparison.Ordinal) &&
               routerManagerCoreSource.Contains(": null;", StringComparison.Ordinal) &&
               routerManagerSource.Contains("session=; Expires=Thu, 01 Jan 1970", StringComparison.Ordinal),
            "router credentials use the coordinated GL.iNet Admin-Token path; dedicated credentials use native AdGuard login and are never sent to router RPC authentication");

        const string routerUser = "router-fixture-user";
        const string routerPassword = "router-fixture-password";
        const string adGuardUser = "adguard-fixture-user";
        const string adGuardPassword = "adguard-fixture-password";
        var routerOnlyEndpoint = new AdGuardCredentialFixtureHandler(routerUser, routerPassword);
        using (var client = new HttpClient(routerOnlyEndpoint) { BaseAddress = new Uri("http://router.fixture:3000/") })
        {
            AdGuardConnectionTestResult result = await AdGuardNativeSessionAuthenticator.TestConnectionAsync(
                client, adGuardUser, adGuardPassword, CancellationToken.None);
            Assert(result == AdGuardConnectionTestResult.AuthenticationFailed && routerOnlyEndpoint.StatusRequests == 0,
                "router-only fixture rejects genuinely independent AdGuard credentials before status access");
        }

        var independentEndpoint = new AdGuardCredentialFixtureHandler(adGuardUser, adGuardPassword);
        using (var client = new HttpClient(independentEndpoint) { BaseAddress = new Uri("http://router.fixture:3000/") })
        {
            AdGuardConnectionTestResult result = await AdGuardNativeSessionAuthenticator.TestConnectionAsync(
                client, adGuardUser, adGuardPassword, CancellationToken.None);
            Assert(result == AdGuardConnectionTestResult.Connected && independentEndpoint.StatusRequests == 1 &&
                   independentEndpoint.LoginRequests == 1,
                "independent AdGuard credentials authenticate to AdGuard Home and permit its status request");
        }

        string statisticsSource = routerManagerSource[
            routerManagerSource.IndexOf("GetAdGuardStatisticsAsync", StringComparison.Ordinal)..];
        string queryLogSource = routerManagerSource[
            routerManagerSource.IndexOf("GetQueryLogResultAsync", StringComparison.Ordinal)..];
        Assert(statisticsSource.Contains("GetAdminTokenAsync", StringComparison.Ordinal) &&
               queryLogSource.Contains("GetAdminTokenAsync", StringComparison.Ordinal),
            "statistics and query-log retrieval share the same selected credential-session acquisition path");

        string isolatedProfilePath = Path.Combine(Path.GetTempPath(), $"RouterPilot-AdGuardCredentials-{Guid.NewGuid():N}");
        try
        {
            var settingsService = new SettingsService(isolatedProfilePath);
            foreach (bool rememberAdGuardPassword in new[] { true, false })
            {
                var profile = new RouterProfile
                {
                    Id = Guid.NewGuid().ToString("N"),
                    RouterHost = "router.fixture",
                    Username = routerUser,
                    EncryptedPassword = settingsService.EncryptPassword(routerPassword),
                    UseRouterCredentialsForAdGuard = false,
                    UseAdGuardHttps = true,
                    AdGuardUsername = adGuardUser,
                    EncryptedAdGuardPassword = rememberAdGuardPassword
                        ? settingsService.EncryptPassword(adGuardPassword)
                        : string.Empty,
                    RememberAdGuardPassword = rememberAdGuardPassword
                };
                settingsService.Save(new AppSettings
                {
                    RouterHost = profile.RouterHost,
                    Username = profile.Username,
                    EncryptedPassword = profile.EncryptedPassword,
                    UseRouterCredentialsForAdGuard = false,
                    UseAdGuardHttps = true,
                    AdGuardUsername = profile.AdGuardUsername,
                    EncryptedAdGuardPassword = profile.EncryptedAdGuardPassword,
                    RememberAdGuardPassword = rememberAdGuardPassword,
                    RouterProfiles = [profile],
                    ActiveRouterProfileId = profile.Id
                });
                RouterProfile persisted = settingsService.Load().RouterProfiles.Single();
                Assert(!persisted.UseRouterCredentialsForAdGuard && persisted.Username == routerUser &&
                       settingsService.DecryptPassword(persisted.EncryptedPassword) == routerPassword &&
                       persisted.AdGuardUsername == adGuardUser && persisted.RememberAdGuardPassword == rememberAdGuardPassword &&
                       settingsService.DecryptPassword(persisted.EncryptedAdGuardPassword) ==
                       (rememberAdGuardPassword ? adGuardPassword : string.Empty),
                    $"isolated profile round-trip preserves independent router and AdGuard credentials (remember={rememberAdGuardPassword})");
            }
        }
        finally
        {
            if (Directory.Exists(isolatedProfilePath)) Directory.Delete(isolatedProfilePath, recursive: true);
        }

        string settingsXaml = File.ReadAllText(Path.Combine(
            Directory.GetCurrentDirectory(), "RouterPilot", "Views", "SettingsView.xaml"));
        string settingsCode = File.ReadAllText(Path.Combine(
            Directory.GetCurrentDirectory(), "RouterPilot", "Views", "SettingsView.xaml.cs"));
        Assert(settingsXaml.Contains("ShowAdGuardPasswordCheckBox", StringComparison.Ordinal) &&
               settingsXaml.Contains("RememberAdGuardPassword", StringComparison.Ordinal) &&
               settingsXaml.Contains("Remember password securely for this Windows user", StringComparison.Ordinal) &&
               settingsCode.Contains("ShowAdGuardPasswordCheckBox_Changed", StringComparison.Ordinal) &&
               settingsCode.Contains("ShowAdGuardPasswordCheckBox.IsChecked = false", StringComparison.Ordinal),
            "dedicated AdGuard credentials use the router-password presentation and reset password visibility");

        var token = new AdGuardTokenState();
        token.Set("session-a");
        Assert(token.TryInvalidate("session-a"), "rejected cached token invalidated");
        Assert(token.Current is null, "invalidated token cleared");
        token.Set("session-b");
        Assert(!token.TryInvalidate("session-a"), "late rejection cannot invalidate newer token");
        Assert(token.Current == "session-b", "new token survives a late rejection");
        Assert(AdGuardConnectionRecoveryPolicy.ShouldRetry(AdGuardAvailabilityState.Unavailable), "temporary unavailability is retried");
        Assert(!AdGuardConnectionRecoveryPolicy.ShouldRetry(AdGuardAvailabilityState.AuthenticationFailed), "authentication failure is not automatically retried");
        Assert(AdGuardConnectionRecoveryPolicy.Delays.Count is >= 5 and <= 8, "recovery retry count is bounded");
        int attempts = 0;
        int waits = 0;
        bool recovered = await AdGuardConnectionRecoveryPolicy.RunAsync((attempt, _) =>
        {
            attempts++;
            return Task.FromResult(attempt == 3
                ? AdGuardConnectionRecoveryPolicy.AttemptResult.Recovered
                : AdGuardConnectionRecoveryPolicy.AttemptResult.Retry);
        }, CancellationToken.None, (_, _) =>
        {
            waits++;
            return Task.CompletedTask;
        });
        Assert(recovered && attempts == 3 && waits == 3, "late dependency or temporary outage recovers without Settings");

        for (int startup = 0; startup < 10; startup++)
        {
            int unavailableAttempts = startup % 4;
            int startupAttempts = 0;
            bool startupRecovered = await AdGuardConnectionRecoveryPolicy.RunAsync((_, _) =>
            {
                int current = startupAttempts++;
                return Task.FromResult(current < unavailableAttempts
                    ? AdGuardConnectionRecoveryPolicy.AttemptResult.Retry
                    : AdGuardConnectionRecoveryPolicy.AttemptResult.Recovered);
            }, CancellationToken.None, (_, _) => Task.CompletedTask);
            Assert(startupRecovered && startupAttempts == unavailableAttempts + 1,
                $"deterministic cold-start recovery scenario {startup + 1}");
        }

        attempts = 0;
        recovered = await AdGuardConnectionRecoveryPolicy.RunAsync((_, _) =>
        {
            attempts++;
            return Task.FromResult(AdGuardConnectionRecoveryPolicy.AttemptResult.Stop);
        }, CancellationToken.None, (_, _) => Task.CompletedTask);
        Assert(!recovered && attempts == 1, "persistent authentication failure stops without credential storm");

        using CancellationTokenSource shutdown = new();
        shutdown.Cancel();
        await AssertThrowsAsync<OperationCanceledException>(async () =>
            await AdGuardConnectionRecoveryPolicy.RunAsync((_, _) =>
                    Task.FromResult(AdGuardConnectionRecoveryPolicy.AttemptResult.Retry),
                shutdown.Token,
                (_, _) => Task.CompletedTask), "shutdown cancels recovery before another attempt");
        Console.WriteLine("AdGuard startup authentication recovery fixtures: PASS");
    }

    private static void VerifyAdGuardStatisticsCompatibilityFixtures()
    {
        // Sanitised structures from the documented /control/stats schema shared
        // by v0.107.x and v1.0.x. Names are synthetic and no query data is kept.
        const string legacyStats = """
            {"time_units":"hours","num_dns_queries":12,"num_blocked_filtering":3,
             "avg_processing_time":0.004,"dns_queries":[1,2,9],"blocked_filtering":[0,1,2],
             "top_queried_domains":[{"example.test":7}],"top_blocked_domains":[{"blocked.test":3}],
             "top_clients":[{"192.0.2.10":12}]}
            """;
        const string v1Stats = """
            {"time_units":"days","num_dns_queries":0,"num_blocked_filtering":0,
             "avg_processing_time":0,"dns_queries":[0,0],"blocked_filtering":[0,0],
             "top_queried_domains":[],"top_blocked_domains":[],"top_clients":[]}
            """;

        AdGuardStatistics legacy = AdGuardStatisticsParser.Parse(legacyStats, DateTime.UnixEpoch);
        Assert(legacy.TotalQueries == 12 && legacy.BlockedQueries == 3 &&
               legacy.QueryHistory.Count == 3 && legacy.HasCompatibleBlockedHistory &&
               legacy.TopClients.Single().Count == 12,
            "v0.107 statistics fixture parses");

        AdGuardStatistics stableV1 = AdGuardStatisticsParser.Parse(v1Stats, DateTime.UnixEpoch);
        Assert(stableV1.TotalQueries == 0 && stableV1.BlockedQueries == 0 &&
               stableV1.QueryHistory.Count == 2 && stableV1.HasCompatibleBlockedHistory,
            "v1.0 statistics fixture preserves genuine zeroes");

        AdGuardStatistics unavailable = AdGuardStatisticsParser.Parse("{", DateTime.UnixEpoch);
        Assert(unavailable.TotalQueries == -1 && unavailable.BlockedQueries == -1,
            "invalid statistics response remains unavailable rather than zero");

        var dashboard = new DashboardViewModel();
        dashboard.AdGuardAvailability = AdGuardAvailabilityState.Available;
        dashboard.AdGuardRunning = true;
        dashboard.AdGuardQueries = "12";
        dashboard.AdGuardBlocked = "3";
        dashboard.AdGuardBlockRate = "25.0%";
        dashboard.UpdateAdGuardStatistics(new AdGuardStatistics
        {
            TotalQueries = 12,
            BlockedQueries = 3,
            QueryHistory = new List<AdGuardTimePoint>()
        });
        dashboard.AdGuardAvailability = AdGuardAvailabilityState.Unavailable;
        Assert(dashboard.HasStaleAdGuardStatistics &&
               dashboard.AdGuardQueriesDisplay.Contains("12", StringComparison.Ordinal) &&
               dashboard.AdGuardQueriesDisplay.Contains("stale", StringComparison.OrdinalIgnoreCase) &&
               !string.IsNullOrWhiteSpace(dashboard.AdGuardStatisticsFreshnessDisplay),
            "temporary failure retains explicitly stale statistics");
        dashboard.ClearAdGuardStatistics();
        Assert(!dashboard.HasStaleAdGuardStatistics &&
               dashboard.AdGuardQueriesDisplay == RouterPilotStatusPresentation.NotAvailable,
            "clearing a router context cannot carry statistics to another router");
    }

    private static async Task VerifyRouterSessionCoordinationAsync()
    {
        using (var coordinator = new RouterSessionCoordinator())
        {
            int attempts = 0;
            var gate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            Task<string> first = coordinator.GetOrAcquireAsync(_ =>
            {
                attempts++;
                return gate.Task;
            }, CancellationToken.None);
            Task<string> second = coordinator.GetOrAcquireAsync(_ =>
            {
                attempts++;
                return gate.Task;
            }, CancellationToken.None);
            gate.SetResult("session-a");
            Assert(await first == "session-a" && await second == "session-a" && attempts == 1,
                "concurrent router authentication is single-flight");

            string reused = await coordinator.GetOrAcquireAsync(_ =>
            {
                attempts++;
                return Task.FromResult("unexpected");
            }, CancellationToken.None);
            Assert(reused == "session-a" && attempts == 1, "valid router session is reused");
        }

        using (var coordinator = new RouterSessionCoordinator())
        {
            int attempts = 0;
            Task<string> failed = coordinator.GetOrAcquireAsync(_ =>
            {
                attempts++;
                return Task.FromException<string>(new GLInetAuthenticationChallengeException());
            }, CancellationToken.None);
            await AssertThrowsAsync<GLInetAuthenticationChallengeException>(() => failed,
                "transient challenge rejection is surfaced once");
            string recovered = await coordinator.GetOrAcquireAsync(_ =>
            {
                attempts++;
                return Task.FromResult("session-b");
            }, CancellationToken.None);
            Assert(recovered == "session-b" && attempts == 2,
                "later bounded recovery can acquire a session after challenge rejection");
        }

        using (var coordinator = new RouterSessionCoordinator())
        {
            int attempts = 0;
            Task<string> rejected = coordinator.GetOrAcquireAsync(_ =>
            {
                attempts++;
                return Task.FromException<string>(new GLInetAuthenticationException());
            }, CancellationToken.None);
            await AssertThrowsAsync<GLInetAuthenticationException>(() => rejected,
                "confirmed credential rejection is surfaced");
            Assert(attempts == 1,
                "confirmed credential rejection does not trigger an automatic acquisition retry");
        }

        var cancelledCoordinator = new RouterSessionCoordinator();
        Task<string> pending = cancelledCoordinator.GetOrAcquireAsync(
            async token =>
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
                return "never";
            },
            CancellationToken.None);
        cancelledCoordinator.Dispose();
        await AssertThrowsAsync<OperationCanceledException>(() => pending,
            "router-context disposal cancels an obsolete authentication attempt");
    }
    static void Assert(bool condition, string name) { if (!condition) throw new InvalidOperationException($"Failed: {name}"); }
    static void AssertThrows<TException>(Action action, string name) where TException : Exception
    {
        try { action(); }
        catch (TException) { return; }
        throw new InvalidOperationException($"Failed: {name}");
    }

    static async Task AssertThrowsAsync<TException>(Func<Task> action, string name) where TException : Exception
    {
        try { await action(); }
        catch (TException) { return; }
        throw new InvalidOperationException($"Failed: {name}");
    }

    static async Task<int> RunLivePtyInputAsync()
    {
        SettingsService settings = new(null);
        var profiles = new RouterProfileService(settings);
        var activeRouter = new ActiveRouterContext(profiles);
        var factory = new MaintenanceInteractiveSessionFactory(
            settings,
            activeRouter,
            new SshConnectionFactory(),
            new SshHostKeyTrustService(settings));

        foreach (string response in new[] { "y", "N" })
        {
            await using IMaintenanceInteractiveSession session = factory.Create(MaintenanceInteractiveOperation.CreateDevelopmentProbe());
            var output = new StringBuilder();
            var outputLock = new object();
            var promptSeen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var finished = new TaskCompletionSource<MaintenanceInteractiveSessionStatus>(TaskCreationOptions.RunContinuationsAsynchronously);

            session.OutputReceived += (_, chunk) =>
            {
                lock (outputLock)
                {
                    output.Append(chunk);
                    if (output.ToString().Contains("Continue? [y/N]", StringComparison.Ordinal))
                        promptSeen.TrySetResult();
                }
            };
            session.StatusChanged += (_, status) =>
            {
                if (status.State is MaintenanceInteractiveSessionState.Completed or
                    MaintenanceInteractiveSessionState.Failed or
                    MaintenanceInteractiveSessionState.ConnectionLost or
                    MaintenanceInteractiveSessionState.OutcomeUnknown)
                    finished.TrySetResult(status);
            };

            await session.StartAsync();
            await promptSeen.Task.WaitAsync(TimeSpan.FromSeconds(15));
            await session.SendInputAsync(response);
            MaintenanceInteractiveSessionStatus result = await finished.Task.WaitAsync(TimeSpan.FromSeconds(15));
            string transcript;
            lock (outputLock) transcript = output.ToString();

            if (result.State != MaintenanceInteractiveSessionState.Completed ||
                !transcript.Contains($"ANSWER=<{response}>", StringComparison.Ordinal))
                throw new InvalidOperationException("Live Maintenance PTY input probe failed.");
        }

        Console.WriteLine("Maintenance interactive PTY input probe: PASS");
        return 0;
    }

    static async Task<int> RunLiveTailscaleVersionAsync()
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(45));
        SettingsService settings = new(null);
        var profiles = new RouterProfileService(settings);
        var activeRouter = new ActiveRouterContext(profiles);
        await using var provider = new RouterManagerProvider(
            settings,
            activeRouter,
            new SshHostKeyTrustService(settings),
            new RouterCertificateTrustService(settings),
            new AdGuardTransportSecurityService(),
            new SshConnectionFactory());
        var canonicalStatus = new TailscaleStatusService(provider, activeRouter);
        var maintenance = new TailscaleMaintenanceService(canonicalStatus);

        TailscaleStatus vpnStatus = await canonicalStatus.GetStatusAsync(timeout.Token);
        await maintenance.CheckAsync(timeout.Token);
        TailscaleMaintenanceSnapshot snapshot = maintenance.Current;

        if (!string.Equals(vpnStatus.Version, snapshot.InstalledVersion, StringComparison.Ordinal))
            throw new InvalidOperationException("Maintenance installed version did not match the canonical VPN status version.");
        if (!TailscaleMaintenanceService.Compare(snapshot.InstalledVersion, snapshot.LatestStableVersion, out _))
            throw new InvalidOperationException("The canonical installed version could not be compared with the official stable release.");

        Console.WriteLine($"VPN_INSTALLED={vpnStatus.Version}");
        Console.WriteLine($"MAINTENANCE_INSTALLED={snapshot.InstalledVersion}");
        Console.WriteLine($"LATEST_STABLE={snapshot.LatestStableVersion}");
        Console.WriteLine($"UPDATE_STATUS={snapshot.UpdateStatus}");
        Console.WriteLine("Tailscale version live validation: PASS");
        return 0;
    }

    static async Task<int> RunLiveMaintenanceUpdateStateAsync()
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(45));
        SettingsService settings = new(null);
        var profiles = new RouterProfileService(settings);
        var activeRouter = new ActiveRouterContext(profiles);
        await using var provider = new RouterManagerProvider(
            settings,
            activeRouter,
            new SshHostKeyTrustService(settings),
            new RouterCertificateTrustService(settings),
            new AdGuardTransportSecurityService(),
            new SshConnectionFactory());

        var adGuard = new AdGuardHomeMaintenanceService(provider);
        var tailscale = new TailscaleMaintenanceService(new TailscaleStatusService(provider, activeRouter));
        await adGuard.CheckAsync(timeout.Token);
        await tailscale.CheckAsync(timeout.Token);

        AdGuardHomeMaintenanceSnapshot adGuardSnapshot = adGuard.Current;
        TailscaleMaintenanceSnapshot tailscaleSnapshot = tailscale.Current;
        bool adGuardEnabled = AdGuardHomeMaintenanceService.CanLaunchUpdater(adGuardSnapshot.UpdateStatus, routerConnected: true, operationRunning: false);
        bool tailscaleEnabled = TailscaleMaintenanceService.CanLaunchUpdater(tailscaleSnapshot.UpdateStatus, routerConnected: true, operationRunning: false);
        if (adGuardEnabled != (adGuardSnapshot.UpdateStatus == AdGuardHomeUpdateStatus.UpdateAvailable) ||
            tailscaleEnabled != (tailscaleSnapshot.UpdateStatus == TailscaleUpdateStatus.UpdateAvailable))
            throw new InvalidOperationException("Maintenance update eligibility did not match the authoritative update state.");

        Console.WriteLine($"ADGUARD_INSTALLED={adGuardSnapshot.InstalledVersion ?? "N/A"}");
        Console.WriteLine($"ADGUARD_LATEST={adGuardSnapshot.LatestStableVersion ?? "N/A"}");
        Console.WriteLine($"ADGUARD_STATUS={adGuardSnapshot.UpdateStatus}; UPDATE_ENABLED={adGuardEnabled}");
        Console.WriteLine($"TAILSCALE_INSTALLED={tailscaleSnapshot.InstalledVersion ?? "N/A"}");
        Console.WriteLine($"TAILSCALE_LATEST={tailscaleSnapshot.LatestStableVersion ?? "N/A"}");
        Console.WriteLine($"TAILSCALE_STATUS={tailscaleSnapshot.UpdateStatus}; UPDATE_ENABLED={tailscaleEnabled}");
        Console.WriteLine("Maintenance update-state live validation: PASS");
        return 0;
    }

    static Task<int> RunWpfConsoleCloseProbeAsync(bool useLiveSession)
    {
        var result = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        Thread thread = new(() => RunWpfConsoleCloseProbe(useLiveSession, result));
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return result.Task;
    }

    static void RunWpfConsoleCloseProbe(bool useLiveSession, TaskCompletionSource<int> result)
    {
        Application? application = null;
        try
        {
            application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            Window owner = new() { Title = "RouterPilot maintenance probe", Width = 420, Height = 240 };
            owner.Show();

            IMaintenanceInteractiveSession session = useLiveSession
                ? CreateLiveSession()
                : new FakeMaintenanceInteractiveSession();
            var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var promptSeen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            session.OutputReceived += (_, output) =>
            {
                if (output.Contains("Continue? [y/N]", StringComparison.Ordinal))
                    promptSeen.TrySetResult();
            };
            session.StatusChanged += (_, status) =>
            {
                if (status.State is MaintenanceInteractiveSessionState.Completed or MaintenanceInteractiveSessionState.Failed)
                    completed.TrySetResult();
            };

            var console = new MaintenanceInteractiveSessionWindow(
                owner,
                "Maintenance probe router",
                session,
                new MaintenanceExternalLauncher(),
                _ => Task.CompletedTask);
            console.Closed += (_, _) =>
            {
                DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
                timer.Tick += (_, _) =>
                {
                    timer.Stop();
                    bool responsive = owner.IsVisible && owner.IsEnabled && application.Dispatcher.HasShutdownStarted == false;
                    owner.Title = "RouterPilot maintenance probe responsive";
                    if (responsive)
                        Console.WriteLine(useLiveSession ? "Live Maintenance WPF close probe: PASS" : "Fake Maintenance WPF close probe: PASS");
                    result.TrySetResult(responsive ? 0 : 1);
                    application.Shutdown();
                };
                timer.Start();
            };
            console.Show();

            _ = Task.Run(async () =>
            {
                try
                {
                    if (useLiveSession)
                    {
                        await promptSeen.Task.WaitAsync(TimeSpan.FromSeconds(15));
                        await session.SendInputAsync("y");
                    }

                    await completed.Task.WaitAsync(TimeSpan.FromSeconds(15));
                    await owner.Dispatcher.InvokeAsync(console.Close);
                }
                catch
                {
                    result.TrySetResult(1);
                    await owner.Dispatcher.InvokeAsync(application.Shutdown);
                }
            });

            application.Run();
        }
        catch
        {
            result.TrySetResult(1);
            application?.Shutdown();
        }
    }

    static IMaintenanceInteractiveSession CreateLiveSession()
    {
        SettingsService settings = new(null);
        var profiles = new RouterProfileService(settings);
        var activeRouter = new ActiveRouterContext(profiles);
        return new MaintenanceInteractiveSessionFactory(
            settings,
            activeRouter,
            new SshConnectionFactory(),
            new SshHostKeyTrustService(settings))
            .Create(MaintenanceInteractiveOperation.CreateDevelopmentProbe());
    }

    sealed class FakeMaintenanceInteractiveSession : IMaintenanceInteractiveSession
    {
        public event EventHandler<string>? OutputReceived;
        public event EventHandler<MaintenanceInteractiveSessionStatus>? StatusChanged;
        public MaintenanceInteractiveOperation Operation { get; } = MaintenanceInteractiveOperation.CreateDevelopmentProbe();
        public MaintenanceInteractiveSessionState State { get; private set; } = MaintenanceInteractiveSessionState.Created;
        public bool CanAcceptInput => State == MaintenanceInteractiveSessionState.Running;

        public async Task StartAsync(CancellationToken cancellationToken = default)
        {
            State = MaintenanceInteractiveSessionState.Running;
            StatusChanged?.Invoke(this, new(State, "Running harmless maintenance probe."));
            OutputReceived?.Invoke(this, "Continue? [y/N] ");
            await Task.Delay(50, cancellationToken);
            State = MaintenanceInteractiveSessionState.Completed;
            StatusChanged?.Invoke(this, new(State, "Maintenance command completed.", 0));
        }

        public Task SendInputAsync(string input, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task CancelAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() { State = MaintenanceInteractiveSessionState.Disposed; return ValueTask.CompletedTask; }
    }

    sealed class ManualTimeProvider(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan amount) => _now += amount;
    }

    sealed class TestActiveRouterContext(RouterProfile profile) : IActiveRouterContext
    {
        public RouterProfile CurrentProfile { get; private set; } = profile;
        public string CurrentProfileId => CurrentProfile.Id;
        public long Version { get; private set; }
        public bool TryGetCurrentProfileId(out string profileId) { profileId = CurrentProfile.Id; return true; }
        public void InvalidateSession() => Version++;
        public void SetProfile(RouterProfile profile) { CurrentProfile = profile; Version++; }
    }

    sealed class TestReleaseHandler(Func<int, CancellationToken, Task<HttpResponseMessage>> responder) : HttpMessageHandler
    {
        private int _callCount;
        public int CallCount => Volatile.Read(ref _callCount);
        public Func<int, CancellationToken, Task<HttpResponseMessage>> Responder { get; set; } = responder;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Responder(Interlocked.Increment(ref _callCount), cancellationToken);
    }

    sealed class AdGuardCredentialFixtureHandler(string acceptedUsername, string acceptedPassword) : HttpMessageHandler
    {
        private bool _authenticated;
        public int LoginRequests { get; private set; }
        public int StatusRequests { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Post && request.RequestUri?.AbsolutePath == "/control/login")
            {
                LoginRequests++;
                string body = await request.Content!.ReadAsStringAsync(cancellationToken);
                using JsonDocument payload = JsonDocument.Parse(body);
                _authenticated = payload.RootElement.GetProperty("name").GetString() == acceptedUsername &&
                                 payload.RootElement.GetProperty("password").GetString() == acceptedPassword;
                return new HttpResponseMessage(_authenticated ? System.Net.HttpStatusCode.OK : System.Net.HttpStatusCode.Unauthorized);
            }

            if (request.Method == HttpMethod.Get && request.RequestUri?.AbsolutePath == "/control/status")
            {
                StatusRequests++;
                return new HttpResponseMessage(_authenticated ? System.Net.HttpStatusCode.OK : System.Net.HttpStatusCode.Unauthorized)
                {
                    Content = new StringContent("{}", Encoding.UTF8, "application/json")
                };
            }

            return new HttpResponseMessage(System.Net.HttpStatusCode.NotFound);
        }
    }

    sealed class IndependentAdGuardHttpFixture(string acceptedUsername, string acceptedPassword) : IDisposable
    {
        private readonly HttpListener _listener = new();
        private readonly CancellationTokenSource _shutdown = new();
        private Task? _serverTask;
        private int _loginRequests;
        private int _statusRequests;
        private int _statisticsRequests;
        private int _queryLogRequests;
        private int _rejectedCredentials;
        private int _unprotectedRequests;
        private int _port;

        public int Port => _port;
        public Uri BaseUri => new($"http://127.0.0.1:{_port}/");
        public int LoginRequests => Volatile.Read(ref _loginRequests);
        public int StatusRequests => Volatile.Read(ref _statusRequests);
        public int StatisticsRequests => Volatile.Read(ref _statisticsRequests);
        public int QueryLogRequests => Volatile.Read(ref _queryLogRequests);
        public int RejectedCredentials => Volatile.Read(ref _rejectedCredentials);
        public int UnprotectedRequests => Volatile.Read(ref _unprotectedRequests);

        public void Start()
        {
            using var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            _port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            _listener.Prefixes.Add(BaseUri.ToString());
            _listener.Start();
            _serverTask = RunAsync();
        }

        private async Task RunAsync()
        {
            try
            {
                while (!_shutdown.IsCancellationRequested)
                {
                    HttpListenerContext context = await _listener.GetContextAsync().ConfigureAwait(false);
                    _ = RespondAsync(context);
                }
            }
            catch (HttpListenerException) when (_shutdown.IsCancellationRequested) { }
            catch (ObjectDisposedException) when (_shutdown.IsCancellationRequested) { }
        }

        private async Task RespondAsync(HttpListenerContext context)
        {
            HttpListenerRequest request = context.Request;
            HttpListenerResponse response = context.Response;
            response.KeepAlive = false;
            string body = string.Empty;
            if (request.HasEntityBody)
            {
                using var reader = new StreamReader(request.InputStream, request.ContentEncoding);
                body = await reader.ReadToEndAsync().ConfigureAwait(false);
            }

            string path = request.Url?.AbsolutePath ?? string.Empty;
            string responseBody = "{}";
            bool allowed = false;
            if (path == "/control/login" && request.HttpMethod == "POST")
            {
                Interlocked.Increment(ref _loginRequests);
                using JsonDocument json = JsonDocument.Parse(body);
                allowed = json.RootElement.GetProperty("name").GetString() == acceptedUsername &&
                          json.RootElement.GetProperty("password").GetString() == acceptedPassword;
                if (allowed)
                    response.AppendHeader("Set-Cookie", "session=synthetic-adguard-session; Path=/");
                else
                    Interlocked.Increment(ref _rejectedCredentials);
            }
            else
            {
                allowed = request.Cookies["session"]?.Value == "synthetic-adguard-session";
                if (!allowed)
                    Interlocked.Increment(ref _unprotectedRequests);
                if (path == "/control/status")
                    Interlocked.Increment(ref _statusRequests);
                else if (path == "/control/stats")
                {
                    Interlocked.Increment(ref _statisticsRequests);
                    responseBody = """{"time_units":"hours","num_dns_queries":17,"num_blocked_filtering":4,"avg_processing_time":0.003,"dns_queries":[8,9],"blocked_filtering":[1,3],"top_clients":[{"192.0.2.9":17}],"top_queried_domains":[],"top_blocked_domains":[]}""";
                }
                else if (path == "/control/querylog")
                {
                    Interlocked.Increment(ref _queryLogRequests);
                    responseBody = """{"data":[{"time":"2026-01-01T00:00:00Z","client":"192.0.2.9","question":{"name":"synthetic.example.","type":"A"},"reason":"NotFiltered"}]}""";
                }
                else
                {
                    response.StatusCode = (int)HttpStatusCode.NotFound;
                    response.Close();
                    return;
                }
            }

            response.StatusCode = allowed ? (int)HttpStatusCode.OK : (int)HttpStatusCode.Unauthorized;
            byte[] payload = Encoding.UTF8.GetBytes(responseBody);
            response.ContentType = "application/json";
            response.ContentLength64 = payload.Length;
            await response.OutputStream.WriteAsync(payload).ConfigureAwait(false);
            response.Close();
        }

        public void Dispose()
        {
            _shutdown.Cancel();
            _listener.Close();
            try { _serverTask?.GetAwaiter().GetResult(); } catch (HttpListenerException) { }
            _shutdown.Dispose();
        }
    }
}
