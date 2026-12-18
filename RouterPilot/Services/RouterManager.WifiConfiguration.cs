using System.Text.Json;
using RouterPilot.Models;

namespace RouterPilot.Services;

public partial class RouterManager
{
    /// <summary>Reads GL.iNet Wi-Fi configuration APIs. This method never invokes a write/reload API.</summary>
    public async Task<WifiConfigurationSnapshot> ReadWifiConfigurationAsync(
        string routerProfileId, long contextVersion, CancellationToken cancellationToken = default)
    {
        string sid = await _sessionService.GetAdminTokenAsync(cancellationToken).ConfigureAwait(false);
        JsonElement? config = await Read("wifi", "get_config").ConfigureAwait(false);
        JsonElement? status = await Read("wifi", "get_status").ConfigureAwait(false);
        JsonElement? mlo = await Read("wifi", "get_mlo_config").ConfigureAwait(false);
        JsonElement? subnets = await Read("vlan_subnet", "get_subnets").ConfigureAwait(false);
        WifiConfigurationSnapshot snapshot = WifiConfigurationParser.Parse(routerProfileId, contextVersion, DateTimeOffset.UtcNow,
            config, status, mlo, subnets);
        (WifiDiscoveryState writeState, string writeDetail) = await DiscoverInstalledWifiWriterAsync(cancellationToken).ConfigureAwait(false);
        _devLog?.Write(RouterPilotDevLogCategory.Router, "WifiConfiguration.WriterCapability",
            $"Read-only installed-handler validation evidence: state={writeState}; {writeDetail}", RouterPilotDevLogLevel.Debug);
        return snapshot with
        {
            SetConfigWriteSupport = writeState,
            Evidence = snapshot.Evidence.Append(new WifiRpcEvidence("wifi.set_config (installed handler read)", writeState, writeDetail)).ToArray()
        };

        async Task<JsonElement?> Read(string service, string method)
        {
            try
            {
                using JsonDocument document = await _sessionService.CallAsync(sid, service, method, cancellationToken).ConfigureAwait(false);
                return document.RootElement.Clone();
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception exception)
            {
                _devLog?.Write(RouterPilotDevLogCategory.Router, "WifiConfiguration.ReadUnavailable",
                    $"Read-only Wi-Fi capability method unavailable: {service}.{method}; category={exception.GetType().Name}",
                    RouterPilotDevLogLevel.Debug);
                return null;
            }
        }
    }

    internal async Task<WifiNetworkCurrentState?> ReadWifiNetworkForMutationAsync(
        string interfaceName, string profileId, long contextVersion, CancellationToken cancellationToken)
    {
        string sid = await _sessionService.GetAdminTokenAsync(cancellationToken).ConfigureAwait(false);
        using JsonDocument document = await _sessionService.CallAsync(sid, "wifi", "get_config", cancellationToken).ConfigureAwait(false);
        return WifiConfigurationParser.ParseInterfaceForMutation(document.RootElement, profileId, contextVersion, interfaceName);
    }

    /// <summary>Reads one current Wi-Fi key on explicit user request. The value is not cached, logged or added to a snapshot.</summary>
    internal async Task<string?> ReadWifiNetworkPasswordAsync(
        string interfaceName, string profileId, long contextVersion, CancellationToken cancellationToken)
    {
        string sid = await _sessionService.GetAdminTokenAsync(cancellationToken).ConfigureAwait(false);
        using JsonDocument document = await _sessionService.CallAsync(sid, "wifi", "get_config", cancellationToken).ConfigureAwait(false);
        return WifiConfigurationParser.ParseInterfacePassword(document.RootElement, interfaceName);
    }

    internal async Task<int> SetWifiNetworkAsync(WifiSetConfigPayload payload, CancellationToken cancellationToken)
    {
        string sid = await _sessionService.GetAdminTokenAsync(cancellationToken).ConfigureAwait(false);
        using JsonDocument document = await _sessionService.CallAsync(sid, "wifi", "set_config", payload.ToRpcParameters(), cancellationToken).ConfigureAwait(false);
        JsonElement root = document.RootElement;
        if (root.TryGetProperty("error", out JsonElement rpcError))
            return rpcError.TryGetProperty("code", out JsonElement errorCode) && errorCode.TryGetInt32(out int code) ? code : -1;
        if (!root.TryGetProperty("result", out JsonElement result)) return -1;
        if (result.ValueKind == JsonValueKind.Array)
        {
            JsonElement[] entries = result.EnumerateArray().ToArray();
            result = entries.Length == 0 ? default : entries[^1];
        }
        if (result.ValueKind == JsonValueKind.Object && result.TryGetProperty("err_code", out JsonElement appCode) && appCode.TryGetInt32(out int value))
            return value;
        return 0;
    }

    private async Task<(WifiDiscoveryState State, string Detail)> DiscoverInstalledWifiWriterAsync(CancellationToken cancellationToken)
    {
        const string command = "f=/usr/lib/oui-httpd/rpc/wifi; if [ ! -r $f ]; then echo RPW_SOURCE_UNAVAILABLE; else for n in set_config iface_name ssid key encryption hidden enabled init random_bssid 'invalid iface_name' 'invalid ssid' 'invalid key' 'invalid encryption' 'invalid hidden' 'invalid enabled' 'invalid random_bssid' err_code; do if grep -a -F -q \"$n\" $f; then echo RPW_HAS:$n; else echo RPW_MISSING:$n; fi; done; fi";
        try
        {
            string output = await _ssh.RunCommandAsync(command, cancellationToken).ConfigureAwait(false);
            return WifiConfigurationParser.ParseInstalledWriterEvidence(output);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception exception)
        {
            return (WifiDiscoveryState.TemporarilyUnavailable, $"Read-only handler inspection unavailable ({exception.GetType().Name}).");
        }
    }
}
