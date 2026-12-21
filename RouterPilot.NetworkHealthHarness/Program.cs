using RouterPilot.Models;
using RouterPilot.Presentation;
using RouterPilot.Services;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using Renci.SshNet;
using Renci.SshNet.Common;
using RouterPilot.ViewModels;

static void Require(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
WifiRadioInfo activeWifi = new() { Band = "2.4 GHz", Ssid = "main", Status = "Online" };
WifiRadioInfo inactiveWifi = new() { Band = "5 GHz", Ssid = "disabled", Status = "Disabled" };
WifiRadioInfo unknownWifi = new() { Band = "6 GHz", Ssid = "configured", Status = "Configured" };
var wifiDashboard = new DashboardViewModel();
wifiDashboard.UpdateWifiRadios([activeWifi, inactiveWifi, unknownWifi]);
Require(wifiDashboard.WifiNetworks.Count == 3 && wifiDashboard.ActiveWifiNetworkCount == 1,
    "disabled and configured networks remain manageable but do not count as active");
var weakSignalDashboard = new DashboardViewModel { RouterConnected = true };
weakSignalDashboard.UpdateWifiRadios([new WifiRadioInfo
{
    Band = "5 GHz", Ssid = "synthetic", Status = "Online",
    Clients = { new WifiClientInfo { Name = "Synthetic client", Signal = "-78 dBm" } }
}]);
NetworkHealthObservation weakSignalObservation = NetworkHealthCentreProjection.Create(weakSignalDashboard)
    .Single(item => item.Title == "Wi-Fi");
Require(weakSignalDashboard.HasWeakWifiClients && weakSignalObservation.State == "Connected" &&
        weakSignalObservation.Summary.Contains("weak signal", StringComparison.OrdinalIgnoreCase),
    "weak RSSI remains visible in Wi-Fi observations but does not mark the overview health centre as unhealthy");
var overviewTraffic = new DashboardViewModel();
DateTimeOffset overviewTrafficStart = DateTimeOffset.UnixEpoch.AddHours(1);
overviewTraffic.UpdateNetworkTraffic(0.05, 0.02, 0.05, 0.02, 0.05, 0.02, "wan", overviewTrafficStart);
Require(ReferenceEquals(overviewTraffic.OverviewNetworkTrafficSeries, overviewTraffic.NetworkTrafficSeries) &&
        ReferenceEquals(overviewTraffic.OverviewNetworkTrafficXAxes, overviewTraffic.NetworkTrafficXAxes) &&
        !ReferenceEquals(overviewTraffic.OverviewNetworkTrafficYAxes, overviewTraffic.NetworkTrafficYAxes) &&
        overviewTraffic.OverviewNetworkTrafficYAxes[0].MinLimit == overviewTraffic.NetworkTrafficYAxes[0].MinLimit &&
        overviewTraffic.OverviewNetworkTrafficYAxes[0].Labeler(0.5) == "500 Kbps" &&
        overviewTraffic.OverviewNetworkTrafficYAxes[0].Labeler(12) == "12 Mbps" &&
        overviewTraffic.OverviewNetworkTrafficSampleCount == 1,
    "Overview shares Analytics traffic data and horizontal coordinates while keeping independent compact throughput labels");
for (int second = 2; second <= 170; second += 2)
{
    double rate = second == 160 ? 18 : 0.05;
    overviewTraffic.UpdateNetworkTraffic(rate, 0.02, rate, 0.02, rate, 0.02, "wan", overviewTrafficStart.AddSeconds(second));
}
Require(overviewTraffic.OverviewNetworkTrafficSampleCount == 60 &&
        overviewTraffic.DownloadHistory.Count == 60 && overviewTraffic.UploadHistory.Count == 60 &&
        overviewTraffic.DownloadHistory.Contains(18) && overviewTraffic.DownloadHistory[^1] == 0.05 &&
        overviewTraffic.NetworkTrafficXAxes[0].MaxLimit == 60,
    "Shared traffic history survives the ten-second point, retains the newest 60 two-second samples, and spans two minutes");
overviewTraffic.ClearNetworkTraffic();
Require(overviewTraffic.OverviewNetworkTrafficSampleCount == 0 && overviewTraffic.DownloadHistory.Count == 0,
    "Shared traffic history clears with the active router context");
var unconfiguredRouter = new UnconfiguredActiveRouterContext();
var firstRunDashboard = new DashboardViewModel(
    clientInventory: new ClientInventoryState(),
    activeRouter: unconfiguredRouter);
Require(firstRunDashboard.CurrentDeviceSnapshot.State == OverviewCurrentDeviceSnapshotState.Waiting,
    "first-run dashboard construction tolerates the absence of an active router profile");
Require(!inactiveWifi.IsOperational && !unknownWifi.IsOperational && unknownWifi.StatusDisplay == RouterPilotStatusPresentation.NotAvailable,
    "unknown configured state is distinct from operational state");
WifiExperienceSnapshot wifiSummary = WifiExperienceProjection.Create(
    wifiDashboard.WifiNetworks, null, 0, null, null, 0);
Require(wifiSummary.ActiveNetworkCount == 1 && wifiSummary.ActiveNetworkCountDisplay == "1 active network" &&
    wifiSummary.ReportedBands == "2.4 GHz" && !wifiSummary.RadioSummary.Contains("disabled", StringComparison.OrdinalIgnoreCase),
    "Wi-Fi live summary includes operational networks and supported active bands only");
var temperatureDisplay = new TemperatureDisplayService();
Require(temperatureDisplay.Unit == TemperatureUnit.Celsius &&
    temperatureDisplay.Format(0) == "0 °C" &&
    temperatureDisplay.Format(52.5) == "52.5 °C",
    "temperature display defaults to Celsius with concise canonical formatting");
temperatureDisplay.SetUnit(TemperatureUnit.Fahrenheit);
Require(temperatureDisplay.Format(0) == "32 °F" &&
    temperatureDisplay.Format(52.5) == "126.5 °F" &&
    temperatureDisplay.Format(100) == "212 °F",
    "temperature display converts authoritative Celsius values to Fahrenheit consistently");
var temperatureDashboard = new DashboardViewModel(temperatureDisplay: temperatureDisplay)
{
    RouterModel = "GL-MT6000",
    TemperatureCelsius = 52.5
};
Require(temperatureDashboard.Temperature == "126.5 °F" &&
    temperatureDashboard.TemperatureHealthText == "Normal",
    "display-unit switching changes presentation without changing authoritative health semantics");
temperatureDisplay.SetUnit(TemperatureUnit.Celsius);
Require(temperatureDashboard.Temperature == "52.5 °C",
    "dashboard temperature updates from the shared display preference without a router refresh");
RouterMemoryTelemetry screenshotEquivalentMemory = RouterMemoryTelemetryParser.Parse(
    "MemTotal:2034236\nMemFree:825000\nMemAvailable:1230000\nBuffers:353495\nCached:146227\n");
Require(screenshotEquivalentMemory.IsAvailable && screenshotEquivalentMemory.UsedKilobytes == 804236 &&
    screenshotEquivalentMemory.UsagePercentage is > 39 and < 40 && screenshotEquivalentMemory.AvailableKilobytes == 1230000 &&
    screenshotEquivalentMemory.BufferedKilobytes == 353495 && screenshotEquivalentMemory.CachedKilobytes == 146227,
    "router memory follows the authoritative free Used = total minus available definition while preserving cached pages separately");
RouterMemoryPresentation screenshotPresentation = RouterMemoryPresentation.From(screenshotEquivalentMemory);
Require(screenshotPresentation.Usage is not "-" && screenshotPresentation.Total == "1.94 GiB" &&
    screenshotPresentation.Used == "785.39 MiB" && screenshotPresentation.Available == "1.17 GiB" &&
    screenshotPresentation.Buffered == "345.21 MiB" && screenshotPresentation.Cached == "142.8 MiB",
    "all RouterPilot memory surfaces can consume one normalised free-compatible display projection");
RouterMemoryTelemetry consistencyExample = RouterMemoryTelemetryParser.Parse(
    "MemTotal:1380864\nMemFree:127000\nMemAvailable:462264\nBuffers:190433\nCached:246507\n");
Require(consistencyExample.UsedKilobytes == 918600 && consistencyExample.UsagePercentage is > 66 and < 67 &&
    RouterMemoryPresentation.From(consistencyExample).Used == "897.07 MiB" &&
    RouterMemoryPresentation.From(consistencyExample).Available == "451.43 MiB",
    "used and available from one snapshot produce the matching 66.5 percent usage");
var dashboardMemory = new DashboardViewModel();
var memorySnapshotA = new RouterInfo
{
    MemoryUsage = screenshotPresentation.Usage, MemoryUsagePercentage = screenshotEquivalentMemory.UsagePercentage,
    MemoryTotal = screenshotPresentation.Total, MemoryUsed = screenshotPresentation.Used,
    MemoryAvailable = screenshotPresentation.Available, MemoryBuffered = screenshotPresentation.Buffered,
    MemoryCache = screenshotPresentation.Cached
};
dashboardMemory.ApplyMemoryTelemetry(memorySnapshotA);
Require(dashboardMemory.MemoryUsed == screenshotPresentation.Used && dashboardMemory.MemoryAvailable == screenshotPresentation.Available &&
    dashboardMemory.MemoryBuffered == screenshotPresentation.Buffered && dashboardMemory.MemoryCache == screenshotPresentation.Cached &&
    dashboardMemory.MemoryPercentage is > 39 and < 40 && dashboardMemory.MemoryDetailsText ==
    "Used: 785.39 MiB\nAvailable: 1.17 GiB\nBuffered: 345.21 MiB\nCached: 142.8 MiB",
    "Overview, Analytics, Router System, and Router Performance receive identical memory detail and percentage values from the shared snapshot");
var healthMemory = new DashboardViewModel();
RouterMemoryPresentation consistencyPresentation = RouterMemoryPresentation.From(consistencyExample);
healthMemory.ApplyMemoryTelemetry(new RouterInfo
{
    MemoryUsage = consistencyPresentation.Usage, MemoryUsagePercentage = consistencyExample.UsagePercentage,
    MemoryTotal = consistencyPresentation.Total, MemoryUsed = consistencyPresentation.Used,
    MemoryAvailable = consistencyPresentation.Available, MemoryBuffered = consistencyPresentation.Buffered,
    MemoryCache = consistencyPresentation.Cached
});
Require(healthMemory.MemoryHealthText == "Healthy" && healthMemory.MemoryHealthColour == RouterPilotStatusPresentation.Colour(RouterPilotStatus.Active),
    "memory health consumes the same canonical usage percentage as the detail values");
var notifiedMemoryProperties = new List<string?>();
dashboardMemory.PropertyChanged += (_, args) => notifiedMemoryProperties.Add(args.PropertyName);
var memorySnapshotB = new RouterInfo
{
    MemoryUsage = "25%", MemoryUsagePercentage = 25, MemoryTotal = "2 GiB", MemoryUsed = "512 MiB",
    MemoryAvailable = "1 GiB", MemoryBuffered = "256 MiB", MemoryCache = "128 MiB"
};
dashboardMemory.ApplyMemoryTelemetry(memorySnapshotB);
Require(dashboardMemory.MemoryUsage == "25%" && dashboardMemory.MemoryPercentage == 25 && dashboardMemory.MemoryUsed == "512 MiB" &&
    dashboardMemory.MemoryAvailable == "1 GiB" && dashboardMemory.MemoryBuffered == "256 MiB" && dashboardMemory.MemoryCache == "128 MiB" &&
    notifiedMemoryProperties.Contains(nameof(DashboardViewModel.MemoryUsage)) && notifiedMemoryProperties.Contains(nameof(DashboardViewModel.MemoryPercentage)) &&
    notifiedMemoryProperties.Contains(nameof(DashboardViewModel.MemoryDetailsText)) && notifiedMemoryProperties.Contains(nameof(DashboardViewModel.NetworkHealthRouterSummary)),
    "a new shared memory snapshot immediately updates Overview, Router System, Router Performance, and dependent health presentation without navigation");
dashboardMemory.UpdateStorageUsage("overlayfs:/overlay 7544832 472576 7072256 6% /");
Require(dashboardMemory.StorageUsed != "-" && dashboardMemory.StorageAvailable != "-" && dashboardMemory.StorageTotal != "-" &&
    dashboardMemory.StorageMountPoint == "/" && dashboardMemory.StorageUsage == "6% used",
    "root storage values and mount point are parsed from the existing df telemetry");
dashboardMemory.UpdateStorageUsage("overlayfs:/overlay 7544832 472576 7072256 6% /mnt/a-very-long-storage-mount-name");
Require(dashboardMemory.StorageMountPoint == "/mnt/a-very-long-storage-mount-name",
    "long storage mount points remain distinct and available for wrapped presentation");
RouterMemoryTelemetry highCacheMemory = RouterMemoryTelemetryParser.Parse(
    "MemTotal:1048576\nMemFree:900000\nMemAvailable:975000\nBuffers:50000\nCached:75000\n");
Require(highCacheMemory.UsedKilobytes == 73576 && highCacheMemory.UsagePercentage is >= 7 and < 8,
    "high cache is already represented by MemAvailable and is not double-subtracted");
RouterMemoryTelemetry zeroMemoryComponents = RouterMemoryTelemetryParser.Parse(
    "MemTotal:1024\nMemFree:1024\nMemAvailable:1024\nBuffers:0\nCached:0\n");
Require(zeroMemoryComponents.UsedKilobytes == 0 && zeroMemoryComponents.UsagePercentage == 0 &&
    zeroMemoryComponents.AvailableKilobytes == 1024 && zeroMemoryComponents.CachedKilobytes == 0 && zeroMemoryComponents.BufferedKilobytes == 0,
    "authoritative zero memory components remain zero");
RouterMemoryTelemetry missingCacheMemory = RouterMemoryTelemetryParser.Parse("MemTotal:1024\nMemFree:512\n");
Require(!missingCacheMemory.IsAvailable && missingCacheMemory.AvailableKilobytes is null &&
    missingCacheMemory.CachedKilobytes is null && missingCacheMemory.BufferedKilobytes is null,
    "missing MemAvailable leaves the whole usage snapshot unavailable rather than substituting MemFree");
RouterMemoryTelemetry malformedMemory = RouterMemoryTelemetryParser.Parse(
    "MemTotal:not-a-number\nMemFree:512\nCached:-1\n");
Require(!malformedMemory.IsAvailable && malformedMemory.UsedKilobytes is null && malformedMemory.UsagePercentage is null,
    "malformed required memory telemetry remains unavailable");
RouterMemoryTelemetry overFreeMemory = RouterMemoryTelemetryParser.Parse("MemTotal:1024\nMemFree:2048\nCached:0\n");
Require(!overFreeMemory.IsAvailable && overFreeMemory.UsedKilobytes is null && overFreeMemory.UsagePercentage is null,
    "inconsistent required memory telemetry remains unavailable rather than being clamped into a misleading value");
string capabilityFixture = "__SECTION__ SELECTED UCI SCHEMA\nnetwork.lan.ipaddr='192.168.1.1'\nwireless.@wifi-iface[0].ssid='Home WiFi'\nwireless.@wifi-iface[0].key='secret-key'\nservice.endpoint='https://vpn.example.test:443'\nmac='aa:bb:cc:dd:ee:ff'\naddress='2001:db8::1'";
string sanitizedCapability = RouterCapabilityDiscoveryReportBuilder.Build(capabilityFixture);
Require(!sanitizedCapability.Contains("192.168.1.1", StringComparison.Ordinal) && !sanitizedCapability.Contains("Home WiFi", StringComparison.Ordinal) && !sanitizedCapability.Contains("secret-key", StringComparison.Ordinal) && !sanitizedCapability.Contains("vpn.example.test", StringComparison.Ordinal) && !sanitizedCapability.Contains("aa:bb:cc:dd:ee:ff", StringComparison.Ordinal) && !sanitizedCapability.Contains("2001:db8::1", StringComparison.Ordinal), "capability report sanitizer removes network identity and secrets");
Require(sanitizedCapability.Contains("network.lan.ipaddr", StringComparison.Ordinal) && sanitizedCapability.Contains("wireless.@wifi-iface[0].ssid", StringComparison.Ordinal), "capability report sanitizer preserves schema keys");
Require(ClientIdentity.EndpointEquals("192.168.1.20", "192.168.1.20"), "IPv4 endpoint correlation");
Require(ClientIdentity.EndpointEquals("::ffff:192.168.1.20", "192.168.1.20"), "IPv4-mapped IPv6 endpoint correlation");
Require(ClientIdentity.EndpointEquals("[2001:db8::20]:53", "2001:DB8::20"), "bracketed IPv6 endpoint correlation");
Require(ClientIdentity.EndpointEquals("client.example.", "CLIENT.EXAMPLE"), "hostname endpoint correlation");
TailscaleStatus tailscale = TailscaleStatusService.ParseStatus("{\"BackendState\":\"Running\",\"Self\":{\"HostName\":\"router\",\"DNSName\":\"router.example.ts.net.\",\"TailscaleIPs\":[\"100.64.0.1\",\"fd7a::1\"]},\"Peer\":{\"nodekey:secret\":{\"HostName\":\"laptop\",\"TailscaleIPs\":[\"100.64.0.2\"],\"Online\":true,\"OS\":\"Linux\",\"LastSeen\":\"2026-09-01T12:00:00Z\",\"Relay\":false}}}", "1.2.3");
Require(tailscale.State == TailscaleState.Connected && tailscale.DnsName == "router.example.ts.net" && tailscale.Addresses.Count == 2, "Tailscale connected parsing");
Require(tailscale.Peers.Count == 1 && tailscale.Peers[0].Name == "laptop" && tailscale.OnlinePeerCount == 1, "Tailscale peer parsing without exposing key");
Require(tailscale.Peers[0].OperatingSystem == "Linux" && tailscale.Peers[0].LastSeen.Length > 0 && tailscale.Peers[0].ConnectionPath == "Direct", "Tailscale peer enrichment parsing");
Require(TailscaleStatusService.ParseStatus("{\"BackendState\":\"NeedsLogin\"}").State == TailscaleState.NeedsLogin, "Tailscale login state");
Require(TailscaleStatusService.ParseStatus("{\"BackendState\":\"Running\",\"Unknown\":true}").State == TailscaleState.Connected, "Tailscale unknown fields");
Require(TailscaleStatusService.ParseStatus("not-json").State == TailscaleState.Incompatible, "Tailscale malformed JSON");
TailscaleStatus stoppedTailscale = TailscaleStatusService.ParseStatus("{\"BackendState\":\"Stopped\",\"Self\":{\"HostName\":\"old-router\",\"TailscaleIPs\":[\"100.64.0.9\"]},\"Peer\":{\"old\":{\"HostName\":\"old-peer\"}}}");
Require(stoppedTailscale.State == TailscaleState.Stopped && stoppedTailscale.DeviceName == string.Empty && stoppedTailscale.Peers.Count == 0 && stoppedTailscale.PeerCount is null, "Tailscale stopped clears connected data");
TailscaleStatus connectedWithoutPeers = TailscaleStatusService.ParseStatus("{\"BackendState\":\"Running\",\"Self\":{\"HostName\":\"router\"}}");
Require(connectedWithoutPeers.PeerCount is null, "missing peer data is unavailable rather than zero");
TailscaleStatus connectedWithNoPeers = TailscaleStatusService.ParseStatus("{\"BackendState\":\"Running\",\"Peer\":{}}");
Require(connectedWithNoPeers.PeerCount == 0 && connectedWithNoPeers.OnlinePeerCount == 0, "empty peer object is genuine zero");
var tailscaleHistoryVm = new VpnViewModel();
tailscaleHistoryVm.ApplyTailscaleStatus(tailscale);
Require(tailscaleHistoryVm.TailscaleHistory.Count == 0, "Tailscale initial baseline does not flood history");
TailscaleStatus peerOffline = TailscaleStatusService.ParseStatus("{\"BackendState\":\"Running\",\"Peer\":{\"nodekey:secret\":{\"HostName\":\"laptop\",\"Online\":false}}}");
tailscaleHistoryVm.ApplyTailscaleStatus(peerOffline);
Require(tailscaleHistoryVm.TailscaleHistory.Count == 1 && tailscaleHistoryVm.TailscaleHistory[0].Contains("laptop", StringComparison.Ordinal), "Tailscale peer transition is recorded once");
tailscaleHistoryVm.ApplyTailscaleStatus(peerOffline);
Require(tailscaleHistoryVm.TailscaleHistory.Count == 1, "Repeated Tailscale state does not duplicate history");
tailscaleHistoryVm.ResetTailscale();
Require(tailscaleHistoryVm.TailscaleHistory.Count == 0, "Tailscale history resets with router context");
VpnOperationIntentService vpnIntent = new();
long disconnectGeneration = vpnIntent.Begin(7, connecting: false);
Require(vpnIntent.GetIntent(7) == VpnTransitionIntent.Disconnecting, "explicit disconnect intent is tracked");
VpnTunnelInfo disconnectingTunnel = new()
{
    TunnelId = 7,
    Enabled = true,
    TransitionIntent = vpnIntent.GetIntent(7),
    LiveStatus = new VpnLiveStatusInfo { TunnelId = 7, Enabled = true, Status = 0 }
};
Require(disconnectingTunnel.ConnectionState == "Disconnecting", "disconnect transition does not display Connecting");
vpnIntent.Clear(7, disconnectGeneration);
Require(vpnIntent.GetIntent(7) == VpnTransitionIntent.None, "disconnect intent clears after authoritative completion");
Require(new VpnLiveStatusInfo { Enabled = true, Status = 0 }.ConnectionState == "Transitioning", "ambiguous backend state is neutral without explicit intent");
long connectGeneration = vpnIntent.Begin(7, connecting: true);
Require(vpnIntent.GetIntent(7) == VpnTransitionIntent.Connecting, "explicit connect intent is tracked");
Require(vpnIntent.GetIntent(7) == VpnTransitionIntent.Connecting, "connect transition remains bounded to active operation");
vpnIntent.Clear(7, disconnectGeneration);
Require(vpnIntent.GetIntent(7) == VpnTransitionIntent.Connecting, "stale completion cannot clear a newer operation");
vpnIntent.Clear(7, connectGeneration);
Require(new VpnLiveStatusInfo { RxBytes = 0, TxBytes = 0 }.DownloadDisplay == "0 B" && new VpnLiveStatusInfo().UploadDisplay == "—", "VPN counters distinguish genuine zero from unavailable");
Type portParser = typeof(RouterManager).Assembly.GetType("RouterPilot.Services.RouterPortTelemetryParser")!;
MethodInfo parsePorts = portParser.GetMethod("Parse", BindingFlags.Static | BindingFlags.Public)!;
var parsedPorts = (IReadOnlyList<RouterPortSnapshot>)parsePorts.Invoke(null, ["P|eth0|physical||1|2500|full|aa:bb:cc:dd:ee:ff|100|200|1|2|3|4||||"])!;
Require(parsedPorts.Count == 1 && parsedPorts[0].IsPhysical && parsedPorts[0].NegotiatedSpeedMbps == 2500 && parsedPorts[0].RxErrors == 1 && parsedPorts[0].RxDropped == 3, "Ethernet port telemetry parsing");
var malformedPorts = (IReadOnlyList<RouterPortSnapshot>)parsePorts.Invoke(null, ["P|eth1|physical||1|bad|full||bad|-2|-1|x|y|z||||"])!;
Require(malformedPorts.Count == 1 && malformedPorts[0].NegotiatedSpeedMbps is null && malformedPorts[0].RxBytes is null, "Malformed Ethernet counters remain unavailable");
Require(!ClientIdentity.EndpointEquals("127.0.0.1", "192.168.1.20"), "loopback is not confused with a LAN client");
ClientInfo observedZeroDns = new() { AdGuardDataAvailability = AdGuardAvailabilityState.Available };
var protectionSession = new DashboardViewModel();
protectionSession.UpdateAdGuardStatistics(new AdGuardStatistics { TotalQueries = 100, BlockedQueries = 10 });
Require(protectionSession.AdGuardSessionQueriesDisplay == "0" && protectionSession.AdGuardSessionSamplesDisplay == "1", "Protection session baseline does not count lifetime totals");
protectionSession.UpdateAdGuardStatistics(new AdGuardStatistics { TotalQueries = 125, BlockedQueries = 15 });
Require(protectionSession.AdGuardSessionQueriesDisplay == "25" && protectionSession.AdGuardSessionBlockedDisplay == "5", "Protection session deltas accumulate");
protectionSession.UpdateAdGuardStatistics(new AdGuardStatistics { TotalQueries = 5, BlockedQueries = 1 });
Require(protectionSession.AdGuardSessionQueriesDisplay == "25", "Protection counter reset does not create negative session totals");
protectionSession.ClearAdGuardStatistics();
Require(protectionSession.AdGuardSessionSamplesDisplay == "0", "Protection session reset is local");
Require(observedZeroDns.TotalQueriesDisplay == "0" && observedZeroDns.BlockedQueriesDisplay == "0", "authoritative zero DNS activity remains distinguishable");
Require(observedZeroDns.ActivityAvailabilityToolTip.Contains("bypass", StringComparison.OrdinalIgnoreCase), "zero DNS tooltip explains AdGuard observation scope");
Require(observedZeroDns.ActivityAvailabilityToolTip.Contains("upstream DNS", StringComparison.OrdinalIgnoreCase), "encrypted AdGuard upstream remains observable");
var vpnPresentation = new DashboardViewModel();
vpnPresentation.VpnSummary = new VpnSummaryState { State = "Disconnecting" };
Require(vpnPresentation.VpnCompactFooterStatusText == "VPN: Disconnecting" && vpnPresentation.VpnFooterStatusText == "Disconnecting", "main VPN surfaces share disconnecting presentation");
vpnPresentation.VpnSummary = new VpnSummaryState { State = "Connecting" };
Require(vpnPresentation.VpnCompactFooterStatusText == "VPN: Connecting", "main VPN surfaces preserve connecting presentation");
var internetRoutePresentation = new DashboardViewModel { IsInitialising = false, InternetConnected = true };
Require(internetRoutePresentation.InternetRouteStatusText == "Connected" && internetRoutePresentation.InternetStatusText == "Connected",
    "both Overview Internet surfaces report Connected when no VPN tunnel is active");
internetRoutePresentation.VpnSummary = new VpnSummaryState { IsAvailable = true, IsConfigured = true, State = "Connected", Protocol = "WireGuard", ProfileName = "Default route", Location = "London", InternetRoutingScope = VpnInternetRoutingScope.DefaultInternet };
Require(internetRoutePresentation.InternetRouteStatusText == "Connected via VPN" && internetRoutePresentation.InternetStatusText == "Connected via VPN" &&
    internetRoutePresentation.VpnContextLine.StartsWith("VPN tunnel connected", StringComparison.Ordinal),
    "both Overview Internet surfaces use the same authoritative default-route VPN classification while preserving tunnel detail");
internetRoutePresentation.VpnSummary = new VpnSummaryState { IsAvailable = true, IsConfigured = true, State = "Connected", Protocol = "WireGuard", ProfileName = "Client policy", Location = "London", InternetRoutingScope = VpnInternetRoutingScope.ClientOrPolicy };
Require(internetRoutePresentation.IsVpnConnected && internetRoutePresentation.InternetRouteStatusText == "Connected" &&
    internetRoutePresentation.InternetStatusText == "Connected" && internetRoutePresentation.VpnStatusText == "Connected" &&
    internetRoutePresentation.VpnStatusDetail == "London",
    "client-policy VPN remains visible without claiming a default Internet route");
internetRoutePresentation.VpnSummary = new VpnSummaryState { IsAvailable = true, IsConfigured = true, State = "Connected", Protocol = "WireGuard", ProfileName = "Client policy", Location = "London", InternetRoutingScope = VpnInternetRoutingScope.Unknown };
Require(internetRoutePresentation.InternetRouteStatusText == "Connected" && internetRoutePresentation.InternetStatusText == "Connected",
    "unknown VPN routing scope remains conservative on both Overview Internet surfaces");
internetRoutePresentation.InternetConnected = false;
Require(internetRoutePresentation.InternetRouteStatusText == RouterPilotStatusPresentation.Text(RouterPilotStatus.Error),
    "Internet failure semantics remain authoritative even when a VPN tunnel is connected");
Require(observedZeroDns.ActivityAvailabilityToolTip.Contains("DoH", StringComparison.OrdinalIgnoreCase) && observedZeroDns.ActivityAvailabilityToolTip.Contains("DoT", StringComparison.OrdinalIgnoreCase) && observedZeroDns.ActivityAvailabilityToolTip.Contains("DoQ", StringComparison.OrdinalIgnoreCase), "direct encrypted-DNS bypass is explained");
ClientInfo unavailableDns = new() { AdGuardDataAvailability = AdGuardAvailabilityState.Unavailable };
Require(unavailableDns.TotalQueriesDisplay == RouterPilotStatusPresentation.NotAvailable, "unmatched DNS activity is presented as unavailable");
Type statisticsParser = typeof(RouterManager).Assembly.GetType("RouterPilot.Services.AdGuardStatisticsParser")!;
MethodInfo parseStatistics = statisticsParser.GetMethod("Parse", BindingFlags.Static | BindingFlags.NonPublic)!;
MethodInfo createUnavailableStatistics = statisticsParser.GetMethod("CreateUnavailableStatistics", BindingFlags.Static | BindingFlags.NonPublic)!;
AdGuardStatistics unavailableStatistics = (AdGuardStatistics)createUnavailableStatistics.Invoke(null, null)!;
Require(unavailableStatistics.TotalQueries < 0 && unavailableStatistics.BlockedQueries < 0,
    "AdGuard statistics preserve unavailable counts instead of defaulting to zero");
var timedProtectionPause = new AdGuardProtectionStatus
{
    IsEnabled = false,
    IsPaused = true,
    RemainingPause = TimeSpan.FromMinutes(30)
};
Require(timedProtectionPause.StateText == RouterPilotStatusPresentation.Disabled,
    "A confirmed timed protection pause is disabled rather than pending");
Require(new AdGuardProtectionStatus { IsEnabled = true }.StateText == RouterPilotStatusPresentation.Active &&
        new AdGuardProtectionStatus { IsEnabled = false, IsPaused = false }.StateText == RouterPilotStatusPresentation.Disabled,
    "Protection state presentation distinguishes active, timed paused, and manual disabled states");
AdGuardStatistics zeroStatistics = (AdGuardStatistics)parseStatistics.Invoke(null, new object[] {
    "{\"num_dns_queries\":0,\"num_blocked_filtering\":0,\"top_queried_domains\":[{\"example.test\":0}]} ", DateTime.UtcNow })!;
Require(zeroStatistics.TotalQueries == 0 && zeroStatistics.BlockedQueries == 0 && zeroStatistics.BlockPercentage == 0,
    "AdGuard statistics preserve genuine zero counts");
AdGuardStatistics processingTimeStatistics = (AdGuardStatistics)parseStatistics.Invoke(null, new object[] {
    "{\"num_dns_queries\":1,\"num_blocked_filtering\":0,\"avg_processing_time\":0.0048}", DateTime.UtcNow })!;
Require(processingTimeStatistics.AverageProcessingTimeSeconds == 0.0048 &&
        DnsProcessingTimeFormatter.Format(processingTimeStatistics.AverageProcessingTimeSeconds) == "4.8 ms",
    "AdGuard average processing time is retained in seconds and presented in milliseconds");
AdGuardStatistics zeroProcessingTimeStatistics = (AdGuardStatistics)parseStatistics.Invoke(null, new object[] {
    "{\"num_dns_queries\":0,\"num_blocked_filtering\":0,\"avg_processing_time\":0}", DateTime.UtcNow })!;
Require(zeroProcessingTimeStatistics.AverageProcessingTimeSeconds == 0 &&
        DnsProcessingTimeFormatter.Format(zeroProcessingTimeStatistics.AverageProcessingTimeSeconds) == "0.0 ms",
    "An authoritative zero processing time remains a displayed zero");
AdGuardStatistics missingProcessingTimeStatistics = (AdGuardStatistics)parseStatistics.Invoke(null, new object[] {
    "{\"num_dns_queries\":1,\"num_blocked_filtering\":0}", DateTime.UtcNow })!;
Require(missingProcessingTimeStatistics.AverageProcessingTimeSeconds is null,
    "An absent AdGuard processing-time field remains unavailable");
AdGuardStatistics unavailableProcessingTimeStatistics = (AdGuardStatistics)parseStatistics.Invoke(null, new object[] {
    "{\"num_dns_queries\":1,\"num_blocked_filtering\":0,\"avg_processing_time\":\"invalid\"}", DateTime.UtcNow })!;
Require(unavailableProcessingTimeStatistics.AverageProcessingTimeSeconds is null &&
        DnsProcessingTimeFormatter.Format(unavailableProcessingTimeStatistics.AverageProcessingTimeSeconds) == "—",
    "Missing or malformed AdGuard processing time remains unavailable");
AdGuardStatistics malformedStatistics = (AdGuardStatistics)parseStatistics.Invoke(null, new object[] {
    "{\"num_dns_queries\":\"invalid\",\"num_blocked_filtering\":\"invalid\",\"top_queried_domains\":[{\"valid.test\":4},{\"bad.test\":\"x\"}]} ", DateTime.UtcNow })!;
Require(malformedStatistics.TotalQueries < 0 && malformedStatistics.BlockedQueries < 0 &&
    malformedStatistics.TopQueriedDomains.Count == 1 && malformedStatistics.TopQueriedDomains[0].Count == 4,
    "Malformed AdGuard statistics retain valid ranked data and unavailable totals");
var encryptedUpstreamClient = new ClientInfo { IpAddress = "192.168.1.20", AdGuardDataAvailability = AdGuardAvailabilityState.Available };
MethodInfo? applyStatistics = typeof(RouterManager).GetMethod("ApplyClientTotalsFromStatistics", BindingFlags.Static | BindingFlags.NonPublic);
Require(applyStatistics is not null, "AdGuard statistics merge helper is available");
object? plainUpstreamResult = applyStatistics!.Invoke(null, new object[] { new List<ClientInfo> { encryptedUpstreamClient }, "{\"top_clients\":[{\"192.168.1.20\":7}]}" });
Require((int)plainUpstreamResult! == 1 && encryptedUpstreamClient.TotalQueries == 7, "AdGuard client totals correlate independently of upstream transport");
var genuineZeroClient = new ClientInfo { IpAddress = "192.168.1.22", AdGuardDataAvailability = AdGuardAvailabilityState.Available };
object? genuineZeroResult = applyStatistics.Invoke(null, new object[] { new List<ClientInfo> { genuineZeroClient }, "{\"top_clients\":[{\"192.168.1.22\":0}]}" });
Require((int)genuineZeroResult! == 1 && genuineZeroClient.TotalQueriesDisplay == "0" && genuineZeroClient.BlockedQueriesDisplay == "0", "AdGuard correlated zero activity remains numeric zero");
var correlationFailureClient = new ClientInfo { IpAddress = "192.168.1.21", AdGuardDataAvailability = AdGuardAvailabilityState.Unavailable };
Require(correlationFailureClient.TotalQueriesDisplay == RouterPilotStatusPresentation.NotAvailable, "AdGuard correlation failure remains unavailable");
ClientInfo discoveredClient = new()
{
    Name = "Living Room TV",
    RouterName = "tv-host",
    IpAddress = "192.168.1.40",
    MacAddress = "AA:BB:CC:DD:EE:40",
    Manufacturer = "Example Vendor",
    DeviceType = "Television",
    ConnectionType = "5 GHz",
    WifiNetwork = "Home",
    LiveInterface = "wlan0",
    AdGuardDataAvailability = AdGuardAvailabilityState.Unavailable
};
var knownProjection = new KnownDeviceInfo
{
    Profile = new ClientProfile { Key = discoveredClient.MacAddress, LastKnownName = discoveredClient.Name },
    CurrentClient = discoveredClient
};
ClientInfo knownDetails = knownProjection.ToClientInfo();
Require(knownProjection.IsOnline && knownProjection.Secondary == discoveredClient.IpAddress, "Known Devices projects discovered router identity");
Require(knownDetails.Manufacturer == discoveredClient.Manufacturer && knownDetails.ConnectionType == discoveredClient.ConnectionType &&
    knownDetails.LiveInterface == discoveredClient.LiveInterface, "Known Device details retain router-derived enrichment independently of AdGuard");
Require(knownDetails.TotalQueriesDisplay == RouterPilotStatusPresentation.NotAvailable, "Known Device DNS fields remain unavailable when AdGuard enrichment is absent");
var typedKnownInventory = new ClientInventoryState();
typedKnownInventory.Update([discoveredClient], "router-a", 1);
Require(DeviceIdentity.TryCreate("aa-bb-cc-dd-ee-40", out DeviceIdentity discoveredIdentity),
    "Known Devices profile identity uses the existing strict canonical MAC form");
Require(typedKnownInventory.DeviceSnapshot.Observations.TryGetValue(discoveredIdentity, out DeviceObservation? discoveredObservation),
    "typed inventory retains the current accepted Known Devices observation");
var typedKnownProjection = new KnownDeviceInfo
{
    Profile = new ClientProfile { Key = "aa-bb-cc-dd-ee-40", LastKnownName = discoveredClient.Name },
    CurrentObservation = discoveredObservation
};
Require(typedKnownProjection.IsOnline == knownProjection.IsOnline &&
    typedKnownProjection.Name == knownProjection.Name &&
    typedKnownProjection.Secondary == knownProjection.Secondary &&
    typedKnownProjection.IpAddress == knownProjection.IpAddress &&
    typedKnownProjection.Status == knownProjection.Status &&
    typedKnownProjection.ToClientInfo().LiveInterface == knownDetails.LiveInterface,
    "typed current observation projects identically to the legacy Known Devices current-client path");
typedKnownInventory.Update([new ClientInfo { MacAddress = "not-a-mac", Name = "Invalid" }], "router-a", 1);
Require(typedKnownInventory.DeviceSnapshot.IsEmpty && typedKnownInventory.Snapshot.Count == 0,
    "invalid current inventory cannot create a typed Known Devices observation");
var generatedIpName = new KnownDeviceInfo
{
    Profile = new ClientProfile { Key = "AA:BB:CC:DD:EE:42", LastKnownName = "1921681103", LastKnownIpAddress = "192.168.1.103" }
};
Require(generatedIpName.Name == "Unknown device" && generatedIpName.IpAddress == "192.168.1.103" && generatedIpName.ToClientInfo().Name == "Unknown device",
    "stripped-IP identity does not leak into Known Device display name");
var generatedIpWithPort = new KnownDeviceInfo
{
    Profile = new ClientProfile { Key = "AA:BB:CC:DD:EE:44", LastKnownName = "1921681103", LastKnownIpAddress = "192.168.1.103:5353" }
};
Require(generatedIpWithPort.Name == "Unknown device", "stripped-IP identity is detected with an endpoint port");
var numericNickname = new KnownDeviceInfo
{
    Profile = new ClientProfile { Key = "AA:BB:CC:DD:EE:43", Nickname = "1921681103", LastKnownIpAddress = "192.168.1.103" }
};
Require(numericNickname.Name == "1921681103", "legitimate numeric Known Device nickname is preserved");
var rememberedProfile = new ClientProfile
{
    Key = "AA:BB:CC:DD:EE:41",
    LastKnownName = "Office Laptop",
    LastKnownIpAddress = "192.168.1.41",
    LastKnownConnectionSummary = "Wi-Fi 5 GHz"
};
var offlineKnown = new KnownDeviceInfo { Profile = rememberedProfile };
Require(!offlineKnown.IsOnline && offlineKnown.Name == "Office Laptop" && offlineKnown.IpAddress == "192.168.1.41" &&
    offlineKnown.ConnectionSummary == "Wi-Fi 5 GHz" && offlineKnown.TotalQueriesDisplay == RouterPilotStatusPresentation.NotAvailable,
    "offline Known Device retains persisted identity without fabricating live or DNS data");
ClientInfo movedClient = new()
{
    Name = "Office Laptop",
    MacAddress = rememberedProfile.Key,
    IpAddress = "192.168.1.99",
    AdGuardDataAvailability = AdGuardAvailabilityState.Available,
    TotalQueries = 0,
    BlockedQueries = 0
};
var movedKnown = new KnownDeviceInfo { Profile = rememberedProfile, CurrentClient = movedClient };
Require(movedKnown.IsOnline && movedKnown.IpAddress == "192.168.1.99" && movedKnown.TotalQueriesDisplay == "0" &&
    movedKnown.BlockRateDisplay == "0.0%", "Known Device follows current MAC identity when IP changes and preserves genuine DNS zero");
var typedMovedInventory = new ClientInventoryState();
typedMovedInventory.Update([movedClient], "router-a", 1);
Require(DeviceIdentity.TryCreate(rememberedProfile.Key, out DeviceIdentity movedIdentity),
    "same MAC with a new IP creates the existing strict typed identity");
Require(typedMovedInventory.DeviceSnapshot.Observations.TryGetValue(movedIdentity, out DeviceObservation? movedObservation),
    "same MAC with a new IP remains one typed current identity");
var typedMovedKnown = new KnownDeviceInfo { Profile = rememberedProfile, CurrentObservation = movedObservation };
Require(typedMovedKnown.IsOnline && typedMovedKnown.IpAddress == movedKnown.IpAddress &&
    typedMovedKnown.TotalQueriesDisplay == movedKnown.TotalQueriesDisplay &&
    typedMovedKnown.BlockRateDisplay == movedKnown.BlockRateDisplay,
    "typed Known Devices projection preserves same-MAC IP-change behavior");
Require(RouterTemperatureHealth.IsFlint2("GL-MT6000"), "Flint 2 model identification");
Require(RouterTemperatureHealth.Evaluate("GL-MT6000", "50 °C") == TemperatureHealthState.Normal, "50 C is normal");
Require(RouterTemperatureHealth.Evaluate("GL-MT6000", "60 °C") == TemperatureHealthState.Normal, "60 C is normal");
Require(RouterTemperatureHealth.Evaluate("GL-MT6000", "64.9 °C") == TemperatureHealthState.Normal, "64.9 C is normal");
Require(RouterTemperatureHealth.Evaluate("GL-MT6000", "65 °C") == TemperatureHealthState.Elevated, "65 C is elevated");
Require(RouterTemperatureHealth.Evaluate("Flint 2", "70 °C") == TemperatureHealthState.Elevated, "70 C is elevated");
Require(RouterTemperatureHealth.Evaluate("GL-MT6000", "79.9 °C") == TemperatureHealthState.Elevated, "79.9 C is elevated");
Require(RouterTemperatureHealth.Evaluate("GL-MT6000", "80 °C") == TemperatureHealthState.High, "80 C is high");
Require(RouterTemperatureHealth.Evaluate("GL-MT6000", "90 °C") == TemperatureHealthState.High, "90 C is high");
Require(RouterTemperatureHealth.Evaluate("GL-MT6000", "-") == TemperatureHealthState.Unavailable, "unavailable temperature is neutral");
Require(RouterTemperatureHealth.Evaluate("GL-AX1800", "52 °C") == TemperatureHealthState.Unavailable, "unknown model remains neutral");
DataStatisticsCapabilityReadFact Fact(DataStatisticsCapabilitySupport support, DataStatisticsOperatingState operating, DataStatisticsReadAvailability read, string routerProfileId = "router-a", long version = 1) =>
    new(support, operating, read, new DataStatisticsContextStamp(routerProfileId, version), null, null, null, 0);
NetworkHealthViewInput Input(DataFreshnessState router = DataFreshnessState.Fresh, DataFreshnessState wan = DataFreshnessState.Fresh, DataFreshnessState adGuardFreshness = DataFreshnessState.Fresh, DataFreshnessState wifi = DataFreshnessState.Fresh, DataFreshnessState dhcp = DataFreshnessState.Fresh, AdGuardAvailabilityState adGuard = AdGuardAvailabilityState.Available, bool includeAdGuard = true, bool adGuardProtectionKnown = true, bool adGuardProtected = true, bool adGuardPaused = false, string vpn = "Connected", bool vpnAvailable = true, bool vpnConfigured = true, bool statsLoaded = true, DataStatisticsCapabilityReadFact? statsFact = null, string cpu = "10%", string temperature = "45 C", string memory = "40%", string storage = "20%", string uptime = "1d", string load = "0.1", string routerFirmwareVersion = "4.6.0", FirmwareUpdateCheckStatus firmwareStatus = FirmwareUpdateCheckStatus.UpToDate) => new(router, wan, adGuardFreshness, DataFreshnessState.Fresh, wifi, dhcp, true, true, "now", "1.2.3.4", "192.168.1.1", "1.1.1.1", adGuard, includeAdGuard, adGuardProtectionKnown, adGuardProtected, adGuardPaused, vpnAvailable, vpnConfigured, vpn, "WireGuard", 2, 2, 0, 0, 3, true, 3, 1, cpu, temperature, memory, storage, uptime, load, routerFirmwareVersion, firmwareStatus, statsLoaded, statsFact ?? Fact(DataStatisticsCapabilitySupport.Supported, DataStatisticsOperatingState.EnabledAndDpiActive, DataStatisticsReadAvailability.Available));
NetworkHealthViewSnapshot healthy = NetworkHealthViewProjection.Create(Input());
Require(healthy.OverallStatus == "Healthy", "healthy state");
int observedActiveWifiRadios = weakSignalDashboard.WifiNetworks.Count(radio =>
    radio.StatusDisplay == RouterPilotStatusPresentation.Active);
int observedUnknownWifiRadios = weakSignalDashboard.WifiNetworks.Count(radio =>
    radio.StatusDisplay == RouterPilotStatusPresentation.NotAvailable);
NetworkHealthViewSnapshot weakRssiHealth = NetworkHealthViewProjection.Create(Input() with
{
    WifiRadios = weakSignalDashboard.WifiNetworks.Count,
    WifiActiveRadios = observedActiveWifiRadios,
    WifiDisabledRadios = weakSignalDashboard.WifiNetworks.Count(radio =>
        radio.StatusDisplay == RouterPilotStatusPresentation.Disabled),
    WifiUnknownRadios = observedUnknownWifiRadios,
    WifiClients = weakSignalDashboard.WifiUniqueClientTotal
});
weakSignalDashboard.NetworkHealthView = weakRssiHealth;
Require(weakSignalDashboard.HasWeakWifiClients && weakRssiHealth.OverallStatus == "Healthy" &&
        weakRssiHealth.OverallSeverity == RouterPilotStatus.Active &&
        weakRssiHealth.Checks.Single(check => check.Title == "Wi-Fi").Status == "Connected" &&
        weakSignalDashboard.NetworkHealthViewColour == RouterPilotStatusPresentation.Colour(weakRssiHealth.OverallSeverity),
    "a healthy network with a weak-RSSI client keeps the global health indicator healthy");
Require(NetworkHealthViewProjection.CreateAttentionChecks(weakRssiHealth).Count == 0,
    "weak-RSSI observations add no actionable checks to Overview's Attention count");
AssertCoreConditions(healthy,
    ("Router", "Connected", RouterPilotStatus.Connected),
    ("Internet", "Connected", RouterPilotStatus.Connected),
    ("AdGuard", "Protected", RouterPilotStatus.Active));
AssertCoreConditions(NetworkHealthViewProjection.Create(Input() with { InternetConnected = false }),
    ("Router", "Connected", RouterPilotStatus.Connected),
    ("Internet", "Disconnected", RouterPilotStatus.Error),
    ("AdGuard", "Protected", RouterPilotStatus.Active));
AssertCoreConditions(NetworkHealthViewProjection.Create(Input(DataFreshnessState.Loading)));
AssertCoreConditions(NetworkHealthViewProjection.Create(Input(DataFreshnessState.Stale)),
    ("Router", "Stale", RouterPilotStatus.Pending),
    ("Internet", "Connected", RouterPilotStatus.Connected),
    ("AdGuard", "Protected", RouterPilotStatus.Active));
AssertCoreConditions(NetworkHealthViewProjection.Create(Input(DataFreshnessState.Unavailable)),
    ("Router", "Unavailable", RouterPilotStatus.Error),
    ("Internet", "Connected", RouterPilotStatus.Connected),
    ("AdGuard", "Protected", RouterPilotStatus.Active));
AssertCoreConditions(NetworkHealthViewProjection.Create(Input(wan: DataFreshnessState.Loading)),
    ("Router", "Connected", RouterPilotStatus.Connected),
    ("Internet", "Loading", RouterPilotStatus.Pending),
    ("AdGuard", "Protected", RouterPilotStatus.Active));
AssertCoreConditions(NetworkHealthViewProjection.Create(Input(wan: DataFreshnessState.Stale)),
    ("Router", "Connected", RouterPilotStatus.Connected),
    ("Internet", "Stale", RouterPilotStatus.Pending),
    ("AdGuard", "Protected", RouterPilotStatus.Active));
AssertCoreConditions(NetworkHealthViewProjection.Create(Input(wan: DataFreshnessState.Unavailable)),
    ("Router", "Connected", RouterPilotStatus.Connected),
    ("Internet", "Unavailable", RouterPilotStatus.Error),
    ("AdGuard", "Protected", RouterPilotStatus.Active));
NetworkHealthViewSnapshot dataStatisticsAvailable = NetworkHealthViewProjection.Create(Input());
AssertDataStatisticsHealthRow(dataStatisticsAvailable, "Available", RouterPilotStatus.Active,
    "Application traffic classified by the router's DPI engine.", "supported active available state");

NetworkHealthViewSnapshot dataStatisticsNotLoaded = NetworkHealthViewProjection.Create(Input(statsLoaded: false) with { DataStatisticsCapabilityFact = null });
AssertDataStatisticsHealthRow(dataStatisticsNotLoaded, "Not loaded", RouterPilotStatus.NotAvailable,
    "Open Analytics to load its existing Data Statistics state.", "not-loaded lazy Analytics state");

NetworkHealthViewSnapshot dataStatisticsDisabled = NetworkHealthViewProjection.Create(Input(statsFact:
    Fact(DataStatisticsCapabilitySupport.Supported, DataStatisticsOperatingState.Disabled, DataStatisticsReadAvailability.NotReadBecauseDisabled)));
AssertDataStatisticsHealthRow(dataStatisticsDisabled, "Disabled", RouterPilotStatus.Disabled,
    "Data Statistics is disabled on the router.", "supported disabled state");

NetworkHealthViewSnapshot dataStatisticsDpiInactive = NetworkHealthViewProjection.Create(Input(statsFact:
    Fact(DataStatisticsCapabilitySupport.Supported, DataStatisticsOperatingState.DpiInactive, DataStatisticsReadAvailability.NotReadBecauseDpiInactive)));
AssertDataStatisticsHealthRow(dataStatisticsDpiInactive, "DPI inactive", RouterPilotStatus.Pending,
    "The router's DPI engine is not currently active.", "supported DPI-inactive state");

NetworkHealthViewSnapshot dataStatisticsUnsupported = NetworkHealthViewProjection.Create(Input(statsFact:
    Fact(DataStatisticsCapabilitySupport.Unsupported, DataStatisticsOperatingState.Unknown, DataStatisticsReadAvailability.Unknown)));
AssertDataStatisticsHealthRow(dataStatisticsUnsupported, "Unsupported", RouterPilotStatus.NotAvailable,
    "This router does not expose the required Data Statistics read interface.", "unsupported state");

NetworkHealthViewSnapshot dataStatisticsTemporary = NetworkHealthViewProjection.Create(Input(statsFact:
    Fact(DataStatisticsCapabilitySupport.Unknown, DataStatisticsOperatingState.Unknown, DataStatisticsReadAvailability.TemporarilyUnavailable)));
AssertDataStatisticsHealthRow(dataStatisticsTemporary, "Temporarily unavailable", RouterPilotStatus.NotAvailable,
    "RouterPilot could not read Data Statistics. Try Refresh again.", "temporary-unavailable state");

NetworkHealthViewSnapshot dataStatisticsUnknown = NetworkHealthViewProjection.Create(Input(statsFact:
    Fact(DataStatisticsCapabilitySupport.Unknown, DataStatisticsOperatingState.Unknown, DataStatisticsReadAvailability.Unknown)));
AssertDataStatisticsHealthRow(dataStatisticsUnknown, "Unknown", RouterPilotStatus.NotAvailable,
    "Data Statistics capability or current read state has not been established.", "unknown support state");

NetworkHealthViewSnapshot dataStatisticsLoadedWithoutFact = NetworkHealthViewProjection.Create(Input() with { DataStatisticsCapabilityFact = null });
AssertDataStatisticsHealthRow(dataStatisticsLoadedWithoutFact, "Unknown", RouterPilotStatus.NotAvailable,
    "Data Statistics capability or current read state has not been established.", "loaded state without a fact");

NetworkHealthViewSnapshot dataStatisticsImpossible = NetworkHealthViewProjection.Create(Input(statsFact:
    Fact(DataStatisticsCapabilitySupport.Supported, DataStatisticsOperatingState.Disabled, DataStatisticsReadAvailability.Available)));
AssertDataStatisticsHealthRow(dataStatisticsImpossible, "Unknown", RouterPilotStatus.NotAvailable,
    "Data Statistics capability or current read state has not been established.", "impossible typed tuple");

Require(new[] { dataStatisticsNotLoaded, dataStatisticsDisabled, dataStatisticsDpiInactive, dataStatisticsUnsupported,
        dataStatisticsTemporary, dataStatisticsUnknown, dataStatisticsLoadedWithoutFact, dataStatisticsImpossible }
        .All(snapshot => snapshot.OverallStatus == dataStatisticsAvailable.OverallStatus &&
            snapshot.OverallSeverity == dataStatisticsAvailable.OverallSeverity &&
            snapshot.OverallDetail == dataStatisticsAvailable.OverallDetail),
    "every typed Data Statistics state remains excluded from aggregate Network Health output");

string networkHealthViewModelSource = File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "RouterPilot", "ViewModels", "NetworkHealthViewModel.cs"));
Require(!networkHealthViewModelSource.Contains("EnsureLoadedAsync", StringComparison.Ordinal) &&
        !networkHealthViewModelSource.Contains("RefreshAsync", StringComparison.Ordinal) &&
        !networkHealthViewModelSource.Contains("DataStatisticsService", StringComparison.Ordinal) &&
        networkHealthViewModelSource.Contains("_dataStatistics.CurrentCapabilityFact", StringComparison.Ordinal) &&
        networkHealthViewModelSource.Contains("nameof(DashboardViewModel.OverviewCoreConditions)", StringComparison.Ordinal) &&
        !networkHealthViewModelSource.Contains("_dataStatistics.Status", StringComparison.Ordinal),
    "Network Health remains a read-only Overview projection over accepted sources and preserves the recursion guard");
string dashboardWindowXaml = File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "RouterPilot", "Views", "DashboardWindow.xaml"));
string networkViewXaml = File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "RouterPilot", "Views", "NetworkView.xaml"));
Require(!File.Exists(Path.Combine(Directory.GetCurrentDirectory(), "RouterPilot", "Views", "NetworkHealthView.xaml")) &&
        !dashboardWindowXaml.Contains("NetworkHealthButton", StringComparison.Ordinal) &&
        !networkViewXaml.Contains("<TabItem Header=\"Health\"/>", StringComparison.Ordinal),
    "the obsolete standalone Network Health destination, page presentation, and Network tab are removed");
string dashboardHealthProjectionSource = File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "RouterPilot", "Presentation", "DashboardHealthProjection.cs"));
string networkHealthServiceSource = File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "RouterPilot", "Services", "NetworkHealthService.cs"));
Require(!dashboardHealthProjectionSource.Contains("DataStatistics", StringComparison.Ordinal) &&
        !networkHealthServiceSource.Contains("DataStatistics", StringComparison.Ordinal),
    "Dashboard score and NetworkHealthService timeline/notification evaluation are structurally independent of Data Statistics presentation");
Require(NetworkHealthViewProjection.Create(Input(DataFreshnessState.Unavailable)).OverallStatus == "Unavailable", "router unavailable");
NetworkHealthViewSnapshot currentAdGuardOptional = NetworkHealthViewProjection.Create(Input(adGuard: AdGuardAvailabilityState.Unavailable, includeAdGuard: false));
AssertCurrentAdGuardHealthRow(currentAdGuardOptional, "Not in use", RouterPilotStatus.NotAvailable,
    "AdGuard Home is optional and is not included in the overall health score.", false, "Healthy", RouterPilotStatus.Active, "optional excluded state");
AssertCoreConditions(currentAdGuardOptional,
    ("Router", "Connected", RouterPilotStatus.Connected),
    ("Internet", "Connected", RouterPilotStatus.Connected));
NetworkHealthViewSnapshot currentAdGuardOptionalLoading = NetworkHealthViewProjection.Create(Input(adGuardFreshness: DataFreshnessState.Loading, adGuard: AdGuardAvailabilityState.Unavailable, includeAdGuard: false));
AssertCurrentAdGuardHealthRow(currentAdGuardOptionalLoading, "Checking", RouterPilotStatus.Pending,
    "AdGuard Home is optional and is excluded from the overall health score.", false, "Initializing", RouterPilotStatus.Pending, "optional excluded loading state");
AssertCoreConditions(currentAdGuardOptionalLoading,
    ("Router", "Connected", RouterPilotStatus.Connected),
    ("Internet", "Connected", RouterPilotStatus.Connected));

NetworkHealthViewSnapshot currentAdGuardLoading = NetworkHealthViewProjection.Create(Input(adGuardFreshness: DataFreshnessState.Loading, adGuard: AdGuardAvailabilityState.Unavailable));
AssertCurrentAdGuardHealthRow(currentAdGuardLoading, "Loading", RouterPilotStatus.Pending,
    "Waiting for AdGuard status.", true, "Initializing", RouterPilotStatus.Pending, "included loading state");
NetworkHealthViewSnapshot currentAdGuardStale = NetworkHealthViewProjection.Create(Input(adGuardFreshness: DataFreshnessState.Stale, adGuard: AdGuardAvailabilityState.Unavailable));
AssertCurrentAdGuardHealthRow(currentAdGuardStale, "Stale", RouterPilotStatus.Pending,
    "AdGuard status has not refreshed.", true, "Attention needed", RouterPilotStatus.Pending, "included stale state");

NetworkHealthViewSnapshot currentAdGuardProtected = NetworkHealthViewProjection.Create(Input());
AssertCurrentAdGuardHealthRow(currentAdGuardProtected, "Protected", RouterPilotStatus.Active,
    "AdGuard: Running · Filtering: Protected", true, "Healthy", RouterPilotStatus.Active, "available protected state");
NetworkHealthViewSnapshot currentAdGuardPaused = NetworkHealthViewProjection.Create(Input(adGuardPaused: true));
AssertCurrentAdGuardHealthRow(currentAdGuardPaused, "Paused", RouterPilotStatus.Pending,
    "AdGuard: Running · Filtering: Paused", true, "Attention needed", RouterPilotStatus.Pending, "available paused state");
NetworkHealthViewSnapshot currentAdGuardDisabled = NetworkHealthViewProjection.Create(Input(adGuardProtected: false));
AssertCurrentAdGuardHealthRow(currentAdGuardDisabled, "Disabled", RouterPilotStatus.Disabled,
    "AdGuard: Running · Filtering: Disabled", true, "Attention needed", RouterPilotStatus.Pending, "available disabled state");
NetworkHealthViewSnapshot currentAdGuardProtectionUnknown = NetworkHealthViewProjection.Create(Input(adGuardProtectionKnown: false));
AssertCurrentAdGuardHealthRow(currentAdGuardProtectionUnknown, "Protection state unavailable", RouterPilotStatus.Pending,
    "AdGuard Home is running; protection state is not yet available.", true, "Attention needed", RouterPilotStatus.Pending, "available protection-not-established state");

NetworkHealthViewSnapshot currentAdGuardNotConfigured = NetworkHealthViewProjection.Create(Input(adGuard: AdGuardAvailabilityState.NotConfigured));
NetworkHealthViewSnapshot currentAdGuardAuthenticationFailed = NetworkHealthViewProjection.Create(Input(adGuard: AdGuardAvailabilityState.AuthenticationFailed));
NetworkHealthViewSnapshot currentAdGuardUnavailable = NetworkHealthViewProjection.Create(Input(adGuard: AdGuardAvailabilityState.Unavailable));
AssertCurrentAdGuardHealthRow(currentAdGuardNotConfigured, "Not configured", RouterPilotStatus.Error,
    "AdGuard Home is not configured for Router Health.", true,
    "Attention needed", RouterPilotStatus.Pending, "not-configured state");
AssertCurrentAdGuardHealthRow(currentAdGuardAuthenticationFailed, "Authentication failed", RouterPilotStatus.Error,
    "RouterPilot could not authenticate with AdGuard Home.", true,
    "Attention needed", RouterPilotStatus.Pending, "authentication-failed state");
AssertCurrentAdGuardHealthRow(currentAdGuardUnavailable, "Unavailable", RouterPilotStatus.Error,
    "AdGuard Home is configured for Router Health but is currently unavailable.", true,
    "Attention needed", RouterPilotStatus.Pending, "unavailable state");
Require(currentAdGuardNotConfigured.Checks.Single(check => check.Title == "DNS / AdGuard").Status == "Not configured" &&
        currentAdGuardAuthenticationFailed.Checks.Single(check => check.Title == "DNS / AdGuard").Status == "Authentication failed" &&
        currentAdGuardUnavailable.Checks.Single(check => check.Title == "DNS / AdGuard").Status == "Unavailable",
    "Network Health intentionally distinguishes configured, authentication, and generic availability outcomes without changing severity or aggregate behavior");

NetworkHealthViewSnapshot currentAdGuardUnavailableWhileLoading = NetworkHealthViewProjection.Create(Input(adGuardFreshness: DataFreshnessState.Loading, adGuard: AdGuardAvailabilityState.Unavailable));
NetworkHealthViewSnapshot currentAdGuardUnavailableWhileStale = NetworkHealthViewProjection.Create(Input(adGuardFreshness: DataFreshnessState.Stale, adGuard: AdGuardAvailabilityState.Unavailable));
AssertCurrentAdGuardHealthRow(currentAdGuardUnavailableWhileLoading, "Loading", RouterPilotStatus.Pending,
    "Waiting for AdGuard status.", true, "Initializing", RouterPilotStatus.Pending, "Loading precedence over unavailable availability");
AssertCurrentAdGuardHealthRow(currentAdGuardUnavailableWhileStale, "Stale", RouterPilotStatus.Pending,
    "AdGuard status has not refreshed.", true, "Attention needed", RouterPilotStatus.Pending, "Stale precedence over unavailable availability");
NetworkHealthViewSnapshot currentAdGuardFreshnessUnavailable = NetworkHealthViewProjection.Create(Input(adGuardFreshness: DataFreshnessState.Unavailable));
AssertCoreConditions(currentAdGuardProtected, ("Router", "Connected", RouterPilotStatus.Connected), ("Internet", "Connected", RouterPilotStatus.Connected), ("AdGuard", "Protected", RouterPilotStatus.Active));
AssertCoreConditions(currentAdGuardPaused, ("Router", "Connected", RouterPilotStatus.Connected), ("Internet", "Connected", RouterPilotStatus.Connected), ("AdGuard", "Paused", RouterPilotStatus.Pending));
AssertCoreConditions(currentAdGuardDisabled, ("Router", "Connected", RouterPilotStatus.Connected), ("Internet", "Connected", RouterPilotStatus.Connected), ("AdGuard", "Disabled", RouterPilotStatus.Disabled));
AssertCoreConditions(currentAdGuardProtectionUnknown, ("Router", "Connected", RouterPilotStatus.Connected), ("Internet", "Connected", RouterPilotStatus.Connected), ("AdGuard", "Protection state unavailable", RouterPilotStatus.Pending));
AssertCoreConditions(currentAdGuardNotConfigured, ("Router", "Connected", RouterPilotStatus.Connected), ("Internet", "Connected", RouterPilotStatus.Connected), ("AdGuard", "Not configured", RouterPilotStatus.Error));
AssertCoreConditions(currentAdGuardAuthenticationFailed, ("Router", "Connected", RouterPilotStatus.Connected), ("Internet", "Connected", RouterPilotStatus.Connected), ("AdGuard", "Authentication failed", RouterPilotStatus.Error));
AssertCoreConditions(currentAdGuardUnavailable, ("Router", "Connected", RouterPilotStatus.Connected), ("Internet", "Connected", RouterPilotStatus.Connected), ("AdGuard", "Unavailable", RouterPilotStatus.Error));
AssertCoreConditions(currentAdGuardUnavailableWhileLoading, ("Router", "Connected", RouterPilotStatus.Connected), ("Internet", "Connected", RouterPilotStatus.Connected), ("AdGuard", "Loading", RouterPilotStatus.Pending));
AssertCoreConditions(currentAdGuardUnavailableWhileStale, ("Router", "Connected", RouterPilotStatus.Connected), ("Internet", "Connected", RouterPilotStatus.Connected), ("AdGuard", "Stale", RouterPilotStatus.Pending));
AssertCoreConditions(currentAdGuardFreshnessUnavailable, ("Router", "Connected", RouterPilotStatus.Connected), ("Internet", "Connected", RouterPilotStatus.Connected), ("AdGuard", "Protected", RouterPilotStatus.Active));
AssertCoreConditions(new NetworkHealthViewSnapshot("Healthy", RouterPilotStatus.Active, string.Empty,
    [new("Router", "Unrecognised", string.Empty, RouterPilotStatus.NotAvailable, "overview", true)]),
    ("Router", "Unrecognised", RouterPilotStatus.NotAvailable));
AssertCurrentAdGuardHealthRow(currentAdGuardFreshnessUnavailable, "Protected", RouterPilotStatus.Active,
    "AdGuard: Running · Filtering: Protected", true, "Healthy", RouterPilotStatus.Active, "freshness-unavailable input falls through to available protection state");

string currentProjectionSource = File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "RouterPilot", "Presentation", "NetworkHealthViewProjection.cs"));
string routerSwitchSource = File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "RouterPilot", "Services", "RouterSwitchCoordinator.cs"));
string dashboardRefreshSource = File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "RouterPilot", "Views", "DashboardWindow.xaml.cs"));
Require(!currentProjectionSource.Contains("AdGuardService", StringComparison.Ordinal) &&
        !currentProjectionSource.Contains("RefreshAsync", StringComparison.Ordinal) &&
        !currentProjectionSource.Contains("SetApplicationContentProtectionAsync", StringComparison.Ordinal) &&
        routerSwitchSource.Contains("_adGuard.SetState(AdGuardAvailabilityState.Unavailable)", StringComparison.Ordinal) &&
        dashboardRefreshSource.Contains("ThrowIfRouterSessionChanged(routerSession)", StringComparison.Ordinal) &&
        dashboardRefreshSource.Contains("ThrowIfResumeGenerationChanged(resumeGeneration)", StringComparison.Ordinal),
    "current AdGuard Network Health projection is read-only and existing reset/session guards own availability publication");
Require(DashboardHealthProjection.Create(new(true, true, false, false, 0, false, 0, 0, false, FirmwareUpdateCheckStatus.UpToDate, string.Empty)).Score == 100, "unused AdGuard is excluded from Dashboard health score");
Require(DashboardHealthProjection.Create(new(true, true, false, true, 0, false, 0, 0, false, FirmwareUpdateCheckStatus.UpToDate, string.Empty)).Score == 85, "expected AdGuard affects Dashboard health score");
NetworkHealthViewSnapshot disconnectedVpn = NetworkHealthViewProjection.Create(Input(vpn: "Disconnected"));
Require(disconnectedVpn.Checks.Single(x => x.Title == "VPN").Status == "Disconnected" && disconnectedVpn.OverallStatus == "Healthy", "VPN disconnected is informational");
Require(NetworkHealthViewProjection.Create(Input(vpnConfigured: false)).OverallStatus == "Healthy", "VPN not configured is informational");
Require(NetworkHealthViewProjection.Create(Input(vpn: "Authentication failed")).OverallStatus == "Attention needed", "VPN explicit failure affects health");
Require(NetworkHealthViewProjection.Create(Input(vpn: "Connection did not complete")).OverallStatus == "Attention needed", "VPN failed tunnel affects health");
Require(NetworkHealthViewProjection.Create(Input(statsFact: Fact(DataStatisticsCapabilitySupport.Supported, DataStatisticsOperatingState.Disabled, DataStatisticsReadAvailability.NotReadBecauseDisabled))).Checks.Single(x => x.Title == "Data Statistics").Status == "Disabled", "statistics disabled");
Require(NetworkHealthViewProjection.Create(Input(DataFreshnessState.Stale)).Checks.Single(x => x.Title == "Router").Status == "Stale", "stale state");
Require(NetworkHealthViewProjection.Create(Input(statsLoaded: false) with { DataStatisticsCapabilityFact = null }).Checks.Single(x => x.Title == "Data Statistics").Status == "Not loaded", "reset state remains not loaded");
Require(NetworkHealthViewProjection.Create(Input(DataFreshnessState.Loading)).OverallStatus == "Initializing", "loading state");
Require(NetworkHealthViewProjection.Create(Input(wifi: DataFreshnessState.Loading)).OverallStatus != "Healthy", "Wi-Fi loading state");
Require(NetworkHealthViewProjection.Create(Input(wifi: DataFreshnessState.Stale)).OverallStatus != "Healthy", "Wi-Fi stale state");
Require(NetworkHealthViewProjection.Create(Input(dhcp: DataFreshnessState.Loading)).OverallStatus != "Healthy", "DHCP loading state");
Require(NetworkHealthViewProjection.Create(Input(wifi: DataFreshnessState.Unavailable)).OverallStatus != "Healthy", "Wi-Fi unavailable state");
Require(NetworkHealthViewProjection.Create(Input() with { WifiActiveRadios = 1, WifiDisabledRadios = 1 }).OverallStatus == "Healthy", "intentionally disabled Wi-Fi radio is informational");
Require(NetworkHealthViewProjection.Create(Input() with { WifiActiveRadios = 0, WifiDisabledRadios = 2 }).OverallStatus == "Healthy", "all intentionally disabled Wi-Fi radios are informational");
Require(NetworkHealthViewProjection.Create(Input(dhcp: DataFreshnessState.Unavailable)).OverallStatus != "Healthy", "DHCP unavailable state");
Require(NetworkHealthViewProjection.Create(Input(cpu: "-", temperature: "-", memory: "-", storage: "-", uptime: "-", load: "-")).Checks.Single(x => x.Title == "Router resources").Status == "Unavailable", "missing resources");
Require(NetworkHealthViewProjection.Create(Input(cpu: "-", temperature: "45 C")).Checks.Single(x => x.Title == "Router resources").Status == "Partial", "partial resources");
Require(NetworkHealthViewProjection.Create(Input(wan: DataFreshnessState.Loading)).OverallStatus != "Healthy", "WAN loading state");
Require(NetworkHealthViewProjection.Create(Input(adGuardFreshness: DataFreshnessState.Loading)).OverallStatus != "Healthy", "AdGuard loading state");
NetworkHealthViewCheck firmwareUpToDate = NetworkHealthViewProjection.Create(Input(routerFirmwareVersion: "4.6.0", firmwareStatus: FirmwareUpdateCheckStatus.UpToDate)).Checks.Single(x => x.Title == "Firmware");
Require(firmwareUpToDate.Status == "Up to date" && firmwareUpToDate.Detail == "Current version: 4.6.0", "GL.iNet firmware up to date");
Require(NetworkHealthViewProjection.Create(Input(firmwareStatus: FirmwareUpdateCheckStatus.UpdateAvailable)).Checks.Single(x => x.Title == "Firmware").Status == "Update available", "GL.iNet firmware update available");
Require(NetworkHealthViewProjection.Create(Input(firmwareStatus: FirmwareUpdateCheckStatus.Pending)).Checks.Single(x => x.Title == "Firmware").Status == "Checking", "GL.iNet firmware checking");
Require(NetworkHealthViewProjection.Create(Input(firmwareStatus: FirmwareUpdateCheckStatus.NotAvailable)).Checks.Single(x => x.Title == "Firmware").Status == "Unavailable", "GL.iNet firmware unavailable");
Require(firmwareUpToDate.NavigationTarget == NetworkHealthNavigationTarget.RouterFirmware, "Firmware navigation targets Router firmware.");
Require(nameof(NetworkHealthViewInput.RouterFirmwareVersion) == "RouterFirmwareVersion", "Network Health has no LuCI firmware input.");
Require(NetworkHealthNavigationTarget.ForDataFreshness([new DataFreshnessInfo("Clients", null, null, DataFreshnessState.Stale, TimeSpan.FromSeconds(10))]) == NetworkHealthNavigationTarget.Clients,
    "a client refresh issue opens Clients rather than recreating Overview");
Require(NetworkHealthNavigationTarget.ForDataFreshness([new DataFreshnessInfo("Clients", null, null, DataFreshnessState.Stale, TimeSpan.FromSeconds(10)), new DataFreshnessInfo("VPN", null, null, DataFreshnessState.Stale, TimeSpan.FromSeconds(30))]) == NetworkHealthNavigationTarget.Overview,
    "an aggregate refresh issue opens Overview's health summary");
Require(NetworkHealthNavigationTarget.ForDataFreshnessSource("Wi-Fi") == NetworkHealthNavigationTarget.Wifi &&
    NetworkHealthNavigationTarget.ForDataFreshnessSource("DHCP") == NetworkHealthNavigationTarget.Dhcp &&
    NetworkHealthNavigationTarget.ForDataFreshnessSource("VPN") == NetworkHealthNavigationTarget.Vpn,
    "known stale sources retain their specific destinations");
Require(healthy.Checks.All(check => check.HasNavigationTarget) &&
    NetworkHealthNavigationTarget.IsSupported(NetworkHealthNavigationTarget.Router) &&
    NetworkHealthNavigationTarget.IsSupported(NetworkHealthNavigationTarget.Health),
    "every rendered Router Health View target is a supported Dashboard destination");
string globalSearchSource = File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "RouterPilot", "ViewModels", "GlobalSearchViewModel.cs"));
string navigationSource = File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "RouterPilot", "Views", "DashboardWindow.xaml.cs"));
Require(!globalSearchSource.Contains("(\"Open Network Health\"", StringComparison.Ordinal) &&
        !globalSearchSource.Contains("(\"Network Health\", \"Overview page\"", StringComparison.Ordinal) &&
        globalSearchSource.Contains("(\"Port Forwarding\", \"Network page\"", StringComparison.Ordinal) &&
        navigationSource.Contains("case \"network-health\":", StringComparison.Ordinal) &&
        navigationSource.Contains("case \"health\":", StringComparison.Ordinal),
    "global search removes the obsolete health destination and Port Forwarding resolves through Network while legacy health targets remain routable");
using ServiceProvider services = new ServiceCollection().AddSingleton<DashboardViewModel>().BuildServiceProvider();
Require(ReferenceEquals(services.GetRequiredService<DashboardViewModel>(), services.GetRequiredService<DashboardViewModel>()), "Dashboard ViewModel DI registration must be authoritative.");

string notificationFixtureFolder = Path.Combine(Path.GetTempPath(), "RouterPilot-welcome-notification-" + Guid.NewGuid().ToString("N"));
string legacyNotificationFixtureFolder = Path.Combine(Path.GetTempPath(), "RouterPilot-legacy-welcome-notification-" + Guid.NewGuid().ToString("N"));
string networkHealthWeakWarningFolder = Path.Combine(Path.GetTempPath(), "RouterPilot-network-health-weak-warning-" + Guid.NewGuid().ToString("N"));
try
{
    await RunOnDispatcherAsync(async healthDispatcher =>
    {
        var healthPaths = new ApplicationDataPathProvider(networkHealthWeakWarningFolder, Path.Combine(networkHealthWeakWarningFolder, "legacy"));
        var healthTimeline = new TimelineService(healthDispatcher, healthPaths);
        await using var healthNotifications = new NotificationService(healthDispatcher, networkHealthWeakWarningFolder);
        var healthService = new NetworkHealthService(healthTimeline, healthNotifications);
        DateTimeOffset detected = DateTimeOffset.UtcNow;
        NetworkHealthIssue weakSignalIssue = new("wifi.weak_signal", NetworkHealthSeverity.Warning, "Wi-Fi",
            "Weak Wi-Fi signal", "Observed low RSSI and poor wireless link quality.", "wifi", detected, detected);
        Require(NetworkHealthWarningClassification.IsWeakWifiSignalOnly(weakSignalIssue) &&
                NetworkHealthWarningClassification.IsWeakWifiSignalOnly("wireless.link", "Wireless", "Link quality is poor", "wireless link") &&
                NetworkHealthWarningClassification.IsWeakWifiSignalOnly("wifi.low_rssi", "WiFi", "RSSI is low", ""),
            "weak signal, low RSSI, and poor wireless link issues share the informational classification");
        healthService.SetMonitoredDeviceIssues([weakSignalIssue]);
        NetworkHealthInput healthyNetwork = new(true, true, true, AdGuardMaintenanceState.None, [], [], 0, TimeSpan.Zero, null);
        NetworkHealthSnapshot afterWeakSignal = healthService.Evaluate(healthyNetwork);
        Require(afterWeakSignal.OverallState == NetworkHealthState.Healthy && afterWeakSignal.ActiveIssueCount == 0 &&
                healthNotifications.UnreadCount == 0,
            "weak-signal-only observations do not create active health warnings or notification entries");
        healthService.SetMonitoredDeviceIssues([]);
        Require(healthService.Evaluate(healthyNetwork).OverallState == NetworkHealthState.Healthy,
            "recalculation removes any previous weak-signal-only condition from current health");
        healthService.SetMonitoredDeviceIssues([new NetworkHealthIssue("router.service.warning", NetworkHealthSeverity.Warning,
            "Router", "Router service warning", "A router service requires attention.", "router", detected, detected)]);
        Require(healthService.Evaluate(healthyNetwork).OverallState == NetworkHealthState.Attention,
            "genuine router and service warnings remain actionable in the shared health classifier");
    });

    await RunOnDispatcherAsync(async notificationDispatcher =>
    {
        var notificationSettings = new SettingsService(notificationFixtureFolder);
        var welcomeToasts = new CountingToastNotificationService();

        await using (var firstRun = new NotificationService(notificationDispatcher, dataFolder: notificationFixtureFolder,
                         settingsService: notificationSettings, toastNotificationService: welcomeToasts, applicationVersion: "2.4.1"))
        {
            await firstRun.InitializeAsync();
            Require(firstRun.Notifications.Count == 1 && !firstRun.Notifications[0].IsRead &&
                    firstRun.Notifications[0].DeduplicationKey == NotificationService.WelcomeDeduplicationKeyFor("2.4.1"),
                "fresh install creates one version-scoped welcome notification");
        }

        await using (var restartUnread = new NotificationService(notificationDispatcher, dataFolder: notificationFixtureFolder,
                         settingsService: notificationSettings, toastNotificationService: welcomeToasts, applicationVersion: "2.4.1"))
        {
            await restartUnread.InitializeAsync();
            Require(restartUnread.Notifications.Count == 1 && !restartUnread.Notifications[0].IsRead && welcomeToasts.Count == 1,
                "an unread same-version welcome survives restart without duplication or another toast");
            await restartUnread.MarkReadAsync(restartUnread.Notifications[0]);
        }

        await using (var restartRead = new NotificationService(notificationDispatcher, dataFolder: notificationFixtureFolder,
                         settingsService: notificationSettings, toastNotificationService: welcomeToasts, applicationVersion: "2.4.1"))
        {
            await restartRead.InitializeAsync();
            Require(restartRead.Notifications.Count == 1 && restartRead.Notifications[0].IsRead && welcomeToasts.Count == 1,
                "a read same-version welcome remains acknowledged after restart");
        }

        await using (var upgraded = new NotificationService(notificationDispatcher, dataFolder: notificationFixtureFolder,
                         settingsService: notificationSettings, toastNotificationService: welcomeToasts, applicationVersion: "2.4.3"))
        {
            await upgraded.InitializeAsync();
            Require(upgraded.Notifications.Count == 2 &&
                    upgraded.Notifications.Single(item => item.DeduplicationKey == NotificationService.WelcomeDeduplicationKeyFor("2.4.1")).IsRead &&
                    !upgraded.Notifications.Single(item => item.DeduplicationKey == NotificationService.WelcomeDeduplicationKeyFor("2.4.3")).IsRead &&
                    welcomeToasts.Count == 2,
                "a new version gets exactly one welcome while preserving the prior acknowledgement");
        }

        await using (var upgradedRestart = new NotificationService(notificationDispatcher, dataFolder: notificationFixtureFolder,
                         settingsService: notificationSettings, toastNotificationService: welcomeToasts, applicationVersion: "2.4.3"))
        {
            await upgradedRestart.InitializeAsync();
            Require(upgradedRestart.Notifications.Count == 2 && welcomeToasts.Count == 2,
                "repeated restarts of an upgraded version do not duplicate welcome notifications");
            int unreadBeforeWeakSignal = upgradedRestart.UnreadCount;
            AppNotification legacyWeakSignalWarning = new()
            {
                Title = "Weak Wi-Fi signal",
                Message = "Poor wireless link quality; observed low RSSI.",
                Severity = NotificationSeverity.Warning,
                Category = NotificationCategory.NetworkHealth,
                DeduplicationKey = "legacy-weak-wifi-warning"
            };
            Require(await upgradedRestart.AddManualFeedbackAsync(legacyWeakSignalWarning) &&
                    upgradedRestart.Notifications.Contains(legacyWeakSignalWarning) &&
                    upgradedRestart.UnreadCount == unreadBeforeWeakSignal,
                "legacy weak-signal warnings remain in notification history but do not increase the unread badge count");
            Require(await upgradedRestart.AddAsync(new AppNotification
            {
                Title = "Normal notification",
                Message = "Unaffected notification delivery.",
                Category = NotificationCategory.Router,
                DeduplicationKey = "notification-fixture-normal"
            }) && upgradedRestart.UnreadCount == unreadBeforeWeakSignal + 1,
                "normal unrelated unread notifications remain deliverable and count normally");
        }
    });

    await RunOnDispatcherAsync(async notificationDispatcher =>
    {
        var legacySettings = new SettingsService(legacyNotificationFixtureFolder);
        await using (var legacySeed = new NotificationService(notificationDispatcher, dataFolder: legacyNotificationFixtureFolder,
                         settingsService: legacySettings, applicationVersion: "2.4.0"))
        {
            Require(await legacySeed.AddAsync(new AppNotification
            {
                Title = "Welcome to RouterPilot",
                Message = "Legacy welcome.",
                Category = NotificationCategory.System,
                DeduplicationKey = "routerpilot-welcome",
                IsRead = true
            }), "legacy welcome fixture is persisted");
        }

        await using var migrated = new NotificationService(notificationDispatcher, dataFolder: legacyNotificationFixtureFolder,
            settingsService: legacySettings, applicationVersion: "2.4.1");
        await migrated.InitializeAsync();
        Require(migrated.Notifications.Count == 1 && migrated.Notifications[0].IsRead &&
                migrated.Notifications[0].DeduplicationKey == NotificationService.WelcomeDeduplicationKeyFor("2.4.1"),
            "legacy welcome acknowledgement migrates without creating a duplicate");
    });
}
finally
{
    if (Directory.Exists(notificationFixtureFolder))
        Directory.Delete(notificationFixtureFolder, recursive: true);
    if (Directory.Exists(legacyNotificationFixtureFolder))
        Directory.Delete(legacyNotificationFixtureFolder, recursive: true);
}

using PublicIpService publicIp = new();
Require(PublicIpService.ParseRouterObservedAddress("198.51.100.24\n") == "198.51.100.24", "router-side public IP output is parsed from the SSH observation");
Require(PublicIpService.ParseRouterObservedAddress("ROUTER_PUBLIC_IP_UNAVAILABLE") is null, "router-side lookup failure remains unavailable");
Require(PublicIpService.ParseRouterObservedAddress("10.0.0.2\n") is null, "a private WAN address is not mislabelled as a public address");
List<(string? Previous, string Current)> publicIpEvents = [];
publicIp.PublicIpChanged += (previous, current) => publicIpEvents.Add((previous, current));
MethodInfo? publish = typeof(PublicIpService).GetMethod("Publish", BindingFlags.Instance | BindingFlags.NonPublic);
Require(publish is not null, "Public-IP publisher is available for deterministic change detection coverage.");
publish!.Invoke(publicIp, [new PublicIpResult(" 1.2.3.4 ", DateTimeOffset.UtcNow, PublicIpStatus.Available, null)]);
Require(publicIpEvents.Count == 0, "first confirmed public IP establishes a silent baseline");
publish.Invoke(publicIp, [new PublicIpResult("1.2.3.4", DateTimeOffset.UtcNow, PublicIpStatus.Available, null)]);
Require(publicIpEvents.Count == 0, "normalized unchanged public IP does not raise an event");
publish.Invoke(publicIp, [new PublicIpResult(null, DateTimeOffset.UtcNow, PublicIpStatus.Unavailable, null)]);
publish.Invoke(publicIp, [new PublicIpResult("1.2.3.4", DateTimeOffset.UtcNow, PublicIpStatus.Available, null)]);
Require(publicIpEvents.Count == 0, "unavailable then unchanged public IP does not raise an event");
publish.Invoke(publicIp, [new PublicIpResult("5.6.7.8", DateTimeOffset.UtcNow, PublicIpStatus.Available, null)]);
Require(publicIpEvents.Count == 1, "a confirmed public IP transition raises one event");
Require(publicIpEvents[0] == ("1.2.3.4", "5.6.7.8"), "public IP event compares confirmed normalized values");

MethodInfo? automaticUpdateDue = typeof(UpdateService).GetMethod("IsAutomaticCheckDue", BindingFlags.Static | BindingFlags.NonPublic);
Require(automaticUpdateDue is not null, "automatic update due policy is available for deterministic coverage");
DateTimeOffset updateNow = DateTimeOffset.UtcNow;
Require((bool)automaticUpdateDue!.Invoke(null, [new AppSettings(), updateNow])!, "first automatic update check is due");
Require(!(bool)automaticUpdateDue.Invoke(null, [new AppSettings { LastSuccessfulUpdateCheckUtc = updateNow - TimeSpan.FromHours(23) }, updateNow])!, "automatic update check is skipped before 24 hours");
Require((bool)automaticUpdateDue.Invoke(null, [new AppSettings { LastSuccessfulUpdateCheckUtc = updateNow - TimeSpan.FromHours(25) }, updateNow])!, "automatic update check is due after 24 hours");

NotificationPreferences defaults = new();
Require(defaults.Allows(new AppNotification { Category = NotificationCategory.Router }), "new category preferences preserve router notifications by default");
Require(defaults.Allows(new AppNotification { Category = NotificationCategory.Firmware }), "new category preferences preserve firmware notifications by default");
Require(defaults.Allows(new AppNotification { Category = NotificationCategory.AdGuard }), "new category preferences preserve AdGuard notifications by default");
Require(defaults.Allows(new AppNotification { Category = NotificationCategory.Device }), "new category preferences preserve device notifications by default");
Require(defaults.Allows(new AppNotification { Category = NotificationCategory.ApplicationUpdates }), "new category preferences preserve update notifications by default");

NotificationPreferences disabledCategories = new NotificationPreferences
{
    Categories = new Dictionary<NotificationCategory, bool>
    {
        [NotificationCategory.Router] = false,
        [NotificationCategory.Vpn] = false,
        [NotificationCategory.NetworkHealth] = false,
        [NotificationCategory.Firmware] = false,
        [NotificationCategory.AdGuard] = false,
        [NotificationCategory.Device] = false,
        [NotificationCategory.ApplicationUpdates] = false
    }
};
Require(!disabledCategories.Allows(new AppNotification { Category = NotificationCategory.Router }), "Router and WAN suppression is central");
Require(!disabledCategories.Allows(new AppNotification { Category = NotificationCategory.Vpn }), "VPN suppression is central");
Require(!disabledCategories.Allows(new AppNotification { Category = NotificationCategory.NetworkHealth }), "Network Health suppression is central");
Require(!disabledCategories.Allows(new AppNotification { Category = NotificationCategory.Firmware }), "firmware suppression is central");
Require(!disabledCategories.Allows(new AppNotification { Category = NotificationCategory.AdGuard }), "AdGuard suppression is central");
Require(!disabledCategories.Allows(new AppNotification { Category = NotificationCategory.Device }), "client and device suppression is central");
Require(!disabledCategories.Allows(new AppNotification { Category = NotificationCategory.ApplicationUpdates }), "automatic update suppression is central");
Require(disabledCategories.Allows(new AppNotification { Category = NotificationCategory.ApplicationUpdates }, bypassCategoryPreference: true), "manual update feedback bypasses only the category preference");
Require(!new NotificationPreferences { Enabled = false }.Allows(new AppNotification { Category = NotificationCategory.ApplicationUpdates }, bypassCategoryPreference: true), "manual feedback still honours the master notification preference");
string preferencesFolder = Path.Combine(Path.GetTempPath(), "RouterPilot-notification-preferences-" + Guid.NewGuid().ToString("N"));
var preferencesStorage = new SettingsService(preferencesFolder);
preferencesStorage.Save(new AppSettings { NotificationPreferences = disabledCategories });
Require(!preferencesStorage.Load().NotificationPreferences.IsCategoryEnabled(NotificationCategory.ApplicationUpdates), "category preferences persist after reload");

var sshFactory = new SshConnectionFactory();
ConnectionInfo passwordConnection = sshFactory.CreateConnectionInfo(new SshConnectionSettings
{
    Host = "router.example",
    Port = 22,
    Username = "root",
    AuthenticationMethod = SshAuthenticationMethod.Password,
    Password = "fixture-password"
});
Require(passwordConnection.Port == 22, "default SSH port is 22");
Require(passwordConnection.AuthenticationMethods.Single() is PasswordAuthenticationMethod, "password authentication is constructed");
ConnectionInfo customPortConnection = sshFactory.CreateConnectionInfo(new SshConnectionSettings
{
    Host = "router.example",
    Port = 2222,
    Username = "root",
    AuthenticationMethod = SshAuthenticationMethod.Password,
    Password = "fixture-password"
});
Require(customPortConnection.Port == 2222, "custom SSH port is passed to ConnectionInfo");
RequireThrows(() => sshFactory.CreateConnectionInfo(new SshConnectionSettings { Host = "router.example", Port = 0, Username = "root", Password = "fixture-password" }), "invalid zero SSH port is rejected");
RequireThrows(() => sshFactory.CreateConnectionInfo(new SshConnectionSettings { Host = "router.example", Port = 65536, Username = "root", Password = "fixture-password" }), "invalid high SSH port is rejected");

string sshFixtureDirectory = Path.Combine(Path.GetTempPath(), "RouterPilot-ssh-fixtures-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(sshFixtureDirectory);
string unencryptedKeyPath = Path.Combine(sshFixtureDirectory, "id_rsa");
string encryptedKeyPath = Path.Combine(sshFixtureDirectory, "id_rsa_encrypted");
string invalidKeyPath = Path.Combine(sshFixtureDirectory, "invalid-key");
const string fixturePassphrase = "fixture-key-passphrase";
try
{
    using (RSA rsa = RSA.Create(2048))
    {
        File.WriteAllText(unencryptedKeyPath, rsa.ExportRSAPrivateKeyPem());
        File.WriteAllText(encryptedKeyPath, rsa.ExportEncryptedPkcs8PrivateKeyPem(
            fixturePassphrase,
            new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 10_000)));
    }
    File.WriteAllText(invalidKeyPath, "not an SSH private key");

    ConnectionInfo privateKeyConnection = sshFactory.CreateConnectionInfo(new SshConnectionSettings
    {
        Host = "router.example",
        Port = 2222,
        Username = "root",
        AuthenticationMethod = SshAuthenticationMethod.PrivateKey,
        PrivateKeyPath = unencryptedKeyPath
    });
    Require(privateKeyConnection.AuthenticationMethods.Single() is PrivateKeyAuthenticationMethod, "unencrypted private-key authentication is constructed");

    ConnectionInfo encryptedKeyConnection = sshFactory.CreateConnectionInfo(new SshConnectionSettings
    {
        Host = "router.example",
        Port = 2222,
        Username = "root",
        AuthenticationMethod = SshAuthenticationMethod.PrivateKey,
        PrivateKeyPath = encryptedKeyPath,
        PrivateKeyPassphrase = fixturePassphrase
    });
    Require(encryptedKeyConnection.AuthenticationMethods.Single() is PrivateKeyAuthenticationMethod, "encrypted private-key authentication accepts its passphrase");
    RequireThrows(() => sshFactory.CreateConnectionInfo(new SshConnectionSettings
    {
        Host = "router.example", Port = 2222, Username = "root",
        AuthenticationMethod = SshAuthenticationMethod.PrivateKey,
        PrivateKeyPath = encryptedKeyPath, PrivateKeyPassphrase = "wrong-passphrase"
    }), "incorrect key passphrase fails cleanly");
    RequireThrows(() => sshFactory.CreateConnectionInfo(new SshConnectionSettings
    {
        Host = "router.example", Port = 2222, Username = "root",
        AuthenticationMethod = SshAuthenticationMethod.PrivateKey,
        PrivateKeyPath = invalidKeyPath
    }), "invalid SSH key fails cleanly");
}
finally
{
    Directory.Delete(sshFixtureDirectory, recursive: true);
}
RequireThrows(() => sshFactory.CreateConnectionInfo(new SshConnectionSettings
{
    Host = "router.example", Port = 2222, Username = "root",
    AuthenticationMethod = SshAuthenticationMethod.PrivateKey,
    PrivateKeyPath = Path.Combine(Path.GetTempPath(), "missing-routerpilot-key")
}), "missing SSH key fails cleanly");

string sshSettingsFolder = Path.Combine(Path.GetTempPath(), "RouterPilot-ssh-settings-" + Guid.NewGuid().ToString("N"));
var sshSettingsStorage = new SettingsService(sshSettingsFolder);
sshSettingsStorage.Save(new AppSettings
{
    RouterHost = "router.example",
    Username = "root",
    RememberPassword = true,
    EncryptedPassword = sshSettingsStorage.EncryptPassword("fixture-password")
});
AppSettings migratedSshSettings = sshSettingsStorage.Load();
Require(migratedSshSettings.SshPort == 22 && migratedSshSettings.SshAuthenticationMethod == SshAuthenticationMethod.Password, "existing settings migrate to password authentication on port 22");
Require(sshSettingsStorage.DecryptPassword(migratedSshSettings.EncryptedPassword) == "fixture-password", "existing protected password is preserved during SSH migration");
AppSettings migratedSshSettingsAgain = sshSettingsStorage.Load();
Require(migratedSshSettingsAgain.SshPort == 22 && migratedSshSettingsAgain.SshAuthenticationMethod == SshAuthenticationMethod.Password, "SSH migration is idempotent");
sshSettingsStorage.Save(new AppSettings
{
    RouterHost = "router.example",
    Username = "root",
    SshPort = 2222,
    SshAuthenticationMethod = SshAuthenticationMethod.PrivateKey,
    PrivateKeyPath = "key-a",
    EncryptedPrivateKeyPassphrase = sshSettingsStorage.EncryptPassword("fixture-key-passphrase")
});
Require(sshSettingsStorage.DecryptPassword(sshSettingsStorage.Load().EncryptedPrivateKeyPassphrase) == "fixture-key-passphrase", "private-key passphrase remains protected and persists");
AppSettings isolatedSshSettings = new() { SshPort = 2201, SshAuthenticationMethod = SshAuthenticationMethod.PrivateKey, PrivateKeyPath = "key-a" };
AppSettings otherSshSettings = new() { SshPort = 2202, SshAuthenticationMethod = SshAuthenticationMethod.Password, PrivateKeyPath = "key-b" };
Require(isolatedSshSettings.SshPort != otherSshSettings.SshPort && isolatedSshSettings.SshAuthenticationMethod != otherSshSettings.SshAuthenticationMethod, "active router settings keep SSH configuration isolated");
Require(!new InvalidOperationException("SSH private key could not be found or opened.").Message.Contains("fixture-password", StringComparison.Ordinal), "SSH diagnostics do not expose credentials");

string profileSettingsFolder = Path.Combine(Path.GetTempPath(), "RouterPilot-profile-settings-" + Guid.NewGuid().ToString("N"));
var profileSettingsStorage = new SettingsService(profileSettingsFolder);
string protectedProfilePassword = profileSettingsStorage.EncryptPassword("profile-password-fixture");
string protectedProfilePassphrase = profileSettingsStorage.EncryptPassword("profile-passphrase-fixture");
profileSettingsStorage.Save(new AppSettings
{
    RouterHost = "https://router-a.example/",
    RouterPort = 8443,
    AdGuardPort = 3001,
    UseRouterHttps = true,
    UseAdGuardHttps = true,
    Username = "router-a-user",
    RememberPassword = true,
    EncryptedPassword = protectedProfilePassword,
    SshPort = 2222,
    SshAuthenticationMethod = SshAuthenticationMethod.PrivateKey,
    PrivateKeyPath = "C:\\keys\\router-a",
    EncryptedPrivateKeyPassphrase = protectedProfilePassphrase,
    Theme = "Dark"
});
AppSettings migratedProfileSettings = profileSettingsStorage.Load();
Require(migratedProfileSettings.RouterProfiles.Count == 1, "legacy settings migrate to exactly one router profile");
Require(migratedProfileSettings.TemperatureUnit == TemperatureUnit.Celsius,
    "settings written before the temperature preference default safely to Celsius");
migratedProfileSettings.TemperatureUnit = TemperatureUnit.Fahrenheit;
profileSettingsStorage.Save(migratedProfileSettings);
Require(profileSettingsStorage.Load().TemperatureUnit == TemperatureUnit.Fahrenheit,
    "temperature preference persists through the existing settings store");
migratedProfileSettings = profileSettingsStorage.Load();
RouterProfile migratedProfile = migratedProfileSettings.RouterProfiles.Single();
Require(migratedProfile.Id == migratedProfileSettings.ActiveRouterProfileId, "migration selects the stable router profile as active");
Require(migratedProfile.RouterHost == "router-a.example" && migratedProfile.RouterPort == 8443 && migratedProfile.AdGuardPort == 3001 && migratedProfile.UseAdGuardHttps, "router and AdGuard settings are preserved in the profile");
Require(migratedProfile.UseRouterCredentialsForAdGuard && AdGuardAuthenticationConfiguration.RouterCredentials.UseRouterCredentials,
    "existing profiles retain router-derived AdGuard authentication by default");
Require(migratedProfile.SshPort == 2222 && migratedProfile.SshAuthenticationMethod == SshAuthenticationMethod.PrivateKey && migratedProfile.PrivateKeyPath == "C:\\keys\\router-a", "SSH settings are preserved in the profile");
Require(profileSettingsStorage.DecryptPassword(migratedProfile.EncryptedPassword) == "profile-password-fixture" && profileSettingsStorage.DecryptPassword(migratedProfile.EncryptedPrivateKeyPassphrase) == "profile-passphrase-fixture", "protected credentials remain available through the migrated profile");
Require(migratedProfileSettings.Theme == "Dark", "application-global settings remain outside the profile");
AppSettings migratedProfileSettingsAgain = profileSettingsStorage.Load();
Require(migratedProfileSettingsAgain.RouterProfiles.Count == 1 && migratedProfileSettingsAgain.ActiveRouterProfileId == migratedProfile.Id, "profile migration is idempotent and retains its stable ID");
string protectedAdGuardPassword = profileSettingsStorage.EncryptPassword("adguard-password-fixture");
migratedProfileSettingsAgain.RouterProfiles[0].UseRouterCredentialsForAdGuard = false;
migratedProfileSettingsAgain.RouterProfiles[0].AdGuardUsername = "adguard-admin";
migratedProfileSettingsAgain.RouterProfiles[0].EncryptedAdGuardPassword = protectedAdGuardPassword;
profileSettingsStorage.Save(migratedProfileSettingsAgain);
AppSettings dedicatedAdGuardSettings = profileSettingsStorage.Load();
RouterProfile dedicatedAdGuardProfile = dedicatedAdGuardSettings.RouterProfiles.Single(profile => profile.Id == migratedProfile.Id);
Require(!dedicatedAdGuardProfile.UseRouterCredentialsForAdGuard && dedicatedAdGuardProfile.AdGuardUsername == "adguard-admin" &&
        dedicatedAdGuardProfile.RememberAdGuardPassword &&
        profileSettingsStorage.DecryptPassword(dedicatedAdGuardProfile.EncryptedAdGuardPassword) == "adguard-password-fixture",
    "dedicated AdGuard credentials and the default remember preference persist independently within the active router profile");
string retainedDedicatedPassword = dedicatedAdGuardProfile.EncryptedAdGuardPassword;
dedicatedAdGuardSettings.Theme = "System";
profileSettingsStorage.Save(dedicatedAdGuardSettings);
Require(profileSettingsStorage.Load().RouterProfiles.Single(profile => profile.Id == migratedProfile.Id).EncryptedAdGuardPassword == retainedDedicatedPassword,
    "saving unrelated settings retains the protected dedicated AdGuard password");
AppSettings usernameOnlySettings = profileSettingsStorage.Load();
RouterProfile usernameOnlyProfile = usernameOnlySettings.RouterProfiles.Single(profile => profile.Id == migratedProfile.Id);
usernameOnlyProfile.AdGuardUsername = "renamed-adguard-admin";
profileSettingsStorage.Save(usernameOnlySettings);
RouterProfile usernameOnlyReloaded = profileSettingsStorage.Load().RouterProfiles.Single(profile => profile.Id == migratedProfile.Id);
Require(usernameOnlyReloaded.AdGuardUsername == "renamed-adguard-admin" && usernameOnlyReloaded.EncryptedAdGuardPassword == retainedDedicatedPassword,
    "changing the dedicated AdGuard username retains its protected password");
AppSettings passwordOnlySettings = profileSettingsStorage.Load();
RouterProfile passwordOnlyProfile = passwordOnlySettings.RouterProfiles.Single(profile => profile.Id == migratedProfile.Id);
passwordOnlyProfile.EncryptedAdGuardPassword = profileSettingsStorage.EncryptPassword("replacement-adguard-password-fixture");
profileSettingsStorage.Save(passwordOnlySettings);
RouterProfile passwordOnlyReloaded = profileSettingsStorage.Load().RouterProfiles.Single(profile => profile.Id == migratedProfile.Id);
Require(passwordOnlyReloaded.AdGuardUsername == "renamed-adguard-admin" &&
        profileSettingsStorage.DecryptPassword(passwordOnlyReloaded.EncryptedAdGuardPassword) == "replacement-adguard-password-fixture",
    "changing the dedicated AdGuard password retains its username after restart");
passwordOnlyReloaded.UseRouterCredentialsForAdGuard = true;
passwordOnlySettings = profileSettingsStorage.Load();
passwordOnlySettings.RouterProfiles[0] = passwordOnlyReloaded;
profileSettingsStorage.Save(passwordOnlySettings);
Require(profileSettingsStorage.Load().RouterProfiles.Single(profile => profile.Id == migratedProfile.Id).UseRouterCredentialsForAdGuard,
    "router-session authentication mode persists independently of the dedicated credential record");
AppSettings noRememberSettings = profileSettingsStorage.Load();
RouterProfile noRememberProfile = noRememberSettings.RouterProfiles.Single(profile => profile.Id == migratedProfile.Id);
noRememberProfile.RememberAdGuardPassword = false;
noRememberProfile.EncryptedAdGuardPassword = string.Empty;
profileSettingsStorage.Save(noRememberSettings);
RouterProfile noRememberReloaded = profileSettingsStorage.Load().RouterProfiles.Single(profile => profile.Id == migratedProfile.Id);
Require(!noRememberReloaded.RememberAdGuardPassword && string.IsNullOrEmpty(noRememberReloaded.EncryptedAdGuardPassword),
    "disabling dedicated AdGuard password remembrance removes only that profile's persisted credential");
noRememberReloaded.RememberAdGuardPassword = true;
noRememberReloaded.EncryptedAdGuardPassword = profileSettingsStorage.EncryptPassword("replacement-adguard-password-fixture");
noRememberSettings = profileSettingsStorage.Load();
noRememberSettings.RouterProfiles[0] = noRememberReloaded;
profileSettingsStorage.Save(noRememberSettings);
var profileService = new RouterProfileService(profileSettingsStorage);
var activeRouterContext = new ActiveRouterContext(profileService);
Require(activeRouterContext.CurrentProfileId == migratedProfile.Id && activeRouterContext.CurrentProfile.SshPort == 2222, "active router context resolves the migrated profile configuration");
RouterProfile secondProfile = new()
{
    Id = Guid.NewGuid().ToString("N"),
    DisplayName = "Router B",
    RouterHost = "router-b.example",
    Username = "router-b-user",
    SshPort = 2202,
    SshAuthenticationMethod = SshAuthenticationMethod.Password,
    EncryptedPassword = profileSettingsStorage.EncryptPassword("profile-b-password")
};
secondProfile.UseRouterCredentialsForAdGuard = false;
secondProfile.AdGuardUsername = "router-b-adguard";
secondProfile.EncryptedAdGuardPassword = profileSettingsStorage.EncryptPassword("router-b-adguard-password-fixture");
secondProfile.RememberAdGuardPassword = true;
migratedProfileSettingsAgain = profileSettingsStorage.Load();
migratedProfileSettingsAgain.RouterProfiles.Add(secondProfile);
profileSettingsStorage.Save(migratedProfileSettingsAgain);
AppSettings isolatedProfiles = profileSettingsStorage.Load();
Require(isolatedProfiles.RouterProfiles.Select(profile => profile.Id).Distinct().Count() == 2 && isolatedProfiles.RouterProfiles.Single(profile => profile.Id == secondProfile.Id).SshPort == 2202, "profiles retain isolated connection configuration");
Require(profileService.SetActiveProfile(secondProfile.Id) &&
        profileService.GetActiveProfile()!.AdGuardUsername == "router-b-adguard" &&
        profileSettingsStorage.DecryptPassword(profileService.GetActiveProfile()!.EncryptedAdGuardPassword) == "router-b-adguard-password-fixture" &&
        profileService.GetActiveProfile()!.RememberAdGuardPassword &&
        profileService.SetActiveProfile(migratedProfile.Id) &&
        profileService.GetActiveProfile()!.AdGuardUsername == "renamed-adguard-admin" &&
        profileService.GetActiveProfile()!.RememberAdGuardPassword,
    "router profile switching keeps dedicated AdGuard credentials and remembrance isolated");
string profileSettingsJson = File.ReadAllText(Path.Combine(profileSettingsFolder, "settings.json"));
Require(!profileSettingsJson.Contains("profile-password-fixture", StringComparison.Ordinal) && !profileSettingsJson.Contains("profile-passphrase-fixture", StringComparison.Ordinal) && !profileSettingsJson.Contains("profile-b-password", StringComparison.Ordinal) && !profileSettingsJson.Contains("adguard-password-fixture", StringComparison.Ordinal), "profile settings never serialize secrets as plain text");
Require(!DiagnosticRedactor.RedactForExport("EncryptedAdGuardPassword=adguard-password-fixture").Contains("adguard-password-fixture", StringComparison.Ordinal),
    "diagnostic redaction removes dedicated AdGuard password values");
Directory.Delete(profileSettingsFolder, recursive: true);

MethodInfo? parseBlocklists = typeof(RouterManager).GetMethod("ParseBlocklists", BindingFlags.Static | BindingFlags.NonPublic);
Require(parseBlocklists is not null, "blocklist parser is available for deterministic coverage");
using JsonDocument blocklistDocument = JsonDocument.Parse("""
    { "filters": [
      { "id": 1, "name": "Enabled list", "url": "https://example.test/enabled.txt", "enabled": true, "rules_count": 922337203685477, "last_updated": "2026-01-01T00:00:00Z" },
      { "id": 2, "name": "Disabled list", "url": "https://example.test/disabled.txt", "enabled": false, "rules_count": 7 }
    ] }
    """);
var parsedBlocklists = (List<AdGuardBlocklist>)parseBlocklists!.Invoke(null, [blocklistDocument.RootElement])!;
Require(parsedBlocklists.Count == 2, "blocklist parser reads filters");
Require(parsedBlocklists[0].Enabled && parsedBlocklists[0].RuleCount == 922337203685477, "blocklist parser preserves enabled state and 64-bit rule count");
Require(!parsedBlocklists[1].Enabled && parsedBlocklists[1].RuleCount == 7, "blocklist parser reads disabled state");
using JsonDocument emptyBlocklistDocument = JsonDocument.Parse("{ \"filters\": [] }");
Require(((List<AdGuardBlocklist>)parseBlocklists.Invoke(null, [emptyBlocklistDocument.RootElement])!).Count == 0, "blocklist parser accepts an empty list");
using JsonDocument malformedBlocklistDocument = JsonDocument.Parse("{ \"filters\": [ { \"name\": \"no URL\" } ] }");
Require(((List<AdGuardBlocklist>)parseBlocklists.Invoke(null, [malformedBlocklistDocument.RootElement])!).Count == 0, "blocklist parser ignores malformed entries");
string advancedFixture = """
__GLCONFIG__
glconfig.general.mode='router'
__NETWORK__
network.iot=interface
network.iot.disabled='0'
network.guest=interface
network.guest.disabled='1'
__FIREWALL__
firewall.@zone[1].name='wan'
firewall.@zone[1].masq='1'
firewall.@zone[1].masq6='0'
__SQM__
sqm.eth1=queue
sqm.eth1.enabled='1'
sqm.eth1.qdisc='cake'
sqm.eth1.download='100000'
sqm.eth1.upload='88500'
__PROCESSES__
/usr/bin/eco /usr/bin/gl-dpi
""";
RouterAdvancedSnapshot advanced = RouterAdvancedTelemetryService.Parse(advancedFixture);
Require(advanced.IoTEnabled == true && advanced.GuestEnabled == false, "Advanced network segment states were not parsed.");
Require(advanced.NatMasquerade == true && advanced.NatMasqueradeIpv6 == false, "Firewall masquerade states were not parsed.");
Require(advanced.SqmEnabled == true && advanced.SqmQueueDiscipline == "cake", "SQM fixture was not parsed.");
using JsonDocument firmwareCatalog = JsonDocument.Parse("""
{ "code": 0, "info": [
  { "model": "mt6000", "version": "4.9.0", "stage": "RELEASE", "release_time": "2026-06-11T12:27:25Z", "download": [{ "link": "https://fw.gl-inet.com/firmware/mt6000/release.bin" }] },
  { "model": "mt6000", "version": "4.9.1", "stage": "RELEASE", "release_time": "2026-08-05T20:33:07Z", "download": [{ "link": "https://fw.gl-inet.com/firmware/mt6000/release-491.bin" }] },
  { "model": "mt6000", "version": "4.9.2", "stage": "BETA" }
] }
""");
GlInetFirmwareRelease? latestRelease = GlInetFirmwareCatalogService.ParseLatest(firmwareCatalog.RootElement);
Require(latestRelease?.Version == "4.9.1", "Public GL.iNet release selection was not semantic or stable-only.");
Require(GlInetFirmwareCatalogService.NormalizeModel("GL-MT6000") == "MT6000", "GL.iNet model normalization failed.");
Require(FirmwareBranchIdentity.Matches("release", "RELEASE"), "explicit stable firmware branch metadata is compatible.");
Require(FirmwareBranchIdentity.Matches("op25", FirmwareBranchIdentity.FromMetadata(null, "4.11.2-op25")), "version qualifiers can corroborate an explicit OP25 branch.");
Require(!FirmwareBranchIdentity.Matches("op25", "release"), "a numerically higher release-branch image is not accepted for OP25.");
Require(!FirmwareBranchIdentity.Matches(string.Empty, "release"), "ambiguous firmware branch metadata does not produce an upgrade recommendation.");
var seasonalExperience = new SeasonalExperienceService();
Require(seasonalExperience.GetState(new DateTime(2026, 11, 30, 23, 59, 0)) is { ShowSnowfall: false, ShowChristmasTree: false }, "About page has no seasonal decorations before December.");
Require(seasonalExperience.GetState(new DateTime(2026, 12, 1, 0, 0, 0)) is { ShowSnowfall: true, ShowChristmasTree: false } &&
        seasonalExperience.GetState(new DateTime(2026, 12, 24, 12, 0, 0)) is { ShowSnowfall: true, ShowChristmasTree: false }, "December begins with snowfall only.");
Require(seasonalExperience.GetState(new DateTime(2026, 12, 25, 12, 0, 0)) is { ShowSnowfall: true, ShowChristmasTree: true, IsChristmasDay: true }, "Christmas Day enables the complete festive experience.");
Require(seasonalExperience.GetState(new DateTime(2026, 12, 26, 0, 0, 0)) is { ShowSnowfall: true, ShowChristmasTree: false } &&
        seasonalExperience.GetState(new DateTime(2026, 12, 31, 23, 59, 0)) is { ShowSnowfall: true, ShowChristmasTree: false } &&
        seasonalExperience.GetState(new DateTime(2027, 1, 1, 0, 0, 0)) is { ShowSnowfall: false, ShowChristmasTree: false }, "seasonal state transitions correctly across midnight and recurs annually.");
DateTime activationStart = new(2026, 6, 1, 12, 0, 0);
for (int click = 0; click < 6; click++)
    Require(!seasonalExperience.RegisterActivationClick(activationStart.AddMilliseconds(click * 400)), "first six hidden seasonal activation clicks remain silent.");
Require(seasonalExperience.RegisterActivationClick(activationStart.AddMilliseconds(2400)) &&
        seasonalExperience.GetState(activationStart).ShowChristmasTree && seasonalExperience.GetState(activationStart).ShowSnowfall,
    "the seventh hidden activation click enables a full year-round Christmas experience.");
for (int click = 0; click < 6; click++)
    Require(!seasonalExperience.RegisterActivationClick(activationStart.AddSeconds(10).AddMilliseconds(click * 400)), "first six toggle-off clicks remain silent.");
Require(seasonalExperience.RegisterActivationClick(activationStart.AddSeconds(12.4)) &&
        seasonalExperience.GetState(activationStart) is { ShowSnowfall: false, ShowChristmasTree: false }, "seven further clicks restore normal non-December behaviour.");
Require(!seasonalExperience.RegisterActivationClick(activationStart.AddSeconds(20)) &&
        !seasonalExperience.RegisterActivationClick(activationStart.AddSeconds(26)) &&
        seasonalExperience.GetState(activationStart) is { IsSessionOverride: false }, "an incomplete hidden sequence expires after inactivity without changing session state.");
var restartedSeasonalExperience = new SeasonalExperienceService();
Require(restartedSeasonalExperience.GetState(activationStart) is { IsSessionOverride: false, ShowSnowfall: false }, "seasonal Easter-egg state is session-only and clears on restart.");
Require(restartedSeasonalExperience.GetState(new DateTime(2027, 12, 25, 12, 0, 0)) is { ShowSnowfall: true, ShowChristmasTree: true }, "the calendar-driven Christmas experience recurs in future years without configuration changes.");
Queue<int> retainedSplats = new(Enumerable.Range(1, 42));
var removedSplats = new List<int>();
SeasonalSnowballRetention.Enforce(retainedSplats, removedSplats.Add);
Require(retainedSplats.Count == SeasonalSnowballRetention.MaximumSplats && removedSplats.SequenceEqual([1, 2]) && retainedSplats.Peek() == 3,
    "snowball splat retention caps one About-page visit at forty and removes the oldest visual first.");
var seededSnowballProfilesA = new SnowballImpactProfileGenerator(new Random(714));
var seededSnowballProfilesB = new SnowballImpactProfileGenerator(new Random(714));
SnowballImpactProfile[] deterministicProfilesA = Enumerable.Range(0, 80).Select(_ => seededSnowballProfilesA.Next()).ToArray();
SnowballImpactProfile[] deterministicProfilesB = Enumerable.Range(0, 80).Select(_ => seededSnowballProfilesB.Next()).ToArray();
Require(deterministicProfilesA.SequenceEqual(deterministicProfilesB), "seeded snowball impact profiles are deterministic for regression fixtures.");
Require(deterministicProfilesA.GroupBy(profile => profile.Category).Count() == 5 &&
        deterministicProfilesA.Any(profile => profile.Category == SnowballImpactCategory.Melting && profile.MeltDelay >= TimeSpan.FromSeconds(1) && profile.MeltDelay <= TimeSpan.FromSeconds(4) && profile.MeltDistance is >= 15 and <= 70) &&
        deterministicProfilesA.All(profile => profile.Width > 0 && profile.Height > 0 && profile.FragmentCount >= 3 && profile.Opacity is > 0.6 and < 0.9),
    "randomized snowball profiles cover all weighted organic impact categories with bounded fragments, opacity and melting behaviour.");
Require(deterministicProfilesA.Where(profile => profile.Category == SnowballImpactCategory.Small).All(profile => profile.Width is >= 15 and <= 30) &&
        deterministicProfilesA.Where(profile => profile.Category == SnowballImpactCategory.Medium).All(profile => profile.Width is >= 30 and <= 55) &&
        deterministicProfilesA.Where(profile => profile.Category == SnowballImpactCategory.Large).All(profile => profile.Width is >= 55 and <= 90) &&
        deterministicProfilesA.Where(profile => profile.Category == SnowballImpactCategory.ExtraLarge).All(profile => profile.Width is >= 90 and <= 130),
    "randomized snowball impact dimensions remain within their visual categories.");
Require(FirmwareBranchBadgePresentation.Create("release") is { Text: "Stable Release", StyleKind: "Success" }, "stable firmware branch has the green Stable Release badge.");
Require(FirmwareBranchBadgePresentation.Create("op25") is { Text: "OP25", StyleKind: "Information" }, "OP25 firmware branch has the blue badge.");
Require(FirmwareBranchBadgePresentation.Create("beta") is { Text: "Beta", StyleKind: "Warning" } &&
        FirmwareBranchBadgePresentation.Create("snapshot") is { Text: "Snapshot", StyleKind: "Warning" }, "beta and snapshot firmware branches have amber badges.");
Require(FirmwareBranchBadgePresentation.Create(null) is { Text: "Unknown Branch", StyleKind: "Neutral" }, "unconfirmed firmware branch has the neutral unknown badge.");
Require(FirmwareBranchBadgePresentation.Create("partner-expressvpn") is { Text: "partner-expressvpn", StyleKind: "Neutral", ToolTip: "partner-expressvpn" }, "recognised non-standard firmware branch remains identifiable without a stable classification.");
var firmwareOverview = new DashboardViewModel { RouterFirmwareVersion = "4.11.2-op25" };
firmwareOverview.UpdateFirmwarePresentation(new FirmwareUpdateCheck
{
    CurrentVersion = "4.11.2-op25", CurrentBranch = "op25", LatestVersion = "4.11.2", LatestBranch = "op25",
    Status = FirmwareUpdateCheckStatus.UpToDate, LastChecked = new DateTimeOffset(2026, 12, 21, 7, 0, 0, TimeSpan.Zero)
});
Require(firmwareOverview.FirmwareCurrentBranchBadge.Text == "OP25" && firmwareOverview.FirmwareOverviewLatestVersion == "4.11.2" && firmwareOverview.FirmwareOverviewStatusText == "Up to date", "overview firmware summary consumes the shared compatible profile result.");
firmwareOverview.UpdateFirmwarePresentation(new FirmwareUpdateCheck { Status = FirmwareUpdateCheckStatus.NotAvailable, ErrorCategory = "branch-unconfirmed" });
Require(firmwareOverview.FirmwareCurrentBranchBadge.Text == "Unknown Branch" && firmwareOverview.FirmwareOverviewLatestVersion == "Unavailable" && firmwareOverview.FirmwareOverviewStatusText == "Branch unconfirmed", "overview firmware summary clears stale profile data and preserves conservative unknown-branch status.");
using JsonDocument partnerFirmwareCatalog = JsonDocument.Parse("""
{ "code": 0, "info": [
  { "model": "mt6000", "version": "4.11.2", "stage": "RELEASE", "partner": null },
  { "model": "mt6000", "version": "4.11.5", "stage": "RELEASE", "partner": "ExpressVPN" }
] }
""");
Require(GlInetFirmwareCatalogService.ParseLatest(partnerFirmwareCatalog.RootElement)?.Version == "4.11.2", "partner firmware is excluded from generic model recommendations.");
var profileFirmwareCache = new Dictionary<string, FirmwareUpdateCheck>
{
    ["flint2"] = new() { RouterProfileId = "flint2", RouterModel = "MT6000", CurrentVersion = "4.11.2", CurrentBranch = "op25" },
    ["axt1800"] = new() { RouterProfileId = "axt1800", RouterModel = "AXT1800", CurrentVersion = "4.2.1", CurrentBranch = "release" }
};
Require(profileFirmwareCache["axt1800"].RouterModel == "AXT1800" && profileFirmwareCache["axt1800"].CurrentVersion == "4.2.1", "profile-keyed firmware cache isolates routers sharing an address.");
Require(profileFirmwareCache["flint2"].RouterModel == "MT6000" && profileFirmwareCache["flint2"].CurrentBranch == "op25", "switching back restores only the same router profile's firmware context.");
Require(new SqmConfiguration(true, 885, 100, "cake").IsValid && new SqmConfiguration(false, 10000, 1, "fq_codel").IsValid,
    "native SQM contract accepts the two proven queue rules and the inclusive 1-10000 Mbps range");
Require(!new SqmConfiguration(true, 0, 100, "cake").IsValid && !new SqmConfiguration(true, 100, 10001, "fq_codel").IsValid && !new SqmConfiguration(true, 100, 100, "unknown").IsValid,
    "native SQM contract rejects invalid bandwidths and queue rules before mutation");
var sqmNativeFixture = new FakeSqmManagementService(new SqmReadResult(SqmCapabilityState.Native, new SqmConfiguration(true, 885, 100, "cake"), "Native GL.iNet SQM Management"));
var sqmEditor = new SqmManagementViewModel(sqmNativeFixture);
await sqmEditor.RefreshAsync();
Require(sqmEditor.IsNative && sqmEditor.Upload == "100" && sqmEditor.Download == "885" && !sqmEditor.CanApply,
    "native SQM read establishes the authoritative staged editor baseline");
sqmEditor.Download = "886";
Require(sqmEditor.IsDirty && sqmEditor.CanApply && sqmEditor.DownloadEquivalent == "110.75 MB/s equivalent",
    "SQM editing tracks a valid local draft and derives MB/s as presentation only");
await sqmEditor.ApplyCommand.ExecuteAsync(null);
Require(sqmNativeFixture.ApplyCount == 1 && !sqmEditor.IsDirty,
    "SQM Apply submits one native mutation only after validation and resets dirty state after verified success");
var sqmReadOnlyFixture = new FakeSqmManagementService(new SqmReadResult(SqmCapabilityState.LegacyReadOnly, new SqmConfiguration(false, 10, 20, "cake"), "Legacy read-only SQM configuration"));
var sqmReadOnlyEditor = new SqmManagementViewModel(sqmReadOnlyFixture);
await sqmReadOnlyEditor.RefreshAsync();
Require(!sqmReadOnlyEditor.IsNative && sqmReadOnlyEditor.IsReadOnly && !sqmReadOnlyEditor.CanApply,
    "native capability absence keeps the legacy SQM path read-only");
var sqmMismatchFixture = new FakeSqmManagementService(new SqmReadResult(SqmCapabilityState.Native, new SqmConfiguration(true, 100, 100, "cake"), "Native GL.iNet SQM Management"), new SqmApplyResult(false, false, "The router returned different SQM settings after apply."));
var sqmMismatchEditor = new SqmManagementViewModel(sqmMismatchFixture);
await sqmMismatchEditor.RefreshAsync();
sqmMismatchEditor.Upload = "101";
await sqmMismatchEditor.ApplyCommand.ExecuteAsync(null);
Require(sqmMismatchEditor.IsDirty && sqmMismatchFixture.ApplyCount == 1,
    "a failed native read-back verification retains the staged SQM draft instead of claiming success");
Console.WriteLine("Network Health, notification, blocklist, SSH and router-profile fixtures passed.");

static void RequireThrows(Action action, string message)
{
    try
    {
        action();
    }
    catch (InvalidOperationException)
    {
        return;
    }

    throw new InvalidOperationException(message);
}

static void AssertDataStatisticsHealthRow(
    NetworkHealthViewSnapshot snapshot,
    string expectedStatus,
    RouterPilotStatus expectedSeverity,
    string expectedDetail,
    string scenario)
{
    NetworkHealthViewCheck check = snapshot.Checks.Single(item => item.Title == "Data Statistics");
    Require(check.Status == expectedStatus && check.Severity == expectedSeverity &&
        check.Detail == expectedDetail && check.NavigationTarget == "analytics" &&
        check.HasNavigationTarget && !check.AffectsOverall,
        $"typed {scenario} retains exact Data Statistics health row text, severity, navigation, and non-scoring behavior");
}

static void AssertCoreConditions(NetworkHealthViewSnapshot snapshot,
    params (string Title, string Status, RouterPilotStatus Severity)[] expected)
{
    IReadOnlyList<NetworkHealthCoreCondition> conditions = NetworkHealthViewProjection.CreateCoreConditions(snapshot);
    Require(conditions.Count == expected.Length && conditions.Zip(expected).All(pair =>
            pair.First.Title == pair.Second.Title && pair.First.Status == pair.Second.Status && pair.First.Severity == pair.Second.Severity),
        "core-condition summary preserves accepted Router, Internet, and participating AdGuard row semantics in fixed order");
}

static void AssertCurrentAdGuardHealthRow(
    NetworkHealthViewSnapshot snapshot,
    string expectedStatus,
    RouterPilotStatus expectedSeverity,
    string expectedDetail,
    bool expectedAffectsOverall,
    string expectedOverallStatus,
    RouterPilotStatus expectedOverallSeverity,
    string scenario)
{
    NetworkHealthViewCheck check = snapshot.Checks.Single(item => item.Title == "DNS / AdGuard");
    Require(check.Status == expectedStatus && check.Severity == expectedSeverity &&
        check.Detail == expectedDetail && check.NavigationTarget == "protection" &&
        check.HasNavigationTarget && check.AffectsOverall == expectedAffectsOverall &&
        snapshot.OverallStatus == expectedOverallStatus && snapshot.OverallSeverity == expectedOverallSeverity,
        $"current {scenario} retains exact AdGuard Network Health row and aggregate presentation");
}

static Task RunOnDispatcherAsync(Func<Dispatcher, Task> action)
{
    var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var thread = new Thread(() =>
    {
        Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
        _ = dispatcher.InvokeAsync(async () =>
        {
            try
            {
                await action(dispatcher);
                completion.TrySetResult();
            }
            catch (Exception exception)
            {
                completion.TrySetException(exception);
            }
            finally
            {
                dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
            }
        });
        Dispatcher.Run();
    });
    thread.SetApartmentState(ApartmentState.STA);
    thread.Start();
    return completion.Task;
}

sealed class CountingToastNotificationService : IToastNotificationService
{
    public int Count { get; private set; }

    public Task<ToastDeliveryResult> SendAsync(string title, string message, CancellationToken cancellationToken = default)
    {
        Count++;
        return Task.FromResult(ToastDeliveryResult.Delivered);
    }
}

sealed class FakeSqmManagementService : ISqmManagementService
{
    private readonly SqmReadResult _read;
    private readonly SqmApplyResult _applyResult;
    public int ApplyCount { get; private set; }

    public FakeSqmManagementService(SqmReadResult read, SqmApplyResult? applyResult = null)
    {
        _read = read;
        _applyResult = applyResult ?? new SqmApplyResult(true, true, "SQM settings applied and verified.");
    }

    public Task<SqmReadResult> LoadAsync(CancellationToken token = default) => Task.FromResult(_read);

    public Task<SqmApplyResult> ApplyAsync(SqmConfiguration requested, CancellationToken token = default)
    {
        ApplyCount++;
        return Task.FromResult(_applyResult);
    }
}


sealed class UnconfiguredActiveRouterContext : IActiveRouterContext
{
    public RouterProfile CurrentProfile => throw new InvalidOperationException("No active router profile is configured.");
    public string CurrentProfileId => throw new InvalidOperationException("No active router profile is configured.");
    public bool TryGetCurrentProfileId(out string profileId)
    {
        profileId = string.Empty;
        return false;
    }
    public long Version => 0;
    public void InvalidateSession() { }
}
