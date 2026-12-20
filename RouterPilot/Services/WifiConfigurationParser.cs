using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using RouterPilot.Models;

namespace RouterPilot.Services;

/// <summary>Parses read-only GL.iNet Wi-Fi RPC responses into a credential-redacted snapshot.</summary>
public static class WifiConfigurationParser
{
    private static readonly byte[] PasswordTokenKey = RandomNumberGenerator.GetBytes(32);

    internal static (WifiDiscoveryState State, string Detail) ParseInstalledWriterEvidence(string output)
    {
        if (output.Contains("RPW_SOURCE_UNAVAILABLE", StringComparison.Ordinal))
            return (WifiDiscoveryState.Unknown, "Installed Wi-Fi RPC handler source is unavailable for read-only inspection.");
        string[] required = ["set_config", "iface_name", "ssid", "key", "encryption", "hidden", "enabled", "init", "random_bssid",
            "invalid iface_name", "invalid ssid", "invalid key", "invalid encryption", "invalid hidden", "invalid enabled", "invalid random_bssid", "err_code"];
        if (required.All(name => output.Contains($"RPW_HAS:{name}", StringComparison.Ordinal)))
            return (WifiDiscoveryState.Supported, "Installed handler includes set_config validation for the required network fields; no live write was attempted.");
        if (output.Contains("RPW_MISSING:set_config", StringComparison.Ordinal))
            return (WifiDiscoveryState.Unsupported, "Installed router handler did not expose set_config.");
        if (output.Contains("RPW_MISSING:", StringComparison.Ordinal))
            return (WifiDiscoveryState.Unknown, "Installed router handler did not provide complete field evidence; editing is disabled.");
        return (WifiDiscoveryState.TemporarilyUnavailable, "Installed router handler could not be inspected.");
    }
    public static WifiConfigurationSnapshot Parse(
        string profileId, long contextVersion, DateTimeOffset observedAt,
        JsonElement? configResponse, JsonElement? statusResponse,
        JsonElement? mloResponse, JsonElement? subnetResponse)
    {
        var evidence = new List<WifiRpcEvidence>();
        JsonElement? config = Payload(configResponse, "wifi.get_config", evidence);
        JsonElement? status = Payload(statusResponse, "wifi.get_status", evidence);
        JsonElement? mlo = Payload(mloResponse, "wifi.get_mlo_config", evidence);
        JsonElement? subnets = Payload(subnetResponse, "vlan_subnet.get_subnets", evidence);
        var radios = new List<WifiConfiguredRadio>();
        var interfaces = new List<WifiConfiguredInterface>();
        var mloInterfaces = new List<WifiMloInterface>();
        var subnetItems = new List<WifiConfiguredSubnet>();
        var fields = new List<WifiConfigurationField>();

        if (config is JsonElement configRoot && TryArray(configRoot, "res", out JsonElement radioArray))
        {
            foreach (JsonElement radio in radioArray.EnumerateArray())
            {
                string band = Text(radio, "band");
                string device = Text(radio, "device");
                JsonElement runtime = FindBy(status, "band", band);
                WifiDiscoveryState runtimeState = evidence.FirstOrDefault(item => item.Method == "wifi.get_status")?.State
                    ?? WifiDiscoveryState.Unknown;
                radios.Add(new WifiConfiguredRadio(device, band, Text(radio, "channel"), Text(radio, "htmode"),
                    Text(radio, "hwmode"), Text(radio, "txpower"), Text(runtime, "state"), Text(runtime, "channel"),
                    IntArray(radio, "channels", "channel"), StringArray(radio, "htmodes"), StringArray(radio, "hwmodes"), StringArray(radio, "encryptions"))
                {
                    OperationalReadState = runtimeState
                });
                AddField(fields, "Band", band, "wifi.get_config", "Band support is model/firmware-specific; verify write API and allowed values.", "May disconnect clients on the affected radio.");
                AddField(fields, "Radio channel", Text(radio, "channel"), "wifi.get_config", "Readback does not establish write support; validate against advertised channels and DFS rules.", "Channel changes may restart the radio and disconnect clients.");
                AddField(fields, "Channel width", Text(radio, "htmode"), "wifi.get_config", "Readback does not establish write support; validate against htmodes.", "Width changes may restart the radio.");
                AddField(fields, "Wireless mode", Text(radio, "hwmode"), "wifi.get_config", "Readback does not establish write support; validate against hwmodes.", "Mode changes may restart the radio or make clients incompatible.");
                AddField(fields, "Transmission power", Text(radio, "txpower"), "wifi.get_config", "No write support verified.", "May affect coverage and regulatory compliance.");
                AddField(fields, "Radio enabled", Text(radio, "disabled"), "wifi.get_config", "Radio-level enablement was not established by the returned interface fields.", "Disabling a radio disconnects every client on it.");
                if (TryArray(radio, "ifaces", out JsonElement ifaceArray))
                    foreach (JsonElement iface in ifaceArray.EnumerateArray())
                    {
                        interfaces.Add(CreateInterface(profileId, contextVersion, iface, band, device));
                        AddField(fields, "SSID", Text(iface, "ssid"), "wifi.get_config", "Readback does not establish write support.", "SSID changes affect connected clients.");
                        AddField(fields, "Password configured", HasCredential(iface, "key") ? "Yes" : "No / unknown", "wifi.get_config (key presence only)", "Credential value intentionally discarded; write support not verified.", "Changing a password disconnects clients; secret must not be logged or retained by discovery.");
                        AddField(fields, "Security", Text(iface, "encryption"), "wifi.get_config", "Validate security mode and required credential constraints before any future write.", "May force client reauthentication or incompatibility.");
                        AddField(fields, "Hidden SSID", BoolText(iface, "hidden"), "wifi.get_config", "Readback does not establish write support.", "May affect client discovery and reconnection.");
                    }
            }
        }

        if (subnets is JsonElement subnetRoot && TryArray(subnetRoot, "subnets", out JsonElement subnetArray))
            foreach (JsonElement item in subnetArray.EnumerateArray())
                subnetItems.Add(new WifiConfiguredSubnet(Text(item, "display_name"), BoolText(item, "enabled"),
                    BoolText(item, "isolate"), Text(item, "wan_access_mode"), FirstText(item, "ip", "gateway"), Text(item, "netmask")));

        if (mlo is JsonElement mloRoot)
        {
            AddField(fields, "Multi-link operation", BoolText(mloRoot, "mlo_bandsupport"), "wifi.get_mlo_config", "Read API only; no MLO write capability established.", "MLO changes may disrupt all linked bands and clients.");
            if (TryArray(mloRoot, "ifaces", out JsonElement mloArray))
                foreach (JsonElement iface in mloArray.EnumerateArray())
                {
                    string networkType = NetworkRole(iface);
                    mloInterfaces.Add(new WifiMloInterface(Text(iface, "name"), BoolText(iface, "mlo_enable"),
                        Text(iface, "mlo_band"), Text(iface, "ssid"), Text(iface, "encryption"), networkType, BoolText(iface, "hidden")));
                }
        }

        string availability = config is not null ? "Configuration read" : "Configuration unavailable";
        return new WifiConfigurationSnapshot(profileId, contextVersion, observedAt, radios, interfaces, mloInterfaces, subnetItems, evidence, fields, availability);
    }

    internal static WifiNetworkCurrentState? ParseInterfaceForMutation(
        JsonElement response, string profileId, long contextVersion, string interfaceName)
    {
        var evidence = new List<WifiRpcEvidence>();
        JsonElement? payload = Payload(response, "wifi.get_config", evidence);
        if (payload is not JsonElement root || !TryArray(root, "res", out JsonElement radios)) return null;
        foreach (JsonElement radio in radios.EnumerateArray())
        {
            if (!TryArray(radio, "ifaces", out JsonElement ifaces)) continue;
            foreach (JsonElement iface in ifaces.EnumerateArray())
            {
                if (!string.Equals(Text(iface, "name"), interfaceName, StringComparison.Ordinal)) continue;
                string band = Text(radio, "band");
                return new WifiNetworkCurrentState
                {
                    SafeState = CreateInterface(profileId, contextVersion, iface, band, Text(radio, "device")),
                    Key = Text(iface, "key"),
                    RandomBssid = OptionalBool(iface, "random_bssid"),
                    Initialized = OptionalBool(iface, "init")
                };
            }
        }
        return null;
    }

    /// <summary>Extracts a key only for a caller that has already established an explicit user action.</summary>
    internal static string? ParseInterfacePassword(JsonElement response, string interfaceName)
    {
        var evidence = new List<WifiRpcEvidence>();
        JsonElement? payload = Payload(response, "wifi.get_config", evidence);
        if (payload is not JsonElement root || !TryArray(root, "res", out JsonElement radios)) return null;
        foreach (JsonElement radio in radios.EnumerateArray())
        {
            if (!TryArray(radio, "ifaces", out JsonElement ifaces)) continue;
            foreach (JsonElement iface in ifaces.EnumerateArray())
                if (string.Equals(Text(iface, "name"), interfaceName, StringComparison.Ordinal))
                    return iface.TryGetProperty("key", out JsonElement key) && key.ValueKind == JsonValueKind.String
                        ? key.GetString() : null;
        }
        return null;
    }

    private static WifiConfiguredInterface CreateInterface(string profileId, long contextVersion, JsonElement iface, string band, string radioDevice)
    {
        string role = NetworkRole(iface);
        string name = Text(iface, "name");
        string key = Text(iface, "key");
        return new WifiConfiguredInterface(name, Text(iface, "ssid"), band,
            BoolText(iface, "enabled"), role, Text(iface, "encryption"), BoolText(iface, "hidden"), key.Length > 0)
        {
            RadioDevice = radioDevice,
            PasswordToken = CreatePasswordToken(profileId, contextVersion, name, key)
        };
    }

    private static string NetworkRole(JsonElement iface)
    {
        bool? guest = OptionalBool(iface, "guest");
        bool? iot = OptionalBool(iface, "iot");
        if (guest == true && iot == true) return "Unknown";
        if (guest == true) return "Guest";
        if (iot == true) return "IoT";
        return guest == false && iot == false ? "Main" : "Unknown";
    }

    private static byte[] CreatePasswordToken(string profileId, long contextVersion, string interfaceName, string key)
    {
        using var hmac = new HMACSHA256(PasswordTokenKey);
        return hmac.ComputeHash(Encoding.UTF8.GetBytes($"{profileId}\0{contextVersion}\0{interfaceName}\0{key}"));
    }

    private static bool? OptionalBool(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out JsonElement value)) return null;
        if (value.ValueKind is JsonValueKind.True or JsonValueKind.False) return value.GetBoolean();
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int number)) return number != 0;
        if (value.ValueKind == JsonValueKind.String)
        {
            string text = value.GetString() ?? string.Empty;
            if (bool.TryParse(text, out bool boolean)) return boolean;
            if (int.TryParse(text, out number)) return number != 0;
        }
        return null;
    }

    private static JsonElement? Payload(JsonElement? response, string method, List<WifiRpcEvidence> evidence)
    {
        if (response is not JsonElement root || root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("result", out JsonElement result))
        { evidence.Add(new(method, response is null ? WifiDiscoveryState.TemporarilyUnavailable : WifiDiscoveryState.Unknown, "No complete RPC result.")); return null; }
        if (result.ValueKind == JsonValueKind.Array)
        {
            JsonElement[] values = result.EnumerateArray().ToArray();
            if (values.Length > 1 && values[0].ValueKind == JsonValueKind.Number && values[0].TryGetInt32(out int code) && code != 0)
            {
                bool explicitlyMissing = code == -32601 || values[^1].ToString().Contains("method not found", StringComparison.OrdinalIgnoreCase);
                evidence.Add(new(method, explicitlyMissing ? WifiDiscoveryState.Unsupported : WifiDiscoveryState.Unknown,
                    explicitlyMissing ? "Router explicitly reported that this method is not available." : "Router returned an unsuccessful result; support is unknown."));
                return null;
            }
            result = values.Length > 1 ? values[^1] : values.FirstOrDefault();
        }
        if (result.ValueKind == JsonValueKind.Object && result.TryGetProperty("res", out _))
        { evidence.Add(new(method, WifiDiscoveryState.Supported, "Read response received.")); return result; }
        if (result.ValueKind == JsonValueKind.Object)
        { evidence.Add(new(method, WifiDiscoveryState.Supported, "Read response received.")); return result; }
        evidence.Add(new(method, WifiDiscoveryState.Unknown, "Response shape was incomplete.")); return null;
    }

    private static void AddField(List<WifiConfigurationField> fields, string name, string value, string source, string validation, string disruption) =>
        fields.Add(new(name, string.IsNullOrWhiteSpace(value) ? "Unknown" : value,
            string.IsNullOrWhiteSpace(value) || value == "Unknown" || value == "No / unknown" ? WifiDiscoveryState.Unknown : WifiDiscoveryState.Supported, source,
            "Not verified; read support is not evidence of write support.", validation, disruption));
    private static bool HasCredential(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String && !string.IsNullOrEmpty(v.GetString());
    private static JsonElement FindBy(JsonElement? array, string key, string value) => array is JsonElement a && TryArray(a, "res", out JsonElement items)
        ? items.EnumerateArray().FirstOrDefault(x => string.Equals(Text(x, key), value, StringComparison.OrdinalIgnoreCase)) : default;
    private static bool TryArray(JsonElement e, string name, out JsonElement array)
    {
        if (e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out array) && array.ValueKind == JsonValueKind.Array) return true;
        array = default;
        return false;
    }
    private static string Text(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out JsonElement v) && v.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined) ? v.ToString() : string.Empty;
    private static string FirstText(JsonElement e, params string[] names) => names.Select(name => Text(e, name)).FirstOrDefault(value => value.Length > 0) ?? string.Empty;
    private static string BoolText(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out JsonElement v)
        ? v.ValueKind switch { JsonValueKind.True => "Enabled", JsonValueKind.False => "Disabled", JsonValueKind.Number => v.TryGetInt32(out int number) ? number == 0 ? "Disabled" : "Enabled" : "Unknown", JsonValueKind.String => v.GetString() ?? "Unknown", _ => "Unknown" } : "Unknown";
    private static IReadOnlyList<int> IntArray(JsonElement e, string arrayName, string valueName) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(arrayName, out JsonElement array) && array.ValueKind == JsonValueKind.Array
        ? array.EnumerateArray().Select(item => int.TryParse(Text(item, valueName), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) ? value : (int?)null).Where(value => value.HasValue).Select(value => value!.Value).ToArray() : [];
    private static IReadOnlyList<string> StringArray(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out JsonElement array) && array.ValueKind == JsonValueKind.Array
        ? array.EnumerateArray().Select(value => value.ToString()).Where(value => value.Length > 0).ToArray() : [];
}
