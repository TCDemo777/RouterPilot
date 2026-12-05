using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using RouterPilot.Models;

namespace RouterPilot.Services;

public sealed class TailscaleStatusService : ITailscaleStatusService
{
    private readonly IRouterManagerProvider _routerProvider;
    private readonly IActiveRouterContext _activeRouter;

    public TailscaleStatusService(IRouterManagerProvider routerProvider, IActiveRouterContext activeRouter)
    { _routerProvider = routerProvider; _activeRouter = activeRouter; }

    public async Task<TailscaleStatus> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        string profileId = _activeRouter.CurrentProfileId;
        long sessionVersion = _activeRouter.Version;
        bool IsCurrent() => profileId == _activeRouter.CurrentProfileId && sessionVersion == _activeRouter.Version;
        RouterManager router;
        try { router = await _routerProvider.GetRouterManagerAsync(cancellationToken).ConfigureAwait(false); }
        catch (Exception exception) when (exception is not OperationCanceledException)
        { return TailscaleStatus.Unavailable("Router communication is unavailable."); }

        string installed = await router.RunReadOnlySshCommandAsync("command -v tailscale 2>/dev/null || true", cancellationToken).ConfigureAwait(false);
        if (!IsCurrent()) return TailscaleStatus.Unavailable("Router session changed while reading Tailscale status.");
        if (installed.StartsWith("SSH_", StringComparison.OrdinalIgnoreCase)) return TailscaleStatus.Unavailable("Router communication is unavailable.");
        if (string.IsNullOrWhiteSpace(installed)) return new(TailscaleState.NotInstalled, "Tailscale is not installed on this router.", string.Empty, string.Empty, string.Empty, [], []);

        string version = VersionFromOutput(await router.RunReadOnlySshCommandAsync("tailscale version 2>/dev/null || true", cancellationToken).ConfigureAwait(false));
        string installedDaemonBinaryVersion = VersionFromOutput(await router.RunReadOnlySshCommandAsync("tailscaled --version 2>/dev/null || true", cancellationToken).ConfigureAwait(false));
        string runningDaemonVersion = VersionFromOutput(await router.RunReadOnlySshCommandAsync("tailscale version --daemon 2>/dev/null || true", cancellationToken).ConfigureAwait(false));
        string json = await router.RunReadOnlySshCommandAsync("tailscale status --json 2>/dev/null || true", cancellationToken).ConfigureAwait(false);
        if (!IsCurrent()) return TailscaleStatus.Unavailable("Router session changed while reading Tailscale status.");
        if (json.Contains("unknown flag", StringComparison.OrdinalIgnoreCase) || json.Contains("invalid option", StringComparison.OrdinalIgnoreCase))
            return new TailscaleStatus(TailscaleState.Incompatible, "This Tailscale version does not provide compatible status information.", version, string.Empty, string.Empty, [], []) { InstalledDaemonBinaryVersion = installedDaemonBinaryVersion, RunningDaemonVersion = runningDaemonVersion };
        if (string.IsNullOrWhiteSpace(json))
        {
            string process = await router.RunReadOnlySshCommandAsync("pidof tailscaled 2>/dev/null || true", cancellationToken).ConfigureAwait(false);
            return string.IsNullOrWhiteSpace(process)
                ? new TailscaleStatus(TailscaleState.Stopped, "The Tailscale service is not running.", version, string.Empty, string.Empty, [], []) { InstalledDaemonBinaryVersion = installedDaemonBinaryVersion, RunningDaemonVersion = runningDaemonVersion }
                : new TailscaleStatus(TailscaleState.NeedsLogin, "Tailscale is available but is not connected to a Tailnet.", version, string.Empty, string.Empty, [], []) { InstalledDaemonBinaryVersion = installedDaemonBinaryVersion, RunningDaemonVersion = runningDaemonVersion };
        }
        TailscaleStatus parsed = ParseStatus(json, version) with { InstalledDaemonBinaryVersion = installedDaemonBinaryVersion, RunningDaemonVersion = runningDaemonVersion };
        if (parsed.State == TailscaleState.Connected && parsed.Addresses.Count == 0)
        {
            string addresses = await router.RunReadOnlySshCommandAsync("tailscale ip 2>/dev/null || true", cancellationToken).ConfigureAwait(false);
            if (!IsCurrent()) return TailscaleStatus.Unavailable("Router session changed while reading Tailscale status.");
            parsed = parsed with { Addresses = addresses.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).Where(x => x.Length > 0).ToArray() };
        }
        return parsed;
    }

    public static TailscaleStatus ParseStatus(string json, string version = "")
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            JsonElement root = document.RootElement;
            string backend = String(root, "BackendState");
            TailscaleState state = backend switch
            {
                "Running" => TailscaleState.Connected,
                "NeedsLogin" or "NeedsMachineAuth" or "NoState" => TailscaleState.NeedsLogin,
                "Stopped" => TailscaleState.Stopped,
                _ => string.IsNullOrWhiteSpace(backend) ? TailscaleState.Incompatible : TailscaleState.Unavailable
            };
            JsonElement self = root.TryGetProperty("Self", out JsonElement selfValue) ? selfValue : default;
            var addresses = state == TailscaleState.Connected ? Strings(self, "TailscaleIPs") : (IReadOnlyList<string>)[];
            var peers = new List<TailscalePeer>();
            JsonElement peerMap = default;
            bool peerDataAvailable = state == TailscaleState.Connected && root.TryGetProperty("Peer", out peerMap) && peerMap.ValueKind == JsonValueKind.Object;
            if (peerDataAvailable)
                foreach (JsonProperty property in peerMap.EnumerateObject())
                {
                    JsonElement peer = property.Value;
                    peers.Add(new TailscalePeer(String(peer, "HostName"), CleanDns(String(peer, "DNSName")), Strings(peer, "TailscaleIPs"),
                        peer.TryGetProperty("Online", out JsonElement online) && online.ValueKind is JsonValueKind.True or JsonValueKind.False ? online.GetBoolean() : null)
                    { OperatingSystem = String(peer, "OS"), LastSeen = String(peer, "LastSeen"), ConnectionPath = ConnectionPath(peer) });
                }
            string detail = state switch
            {
                TailscaleState.Connected => "Connected",
                TailscaleState.NeedsLogin => "Tailscale is available but is not connected to a Tailnet.",
                TailscaleState.Stopped => "The Tailscale service is not running.",
                _ => "Tailscale status is currently unavailable."
            };
            return new(state, detail, version, state == TailscaleState.Connected ? String(self, "HostName") : string.Empty, state == TailscaleState.Connected ? CleanDns(String(self, "DNSName")) : string.Empty, addresses, peers) { PeerDataAvailable = peerDataAvailable };
        }
        catch (JsonException) { return new(TailscaleState.Incompatible, "This Tailscale version does not provide compatible status information.", version, string.Empty, string.Empty, [], []); }
    }

    private static string String(JsonElement value, string name) => value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out JsonElement item) && item.ValueKind == JsonValueKind.String ? item.GetString() ?? string.Empty : string.Empty;
    private static string ConnectionPath(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty("Relay", out JsonElement relay)) return string.Empty;
        if (relay.ValueKind == JsonValueKind.String) return relay.GetString() ?? string.Empty;
        if (relay.ValueKind == JsonValueKind.True) return "Relay";
        if (relay.ValueKind == JsonValueKind.False) return "Direct";
        return string.Empty;
    }
    private static IReadOnlyList<string> Strings(JsonElement value, string name) => value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out JsonElement item) && item.ValueKind == JsonValueKind.Array ? item.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString() ?? string.Empty).Where(x => x.Length > 0).ToArray() : [];
    private static string CleanDns(string value) => value.TrimEnd('.');
    private static string VersionFromOutput(string output)
    {
        foreach (string line in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            Match match = Regex.Match(line, @"(?<![A-Za-z0-9])v?\d+\.\d+\.\d+(?:\.\d+)?(?:-tiny\.by\.admon\.\d+)?", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
            if (match.Success && TailscaleMaintenanceService.TryParseVersion(match.Value, out _)) return match.Value;
        }
        return string.Empty;
    }
}
