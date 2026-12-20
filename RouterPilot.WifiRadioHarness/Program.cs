using System.Text.Json;
using RouterPilot.Models;
using RouterPilot.Services;

int checks = 0;
void Check(bool condition, string message)
{
    checks++;
    if (!condition) throw new InvalidOperationException(message);
}

static JsonElement? Json(string? value)
{
    if (value is null) return null;
    using JsonDocument document = JsonDocument.Parse(value);
    return document.RootElement.Clone();
}

WifiConfigurationSnapshot Parse(string? config, string? status) => WifiConfigurationParser.Parse(
    "fixture-router", 7, DateTimeOffset.Parse("2026-12-19T12:00:00Z"), Json(config), Json(status), Json(null), Json(null));

static string Radio(string device, string band, string? channel, string? width, int[]? channels, string[]? widths, string? ifaceArray = null)
{
    string channelJson = channel is null ? string.Empty : $",\"channel\":\"{channel}\"";
    string widthJson = width is null ? string.Empty : $",\"htmode\":\"{width}\"";
    string channelsJson = channels is null ? string.Empty : $",\"channels\":[{string.Join(',', channels.Select(value => $"{{\"channel\":{value}}}"))}]";
    string widthsJson = widths is null ? string.Empty : $",\"htmodes\":[{string.Join(',', widths.Select(value => $"\"{value}\""))}]";
    return $"{{\"device\":\"{device}\",\"band\":\"{band}\"{channelJson}{widthJson}{channelsJson}{widthsJson}{ifaceArray ?? string.Empty}}}";
}

static string Config(params string[] radios) => $"{{\"result\":{{\"res\":[{string.Join(',', radios)}]}}}}";
static string Status(params string[] entries) => $"{{\"result\":{{\"res\":[{string.Join(',', entries)}]}}}}";

int[] channelNumbers24 = Enumerable.Range(1, 13).ToArray();
int[] channelNumbers5 = Enumerable.Range(36, 27).Select(index => 36 + ((index - 36) * 4)).Where(value => value <= 140).ToArray();
string flint24 = Radio("mt798611", "2G", "0", "20", channelNumbers24, []);
string flint5 = Radio("mt798612", "5G", "auto", "HE160", channelNumbers5, []);
WifiConfigurationSnapshot flint = Parse(Config(flint24, flint5), Status(
    "{\"band\":\"2G\",\"channel\":\"4\",\"state\":\"ready\"}",
    "{\"band\":\"5G\",\"channel\":\"64\",\"state\":\"ready\"}"));
Check(flint.Radios.Count == 2 && flint.Freshness == WifiConfigurationFreshness.Current,
    "Flint 2 fixtures should produce two current physical radio records.");
WifiConfiguredRadio radio24 = flint.Radios[0];
WifiConfiguredRadio radio5 = flint.Radios[1];
Check(radio24.Device == "mt798611" && radio24.DeviceDisplay == "Radio mt798611" && radio24.BandDisplay == "2.4 GHz" &&
      radio24.ConfiguredChannelMode == "Automatic" && radio24.ConfiguredManualChannelDisplay == string.Empty &&
      radio24.OperatingChannelDisplay == "Channel 4" && radio24.ChannelWidthDisplay == "20 MHz" &&
      radio24.FirmwareAdvertisedChannelsDisplay == "Firmware-advertised channels: " + string.Join(", ", channelNumbers24),
    "2.4 GHz auto channel fixture was not projected accurately.");
Check(radio5.Device == "mt798612" && radio5.BandDisplay == "5 GHz" &&
      radio5.ConfiguredChannelMode == "Automatic" && radio5.OperatingChannelDisplay == "Channel 64" &&
      radio5.ChannelWidthDisplay == "160 MHz" && radio5.SupportedWidthsDisplay == string.Empty,
    "5 GHz auto channel fixture should separate runtime channel and omit unreturned width choices.");
Check(radio24.OperationalStatusDisplay == "Ready" && radio5.OperationalStatusDisplay == "Ready" &&
      !radio24.OperatingChannelDisplay.Contains('0') && !radio5.OperatingChannelDisplay.Contains('0'),
    "Operating status or channel normalization rendered a zero channel.");
WifiConfigurationSnapshot zeroRuntimeChannel = Parse(Config(Radio("zero-runtime", "2G", "0", "20", [1, 6, 11], null)),
    Status("{\"band\":\"2G\",\"channel\":\"0\",\"state\":\"ready\"}"));
Check(zeroRuntimeChannel.Radios[0].OperatingChannelDisplay == "Unknown",
    "A zero-valued operating channel must be shown as unknown, never as channel zero.");

WifiConfigurationSnapshot manual = Parse(Config(Radio("radio-manual", "5G", "36", "VHT80", [36, 40, 44, 48], ["VHT20", "VHT40", "VHT80"])),
    Status("{\"band\":\"5G\",\"channel\":\"40\",\"state\":\"up\"}"));
Check(manual.Radios[0].ConfiguredChannelMode == "Manual" && manual.Radios[0].IsManualChannel &&
      manual.Radios[0].ConfiguredManualChannelDisplay == "Channel 36" &&
      manual.Radios[0].OperatingChannelDisplay == "Channel 40" &&
      manual.Radios[0].SupportedWidthsDisplay == "Supported widths: VHT20, VHT40, VHT80",
    "Manual channel, separate operating channel or returned width choices were not represented correctly.");

WifiConfigurationSnapshot otherBand = Parse(Config(Radio("radio6", "6G", "5", "EHT320", [1, 5, 9], ["EHT320"])),
    Status("{\"band\":\"6G\",\"channel\":\"5\",\"state\":\"ready\"}"));
Check(otherBand.Radios[0].BandDisplay == "6 GHz" && otherBand.Radios[0].ConfiguredChannelMode == "Manual" &&
      otherBand.Radios[0].ChannelWidthDisplay == "320 MHz" && otherBand.Radios[0].OperatingChannelDisplay == "Channel 5",
    "Other-band radio values were not handled generically.");

string sharedIfaces = ",\"ifaces\":[{\"name\":\"main\",\"ssid\":\"Synthetic main\"},{\"name\":\"guest\",\"ssid\":\"Synthetic guest\"}]";
WifiConfigurationSnapshot sharedRadio = Parse(Config(Radio("shared-phy", "2G", "auto", "HE20", [1, 6, 11], null, sharedIfaces)),
    Status("{\"band\":\"2G\",\"channel\":\"6\",\"state\":\"ready\"}"));
Check(sharedRadio.Radios.Count == 1 && sharedRadio.Interfaces.Count == 2 &&
      sharedRadio.Interfaces.All(item => item.RadioDevice == "shared-phy"),
    "Multiple SSIDs were incorrectly duplicated as physical radio cards.");

string roleIfaces = ",\"ifaces\":[" +
    "{\"name\":\"main-if\",\"ssid\":\"Shared SSID\",\"guest\":false,\"iot\":false}," +
    "{\"name\":\"guest-if\",\"ssid\":\"Guest-named SSID\",\"guest\":true,\"iot\":false}," +
    "{\"name\":\"iot-if\",\"ssid\":\"Shared SSID\",\"guest\":false,\"iot\":\"1\"}," +
    "{\"name\":\"conflict-if\",\"ssid\":\"Conflict\",\"guest\":true,\"iot\":true}," +
    "{\"name\":\"unknown-if\",\"ssid\":\"My Guest WiFi\"}]";
WifiConfigurationSnapshot roles = Parse(
    Config(Radio("role-phy", "2G", "auto", "HE20", [1, 6, 11], null, roleIfaces)),
    Status("{\"band\":\"2G\",\"channel\":\"6\",\"state\":\"ready\"}"));
Check(roles.Interfaces.Select(item => item.RoleDisplay).SequenceEqual(["Main", "Guest", "IoT", "Unknown", "Unknown"]),
    "Configured Main, Guest and IoT roles must come only from explicit flags; missing or conflicting flags stay Unknown.");
WifiRadioInfo[] roleTelemetry =
[
    new() { Radio = "role-phy", Interface = "main-if", Ssid = "Shared SSID", Band = "2.4 GHz", Status = "Active" },
    new() { Radio = "role-phy", Interface = "guest-if", Ssid = "Guest-named SSID", Band = "2.4 GHz", Status = "Disabled" },
    new() { Radio = "role-phy", Interface = "iot-if", Ssid = "Shared SSID", Band = "2.4 GHz", Status = "Active" },
    new() { Radio = "role-phy", Interface = "unknown-if", Ssid = "My Guest WiFi", Band = "2.4 GHz", Status = "Active" }
];
WifiConfigurationTelemetryProjection.ApplyNetworkRoles(roles, roleTelemetry);
Check(roleTelemetry.Select(item => item.NetworkRoleDisplay).SequenceEqual(["Main", "Guest", "IoT", "Unknown"]),
    "Operational and inactive SSIDs must share roles through radio/interface identity, not SSID wording.");
Check(roleTelemetry.Select(item => item.RoleDisplay).SequenceEqual(["Main", "Guest", "IoT", "Unknown"]),
    "Operational role badges must expose the same display property used by configured-network badge styling.");
bool roleDisplayNotified = false;
var roleNotificationProbe = new WifiRadioInfo { Radio = "role-phy", Interface = "main-if", Ssid = "Shared SSID", Band = "2.4 GHz", Status = "Active" };
roleNotificationProbe.PropertyChanged += (_, args) => roleDisplayNotified |= args.PropertyName == nameof(WifiRadioInfo.RoleDisplay);
WifiConfigurationTelemetryProjection.ApplyNetworkRoles(roles, [roleNotificationProbe]);
Check(roleDisplayNotified && roleNotificationProbe.RoleDisplay == "Main",
    "operational role changes notify the shared WPF badge display binding");
roleTelemetry[0].Clients.Add(new WifiClientInfo { MacAddress = "02:00:00:00:00:01", Name = "Main client" });
roleTelemetry[1].Status = "Active";
roleTelemetry[1].Band = "5 GHz";
roleTelemetry[1].Clients.Add(new WifiClientInfo { MacAddress = "02:00:00:00:00:02", Name = "Guest client" });
roleTelemetry[2].Band = "6 GHz";
roleTelemetry[2].Clients.Add(new WifiClientInfo { MacAddress = "02:00:00:00:00:03", Name = "IoT client" });
roleTelemetry[3].Band = "60 GHz";
roleTelemetry[3].Clients.Add(new WifiClientInfo { MacAddress = "02:00:00:00:00:04", Name = "Unclassified client" });
var duplicateMloObservation = new WifiRadioInfo { Radio = "mlo-secondary", Interface = "mlo1", Band = "6 GHz", Status = "Active" };
duplicateMloObservation.Clients.Add(new WifiClientInfo { MacAddress = "02:00:00:00:00:02", Name = "Guest client" });
WifiClientDistributionSummary distribution = WifiClientDistributionProjection.Project(roleTelemetry.Append(duplicateMloObservation)).Summary;
Check(distribution.Total == 4 && distribution.Band24 == 1 && distribution.Band5 == 0 && distribution.Band6 == 1 &&
      distribution.OtherFrequency == 2 && distribution.Main == 1 && distribution.Guest == 1 && distribution.IoT == 1 &&
      distribution.UnknownRole == 1 && distribution.Band24 + distribution.Band5 + distribution.Band6 + distribution.OtherFrequency == distribution.Total &&
      distribution.Main + distribution.Guest + distribution.IoT + distribution.UnknownRole == distribution.Total,
    $"Frequency and explicit role distributions reconcile independently and deduplicate a client observed on multiple MLO interfaces: {distribution}.");
roleTelemetry[1].Clients.Add(new WifiClientInfo { MacAddress = "02:00:00:00:00:01", Name = "Main client" });
WifiClientDistributionSummary ambiguousDistribution = WifiClientDistributionProjection.Project(roleTelemetry).Summary;
Check(ambiguousDistribution.Total == 4 && ambiguousDistribution.Main == 0 && ambiguousDistribution.Guest == 1 &&
      ambiguousDistribution.IoT == 1 && ambiguousDistribution.UnknownRole == 2 && ambiguousDistribution.OtherFrequency == 2,
    "A multi-interface client with conflicting explicit roles or frequencies is counted once in Unknown rather than arbitrarily assigned.");
Check(WifiClientDistributionProjection.Project([]).Summary.Total == 0 &&
      WifiRecommendationPresentation.ResolveDeviceName("Living Room TV", "router-host", "02:00:00:00:00:01") == "Living Room TV" &&
      WifiRecommendationPresentation.ResolveDeviceName("Unknown device", "phone-host", "02:00:00:00:00:01") == "phone-host" &&
      WifiRecommendationPresentation.ResolveDeviceName("Unknown device", "Unknown device", "02:00:00:00:00:01") == "02:00:00:00:00:01" &&
      WifiRecommendationPresentation.ResolveDeviceName("Unknown device", "Unknown device", "-") == "Unknown device" &&
      WifiRecommendationPresentation.CanOpenDetails("02:00:00:00:00:01") && !WifiRecommendationPresentation.CanOpenDetails("phone-host"),
    "Empty Wi-Fi distributions and recommendation name/identity fallbacks preserve only reliable MAC navigation.");
WifiRadioInfo clipboardRadio = new() { Ssid = "Synthetic SSID", Band = "5 GHz", Channel = "44", Security = "sae-mixed", Status = "Active" };
var clipboardInfo = WifiNetworkClipboardInfo.From(clipboardRadio);
WifiNetworkClipboardInfo configuredClipboardInfo = WifiNetworkClipboardInfo.From(roles.Interfaces[0] with { HasPassword = true });
Check(clipboardInfo.Tooltip.Contains("Synthetic SSID", StringComparison.Ordinal) &&
      clipboardInfo.Tooltip.Contains("WPA2/WPA3 Personal", StringComparison.Ordinal) &&
      clipboardInfo.ValueFor("Channel") == "Channel 44" && clipboardInfo.Summary.Contains("Network role: Unknown", StringComparison.Ordinal) &&
      !clipboardInfo.Summary.Contains("fixture-secret", StringComparison.OrdinalIgnoreCase) &&
      !configuredClipboardInfo.HasChannel && !configuredClipboardInfo.Summary.Contains("Password", StringComparison.OrdinalIgnoreCase),
    "Network tooltip and clipboard projection contain labelled non-sensitive values and omit unavailable configured channel data.");
WifiConfigurationTelemetryProjection.ApplyNetworkRoles(roles with { Availability = "Refresh failed; showing last verified configuration." }, roleTelemetry);
Check(roleTelemetry.All(item => item.NetworkRole == WifiNetworkRole.Unknown),
    "Stale configuration must not be applied as a current operational role.");

WifiConfigurationSnapshot missing = Parse(Config(Radio("missing", "2G", null, null, null, null)), Status());
Check(missing.Freshness == WifiConfigurationFreshness.Current &&
      missing.Radios[0].ConfiguredChannelMode == "Unknown" && missing.Radios[0].OperatingChannelDisplay == "Unknown" &&
      missing.Radios[0].ChannelWidthDisplay == "Unknown" && missing.Radios[0].FirmwareAdvertisedChannelsDisplay == string.Empty &&
      missing.Radios[0].SupportedWidthsDisplay == string.Empty && missing.Radios[0].OperationalStatusDisplay == "Unknown",
    "Missing field values should stay unknown and must not be inferred.");

WifiConfigurationSnapshot statusMissing = Parse(Config(Radio("status-missing", "2G", "auto", "HE20", [1, 6, 11], null)), null);
Check(statusMissing.Radios[0].OperatingChannelDisplay == "Unavailable" &&
      statusMissing.Radios[0].OperationalStatusDisplay == "Unavailable",
    "Unavailable runtime telemetry must be distinguished from unknown values.");
WifiConfigurationSnapshot statusUnsupported = Parse(Config(Radio("status-unsupported", "2G", "auto", "HE20", [1, 6, 11], null)),
    "{\"result\":[-32601,\"Method not found\"]}");
Check(statusUnsupported.Radios[0].OperatingChannelDisplay == "Unsupported" &&
      statusUnsupported.Radios[0].OperationalStatusDisplay == "Unsupported",
    "Unsupported runtime telemetry must remain distinct from unavailable or unknown.");

WifiConfigurationSnapshot unsupported = Parse("{\"result\":[-32601,\"Method not found\"]}", null);
Check(unsupported.Freshness == WifiConfigurationFreshness.Unsupported &&
      unsupported.FreshnessDisplay == "Unsupported by router",
    "Unsupported configuration RPC state was not preserved.");
WifiConfigurationSnapshot unavailable = Parse(null, null);
Check(unavailable.Freshness == WifiConfigurationFreshness.Unavailable && unavailable.FreshnessDisplay == "Unavailable",
    "Unavailable configuration read was not distinguished from unknown.");
WifiConfigurationSnapshot unknown = Parse("{\"result\":{}}", null);
Check(unknown.Freshness == WifiConfigurationFreshness.Unknown && unknown.FreshnessDisplay == "Unknown",
    "Malformed or incomplete configuration should remain unknown.");
WifiConfigurationSnapshot stale = flint with { Availability = "Refresh failed; showing last verified configuration." };
Check(stale.Freshness == WifiConfigurationFreshness.Stale && stale.FreshnessDisplay.StartsWith("Stale ·", StringComparison.Ordinal),
    "Last verified values after refresh failure should be identified as stale.");

Console.WriteLine($"Wi-Fi radio presentation harness passed {checks} checks.");
