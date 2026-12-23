using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Drawing;
using System.Collections.ObjectModel;
using System.ComponentModel;
using ZXing.Windows.Compatibility;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using RouterPilot.Models;
using RouterPilot.Presentation;
using RouterPilot.Services;
using RouterPilot.ViewModels;

static void Require(bool condition, string message)
{
    if (!condition)
        throw new InvalidOperationException(message);
}

// Query Log client filtering must use the AdGuard endpoint, never a friendly
// label. These calls exercise the same predicate used by the production view.
var duplicateNameOne = new QueryLogEntry { ClientName = "Kitchen speaker", ClientAddress = "192.0.2.40" };
var duplicateNameTwo = new QueryLogEntry { ClientName = "Kitchen speaker", ClientAddress = "192.0.2.41" };
Require(ProtectionViewModel.MatchesQueryLogClientIdentity(duplicateNameOne, "192.0.2.40") &&
        !ProtectionViewModel.MatchesQueryLogClientIdentity(duplicateNameTwo, "192.0.2.40"),
    "Query Log selection does not leak history between duplicate friendly names");
Require(ProtectionViewModel.MatchesQueryLogClientIdentity(
            new QueryLogEntry { ClientAddress = "[2001:db8::40]:53" }, "2001:db8::40") &&
        ProtectionViewModel.MatchesQueryLogClientIdentity(
            new QueryLogEntry { ClientAddress = "192.0.2.40:53" }, "192.0.2.40"),
    "Query Log filtering normalizes IPv4 and IPv6 endpoints");
Require(ProtectionViewModel.MatchesQueryLogClientIdentity(duplicateNameTwo, string.Empty),
    "Clearing the Query Log client filter returns all clients");
string protectionViewModelSource = File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "RouterPilot", "ViewModels", "ProtectionViewModel.cs"));
string protectionViewXaml = File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "RouterPilot", "Views", "ProtectionView.xaml"));
string protectionViewCodeBehind = File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "RouterPilot", "Views", "ProtectionView.xaml.cs"));
Require(protectionViewModelSource.Contains("SelectedQueryLogClientIdentity", StringComparison.Ordinal) &&
        protectionViewModelSource.Contains("requestVersion != _queryLogRequestVersion", StringComparison.Ordinal) &&
        protectionViewXaml.Contains("SelectedValuePath=\"Identity\"", StringComparison.Ordinal) &&
        protectionViewXaml.Contains("<ComboBox.ItemTemplate>", StringComparison.Ordinal) &&
        protectionViewXaml.Contains("Click=\"ViewInsightsClientActivity_Click\"", StringComparison.Ordinal),
    "production navigation, SelectedValue binding, and stale-query safeguards are wired to endpoint identities");
int topClientsOffset = protectionViewXaml.IndexOf("ItemsSource=\"{Binding TopClientsPreview", StringComparison.Ordinal);
int topDomainsOffset = protectionViewXaml.IndexOf("ItemsSource=\"{Binding TopQueriedDomainsPreview", StringComparison.Ordinal);
int topClientsEnd = protectionViewXaml.IndexOf("TopClientsEmptyText", topClientsOffset, StringComparison.Ordinal);
int topDomainsEnd = protectionViewXaml.IndexOf("TopQueriedDomainsEmptyText", topDomainsOffset, StringComparison.Ordinal);
Require(topClientsOffset >= 0 && topDomainsOffset >= 0 &&
        topClientsEnd > topClientsOffset && topDomainsEnd > topDomainsOffset &&
        protectionViewXaml.IndexOf("Tag=\"{Binding Mode=OneWay}\" Click=\"ViewInsightsClientActivity_Click\"", topClientsOffset, StringComparison.Ordinal) is int topClientsRoute && topClientsRoute >= topClientsOffset && topClientsRoute < topClientsEnd &&
        protectionViewXaml.IndexOf("Tag=\"{Binding Name, Mode=OneWay}\" Click=\"ViewInsightsDomainActivity_Click\"", topDomainsOffset, StringComparison.Ordinal) is int topDomainsRoute && topDomainsRoute >= topDomainsOffset && topDomainsRoute < topDomainsEnd &&
        protectionViewCodeBehind.Contains("ApplyQueryLogNavigation(clientAddress: client.Address)", StringComparison.Ordinal),
    "Most Active Clients uses the endpoint-selection route and does not populate the domain filter");
const int blockedServiceFixtureCount = 1_000;
BlockedServiceItem[] blockedCatalogue = Enumerable.Range(0, blockedServiceFixtureCount)
    .Select(index => new BlockedServiceItem
    {
        Id = $"service-{index:D4}", Name = $"Service {index:D4}", Category = $"Category {index % 12:D2}",
        IconSvg = "", GroupId = $"group-{index % 5}"
    }).ToArray();
var blockedEnabledIds = blockedCatalogue.Where((_, index) => index % 7 == 0)
    .Select(service => service.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
var oldRefreshCollection = new ObservableCollection<BlockedServiceItem>(blockedCatalogue);
int legacyCollectionEvents = 0;
oldRefreshCollection.CollectionChanged += (_, _) => legacyCollectionEvents++;
var legacyRefreshTimer = Stopwatch.StartNew();
oldRefreshCollection.Clear();
foreach (BlockedServiceItem definition in blockedCatalogue)
    oldRefreshCollection.Add(new BlockedServiceItem
    {
        Id = definition.Id, Name = definition.Name, Category = definition.Category,
        IconSvg = definition.IconSvg, GroupId = definition.GroupId,
        IsBlocked = blockedEnabledIds.Contains(definition.Id), SavedIsBlocked = blockedEnabledIds.Contains(definition.Id)
    });
legacyRefreshTimer.Stop();
var reconciledCollection = new ObservableCollection<BlockedServiceItem>(blockedCatalogue);
int reconciledCollectionEvents = 0;
reconciledCollection.CollectionChanged += (_, _) => reconciledCollectionEvents++;
IReadOnlyList<BlockedServiceItem> stableServices = BlockedServiceCatalogueReconciler.Reconcile(
    reconciledCollection, blockedCatalogue, blockedEnabledIds, out bool firstCollectionChanged, out bool firstStateChanged);
var reconciliationTimer = Stopwatch.StartNew();
IReadOnlyList<BlockedServiceItem> stableRefresh = BlockedServiceCatalogueReconciler.Reconcile(
    reconciledCollection, blockedCatalogue, blockedEnabledIds, out bool repeatedCollectionChanged, out bool repeatedStateChanged);
reconciliationTimer.Stop();
Require(!firstCollectionChanged && firstStateChanged && !repeatedCollectionChanged && !repeatedStateChanged &&
        stableServices.Count == blockedServiceFixtureCount && stableRefresh.Select((item, index) => ReferenceEquals(item, blockedCatalogue[index])).All(same => same) &&
        reconciledCollectionEvents == 0 && legacyCollectionEvents == blockedServiceFixtureCount + 1,
    "Unchanged blocked-service refreshes reuse the same items and avoid the legacy clear-plus-1,000-add collection publication.");
Console.WriteLine($"Blocked Services synthetic refresh ({blockedServiceFixtureCount:N0} items): legacy publication {legacyRefreshTimer.Elapsed.TotalMilliseconds:F1} ms / {legacyCollectionEvents:N0} collection events; unchanged production reconciliation {reconciliationTimer.Elapsed.TotalMilliseconds:F1} ms / {reconciledCollectionEvents} collection events.");
WpfQueryLogSelectionFixture.Verify();
WpfPackagePerformanceFixture.Verify();

using (JsonDocument configFixture = JsonDocument.Parse("""
    {"result":{"res":[{"device":"radio0","band":"2.4GHz","channel":"auto","htmode":"HE20","txpower":"20","hwmode":"11ax","channels":[{"channel":1},{"channel":6}],"htmodes":["HE20","HE40"],"hwmodes":["11ax"],"ifaces":[{"name":"default_radio0","ssid":"Fixture WiFi","enabled":true,"guest":false,"iot":false,"encryption":"psk2","hidden":false,"key":"fixture-secret-that-must-not-escape","random_bssid":true,"init":true}]}]}}
    """))
using (JsonDocument statusFixture = JsonDocument.Parse("""{"result":{"res":[{"band":"2.4GHz","channel":6,"state":"up"}]}}"""))
using (JsonDocument mloFixture = JsonDocument.Parse("""{"result":{"mlo_bandsupport":false,"ifaces":[]}}"""))
using (JsonDocument subnetFixture = JsonDocument.Parse("""{"result":{"subnets":[{"display_name":"Guest","enabled":true,"isolate":true,"wan_access_mode":"allow","ip":"192.0.2.1","netmask":"255.255.255.0"}]}}"""))
{
    WifiConfigurationSnapshot wifiConfig = WifiConfigurationParser.Parse("fixture-router", 7, DateTimeOffset.UtcNow,
        configFixture.RootElement, statusFixture.RootElement, mloFixture.RootElement, subnetFixture.RootElement);
    Require(wifiConfig.Radios.Count == 1 && wifiConfig.Radios[0].SupportedChannels.SequenceEqual([1, 6]) &&
        wifiConfig.Radios[0].SupportedWidths.SequenceEqual(["HE20", "HE40"]),
        "Wi-Fi discovery retains the router-advertised channels and widths without model assumptions");
    Require(wifiConfig.Radios[0].Channel == "auto" && wifiConfig.Radios[0].OperationalChannel == "6" &&
        wifiConfig.Radios[0].OperationalState == "up", "configured and operational Wi-Fi values remain distinct");
    Require(wifiConfig.Interfaces.Single().HasPassword && wifiConfig.Interfaces.Single().Ssid == "Fixture WiFi" &&
        !System.Text.Json.JsonSerializer.Serialize(wifiConfig).Contains("fixture-secret-that-must-not-escape", StringComparison.Ordinal),
        "Wi-Fi configuration snapshots retain only password presence and never the credential value");
    Require(WifiConfigurationParser.ParseInterfacePassword(configFixture.RootElement, "default_radio0") == "fixture-secret-that-must-not-escape" &&
        WifiConfigurationParser.ParseInterfacePassword(configFixture.RootElement, "unknown-interface") is null,
        "on-demand password retrieval reads only the selected authenticated interface and does not alter snapshots");
    WifiConfiguredInterface configuredDisplay = wifiConfig.Interfaces.Single();
    Require(configuredDisplay.RadioDevice == "radio0" && configuredDisplay.NetworkType == "Main" &&
        configuredDisplay.BandDisplay == "2.4 GHz" && configuredDisplay.SecurityDisplay == "WPA2 Personal" &&
        configuredDisplay.VisibilityDisplay == "Visibility: Visible" &&
        WifiConfigurationDisplay.Security("sae-mixed") == "WPA2/WPA3 Personal" &&
        WifiConfigurationDisplay.Security("future-suite") == "future-suite",
        "Wi-Fi friendly labels map known band/security values, derive Main only from explicit role flags, and preserve unknown suites");
    WifiRadioInfo matchedTelemetry = new() { Radio = "radio0", Interface = "phy0-ap0", Ssid = "Fixture WiFi", Band = "2.4 GHz", Status = "Online" };
    matchedTelemetry.Clients.Add(new WifiClientInfo { MacAddress = "02:00:00:00:00:01" });
    matchedTelemetry.Clients.Add(new WifiClientInfo { MacAddress = "02:00:00:00:00:02" });
    WifiConfigurationSnapshot correlated = WifiConfigurationTelemetryProjection.Apply(wifiConfig, [matchedTelemetry]);
    Require(correlated.Interfaces.Single().ConnectedDeviceCount == 2 &&
        correlated.Interfaces.Single().OperationalStatus == RouterPilotStatusPresentation.Active,
        "Wi-Fi config correlation uses verified radio, band and SSID identity to present current existing telemetry");
    WifiConfigurationSnapshot wrongRadio = WifiConfigurationTelemetryProjection.Apply(wifiConfig,
        [new WifiRadioInfo { Radio = "radio9", Interface = "phy0-ap0", Ssid = "Fixture WiFi", Band = "2.4 GHz", Status = "Online" }]);
    Require(wrongRadio.Interfaces.Single().ConnectedDeviceCount is null && wrongRadio.Interfaces.Single().OperationalStatus == "Unknown",
        "Wi-Fi configuration never borrows counts from an SSID match on a different radio");
    WifiConfigurationSnapshot ambiguousConfig = wifiConfig with
    {
        Interfaces = [configuredDisplay, configuredDisplay with { Name = "duplicate-interface" }]
    };
    WifiConfigurationSnapshot ambiguousCorrelation = WifiConfigurationTelemetryProjection.Apply(ambiguousConfig, [matchedTelemetry]);
    Require(ambiguousCorrelation.Interfaces.All(item => item.ConnectedDeviceCount is null && item.OperationalStatus == "Unknown"),
        "Wi-Fi telemetry remains Unknown when radio-and-SSID identity is ambiguous");
    string wifiEditorXaml = File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "RouterPilot", "Views", "WifiNetworkEditorWindow.xaml"));
    string wifiEditorCode = File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "RouterPilot", "Views", "WifiNetworkEditorWindow.xaml.cs"));
    Require(wifiEditorXaml.Contains("RouterPilot.CompactToggleSwitch", StringComparison.Ordinal) &&
        wifiEditorXaml.Contains("presentation:ToggleSwitchVisual.IsOn", StringComparison.Ordinal) &&
        !wifiEditorXaml.Contains("<CheckBox", StringComparison.Ordinal) &&
        wifiEditorCode.Contains("SecurityComboBox.SelectedValue as string", StringComparison.Ordinal) &&
        wifiEditorXaml.Contains("<ComboBox.ItemTemplate><DataTemplate><TextBlock Text=\"{Binding Display}\"", StringComparison.Ordinal) &&
        !wifiEditorXaml.Contains("DisplayMemberPath=", StringComparison.Ordinal) &&
        wifiEditorXaml.Contains("SelectedValuePath=\"Value\"", StringComparison.Ordinal) &&
        wifiEditorXaml.Contains("Current password", StringComparison.Ordinal) &&
        wifiEditorCode.Contains("NoChangesText.Visibility", StringComparison.Ordinal) &&
        wifiEditorCode.Contains("RetrieveCurrentPassword_Click", StringComparison.Ordinal) &&
        wifiEditorCode.Contains("private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false", StringComparison.Ordinal),
        "Wi-Fi editor uses theme-aware switch controls, preserves RPC security values, distinguishes neutral no-change state, and cancels without applying");
    IReadOnlyList<WifiSecurityOption> securityOptions = WifiConfigurationDisplay.SecurityOptions(["psk2", "sae", "sae-mixed", "open"]);
    Require(securityOptions.Select(option => option.Display).SequenceEqual(["WPA2 Personal", "WPA3 Personal", "WPA2/WPA3 Personal", "Open (No security)"]) &&
        securityOptions.Select(option => option.Value).SequenceEqual(["psk2", "sae", "sae-mixed", "open"]) &&
        securityOptions[2].ToString() == "WPA2/WPA3 Personal",
        "Wi-Fi security options display friendly labels while preserving supported router values");
    WifiConfiguredInterface sharingNetwork = configuredDisplay with { Ssid = "Test;SSID: \\\\", Hidden = "Enabled", Security = "sae-mixed" };
    string? sharingPayload = WifiNetworkSharing.BuildPayload(sharingNetwork, "p;ass:word,\\\"");
    Require(sharingPayload == "WIFI:T:WPA;S:Test\\;SSID\\: \\\\\\\\;P:p\\;ass\\:word\\,\\\\\\\";H:true;;" &&
        WifiNetworkSharing.BuildPayload(sharingNetwork with { Security = "future-suite" }, "password") is null &&
        WifiNetworkSharing.BuildPayload(sharingNetwork with { Security = "open" }, string.Empty)?.Contains("T:nopass", StringComparison.Ordinal) == true,
        "Wi-Fi sharing escapes special characters, represents hidden networks, and rejects unsupported security suites");
    byte[]? qrPng = sharingPayload is null ? null : WifiNetworkSharing.CreatePng(sharingPayload);
    Require(qrPng is { Length: > 256 }, "Wi-Fi sharing generates a readable PNG with a QR quiet zone");
    using (var qrStream = new MemoryStream(qrPng!))
    using (var qrBitmap = new Bitmap(qrStream))
    {
        var decoder = new BarcodeReader();
        Require(decoder.Decode(qrBitmap)?.Text == sharingPayload, "synthetic Wi-Fi QR image decodes to the escaped payload");
    }
    string longSsid = new('S', 32);
    string longPassword = new('p', 63);
    string? longPayload = WifiNetworkSharing.BuildPayload(sharingNetwork with { Ssid = longSsid, Hidden = "Disabled" }, longPassword);
    byte[]? longQrPng = longPayload is null ? null : WifiNetworkSharing.CreatePng(longPayload);
    using (var longQrStream = longQrPng is null ? null : new MemoryStream(longQrPng))
    using (var longQrBitmap = longQrStream is null ? null : new Bitmap(longQrStream))
    {
        Require(longQrBitmap is not null && new BarcodeReader().Decode(longQrBitmap)?.Text == longPayload,
            "maximum-length synthetic SSID and password remain readable in the exported QR image");
    }
    string shareWindowXaml = File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "RouterPilot", "Views", "WifiNetworkShareWindow.xaml"));
    string shareWindowCode = File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "RouterPilot", "Views", "WifiNetworkShareWindow.xaml.cs"));
    Require(shareWindowXaml.Contains("Anyone with this QR code", StringComparison.Ordinal) &&
        shareWindowXaml.Contains("Stretch=\"Uniform\"", StringComparison.Ordinal) &&
        shareWindowXaml.Contains("Width=\"264\" Height=\"264\" Background=\"White\" ClipToBounds=\"True\"", StringComparison.Ordinal) &&
        shareWindowXaml.Contains("Width=\"216\" Height=\"216\" HorizontalAlignment=\"Center\" VerticalAlignment=\"Center\" Stretch=\"Uniform\"", StringComparison.Ordinal) &&
        shareWindowXaml.Contains("Border Padding=\"12\" Background=\"White\"", StringComparison.Ordinal) &&
        shareWindowXaml.Contains("StretchDirection=\"DownOnly\"", StringComparison.Ordinal) &&
        shareWindowXaml.Contains("ClipToBounds=\"True\"", StringComparison.Ordinal) &&
        shareWindowXaml.Contains("RenderOptions.BitmapScalingMode=\"NearestNeighbor\"", StringComparison.Ordinal) &&
        shareWindowXaml.Contains("TextTrimming=\"CharacterEllipsis\"", StringComparison.Ordinal) &&
        shareWindowXaml.Contains("ShowPasswordButton\" Width=\"62\"", StringComparison.Ordinal) &&
        wifiEditorXaml.Contains("x:Name=\"ShowPasswordLabel\"", StringComparison.Ordinal) &&
        wifiEditorCode.Contains("ShowPasswordLabel.Text = _showPassword ? \"Hide\" : \"Show\"", StringComparison.Ordinal) &&
        shareWindowCode.Contains("ShowPasswordButton.Content = _shown ? \"Hide\" : \"Show\"", StringComparison.Ordinal) &&
        shareWindowXaml.Contains("CopyPasswordButton\" Width=\"112\"", StringComparison.Ordinal) &&
        shareWindowCode.Contains("Clipboard.SetText", StringComparison.Ordinal) && shareWindowCode.Contains("SaveFileDialog", StringComparison.Ordinal) &&
        shareWindowCode.Contains("ClearSensitiveState", StringComparison.Ordinal),
        "Wi-Fi sharing requires explicit copy/export actions and clears temporary credential state on close");
    Require(wifiConfig.Subnets.Single().ClientIsolation == "Enabled" && wifiConfig.IsForContext("fixture-router", 7) &&
        !wifiConfig.IsForContext("other-router", 7), "subnet data and router context association are preserved");
    WifiConfigurationDraft draft = new("fixture-router", 7, wifiConfig.ObservedAt,
        [new WifiDraftChange("SSID", "default_radio0", "Updated fixture")]);
    WifiApplyPlan plan = WifiConfigurationPlanner.CreatePlan(wifiConfig, draft);
    Require(plan.IsLocallyValid && plan.Changes.Single().BaselineValue == "Fixture WiFi" &&
        plan.Summary.Contains("no write support", StringComparison.OrdinalIgnoreCase),
        "Wi-Fi edit planning is local and explicitly does not establish or dispatch write support");
    WifiConfigurationDraft staleDraft = draft with { RouterProfileId = "other-router" };
    Require(!WifiConfigurationPlanner.CreatePlan(wifiConfig, staleDraft).IsLocallyValid,
        "Wi-Fi plans fail closed after a router context change");
    WifiConfiguredInterface configured = wifiConfig.Interfaces.Single();
    WifiNetworkEditDraft noChange = new()
    {
        RouterProfileId = wifiConfig.RouterProfileId, ContextVersion = wifiConfig.ContextVersion,
        BaselineObservedAt = wifiConfig.ObservedAt, InterfaceName = configured.Name,
        BaselineSsid = configured.Ssid, BaselineSecurity = configured.Security,
        BaselineHidden = configured.Hidden, BaselineEnabled = configured.Enabled
    };
    WifiNetworkEditValidation noChangeValidation = WifiNetworkEditPlanner.Validate(wifiConfig, noChange);
    Require(!noChangeValidation.HasChanges && !noChangeValidation.CanApply && noChangeValidation.Errors.Count > 0,
        "Wi-Fi editor rejects empty drafts and does not enable apply without verified write support");
    WifiNetworkEditDraft changed = new()
    {
        RouterProfileId = wifiConfig.RouterProfileId, ContextVersion = wifiConfig.ContextVersion,
        BaselineObservedAt = wifiConfig.ObservedAt, InterfaceName = configured.Name,
        BaselineSsid = configured.Ssid, BaselineSecurity = configured.Security,
        BaselineHidden = configured.Hidden, BaselineEnabled = configured.Enabled,
        ProposedSsid = "Updated fixture", ProposedPassword = "new-fixture-passphrase"
    };
    WifiNetworkEditValidation blockedWrite = WifiNetworkEditPlanner.Validate(wifiConfig, changed);
    Require(blockedWrite.IsValid && blockedWrite.HasChanges && !blockedWrite.CanApply &&
        blockedWrite.ReviewSummary.Contains("Password will change", StringComparison.Ordinal) &&
        !blockedWrite.ReviewSummary.Contains("new-fixture-passphrase", StringComparison.Ordinal),
        "Wi-Fi review summarizes password changes without exposing the password and blocks unverified router writes");
    Require(WifiNetworkEditPlanner.ValidPassword("abcdefgh") && WifiNetworkEditPlanner.ValidPassword(new string('a', 64)) &&
        !WifiNetworkEditPlanner.ValidPassword("short") && !WifiNetworkEditPlanner.ValidPassword(new string('g', 64)),
        "Wi-Fi password validation accepts supported lengths and 64-digit hexadecimal keys only");
    WifiNetworkEditDraft invalidSsid = new()
    {
        RouterProfileId = wifiConfig.RouterProfileId, ContextVersion = wifiConfig.ContextVersion,
        BaselineObservedAt = wifiConfig.ObservedAt, InterfaceName = configured.Name,
        BaselineSsid = configured.Ssid, BaselineSecurity = configured.Security,
        BaselineHidden = configured.Hidden, BaselineEnabled = configured.Enabled,
        ProposedSsid = new string('x', 33)
    };
    Require(!WifiNetworkEditPlanner.Validate(wifiConfig, invalidSsid).IsValid,
        "Wi-Fi editor rejects SSIDs beyond the supported 32-byte limit");
    WifiNetworkEditDraft unsupportedSecurity = new()
    {
        RouterProfileId = wifiConfig.RouterProfileId, ContextVersion = wifiConfig.ContextVersion,
        BaselineObservedAt = wifiConfig.ObservedAt, InterfaceName = configured.Name,
        BaselineSsid = configured.Ssid, BaselineSecurity = configured.Security,
        BaselineHidden = configured.Hidden, BaselineEnabled = configured.Enabled,
        ProposedSecurity = "future-security-mode"
    };
    Require(!WifiNetworkEditPlanner.Validate(wifiConfig, unsupportedSecurity).IsValid,
        "Wi-Fi editor does not offer or accept security modes absent from router-advertised options");
    WifiConfigurationSnapshot simulatedWritable = wifiConfig with { SetConfigWriteSupport = WifiDiscoveryState.Supported };
    WifiSetConfigPayload? payload = WifiNetworkEditPlanner.BuildPayload(simulatedWritable, changed,
        "retained-fixture-password", currentRandomBssid: true, currentInitialized: true);
    Require(payload is { InterfaceName: "default_radio0", Ssid: "Updated fixture", Encryption: "psk2",
        Key: "new-fixture-passphrase", Hidden: false, Enabled: true, RandomBssid: true, Initialized: true } &&
        payload.ToRpcParameters().Count == 8 && payload.ToRpcParameters().ContainsKey("enabled") &&
        !payload.ToString().Contains(payload.Key, StringComparison.Ordinal),
        "simulated exact wifi.set_config payload preserves complete required fields including enablement and redacts the key diagnostic representation");

    string writerEvidence = string.Join('\n', new[] { "set_config", "iface_name", "ssid", "key", "encryption", "hidden", "enabled", "init", "random_bssid",
        "invalid iface_name", "invalid ssid", "invalid key", "invalid encryption", "invalid hidden", "invalid enabled", "invalid random_bssid", "err_code" }
        .Select(value => $"RPW_HAS:{value}"));
    Require(WifiConfigurationParser.ParseInstalledWriterEvidence(writerEvidence).State == WifiDiscoveryState.Supported &&
        WifiConfigurationParser.ParseInstalledWriterEvidence("RPW_HAS:set_config\nRPW_HAS:ssid").State == WifiDiscoveryState.TemporarilyUnavailable,
        "Wi-Fi editing remains unavailable unless installed handler evidence includes set_config field validation");

    var mutationContext = new HarnessActiveRouterContext("fixture-router", 7);
    var fakeWifiTransport = new HarnessWifiMutationTransport(configured, "fixture-secret-that-must-not-escape");
    var mutationService = new WifiNetworkMutationService(fakeWifiTransport, mutationContext);
    WifiNetworkMutationResult applied = await mutationService.ApplyAsync(simulatedWritable, changed, true);
    Require(applied.Outcome == WifiNetworkMutationOutcome.AppliedAndVerified && applied.Dispatched &&
        fakeWifiTransport.SendCount == 1 && fakeWifiTransport.Current!.SafeState.Ssid == "Updated fixture" &&
        fakeWifiTransport.Current.Key == "new-fixture-passphrase",
        "Mocked staged Wi-Fi apply uses one exact dispatch and requires readback verification");

    var concurrentTransport = new HarnessWifiMutationTransport(configured, "fixture-secret-that-must-not-escape");
    var concurrentService = new WifiNetworkMutationService(concurrentTransport, new HarnessActiveRouterContext("fixture-router", 7));
    WifiNetworkMutationResult[] concurrentApply = await Task.WhenAll(
        concurrentService.ApplyAsync(simulatedWritable, changed, true),
        concurrentService.ApplyAsync(simulatedWritable, changed, true));
    Require(concurrentTransport.SendCount == 1 && concurrentApply.Count(result => result.Dispatched) == 1,
        "Concurrent Wi-Fi apply attempts are serialized so only one mutation is dispatched");

    var changedContext = new HarnessActiveRouterContext("fixture-router", 7);
    var contextTransport = new HarnessWifiMutationTransport(configured, "fixture-secret-that-must-not-escape");
    var contextService = new WifiNetworkMutationService(contextTransport, changedContext);
    changedContext.SwitchTo("other-router", 8);
    WifiNetworkMutationResult contextBlocked = await contextService.ApplyAsync(simulatedWritable, changed, true);
    Require(contextBlocked.Outcome == WifiNetworkMutationOutcome.ConfigurationConflict && contextTransport.SendCount == 0,
        "Wi-Fi apply is blocked without dispatch when active router context changes");

    var conflictTransport = new HarnessWifiMutationTransport(configured, "fixture-secret-that-must-not-escape");
    conflictTransport.ReplaceState(new WifiNetworkCurrentState
    {
        SafeState = conflictTransport.Current!.SafeState with { Ssid = "Changed by another administrator" },
        Key = conflictTransport.Current.Key,
        RandomBssid = true,
        Initialized = true
    });
    var conflictService = new WifiNetworkMutationService(conflictTransport, new HarnessActiveRouterContext("fixture-router", 7));
    WifiNetworkMutationResult conflict = await conflictService.ApplyAsync(simulatedWritable, changed, true);
    WifiNetworkMutationResult notConfirmed = await conflictService.ApplyAsync(simulatedWritable, changed, false);
    Require(conflict.Outcome == WifiNetworkMutationOutcome.ConfigurationConflict && conflictTransport.SendCount == 0 &&
        notConfirmed.Outcome == WifiNetworkMutationOutcome.NotConfirmed && conflictTransport.SendCount == 0,
        "Wi-Fi apply detects pre-write configuration conflicts and requires explicit confirmation before dispatch");

    var lostReplyTransport = new HarnessWifiMutationTransport(configured, "fixture-secret-that-must-not-escape") { LoseReplyAfterApplying = true };
    var lostReplyService = new WifiNetworkMutationService(lostReplyTransport, new HarnessActiveRouterContext("fixture-router", 7));
    WifiNetworkMutationResult lostReply = await lostReplyService.ApplyAsync(simulatedWritable, changed, true);
    WifiNetworkMutationResult readOnlyVerify = await lostReplyService.VerifyReadOnlyAsync(simulatedWritable, changed);
    Require(lostReply.Outcome == WifiNetworkMutationOutcome.AppliedAndVerified &&
        readOnlyVerify.Outcome == WifiNetworkMutationOutcome.AppliedAndVerified && lostReplyTransport.SendCount == 1,
        "A lost Wi-Fi write response is resolved by readback without repeating the dispatch");
}

using (JsonDocument partialConfig = JsonDocument.Parse("""{"result":{"res":[{"band":"future-band","ifaces":[{"ssid":"Open test","encryption":"future-security"}]}]}}"""))
{
    WifiConfigurationSnapshot partial = WifiConfigurationParser.Parse("fixture-router", 8, DateTimeOffset.UtcNow,
        partialConfig.RootElement, null, null, null);
    Require(partial.Radios.Single().Band == "future-band" && partial.Radios.Single().Channel == string.Empty &&
        partial.Interfaces.Single().Security == "future-security" && !partial.Interfaces.Single().HasPassword &&
        partial.Evidence.Any(item => item.Method == "wifi.get_mlo_config" && item.State == WifiDiscoveryState.TemporarilyUnavailable),
        "incomplete responses preserve unknown values, future bands, unknown security strings and unavailable method evidence");
}

using (JsonDocument unsupportedMlo = JsonDocument.Parse("""{"result":[-32601,{}]}"""))
{
    WifiConfigurationSnapshot unsupported = WifiConfigurationParser.Parse("fixture-router", 9, DateTimeOffset.UtcNow,
        null, null, unsupportedMlo.RootElement, null);
    Require(unsupported.Evidence.Single(item => item.Method == "wifi.get_mlo_config").State == WifiDiscoveryState.Unsupported,
        "router-reported unavailable MLO method is distinct from an incomplete or unavailable read");
}

string installed591Fixture = string.Join("\n\n", Enumerable.Range(1, 591).Select(index => $"Package: fixture-{index:D3}\nVersion: 1.0\nStatus: install user installed"));
PluginInventorySnapshot installedWithoutIndex = PluginPackageParser.Merge(
    "__RP_MANAGER:opkg\n" + installed591Fixture + "\n__RP_EXIT:0",
    "__RP_MANAGER:opkg\npermission denied\n__RP_EXIT:1",
    string.Empty);
Require(installedWithoutIndex.InstalledCount == 591 && installedWithoutIndex.InstalledStatus == PluginInventoryAvailability.Available &&
        installedWithoutIndex.IndexStatus == PluginInventoryAvailability.PermissionDenied,
    "591 installed packages remain available and independently report a permission-denied repository index");
PluginInventorySnapshot apkPackages = PluginPackageParser.Merge(
    "__RP_MANAGER:apk\nbase-files-1.0\nrouter-ui-2.0\n__RP_EXIT:0",
    "__RP_MANAGER:unsupported",
    string.Empty);
Require(apkPackages.InstalledCount == 2 && apkPackages.InstalledStatus == PluginInventoryAvailability.Available &&
        apkPackages.IndexStatus == PluginInventoryAvailability.Unsupported,
    "apk installed inventory is read independently when repository-index discovery is unsupported");
PluginInventorySnapshot unsupportedPackages = PluginPackageParser.Merge("__RP_MANAGER:unsupported", "__RP_MANAGER:unsupported", string.Empty);
Require(unsupportedPackages.InstalledStatus == PluginInventoryAvailability.Unsupported && unsupportedPackages.IndexStatus == PluginInventoryAvailability.Unsupported,
    "unsupported package manager is distinct from a failed or empty package inventory");
PluginInventorySnapshot emptyPackages = PluginPackageParser.Merge("__RP_MANAGER:opkg\n__RP_EXIT:0", "__RP_MANAGER:opkg-call\n__RP_EXIT:0", string.Empty);
Require(emptyPackages.InstalledStatus == PluginInventoryAvailability.Available && emptyPackages.IndexStatus == PluginInventoryAvailability.Available &&
        emptyPackages.InstalledCount == 0 && emptyPackages.AvailableCount == 0,
    "successful empty opkg inventory is distinguished from unavailable or not-yet-loaded data");
PluginInventorySnapshot malformedPackages = PluginPackageParser.Merge("__RP_MANAGER:opkg\nnot a package record\n__RP_EXIT:0", "", "");
Require(malformedPackages.InstalledStatus == PluginInventoryAvailability.Failed,
    "malformed package output is not presented as a confirmed empty inventory");
PluginInventorySnapshot failedPackageRead = PluginPackageParser.Merge("__RP_MANAGER:opkg\npermission denied\n__RP_EXIT:13", "", "");
Require(failedPackageRead.InstalledStatus == PluginInventoryAvailability.PermissionDenied,
    "package command permission failure is reported explicitly");
Require(PluginPackageService.BuildProbeCommand("installed").Contains("apk info -v", StringComparison.Ordinal) &&
        PluginPackageService.BuildProbeCommand("installed").Contains("opkg status", StringComparison.Ordinal) &&
        !PluginPackageService.BuildProbeCommand("installed").Contains("install ", StringComparison.OrdinalIgnoreCase) &&
        !PluginPackageService.BuildProbeCommand("available").Contains("update", StringComparison.OrdinalIgnoreCase),
    "package capability probes include read-only opkg/apk detection and do not install or refresh indexes");
string dashboardNavigationXaml = File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "RouterPilot", "Views", "DashboardWindow.xaml"));
string advancedRouterXaml = File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "RouterPilot", "Views", "RouterView.xaml"));
string packagesPresentationXaml = File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "RouterPilot", "Views", "PluginPackagesView.xaml"));
string packagesViewModelSource = File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "RouterPilot", "ViewModels", "PluginPackagesViewModel.cs")).Replace("\r\n", "\n", StringComparison.Ordinal);
string packagesViewCode = File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "RouterPilot", "Views", "PluginPackagesView.xaml.cs"));
int packagesTabStart = advancedRouterXaml.IndexOf("<TabItem Header=\"Packages\">", StringComparison.Ordinal);
int packagesTabEnd = advancedRouterXaml.IndexOf("<TabItem Header=\"Firmware\">", packagesTabStart, StringComparison.Ordinal);
string packagesTabMarkup = packagesTabStart >= 0 && packagesTabEnd > packagesTabStart
    ? advancedRouterXaml[packagesTabStart..packagesTabEnd]
    : string.Empty;
Require(!dashboardNavigationXaml.Contains("ApplicationsButton", StringComparison.Ordinal) &&
        !advancedRouterXaml.Contains("PackageInventoryExpander", StringComparison.Ordinal) &&
        !advancedRouterXaml.Contains("RouterLogsExpander", StringComparison.Ordinal) &&
        advancedRouterXaml.Contains("Header=\"Packages\"", StringComparison.Ordinal) &&
        packagesPresentationXaml.Contains("router's GL.iNet or LuCI interface", StringComparison.Ordinal) &&
        packagesPresentationXaml.Contains("EnableRowVirtualization=\"True\"", StringComparison.Ordinal) &&
        packagesPresentationXaml.Contains("VirtualizationMode=\"Recycling\"", StringComparison.Ordinal) &&
        !packagesPresentationXaml.Contains("InstallCommand", StringComparison.Ordinal) &&
        !packagesPresentationXaml.Contains("RemoveCommand", StringComparison.Ordinal) &&
        !packagesPresentationXaml.Contains("ForceUpdateCommand", StringComparison.Ordinal) &&
        !packagesViewModelSource.Contains("Loaded +=", StringComparison.Ordinal) &&
        !packagesViewCode.Contains("RefreshAsync", StringComparison.Ordinal) &&
        !packagesViewCode.Contains("LoadAsync", StringComparison.Ordinal) &&
        !packagesTabMarkup.Contains("<ScrollViewer", StringComparison.Ordinal),
    "package inventory is dedicated, lazy-loaded and read-only without duplicate legacy view instances");

int packageLoadStarted = 0;
var packageLoadGate = new PluginPackageLoadGate();
Task<int> activePackageLoad = packageLoadGate.RunAsync(async _ =>
{
    Interlocked.Increment(ref packageLoadStarted);
    await Task.Delay(100);
    return 1;
}, CancellationToken.None);
await Task.Yield();
bool overlappingPackageLoadRejected = false;
try
{
    await packageLoadGate.RunAsync(_ => Task.FromResult(2), CancellationToken.None);
}
catch (InvalidOperationException)
{
    overlappingPackageLoadRejected = true;
}
await activePackageLoad;
Require(overlappingPackageLoadRejected && packageLoadStarted == 1,
    "package service load gate rejects a concurrent inventory request");
Require(!packagesPresentationXaml.Contains("Refresh indexes", StringComparison.OrdinalIgnoreCase) &&
        packagesPresentationXaml.Contains("{Binding LoadPackagesButtonText}", StringComparison.Ordinal) &&
        packagesPresentationXaml.Contains("{Binding CanLoadPackages}", StringComparison.Ordinal) &&
        packagesPresentationXaml.Contains("{Binding IsLoading, Converter=", StringComparison.Ordinal) &&
        packagesViewModelSource.Contains("[RelayCommand(CanExecute = nameof(CanLoadPackages))]", StringComparison.Ordinal) &&
        packagesViewModelSource.Contains("CanLoadPackages => !IsLoading && !IsOperating", StringComparison.Ordinal) &&
        packagesViewModelSource.Contains("IsLoading = true;", StringComparison.Ordinal) &&
        packagesViewModelSource.Contains("IsLoading = false;", StringComparison.Ordinal) &&
        packagesViewModelSource.Contains("finally\n        {\n            IsLoading = false;", StringComparison.Ordinal) &&
        packagesViewModelSource.Contains("catch (OperationCanceledException)", StringComparison.Ordinal) &&
        packagesViewModelSource.Contains("_loadCancellation =\n            new CancellationTokenSource(TimeSpan.FromSeconds(60))", StringComparison.Ordinal) &&
        !packagesPresentationXaml.Contains("Click=\"Refresh", StringComparison.Ordinal),
    "package inventory is explicitly loaded by one guarded button without an automatic index refresh action");

Require(!AdGuardCredentialTransportPolicy.RequiresHttpAcknowledgement(useRouterCredentials: true, useHttps: false),
    "router credential HTTP compatibility does not require the dedicated-credential acknowledgement");
Require(!AdGuardCredentialTransportPolicy.RequiresHttpAcknowledgement(useRouterCredentials: false, useHttps: true),
    "dedicated HTTPS credentials do not require the HTTP acknowledgement");
Require(AdGuardCredentialTransportPolicy.RequiresHttpAcknowledgement(useRouterCredentials: false, useHttps: false),
    "dedicated HTTP credentials require an explicit acknowledgement");
Require(!AdGuardCredentialTransportPolicy.IsAcknowledgementValid(false, useRouterCredentials: false, useHttps: false),
    "unacknowledged dedicated HTTP credentials remain blocked");
Require(AdGuardCredentialTransportPolicy.IsAcknowledgementValid(true, useRouterCredentials: false, useHttps: false),
    "acknowledged dedicated HTTP credentials may proceed");
Require(!AdGuardHttpClientSecurityPolicy.AllowAutoRedirect,
    "authenticated AdGuard clients do not automatically follow redirects");

string routerLogFixture = string.Join('\n', Enumerable.Range(0, 130)
    .Select(index => $"<6>Sat router log entry {index}"));
IReadOnlyList<RouterLogEntry> boundedRouterLogs = RouterLogParser.Parse(
    routerLogFixture,
    RouterLogsViewModel.RecentLogCapacity);
Require(boundedRouterLogs.Count == RouterLogsViewModel.RecentLogCapacity,
    "router logs retain the configured bounded capacity");
Require(boundedRouterLogs.First().Message == "router log entry 30" &&
        boundedRouterLogs.Last().Message == "router log entry 129",
    "router logs retain the newest entries while preserving source order before newest-first projection");
Require(boundedRouterLogs.Select(entry => entry.Message).Distinct().Count() == RouterLogsViewModel.RecentLogCapacity,
    "router logs do not duplicate entries while applying the bound");

MethodInfo? hasUsableIp = typeof(RouterPilot.ViewModels.ClientsViewModel).GetMethod(
    "HasUsableClientIp", BindingFlags.Static | BindingFlags.NonPublic);
Require(hasUsableIp is not null, "Clients IP filter helper is available");
bool UsableIp(string? value) => (bool)hasUsableIp!.Invoke(null, new object?[] { value })!;
Require(UsableIp("192.168.1.103") && UsableIp("2001:db8::103"), "IP filter accepts IPv4 and IPv6");
Require(!UsableIp(null) && !UsableIp(string.Empty) && !UsableIp(" ") && !UsableIp("-") && !UsableIp("—") && !UsableIp("N/A"), "IP filter rejects unavailable values");
Require(!UsableIp("1921681103"), "IP filter rejects internal stripped-IP identity keys");
Require(UsableIp("[2001:db8::103]:53"), "IP filter accepts bracketed IPv6 endpoints");

var presenceFixture = Enumerable.Range(1, 7).Select(index => new ClientInfo
{
    MacAddress = $"02:00:00:00:00:{index:X2}", IpAddress = $"192.0.2.{index}",
    ConnectionType = index <= 4 ? "Ethernet" : "5 GHz", WifiNetwork = index <= 4 ? "-" : "Home"
}).Append(new ClientInfo
{
    MacAddress = "02:00:00:00:00:08", IpAddress = "192.0.2.8", ConnectionType = "5 GHz", WifiNetwork = "Home"
}).ToList();
HashSet<string> livePresenceKeys = ClientPresenceProjection.GetLiveIdentityKeys(presenceFixture.Take(7));
List<ClientInfo> projectedOnline = ClientPresenceProjection.SelectOnline(presenceFixture, livePresenceKeys);
Require(projectedOnline.Count == 7 && projectedOnline.Select(ClientPresenceProjection.GetIdentityKey).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 7,
    "seven live devices count online while the offline remembered lease is excluded and duplicate identity projection is unique");
Require(ClientPresenceProjection.SelectOnline(presenceFixture.Append(presenceFixture[0]), livePresenceKeys).Count == 7,
    "repeated observations of one online device do not inflate the current-device count");
HashSet<string> fixtureWifiMacs = projectedOnline.Skip(4).Select(client => LanClientClassifier.NormalizeMac(client.MacAddress)).ToHashSet(StringComparer.OrdinalIgnoreCase);
int fixtureWired = projectedOnline.Count(client => LanClientClassifier.Classify(client.MacAddress, fixtureWifiMacs, client.ConnectionType == "Ethernet" ? "cable" : "") == LanConnectionType.Wired);
int fixtureWifi = projectedOnline.Count(client => LanClientClassifier.Classify(client.MacAddress, fixtureWifiMacs, client.ConnectionType == "Ethernet" ? "cable" : "") == LanConnectionType.WiFi);
Require(fixtureWired == 4 && fixtureWifi == 3, "authoritative attachment evidence yields four wired and three wireless live devices");
Require(LanClientClassifier.Classify("02:00:00:00:00:08", fixtureWifiMacs, "") == LanConnectionType.Unknown,
    "offline status or absent wireless data alone does not infer Ethernet attachment");
Require(LanClientClassifier.Classify("02:00:00:00:00:20", new HashSet<string>(), "") == LanConnectionType.Unknown &&
        LanClientClassifier.Classify("02:00:00:00:00:21", new HashSet<string>(), "cable") == LanConnectionType.Wired,
    "unknown interfaces remain unknown while explicit cable evidence is wired");
MethodInfo? buildRouterClients = typeof(RouterPilot.ViewModels.ClientsViewModel).GetMethod("BuildRouterClients", BindingFlags.Static | BindingFlags.NonPublic);
Require(buildRouterClients is not null, "production client attachment projection helper is available");
List<WifiClientInfo> routerAttachmentFixture = Enumerable.Range(1, 7).Select(index => new WifiClientInfo
{
    Name = $"fixture-{index}", MacAddress = $"02:00:00:00:00:{index:X2}", IpAddress = $"192.0.2.{index}",
    Interface = index <= 4 ? "cable" : "wlan0", Band = index <= 4 ? "-" : "5 GHz", Ssid = index <= 4 ? "-" : "Home"
}).ToList();
List<ClientInfo> productionAttachmentProjection = (List<ClientInfo>)buildRouterClients!.Invoke(null,
    [routerAttachmentFixture, fixtureWifiMacs])!;
Require(productionAttachmentProjection.Count == 7 && productionAttachmentProjection.Count(client => client.IsEthernetConnection) == 4 &&
        productionAttachmentProjection.Count(client => client.IsWifiConnection) == 3,
    "production Clients projection displays four cable-backed Ethernet records and three Wi-Fi station records");
ClientInfo lastKnownWifi = new() { ConnectionType = "Unknown", ConnectionSummaryOverride = "Last known: Wi-Fi • 5 GHz • Home" };
Require(!lastKnownWifi.IsWifiConnection && lastKnownWifi.ConnectionSummary.StartsWith("Last known: Wi-Fi", StringComparison.Ordinal),
    "remembered wireless attachment remains explicitly last known and does not claim current Wi-Fi association");
ClientInfo rememberedWifi = new() { MacAddress = "02:00:00:00:00:08", ConnectionType = "Unknown" };
ClientProfile rememberedWifiProfile = new() { Key = "020000000008", LastKnownConnectionSummary = "Wi-Fi • 5 GHz • Home" };
ClientAttachmentPresentation.ApplyLastKnown(rememberedWifi, rememberedWifiProfile, currentlyOnline: false);
Require(rememberedWifi.ConnectionSummary == "Last known: Wi-Fi • 5 GHz • Home" && !rememberedWifi.IsWifiConnection,
    "production last-known attachment presentation preserves offline Wi-Fi history without claiming a live association");
ClientInfo onlineWifi = new() { MacAddress = "02:00:00:00:00:08", ConnectionType = "5 GHz" };
ClientAttachmentPresentation.ApplyLastKnown(onlineWifi, rememberedWifiProfile, currentlyOnline: true);
Require(string.IsNullOrEmpty(onlineWifi.ConnectionSummaryOverride), "current attachment is not overwritten by last-known presentation");

var parsedDhcpLeases = DhcpLeaseParser.Parse("0 aa:bb:cc:dd:ee:ff 192.168.1.42 *\n");
Require(parsedDhcpLeases.Count == 1 && parsedDhcpLeases[0].IsStatic &&
    parsedDhcpLeases[0].Hostname == "—" && parsedDhcpLeases[0].IpAddress == "192.168.1.42",
    "DHCP lease parser preserves static and unavailable-host semantics");

MethodInfo? parseDhcpConfiguration = typeof(RouterManager).GetMethod("ParseDhcpConfiguration", BindingFlags.Static | BindingFlags.NonPublic);
Require(parseDhcpConfiguration is not null, "DHCP UCI configuration parser is available");
var parsedConfiguration = ((ValueTuple<List<DhcpConfigurationInfo>, List<DhcpReservationInfo>>)parseDhcpConfiguration!.Invoke(null,
    ["dhcp.@host[0]=host\ndhcp.@host[0].mac='AA-BB-CC-DD-EE-01'\ndhcp.@host[0].ip='192.168.1.20'\ndhcp.@host[0].tag='Office Printer'\ndhcp.@host[0].name='unrelated.example'\n"])!);
Require(parsedConfiguration.Item2.Count == 1 && parsedConfiguration.Item2[0].ConfiguredName == "Office Printer" && parsedConfiguration.Item2[0].Hostname == "Office Printer",
    "GL.iNet DHCP host tag is the configured reservation display name, not name");

var configuredLease = new DhcpLeaseInfo { MacAddress = "aa:bb:cc:dd:ee:01", IpAddress = "192.168.1.20", Hostname = "HP1234", ClientName = "HP1234", IsStatic = true };
DhcpConfiguredNameResolver.Apply([configuredLease], [new DhcpReservationInfo { MacAddress = "AA-BB-CC-DD-EE-01", IpAddress = "192.168.1.20", ConfiguredName = "Office Printer", Hostname = "Office Printer" }]);
Require(configuredLease.ConfiguredName == "Office Printer" && configuredLease.ClientName == "Office Printer", "configured UCI name wins over observed DHCP hostname with normalized MAC");
var observedOnlyLease = new DhcpLeaseInfo { MacAddress = "AA:BB:CC:DD:EE:02", IpAddress = "192.168.1.21", Hostname = "NAS", ClientName = "NAS", IsStatic = true };
DhcpConfiguredNameResolver.Apply([observedOnlyLease], [new DhcpReservationInfo { MacAddress = "AA:BB:CC:DD:EE:02", IpAddress = "192.168.1.21", Hostname = "—" }]);
Require(observedOnlyLease.ConfiguredName is null && observedOnlyLease.ClientName == "NAS", "observed hostname remains the fallback without a configured name");
var unavailableNameLease = new DhcpLeaseInfo { MacAddress = "AA:BB:CC:DD:EE:03", IpAddress = "192.168.1.22", Hostname = "—", ClientName = "—", IsStatic = true };
DhcpConfiguredNameResolver.Apply([unavailableNameLease], Array.Empty<DhcpReservationInfo>());
Require(unavailableNameLease.ClientName == "—", "missing configured and observed names display an em dash");
var duplicateLease = new DhcpLeaseInfo { MacAddress = "AA:BB:CC:DD:EE:04", IpAddress = "192.168.1.23", Hostname = "Observed", ClientName = "Observed", IsStatic = true };
DhcpConfiguredNameResolver.Apply([duplicateLease], [new DhcpReservationInfo { MacAddress = "AA:BB:CC:DD:EE:04", IpAddress = "192.168.1.23", ConfiguredName = "First" }, new DhcpReservationInfo { MacAddress = "aa-bb-cc-dd-ee-04", IpAddress = "192.168.1.23", ConfiguredName = "Second" }]);
Require(duplicateLease.ConfiguredName is null && duplicateLease.ClientName == "Observed", "duplicate reservation identities are not guessed");

var reservationFixture = new List<DhcpReservationInfo>
{
    new() { MacAddress = "AA:BB:CC:DD:EE:11", IpAddress = "192.168.1.31", ConfiguredName = "GL Printer", Hostname = "GL Printer" },
    new() { MacAddress = "AA:BB:CC:DD:EE:12", IpAddress = "192.168.1.32", Hostname = "—" },
    new() { MacAddress = "AA:BB:CC:DD:EE:13", IpAddress = "192.168.1.33", Hostname = "—" },
    new() { MacAddress = "AA:BB:CC:DD:EE:14", IpAddress = "192.168.1.34", Hostname = "—" }
};
var reservationLeaseFixture = new[]
{
    new DhcpLeaseInfo { MacAddress = "AA:BB:CC:DD:EE:11", Hostname = "old-printer", ClientName = "old-printer" },
    new DhcpLeaseInfo { MacAddress = "AA:BB:CC:DD:EE:12", Hostname = "luci-nas", ClientName = "luci-nas" },
    new DhcpLeaseInfo { MacAddress = "AA:BB:CC:DD:EE:13", Hostname = "luci-tv", ClientName = "luci-tv" },
    new DhcpLeaseInfo { MacAddress = "AA:BB:CC:DD:EE:14", Hostname = "luci-laptop", ClientName = "luci-laptop" }
};
MethodInfo? applyObservedReservationNames = typeof(DashboardViewModel).GetMethod("ApplyObservedLeaseNames", BindingFlags.Static | BindingFlags.NonPublic);
Require(applyObservedReservationNames is not null, "reservation hostname association helper is available");
applyObservedReservationNames!.Invoke(null, [reservationFixture, reservationLeaseFixture]);
Require(reservationFixture.Select(reservation => reservation.Hostname).SequenceEqual(new[] { "GL Printer", "luci-nas", "luci-tv", "luci-laptop" }),
    "configured GL hostname and exact-MAC LuCI observed hostnames display on all four reservations");
Require(reservationFixture.Skip(1).Zip(reservationLeaseFixture.Skip(1)).All(pair => ClientIdentity.MacEquals(pair.First.MacAddress, pair.Second.MacAddress)),
    "View client identity and DHCP reservation hostname association use the same exact MAC identities");

var routerNames = ClientConfiguredNameResolver.RouterByMac([
    new DhcpReservationInfo { MacAddress = "aa:bb:cc:dd:ee:ff", IpAddress = "192.168.1.20", ConfiguredName = "Office Printer" }]);
Require(routerNames.TryGetValue("AABBCCDDEEFF", out string? routerConfigured) && routerConfigured == "Office Printer", "router configured names normalize MAC identities");
var adGuardNames = ClientConfiguredNameResolver.AdGuardByIdentity([
    new ClientInfo { Name = "Lounge Television", MacAddress = "AA:BB:CC:DD:EE:FF", IsConfiguredAdGuardClient = true },
    new ClientInfo { Name = "IP-only client", IpAddress = "192.168.1.25", IsConfiguredAdGuardClient = true },
    new ClientInfo { Name = "CIDR must not match", IpAddress = "192.168.1.0/24", IsConfiguredAdGuardClient = true }]);
Require(adGuardNames.ByMac.TryGetValue("AABBCCDDEEFF", out string? adGuardConfigured) && adGuardConfigured == "Lounge Television" &&
    adGuardNames.ByIp.TryGetValue("192.168.1.25", out string? ipConfigured) && ipConfigured == "IP-only client" && !adGuardNames.ByIp.ContainsKey("192.168.1.0/24"),
    "configured AdGuard names use only exact MAC or IP identities, never CIDR");
Require(ClientNamePresentation.Resolve(ClientNameSource.Automatic, "LGwebOSTV", "Living Room TV", "Lounge Television") == "LGwebOSTV" &&
    ClientNamePresentation.Resolve(ClientNameSource.Router, "LGwebOSTV", "Living Room TV", "Lounge Television") == "Living Room TV" &&
    ClientNamePresentation.Resolve(ClientNameSource.AdGuard, "LGwebOSTV", "Living Room TV", "Lounge Television") == "Lounge Television" &&
    ClientNamePresentation.Resolve(ClientNameSource.AdGuard, "LGwebOSTV", "Living Room TV", null) == "LGwebOSTV" &&
    ClientNamePresentation.Resolve(ClientNameSource.ConfiguredNames, "LGwebOSTV", "Living Room TV", "Lounge Television") == "Living Room TV" &&
    ClientNamePresentation.Resolve(ClientNameSource.ConfiguredNames, "LGwebOSTV", null, "Lounge Television") == "Lounge Television" &&
    ClientNamePresentation.Resolve(ClientNameSource.ConfiguredNames, "LGwebOSTV", " ", " ") == "LGwebOSTV",
    "naming preference selects configured source with per-client fallback");
Require(ClientNamePresentation.ResolveSource(ClientNameSource.Router, "Living Room TV", "Lounge Television") == "Router" &&
    ClientNamePresentation.ResolveSource(ClientNameSource.ConfiguredNames, "", "Lounge Television") == "AdGuard" &&
    ClientNamePresentation.ResolveSource(ClientNameSource.AdGuard, "Living Room TV", "") == "RouterPilot" &&
    ClientNamePresentation.ResolveSource(ClientNameSource.Automatic, "Living Room TV", "Lounge Television") == "RouterPilot",
    "name-source presentation follows the same configured-name precedence");
string clientsViewSource = File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "RouterPilot", "Views", "ClientsView.xaml"));
int nameSourceStart = clientsViewSource.IndexOf("Text=\"{Binding NameSource, StringFormat=Name from: {0}}\"", StringComparison.Ordinal);
int nameSourceEnd = clientsViewSource.IndexOf("</TextBlock>", nameSourceStart, StringComparison.Ordinal);
string nameSourcePresentation = nameSourceStart >= 0 && nameSourceEnd > nameSourceStart
    ? clientsViewSource[nameSourceStart..nameSourceEnd]
    : string.Empty;
Require(nameSourcePresentation.Contains("DataTrigger Binding=\"{Binding NameSource}\" Value=\"Unknown\"", StringComparison.Ordinal) &&
        nameSourcePresentation.Contains("DataTrigger Binding=\"{Binding NameSource}\" Value=\"\"", StringComparison.Ordinal) &&
        !nameSourcePresentation.Contains("<Button", StringComparison.Ordinal) &&
        !nameSourcePresentation.Contains("Click=", StringComparison.Ordinal),
    "Clients cards present the accepted name source textually, omit no-useful-provenance fallback, and add no interaction");
int clientsSummaryStart = clientsViewSource.IndexOf("Devices on your network", StringComparison.Ordinal);
int clientsSummaryEnd = clientsViewSource.IndexOf("FindSortWide", clientsSummaryStart, StringComparison.Ordinal);
string clientsSummary = clientsSummaryStart >= 0 && clientsSummaryEnd > clientsSummaryStart
    ? clientsViewSource[clientsSummaryStart..clientsSummaryEnd]
    : string.Empty;
Require(clientsViewSource.Contains("Text=\"Devices\"", StringComparison.Ordinal) &&
    clientsSummary.Contains("CurrentDeviceSummary", StringComparison.Ordinal) &&
    clientsSummary.Contains("OnlineDeviceCountDisplay", StringComparison.Ordinal) &&
    clientsSummary.Contains("WifiDeviceCountDisplay", StringComparison.Ordinal) &&
    clientsSummary.Contains("EthernetDeviceCountDisplay", StringComparison.Ordinal) &&
    clientsSummary.Contains("UnknownConnectionDeviceCountDisplay", StringComparison.Ordinal) &&
    clientsSummary.Contains("ReviewDeviceCountDisplay", StringComparison.Ordinal) &&
    clientsSummary.Contains("<WrapPanel", StringComparison.Ordinal) &&
    !clientsSummary.Contains("Mac", StringComparison.Ordinal) &&
    !clientsSummary.Contains("<Button", StringComparison.Ordinal) &&
    clientsViewSource.Contains("ClientEmptyTitle", StringComparison.Ordinal) &&
    clientsViewSource.Contains("ClientEmptyMessage", StringComparison.Ordinal),
    "Clients exposes a wrapping, non-interactive current-device summary without raw identity and preserves distinct waiting, empty, and filtered-empty presentation");
Require(new AppSettings().ClientNameSource == ClientNameSource.Automatic, "missing persisted name-source setting defaults to Automatic");
MethodInfo? flightDeckClick = typeof(RouterPilot.Views.AboutView).GetMethod(
    "IsFlightDeckActivationClick",
    BindingFlags.Static | BindingFlags.NonPublic);
Require(flightDeckClick is not null, "About Flight Deck activation contract is available");
int flightDeckClicks = 0;
DateTime flightDeckWindow = default;
DateTime flightDeckNow = new(2026, 9, 9, 20, 0, 0, DateTimeKind.Utc);
for (int click = 1; click <= 6; click++)
{
    object?[] arguments = [flightDeckClicks, flightDeckWindow, flightDeckNow];
    Require(!(bool)flightDeckClick!.Invoke(null, arguments)!, $"Flight Deck remains inactive after click {click}");
    flightDeckClicks = (int)arguments[0]!;
    flightDeckWindow = (DateTime)arguments[1]!;
}
object?[] seventhClick = [flightDeckClicks, flightDeckWindow, flightDeckNow];
Require((bool)flightDeckClick!.Invoke(null, seventhClick)!, "Flight Deck activates on the seventh click");
object?[] expiredWindowClick = [(int)seventhClick[0]!, (DateTime)seventhClick[1]!, flightDeckNow.AddSeconds(4)];
Require(!(bool)flightDeckClick!.Invoke(null, expiredWindowClick)!, "Flight Deck click window resets after three seconds");
var sharedHttpHandler = new StubMacLookupHandler();
using var sharedHttpClient = new HttpClient(sharedHttpHandler);
await sharedHttpClient.GetAsync("https://example.invalid/first-request");
var resolverAfterSharedRequest = new DeviceIdentityResolver(sharedHttpClient);
Require(await resolverAfterSharedRequest.ResolveManufacturerAsync("00:11:22:33:44:55") == "Example Vendor" && sharedHttpHandler.RequestCount == 2,
    "client identity resolver does not mutate an injected HttpClient after its first request");
MethodInfo? parseAdGuardClients = typeof(RouterManager).GetMethod("ParseAdGuardClients", BindingFlags.Static | BindingFlags.NonPublic);
Require(parseAdGuardClients is not null, "AdGuard clients parser is available");
var parsedAdGuard = (List<ClientInfo>)parseAdGuardClients!.Invoke(null,
    ["{\"clients\":[{\"name\":\"Lounge Television\",\"ids\":[\"192.168.1.25\",\"192.168.1.0/24\"]}],\"auto_clients\":[{\"name\":\"Runtime name\",\"ip\":\"192.168.1.26\"}]}"])!;
Require(parsedAdGuard.Any(item => item.Name == "Lounge Television" && item.IsConfiguredAdGuardClient) &&
    parsedAdGuard.Any(item => item.Name == "Runtime name" && !item.IsConfiguredAdGuardClient),
    "AdGuard configured clients are distinguished from automatic runtime clients");

var parsedWifi = WifiDiscoveryParser.ParseConfiguredNetworks(
    "N|radio0|dev0|phy0|Home WiFi|5g|36|psk2|Online|lan|HE80\n" +
    "N|radio1|dev1|phy1||6g|auto|open|Configured|guest|\n");
Require(parsedWifi.Count == 2 && parsedWifi[0].Band == "5 GHz" &&
    parsedWifi[0].Security == "WPA2" && parsedWifi[0].ChannelWidth == "80 MHz" &&
    parsedWifi[1].Ssid == "Hidden network" && parsedWifi[1].Band == "6 GHz" &&
    parsedWifi[1].GuestClassification == WifiGuestClassification.VerifiedGuest,
    "Wi-Fi parser preserves configured radio normalization");
Require(WifiDiscoveryParser.ParseHostapdNetworks("L|phy0|wlan0|Home WiFi|2g|6|Online\n").Single().Band == "2.4 GHz" &&
    WifiDiscoveryParser.FormatSignal("-55") == "-55 dBm" &&
    WifiDiscoveryParser.InferBandFromChannel("11") == "2.4 GHz",
    "Wi-Fi parser preserves hostapd and signal/band transformations");

ClientInfo MakeWifiClient(string mac, string name, string connectionType = "5 GHz", string network = "Home") => new()
{
    MacAddress = mac,
    Name = name,
    ConnectionType = connectionType,
    WifiNetwork = network
};

ClientInventoryState wifiInventory = new();
wifiInventory.Update(
[
    MakeWifiClient("00:00:00:00:00:01", "Zulu"),
    MakeWifiClient("00:00:00:00:00:02", "Beta"),
    MakeWifiClient("00:00:00:00:00:03", "Beta"),
    MakeWifiClient("00:00:00:00:00:04", "Alpha"),
    MakeWifiClient("00:00:00:00:00:05", "Delta"),
    MakeWifiClient("00:00:00:00:00:06", "Offline"),
    MakeWifiClient("00:00:00:00:00:07", "Office", "Ethernet", "-")
], "router-wifi", 12);
wifiInventory.UpdateAuthoritativePresence(new Dictionary<string, bool>
{
    ["00:00:00:00:00:01"] = true,
    ["00:00:00:00:00:02"] = true,
    ["00:00:00:00:00:03"] = true,
    ["00:00:00:00:00:04"] = true,
    ["00:00:00:00:00:05"] = true,
    ["00:00:00:00:00:06"] = false,
    ["00:00:00:00:00:07"] = true
});

WifiExperienceSnapshot wifiPresentation = WifiExperienceProjection.Create(
[
    new WifiRadioInfo { Band = "5 GHz", Status = "active" },
    new WifiRadioInfo { Band = "2.4 GHz", Status = "disabled" },
    new WifiRadioInfo { Band = "5 GHz", Status = "unrecognized" }
],
    string.Empty,
    8,
    wifiInventory.DeviceSnapshot,
    "router-wifi",
    12);
Require(wifiPresentation.ActiveNetworkCount == 1 && wifiPresentation.ActiveNetworkCountDisplay == "1 active network" &&
    wifiPresentation.RadioSummary.Contains("1 active", StringComparison.Ordinal) &&
    wifiPresentation.ReportedBands == "5 GHz",
    "Wi-Fi live summary includes only networks with confirmed operational state and supported active bands");
Require(wifiPresentation.WifiDeviceCount == 5 && wifiPresentation.WifiDevices.Count == WifiExperienceProjection.DevicePreviewLimit,
    $"Wi-Fi device projection counts all current Wi-Fi observations and caps preview at four (count={wifiPresentation.WifiDeviceCount}, preview={wifiPresentation.WifiDevices.Count})");
Require(wifiPresentation.WifiDevices.Select(item => item.Name).SequenceEqual(["Alpha", "Beta", "Beta", "Delta"]) &&
    wifiPresentation.WifiDevices.All(item => item.IsExplicitlyOnline),
    $"Wi-Fi device preview deterministically orders explicit online observations first (names={string.Join(",", wifiPresentation.WifiDevices.Select(item => item.Name))})");
Require(wifiPresentation.WifiDevices[1].Connection == MakeWifiClient("00:00:00:00:02:02", "Expected", "5 GHz", "Home").ConnectionSummary,
    $"Wi-Fi device preview preserves accepted Wi-Fi connection context (connection={wifiPresentation.WifiDevices[1].Connection})");
Require(!wifiPresentation.WifiDevices.Any(item => item.Name is "Offline" or "Office") &&
    !string.Join(" ", wifiPresentation.WifiDevices.Select(item => item.Name + item.Connection)).Contains("00:00:00", StringComparison.Ordinal),
    "Wi-Fi device presentation uses accepted friendly names and does not expose MAC identity");

ClientInventoryState unknownPresenceWifiInventory = new();
unknownPresenceWifiInventory.Update(
    [MakeWifiClient("00:00:00:00:01:01", "Presence unknown")],
    "router-wifi",
    12);
WifiExperienceSnapshot unknownPresenceWifi = WifiExperienceProjection.Create(
    [], string.Empty, 0, unknownPresenceWifiInventory.DeviceSnapshot, "router-wifi", 12);
Require(unknownPresenceWifi.WifiDeviceCount == 1 &&
    unknownPresenceWifi.WifiDevices.Single().PresenceDisplay == "Observed · online status not confirmed" &&
    !unknownPresenceWifi.WifiDevices.Single().IsExplicitlyOnline,
    "unknown Wi-Fi presence remains observed without being described as online");

Require(WifiExperienceProjection.Create([], string.Empty, 0, wifiInventory.DeviceSnapshot, "router-other", 12)
        .WifiDeviceSummary == "Waiting for current Wi-Fi device information…" &&
    WifiExperienceProjection.Create([], string.Empty, 0, wifiInventory.DeviceSnapshot, "router-wifi", 13)
        .WifiDeviceCount == 0,
    "Wi-Fi device projection rejects inventory from another router profile or context version");
wifiInventory.Clear();
Require(WifiExperienceProjection.Create([], string.Empty, 0, wifiInventory.DeviceSnapshot, "router-wifi", 12)
        .WifiDeviceSummary == "Waiting for current Wi-Fi device information…",
    "Wi-Fi device projection clears when the accepted inventory is reset during router switching");

WifiExperienceSnapshot waitingWifi = WifiExperienceProjection.Create([], string.Empty, 0, null, "router-wifi", 12);
WifiExperienceSnapshot unavailableWifi = WifiExperienceProjection.Create([], "Wi-Fi read unavailable", 0, null, "router-wifi", 12);
Require(waitingWifi.ActiveNetworkCountDisplay == "Not yet observed" &&
    waitingWifi.RadioSummary == "Waiting for accepted router Wi-Fi information." &&
    unavailableWifi.ActiveNetworkCountDisplay == "Unavailable" &&
    unavailableWifi.RadioDetail == "Wi-Fi read unavailable",
    "Wi-Fi summary distinguishes not-yet-available information from an existing read failure");

string networkViewXaml = File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "RouterPilot", "Views", "NetworkView.xaml"));
int wifiDeviceStart = networkViewXaml.IndexOf("x:Name=\"WifiDevicesHost\"", StringComparison.Ordinal);
int wifiDeviceEnd = wifiDeviceStart < 0 ? -1 : networkViewXaml.IndexOf("x:Name=\"WifiRadiosTabContent\"", wifiDeviceStart, StringComparison.Ordinal);
string wifiDeviceSection = wifiDeviceStart >= 0 && wifiDeviceEnd > wifiDeviceStart
    ? networkViewXaml[wifiDeviceStart..wifiDeviceEnd]
    : string.Empty;
int wifiDeviceTemplateStart = wifiDeviceSection.IndexOf("<DataTemplate>", StringComparison.Ordinal);
int wifiDeviceTemplateEnd = wifiDeviceTemplateStart < 0 ? -1 : wifiDeviceSection.IndexOf("</DataTemplate>", wifiDeviceTemplateStart, StringComparison.Ordinal);
string wifiDeviceTemplate = wifiDeviceTemplateStart >= 0 && wifiDeviceTemplateEnd > wifiDeviceTemplateStart
    ? wifiDeviceSection[wifiDeviceTemplateStart..wifiDeviceTemplateEnd]
    : string.Empty;
int wifiHeroStart = networkViewXaml.IndexOf("x:Name=\"WifiExperienceHost\"", StringComparison.Ordinal);
int wifiHeroEnd = wifiHeroStart < 0 ? -1 : networkViewXaml.IndexOf("</Border>", wifiHeroStart, StringComparison.Ordinal);
string wifiHeroSection = wifiHeroStart >= 0 && wifiHeroEnd > wifiHeroStart
    ? networkViewXaml[wifiHeroStart..wifiHeroEnd]
    : string.Empty;
Require(wifiDeviceSection.Contains("ItemsSource=\"{Binding WifiDevices, Mode=OneWay}\"", StringComparison.Ordinal) &&
    wifiDeviceSection.Contains("{Binding Name, Mode=OneWay}", StringComparison.Ordinal) &&
    wifiDeviceSection.Contains("{Binding Connection, Mode=OneWay}", StringComparison.Ordinal) &&
    wifiDeviceSection.Contains("{Binding PresenceDisplay, Mode=OneWay}", StringComparison.Ordinal) &&
    wifiDeviceSection.Contains("View all devices", StringComparison.Ordinal) &&
    !wifiDeviceSection.Contains("MacAddress", StringComparison.Ordinal) &&
    !wifiDeviceTemplate.Contains("<Button", StringComparison.Ordinal) &&
    wifiHeroSection.Contains("ReportedBands, Mode=OneWay", StringComparison.Ordinal) &&
    wifiHeroSection.Contains("<WrapPanel>", StringComparison.Ordinal) &&
    networkViewXaml.Contains("Restarting Wi-Fi may temporarily disconnect wireless devices.", StringComparison.Ordinal),
    "Wi-Fi current-device presentation is textual, non-interactive, MAC-free and uses wrapping layout");
Require(networkViewXaml.Contains("x:Name=\"NetworkTabs\"", StringComparison.Ordinal) &&
    networkViewXaml.Contains("x:Name=\"WifiTabs\"", StringComparison.Ordinal) &&
    networkViewXaml.Contains("<TabItem Header=\"Wireless Networks\"/>", StringComparison.Ordinal) &&
    networkViewXaml.Contains("<TabItem Header=\"Radios\"/>", StringComparison.Ordinal) &&
    networkViewXaml.Contains("x:Name=\"WifiHeadingContent\"", StringComparison.Ordinal) &&
    networkViewXaml.Contains("<TabItem Header=\"Network Map\"/>", StringComparison.Ordinal) &&
    networkViewXaml.Contains("<TabItem Header=\"DHCP\"/>", StringComparison.Ordinal) &&
    networkViewXaml.Contains("<TabItem Header=\"Port Forwarding\"/>", StringComparison.Ordinal) &&
    !networkViewXaml.Contains("<TabItem Header=\"Health\"/>", StringComparison.Ordinal) &&
    !networkViewXaml.Contains("<TabItem Header=\"Internet Quality\"/>", StringComparison.Ordinal) &&
    !networkViewXaml.Contains("<TabItem Header=\"Wi-Fi\"/>", StringComparison.Ordinal),
    "Wi-Fi has an independent Overview, Wireless Networks and Radios tab strip; Network keeps Map, DHCP and Port Forwarding only");
string networkViewCodeBehind = File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "RouterPilot", "Views", "NetworkView.xaml.cs"));
Require(networkViewCodeBehind.Contains("if (networkTab.HasValue) NetworkTabs.SelectedIndex = networkTab.Value", StringComparison.Ordinal) &&
    networkViewCodeBehind.Contains("if (section is \"wireless-networks\" or \"radios\")", StringComparison.Ordinal),
    "Network and Wi-Fi preserve independent selected tabs when switching between their destinations");
Require(networkViewCodeBehind.Contains("dashboard.ShowClients()", StringComparison.Ordinal),
    "View all devices reuses the existing Clients destination");
Require(networkViewXaml.Contains("ContextMenu x:Key=\"Network.WifiNetworkContextMenu\"", StringComparison.Ordinal) &&
    networkViewXaml.Contains("Copy network summary", StringComparison.Ordinal) &&
    networkViewXaml.Contains("ToolTip=\"{Binding NetworkTooltip}\"", StringComparison.Ordinal) &&
    networkViewXaml.Contains("OpenWifiRecommendationClient_Click", StringComparison.Ordinal) &&
    networkViewXaml.Contains("IsEnabled=\"{Binding CanOpenDetails}\"", StringComparison.Ordinal) &&
    networkViewCodeBehind.Contains("OpenClientDetailsForDeviceIdentity(macAddress)", StringComparison.Ordinal) &&
    networkViewCodeBehind.Contains("Clipboard.SetText(value)", StringComparison.Ordinal),
    "Wi-Fi tooltips and copy actions use safe shared presentation data while recommendation clicks target existing exact-identity client details");
string detailsPanelXaml = File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "RouterPilot", "Views", "ClientDetailsPanel.xaml"));
string detailsPanelCode = File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "RouterPilot", "Views", "ClientDetailsPanel.xaml.cs"));
string detailsWindowXaml = File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "RouterPilot", "Views", "ClientDetailsWindow.xaml"));
string wifiMapCode = File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "RouterPilot", "Controls", "WifiRadialMap.cs"));
Require(networkViewXaml.Contains("x:Name=\"MapDetailsOverlay\"", StringComparison.Ordinal) &&
    networkViewXaml.Contains("<views:ClientDetailsPanel x:Name=\"MapClientDetailsPanel\"", StringComparison.Ordinal) &&
    networkViewCodeBehind.Contains("MapClientDetailsPanel.InitializeClient(client", StringComparison.Ordinal) &&
    networkViewCodeBehind.Contains("DeviceIdentity.TryCreate(macKey", StringComparison.Ordinal) &&
    !networkViewCodeBehind.Contains("NavigateToClientAndOpenDetailsAsync(macAddress)", StringComparison.Ordinal),
    "Network Map opens the identity-validated reusable client details panel in place without navigating to Clients");
Require(detailsPanelXaml.Contains("x:Class=\"RouterPilot.Views.ClientDetailsPanel\"", StringComparison.Ordinal) &&
    detailsPanelCode.Contains("ActivatorUtilities.CreateInstance<ClientDetailsViewModel>", StringComparison.Ordinal) &&
    detailsWindowXaml.Contains("<views:ClientDetailsPanel x:Name=\"DetailsPanel\"", StringComparison.Ordinal),
    "Clients and map overlays host the same existing client details presentation and ViewModel");
Require(wifiMapCode.Contains("CloseCard(clearSelection: false);", StringComparison.Ordinal) &&
    wifiMapCode.Contains("ViewDeviceDetailsRequested?.Invoke(selected)", StringComparison.Ordinal) &&
    networkViewCodeBehind.Contains("WifiRadialMapControl.ViewDeviceDetailsRequested += point =>", StringComparison.Ordinal),
    "Wi-Fi radial map dismisses its compact popup while retaining marker selection and opens the shared in-place details panel");
string dashboardWindowSource = File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "RouterPilot", "Views", "DashboardWindow.xaml.cs"));
Require(dashboardWindowSource.Contains("_networkView ??= new NetworkView()", StringComparison.Ordinal) &&
    dashboardWindowSource.Contains("SelectNavigationButton(wifiDestination ? WifiButton : NetworkButton)", StringComparison.Ordinal),
    "Network and Wi-Fi reuse one view instance while selecting the correct independent sidebar destination");
Require(dashboardWindowSource.Contains("_viewModel.ClearWifiRadiosForRouterSwitch()", StringComparison.Ordinal) &&
    dashboardWindowSource.Contains("_viewModel.WifiRefreshError = string.Empty", StringComparison.Ordinal),
    "router switching clears accepted Wi-Fi radio state before refreshing the newly selected router");

Require(AdGuardRecoveryPolicy.ShouldRetryTransport(new HttpRequestException(), false, false),
    "AdGuard transport recovery retries once");
Require(!AdGuardRecoveryPolicy.ShouldRetryTransport(new HttpRequestException(), false, true) &&
    !AdGuardRecoveryPolicy.ShouldRetryTransport(new HttpRequestException(), true, false),
    "AdGuard transport recovery does not retry repeatedly or after cancellation");
Require(AdGuardRuntimeStatusParser.IsRunning("service status unavailable", "1234 /usr/bin/AdGuardHome --no-check-update"),
    "AdGuard process probe establishes running state when init status is unavailable");
Require(!AdGuardRuntimeStatusParser.IsRunning("not running", ""),
    "AdGuard stopped state is not mistaken for running");
Require(AdGuardRuntimeStatusParser.IsRunning("running", ""),
    "AdGuard init status running state is preserved");
Require(ResumeRecoveryPolicy.Delays.Length == 6 &&
    ResumeRecoveryPolicy.Delays[0] < ResumeRecoveryPolicy.Delays[1] &&
    ResumeRecoveryPolicy.Delays[1] < ResumeRecoveryPolicy.Delays[2] &&
    ResumeRecoveryPolicy.Delays.Aggregate(TimeSpan.Zero, (total, delay) => total + delay) >= TimeSpan.FromSeconds(110) &&
    ResumeRecoveryPolicy.Delays.Aggregate(TimeSpan.Zero, (total, delay) => total + delay) < ResumeRecoveryPolicy.MaximumRecoveryWindow,
    "Resume recovery uses bounded attempts throughout the existing re-establishment window");
Require(ResumeRecoveryPolicy.IsRecovered(true, true) &&
    !ResumeRecoveryPolicy.IsRecovered(true, false) &&
    !ResumeRecoveryPolicy.IsRecovered(false, true),
    "Resume recovery requires both router and AdGuard availability");
Require(ResumeRecoveryPolicy.ShouldContinue(AdGuardAvailabilityState.Available) &&
    ResumeRecoveryPolicy.ShouldContinue(AdGuardAvailabilityState.Unavailable) &&
    !ResumeRecoveryPolicy.ShouldContinue(AdGuardAvailabilityState.NotConfigured),
    "Resume recovery retries transient unavailability but not an unconfigured AdGuard Home");
Require(ResumeRecoveryPolicy.MaximumRecoveryWindow == TimeSpan.FromMinutes(2),
    "resume recovery remains bounded by the existing freshness re-establishment window");

await using (var coordinator = new RefreshCoordinator())
{
    const string recoveryTask = "resume-test";
    var firstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    int calls = 0;
    int active = 0;
    int maximumActive = 0;
    coordinator.Register(recoveryTask, TimeSpan.FromMinutes(1), async cancellationToken =>
    {
        int current = Interlocked.Increment(ref active);
        maximumActive = Math.Max(maximumActive, current);
        try
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                firstEntered.SetResult();
                await releaseFirst.Task.WaitAsync(cancellationToken);
            }
        }
        finally
        {
            Interlocked.Decrement(ref active);
        }
    }, enabled: false);

    Task<bool> firstRefresh = coordinator.RunNowAsync(recoveryTask);
    await firstEntered.Task;
    Require(!await coordinator.RunNowAsync(recoveryTask),
        "ordinary non-blocking refresh reports a busy scheduler slot");
    Task<bool> recoveryRefresh = coordinator.RunWhenAvailableAsync(recoveryTask);
    Require(!recoveryRefresh.IsCompleted,
        "resume recovery waits for a cancelled pre-suspend refresh instead of spending an attempt");
    releaseFirst.SetResult();
    Require(await firstRefresh && await recoveryRefresh && calls == 2 && maximumActive == 1,
        "resume recovery executes the same callback once the scheduler slot is available without overlap");
}

await using (var coordinator = new RefreshCoordinator())
{
    const string cancellationTask = "resume-cancellation-test";
    var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    int calls = 0;
    coordinator.Register(cancellationTask, TimeSpan.FromMinutes(1), async cancellationToken =>
    {
        if (Interlocked.Increment(ref calls) == 1)
        {
            entered.SetResult();
            await release.Task.WaitAsync(cancellationToken);
        }
    }, enabled: false);
    Task<bool> activeRefresh = coordinator.RunNowAsync(cancellationTask);
    await entered.Task;
    using var cancellation = new CancellationTokenSource();
    Task<bool> cancelledRecovery = coordinator.RunWhenAvailableAsync(cancellationTask, cancellation.Token);
    cancellation.Cancel();
    try
    {
        await cancelledRecovery;
        throw new InvalidOperationException("cancelled recovery unexpectedly ran");
    }
    catch (OperationCanceledException)
    {
    }
    release.SetResult();
    await activeRefresh;
    Require(calls == 1, "cancelled resume recovery does not run after the active refresh completes");
}

var adGuardRefreshEpoch = new AdGuardRefreshEpoch();
long preSuspendEpoch = adGuardRefreshEpoch.Capture();
long resumedEpoch = adGuardRefreshEpoch.Advance();
Require(!adGuardRefreshEpoch.IsCurrent(preSuspendEpoch) &&
    adGuardRefreshEpoch.IsCurrent(resumedEpoch),
    "pre-suspend AdGuard refresh results cannot overwrite a newer recovery state");

RouterCapabilitySnapshot unknownCapabilities = RouterCapabilitySnapshot.Unknown;
Require(unknownCapabilities.Temperature == RouterCapabilityState.Unknown &&
    RouterCapabilitySnapshot.FromEvidence(true) == RouterCapabilityState.Supported &&
    RouterCapabilitySnapshot.FromEvidence(false) == RouterCapabilityState.Unknown,
    "Router capability model distinguishes supported evidence from unknown");

DateTime trafficTimestamp = new(2026, 8, 31, 12, 0, 0, DateTimeKind.Utc);
NetworkTrafficSnapshot traffic = NetworkTrafficSnapshotParser.Parse(" eth1 | 123 | 456 ", trafficTimestamp);
Require(traffic.InterfaceName == "eth1" && traffic.ReceivedBytes == 123 &&
    traffic.TransmittedBytes == 456 && traffic.CapturedAtUtc == trafficTimestamp,
    "Network traffic parser preserves counter transformation");
NetworkTrafficSnapshot malformedTraffic = NetworkTrafficSnapshotParser.Parse("||not-a-number", trafficTimestamp);
Require(malformedTraffic.InterfaceName == "-" && malformedTraffic.ReceivedBytes == 0 &&
    malformedTraffic.TransmittedBytes == 0,
    "Network traffic parser preserves malformed fallback behavior");

IReadOnlyList<RouterPortSnapshot> ports = RouterPortTelemetryParser.Parse(
    "P|eth-wan|physical||1|2500|full|aa:bb:cc:dd:ee:ff|100|200|0|0|0|0|br-lan|||\n" +
    "P|br-lan|bridge||0|||aa:bb:cc:dd:ee:00||||||br-lan|||\n" +
    "P|lo|loopback||||||||||||||||\n");
Require(ports.Count == 3 && ports[0].InterfaceName == "eth-wan" &&
    ports[0].LinkState == "Connected" && ports[0].SpeedDisplay == "2.5 Gbps" &&
    ports[0].Duplex == "Full" && ports[0].ErrorsDisplay == "0 / 0" &&
    ports[1].LinkState == "Disconnected" && ports[1].SpeedDisplay == "—" &&
    ports[2].InterfaceType == RouterInterfaceType.Loopback,
    "Router port parser preserves link, speed, counters and interface classification");
Require(RouterPortTelemetryParser.Parse(
    "P|eth0|physical||1|bad|half|mac|bad|2|0|0|0|0||||\n" +
    "P|eth0|physical||1|1000|full|mac|1|2|0|0|0|0||||\n").Count == 1,
    "Router port parser tolerates malformed and duplicate interface records");

RouterMultiWanSnapshot multiWan = RouterMultiWanParser.Parse(
    "S|supported|1|failover|backup|primary\n" +
    "W|backup|Backup|repeater|wwan|wwan0|1|1|online|1|0|1|192.0.2.1|||2|2|1\n" +
    "W|primary|Primary|ethernet|wan|eth0|1|1|offline|0|1|0|198.51.100.1|198.51.100.2|||1|1|3\n" +
    "W|backup|Duplicate|ethernet|wan2|eth2|1|1|online|1|0|0||||||",
    DateTimeOffset.UtcNow);
Require(multiWan.Mode == RouterMultiWanMode.Failover && multiWan.WanPaths.Count == 2 &&
    multiWan.WanPaths[0].Id == "backup" && multiWan.WanPaths[0].RuntimeState == RouterWanRuntimeState.Online &&
    multiWan.WanPaths[1].ConnectionType == RouterWanConnectionType.Ethernet,
    "Multi-WAN parser preserves mode, status, types and deterministic ordering");
RouterMultiWanSnapshot ordinaryWan = RouterMultiWanParser.Parse(
    "S|unknown|unknown|unknown||\n" +
    "W|wan|Ethernet WAN|ethernet|wan|eth0|1|1|online|1|0|0|192.0.2.1|198.51.100.2||||",
    DateTimeOffset.UtcNow);
Require(ordinaryWan.WanPaths.Count == 1 &&
    ordinaryWan.CapabilityState == RouterCapabilityState.Unknown &&
    ordinaryWan.Mode == RouterMultiWanMode.Unknown,
    "Ordinary WAN telemetry does not imply Multi-WAN support or mode");
RouterMultiWanSnapshot supportedSingleWan = RouterMultiWanParser.Parse(
    "S|supported|0|unknown||\n" +
    "W|wan|Ethernet WAN|ethernet|wan|eth0|1|1|online|1|0|0||||||||",
    DateTimeOffset.UtcNow);
Require(supportedSingleWan.WanPaths.Count == 1 &&
    supportedSingleWan.CapabilityState == RouterCapabilityState.Supported,
    "Authoritatively capable platform may have one configured WAN");
RouterMultiWanSnapshot unsupportedMultiWan = RouterMultiWanParser.Parse(
    "S|unsupported|0|unknown||\n" +
    "W|wan|Ethernet WAN|ethernet|wan|eth0|1|1|online|1|0|0||||||||",
    DateTimeOffset.UtcNow);
Require(unsupportedMultiWan.CapabilityState == RouterCapabilityState.Unsupported,
    "Authoritative unsupported evidence remains Unsupported");
RouterMultiWanSnapshot twoWanWithoutEvidence = RouterMultiWanParser.Parse(
    "S|unknown|unknown|unknown||\n" +
    "W|wan-a|WAN A|ethernet|wan-a|eth0|1|1|online|1|1|0||||||||\n" +
    "W|wan-b|WAN B|ethernet|wan-b|eth1|1|1|online|1|0|0||||||||",
    DateTimeOffset.UtcNow);
Require(twoWanWithoutEvidence.WanPaths.Count == 2 &&
    twoWanWithoutEvidence.CapabilityState == RouterCapabilityState.Unknown &&
    twoWanWithoutEvidence.Mode == RouterMultiWanMode.Unknown,
    "Multiple WAN paths do not imply Multi-WAN capability or mode");
Require(RouterMultiWanParser.Parse(string.Empty, DateTimeOffset.UtcNow).CapabilityState == RouterCapabilityState.Unknown,
    "Multi-WAN empty probe remains unknown");

RouterDnsSnapshot dns = RouterDnsParser.Parse(
    "S|supported|dnsmasq|automatic|running|doh|unknown|unknown\n" +
    "U| 1.1.1.1\nU|https://user:secret@dns.example.test/path?token=redacted\nU|1.1.1.1\n",
    DateTimeOffset.UtcNow);
Require(dns.CapabilityState == RouterCapabilityState.Supported &&
    dns.ServiceName == "dnsmasq" &&
    dns.Mode == RouterDnsMode.Automatic && dns.RuntimeState == RouterDnsRuntimeState.Running &&
    dns.EncryptionMode == RouterDnsEncryptionMode.DoH && dns.UpstreamResolvers.Count == 2 &&
    dns.UpstreamResolvers.All(value => !value.Contains("secret", StringComparison.OrdinalIgnoreCase) &&
        !value.Contains("token", StringComparison.OrdinalIgnoreCase)),
    "Router DNS parser preserves safe configuration and redacts resolver credentials");
RouterDnsSnapshot unknownDns = RouterDnsParser.Parse(string.Empty, DateTimeOffset.UtcNow);
Require(unknownDns.CapabilityState == RouterCapabilityState.Unknown &&
    unknownDns.Mode == RouterDnsMode.Unknown && unknownDns.UpstreamResolvers.Count == 0,
    "Router DNS probe failure remains unknown");

// Shared identity resolver: strict EUI-48 parsing, address classification,
// consistent vendor precedence, and safe handling of non-MAC identifiers.
IDeviceIdentityResolver identityResolver = new DeviceIdentityResolver();
foreach (string macForm in new[] { "00:BB:CC:DD:EE:FF", "00-BB-CC-DD-EE-FF", "00bb.ccdd.eeff", "00BBCCDDEEFF", "00bbccddeeff" })
{
    Require(identityResolver.TryParseMac(macForm, out ParsedMacAddress? parsed) &&
        parsed is not null && parsed.Canonical == "00BBCCDDEEFF" && parsed.Kind == MacAddressKind.Universal,
        $"strict MAC parser accepts {macForm}");
}
foreach (string invalidMac in new[] { "192.168.1.1", "2001:db8::1", "1921681103", "living-room", "AA:BB:CC:DD:EE" })
    Require(!identityResolver.TryParseMac(invalidMac, out _), $"strict MAC parser rejects {invalidMac}");
Require(identityResolver.ResolveManufacturer("00:1B:63:DD:EE:FF") == "Apple", "existing vendor mapping preserved");
Require(identityResolver.ResolveManufacturer("02:1B:63:DD:EE:FF") == "Private/local MAC", "locally administered MAC is classified factually");
Require(identityResolver.ResolveManufacturer("01:1B:63:DD:EE:FF") == "Unknown manufacturer", "multicast MAC has no IEEE attribution");
Require(identityResolver.ResolveManufacturer("00:BB:CC:DD:EE:FF", "Living Room TV") == "Unknown manufacturer", "unknown vendor does not fabricate from friendly name");
Require(identityResolver.ResolveManufacturer("00:BB:CC:DD:EE:FF", authoritativeManufacturer: "Trusted Vendor") == "Trusted Vendor", "trusted manufacturer takes precedence");
Require(identityResolver.ResolveManufacturer("00:1B:63:DD:EE:FF") == "Apple", "duplicate vendor lookup reuses consistent result");
Require(identityResolver.ResolveFriendlyName(new DeviceIdentitySignals("My iPhone", "router-name", "dhcp-name", "mdns-name", "adguard-name", "saved-name", "192.168.1.20")) == "My iPhone", "personalised name wins");
Require(identityResolver.ResolveFriendlyName(new DeviceIdentitySignals(null, "router-name", "dhcp-name", "mdns-name", "adguard-name", "saved-name", "192.168.1.20")) == "router-name", "router name wins over lower-priority sources");
Require(identityResolver.ResolveFriendlyName(new DeviceIdentitySignals(null, "-", "dhcp-name", "mdns-name", "adguard-name", "saved-name", "192.168.1.20")) == "dhcp-name", "DHCP name fills missing router name");
Require(identityResolver.ResolveFriendlyName(new DeviceIdentitySignals(null, "-", null, "Living-Room-TV.local", "adguard-name", "saved-name", "192.168.1.20")) == "Living-Room-TV", "mDNS name is normalized");
Require(identityResolver.ResolveFriendlyName(new DeviceIdentitySignals(null, "-", null, null, "adguard-name", "saved-name", "192.168.1.20")) == "adguard-name", "AdGuard name is used only as a correlated fallback");
Require(identityResolver.ResolveFriendlyName(new DeviceIdentitySignals(null, "-", null, null, null, "saved-name", "192.168.1.20")) == "saved-name", "persisted name is retained");
Require(identityResolver.ResolveFriendlyName(new DeviceIdentitySignals(null, "1921681103", null, null, null, null, "192.168.1.103")) == "Unknown device", "generated IP identity does not become a friendly name");
Require(identityResolver.ResolveFriendlyName(new DeviceIdentitySignals(null, "Windows", null, null, null, null, "192.168.1.20")) == "Unknown device", "operating system is not promoted to device name");
Require(identityResolver.ResolveFriendlyName(null, "Windows", null, "192.168.1.20") == "Unknown device", "legacy resolver overload also rejects operating-system names");
Require(identityResolver.ClassifyDeviceNameCandidate("192.168.1.20") == DeviceNameCandidateKind.IpAddress, "raw IP is not a device name");
Require(identityResolver.ClassifyDeviceNameCandidate("AA:BB:CC:DD:EE:FF") == DeviceNameCandidateKind.MacAddress, "raw MAC is not a device name");
Require(identityResolver.ResolveFriendlyName(new DeviceIdentitySignals(null, "DESKTOP-A1B2C3", null, null, null, null, "192.168.1.20")) == "DESKTOP-A1B2C3", "specific machine hostname is retained");
Require(identityResolver.ResolveFriendlyName(new DeviceIdentitySignals(null, "-", null, "AirPlay", null, null, "192.168.1.20")) == "Unknown device", "service type is not promoted to device name");
Require(identityResolver.ClassifyDeviceNameCandidate("Android") == DeviceNameCandidateKind.OperatingSystem, "Android is classified as operating system");
Require(identityResolver.ResolveOperatingSystem("Windows") == "Windows", "operating system remains available separately");
Require(identityResolver.ResolveFriendlyName(new DeviceIdentitySignals("Windows", "Android", null, null, null, null, "192.168.1.20")) == "Windows", "explicit user nickname is preserved");
ClientInfo unavailableDnsClient = new() { AdGuardDataAvailability = AdGuardAvailabilityState.Unavailable, TotalQueries = 17, BlockedQueries = 4 };
Require(unavailableDnsClient.TotalQueriesDisplay == RouterPilotStatusPresentation.NotAvailable &&
    unavailableDnsClient.BlockedQueriesDisplay == RouterPilotStatusPresentation.NotAvailable &&
    unavailableDnsClient.BlockRateDisplay == RouterPilotStatusPresentation.NotAvailable,
    "unavailable DNS metrics never become numeric zeros");
Require(unavailableDnsClient.ActivityAvailabilityToolTip.Contains("policy-based VPN", StringComparison.OrdinalIgnoreCase) &&
    unavailableDnsClient.ActivityAvailabilityToolTip.Contains("control DNS", StringComparison.OrdinalIgnoreCase), "DNS unavailable tooltip explains policy-based VPN configuration");
// DNS observability regression: global AdGuard availability does not imply
// per-client attribution. The same live client must transition from
// unavailable -> correlated activity/zero without being replaced or duplicated.
ClientInfo bypassedClient = new()
{
    Name = "Office laptop",
    Manufacturer = "Dell",
    MacAddress = "00:24:E8:AA:BB:CC",
    IpAddress = "192.168.1.42",
    AdGuardDataAvailability = AdGuardAvailabilityState.Unavailable
};
List<ClientInfo> visibleClients = [bypassedClient];
Require(visibleClients.Count == 1 &&
    bypassedClient.TotalQueriesDisplay == RouterPilotStatusPresentation.NotAvailable &&
    bypassedClient.BlockedQueriesDisplay == RouterPilotStatusPresentation.NotAvailable &&
    bypassedClient.BlockRateDisplay == RouterPilotStatusPresentation.NotAvailable,
    "AdGuard-available-but-unmatched client remains visible with unavailable DNS metrics");
bypassedClient.AdGuardDataAvailability = AdGuardAvailabilityState.Available;
bypassedClient.TotalQueries = 12;
bypassedClient.BlockedQueries = 3;
Require(visibleClients.Count == 1 && bypassedClient.TotalQueriesDisplay == "12" &&
    bypassedClient.BlockedQueriesDisplay == "3" && bypassedClient.BlockRateDisplay == "25.0%" &&
    bypassedClient.Name == "Office laptop" && bypassedClient.Manufacturer == "Dell",
    "later AdGuard correlation updates the existing client without duplication or identity loss");
bypassedClient.TotalQueries = 0;
bypassedClient.BlockedQueries = 0;
Require(bypassedClient.TotalQueriesDisplay == "0" && bypassedClient.BlockedQueriesDisplay == "0" &&
    bypassedClient.BlockRateDisplay == "0.0%",
    "correlated genuine zero activity remains distinct from unavailable DNS");
MethodInfo? cleanMdns = typeof(MdnsIdentityService).GetMethod("CleanHostnameForDisplay", BindingFlags.Static | BindingFlags.NonPublic);
Require(cleanMdns is not null, "mDNS hostname cleanup helper is available");
string? CleanMdns(string value) => (string?)cleanMdns!.Invoke(null, new object?[] { value });
Require(CleanMdns("Aaron-iPhone.local.") == "Aaron-iPhone", "mDNS local suffix and trailing dot are removed");
Require(CleanMdns("localhost") is null && CleanMdns("192.168.1.10") is null, "unusable mDNS names are rejected");
var onlineStub = new StubMacLookupHandler();
var onlineResolver = new DeviceIdentityResolver(new HttpClient(onlineStub));
Require(await onlineResolver.ResolveManufacturerAsync("00:BB:CC:DD:EE:FF") == "Example Vendor", "online MACLookup result is used");
Require(await onlineResolver.ResolveManufacturerAsync("00:BB:CC:11:22:33") == "Example Vendor" && onlineStub.RequestCount == 1, "same prefix uses the online cache and request de-duplication");
var fallbackStub = new StubMacLookupHandler { StatusCode = HttpStatusCode.InternalServerError };
var fallbackResolver = new DeviceIdentityResolver(new HttpClient(fallbackStub));
Require(await fallbackResolver.ResolveManufacturerAsync("00:1B:63:DD:EE:FF") == "Apple", "HTTP failure falls back to local vendor data");
var privateStub = new StubMacLookupHandler();
var privateResolver = new DeviceIdentityResolver(new HttpClient(privateStub));
Require(await privateResolver.ResolveManufacturerAsync("02:1B:63:DD:EE:FF") == "Private/local MAC" && privateStub.RequestCount == 0, "private MAC skips online lookup");
var offlineKnown = new KnownDeviceInfo
{
    Profile = new ClientProfile { Key = "001B63DDEEFF", LastKnownName = "Offline laptop" },
    IdentityResolver = identityResolver
};
Require(offlineKnown.Manufacturer == "Apple" && offlineKnown.ToClientInfo().Manufacturer == "Apple", "offline known client resolves persisted MAC manufacturer");
MethodInfo? isUnknownName = typeof(RouterPilot.ViewModels.ClientsViewModel).GetMethod(
    "IsUnknownDeviceName", BindingFlags.Static | BindingFlags.NonPublic);
Require(isUnknownName is not null, "Known-device name filter helper is available");
bool UnknownName(string? value) => (bool)isUnknownName!.Invoke(null, new object?[] { value })!;
Require(UnknownName("Unknown device") && UnknownName("Unknown") && UnknownName("—"), "unknown device display states are filterable");
Require(!UnknownName("Living Room TV") && !UnknownName("Unknown manufacturer"), "friendly names remain visible despite unknown metadata");
MethodInfo? isOnline = typeof(RouterPilot.ViewModels.ClientsViewModel).GetMethod(
    "IsOnlineStatus", BindingFlags.Static | BindingFlags.NonPublic);
Require(isOnline is not null, "online status presentation helper is available");
bool Online(string value) => (bool)isOnline!.Invoke(null, new object?[] { value })!;
Require(Online("Online") && Online("Active") && Online("Recently active"), "live status values are online");
Require(!Online("Offline") && !Online("Unknown"), "offline and unknown status values are not online");
Require(Online("Online"), "online classification is independent of manufacturer lookup");

MethodInfo? detectHealth = typeof(RouterPilot.ViewModels.ClientsViewModel).GetMethod(
    "DetectHealth", BindingFlags.Static | BindingFlags.NonPublic);
Require(detectHealth is not null, "client presence status helper is available");
var currentRouterClientWithOldDnsActivity = new ClientInfo
{
    MacAddress = "AA:BB:CC:DD:EE:90",
    AdGuardDataAvailability = AdGuardAvailabilityState.Available,
    LastSeen = DateTime.Now.AddHours(-2).ToString("O"),
    TotalQueries = 42
};
var currentRouterClientStatus = ((ValueTuple<string, string>)detectHealth!.Invoke(
    null, new object?[] { currentRouterClientWithOldDnsActivity })!);
Require(currentRouterClientStatus.Item1 == "Online",
    "a current router snapshot remains online when its DNS activity is old");

static ClientInfo Client(string mac, string name, string ip) => new()
{
    MacAddress = mac,
    Name = name,
    RouterName = name,
    IpAddress = ip
};

// Slice 01 / Phase 1 characterization: the historic alphanumeric profile
// normalizer and the strict hardware-MAC inventory normalizer are deliberately
// distinct. A future typed MAC identity must adopt only the strict path.
Require(ClientIdentity.NormalizeMac("aa:bb:cc:dd:ee:ff") == "AABBCCDDEEFF" &&
    ClientIdentity.NormalizeHexMac("aa:bb:cc:dd:ee:ff") == "AABBCCDDEEFF",
    "case and colon separators canonicalize consistently for valid MACs");
Require(ClientIdentity.NormalizeHexMac("aa-bb-cc-dd-ee-ff") == "AABBCCDDEEFF" &&
    ClientIdentity.NormalizeHexMac("aa.bb.cc.dd.ee.ff") == "AABBCCDDEEFF" &&
    ClientIdentity.NormalizeHexMac("aabbccddeeff") == "AABBCCDDEEFF",
    "hyphen, dot, and separator-free valid MAC forms use the shared strict key");
Require(ClientIdentity.NormalizeMac("gg:hh:ii:jj:kk:ll") == "GGHHIIJJKKLL" &&
    ClientIdentity.NormalizeHexMac("gg:hh:ii:jj:kk:ll") == string.Empty,
    "historic alphanumeric normalization remains distinct from strict hexadecimal eligibility");
Require(ClientIdentity.NormalizeHexMac("AA:BB:CC:DD:EE") == "AABBCCDDEE" &&
    ClientIdentity.NormalizeHexMac(null) == string.Empty &&
    ClientIdentity.NormalizeHexMac("not-a-mac") != "AABBCCDDEEFF",
    "wrong length, null, and invalid values do not produce a strict shared MAC key");

var typedIdentities = new HashSet<DeviceIdentity>();
foreach (string form in new[] { "aa:bb:cc:dd:ee:ff", "AA-BB-CC-DD-EE-FF", "aa.bb.cc.dd.ee.ff", "AABBCCDDEEFF" })
{
    Require(DeviceIdentity.TryCreate(form, out DeviceIdentity identity) && identity.CanonicalMac == "AABBCCDDEEFF",
        $"typed identity accepts the existing strict form {form}");
    typedIdentities.Add(identity);
}
Require(DeviceIdentity.TryCreate("AABBCCDDEEFF", out DeviceIdentity canonicalIdentity),
    "canonical strict MAC creates a typed identity");
Require(typedIdentities.Count == 1 && typedIdentities.Single().GetHashCode() == canonicalIdentity.GetHashCode(),
    "typed identity equality and hashing use the canonical strict MAC key");
var typedIdentityMap = new Dictionary<DeviceIdentity, string>
{
    [canonicalIdentity] = "canonical"
};
Require(typedIdentityMap.TryGetValue(typedIdentities.Single(), out string? typedIdentityValue) &&
    typedIdentityMap.Count == 1 && typedIdentityValue == "canonical",
    "typed identity supports deterministic dictionary and set lookup");
foreach (string? invalid in new[] { null, "", "AA:BB:CC:DD:EE", "GG:HH:II:JJ:KK:LL", "not-a-mac" })
    Require(!DeviceIdentity.TryCreate(invalid, out _), "invalid input cannot create a typed MAC identity");

var inventoryCharacterization = new ClientInventoryState();
ClientInfo duplicateFirst = Client("aa:bb:cc:dd:ee:10", "First observed", "192.168.8.10");
ClientInfo duplicateLast = Client("AA-BB-CC-DD-EE-10", "Last observed", "192.168.8.11");
inventoryCharacterization.Update([duplicateFirst, duplicateLast, Client("GG:HH:II:JJ:KK:LL", "Invalid", "192.168.8.12")]);
Require(inventoryCharacterization.Snapshot.Count == 1 &&
    inventoryCharacterization.Snapshot.TryGetValue("AABBCCDDEE10", out ClientInfo? publishedDuplicate) &&
    ReferenceEquals(publishedDuplicate, duplicateLast),
    "legacy ClientInventoryState normalizes equivalent observations and retains its current last-record winner");
Require(DeviceIdentity.TryCreate("AA:BB:CC:DD:EE:10", out DeviceIdentity duplicateIdentity),
    "accepted shared inventory key creates a typed identity");
Require(inventoryCharacterization.DeviceSnapshot.Observations.Keys.Select(identity => identity.CanonicalMac)
    .OrderBy(key => key).SequenceEqual(inventoryCharacterization.Snapshot.Keys.OrderBy(key => key)) &&
    inventoryCharacterization.DeviceSnapshot.Observations.TryGetValue(duplicateIdentity, out DeviceObservation? typedDuplicate) &&
    ReferenceEquals(typedDuplicate.Client, duplicateLast) && typedDuplicate.IsOnline is null,
    "typed and legacy inventory views derive from the same accepted duplicate winner with unknown presence");

OverviewCurrentDeviceSnapshot waitingOverviewDevices = OverviewCurrentDeviceProjection.Create(
    DeviceInventorySnapshot.Empty, "router-a", 1);
Require(waitingOverviewDevices.State == OverviewCurrentDeviceSnapshotState.Waiting &&
    waitingOverviewDevices.Summary == "Waiting for current device information…" &&
    waitingOverviewDevices.ObservedCount == 0 && waitingOverviewDevices.ObservedCountDisplay == "—",
    "an unaccepted or un-stamped device inventory produces the conservative Overview waiting state");

var initialSessionOverviewInventory = new ClientInventoryState();
initialSessionOverviewInventory.Update([Client("AA:BB:CC:DD:EE:99", "Initial session device", "192.168.8.99")]);
Require(OverviewCurrentDeviceProjection.Create(initialSessionOverviewInventory.DeviceSnapshot, "router-a", 0) is
        { State: OverviewCurrentDeviceSnapshotState.Populated, ObservedCount: 1 } &&
    OverviewCurrentDeviceProjection.Create(initialSessionOverviewInventory.DeviceSnapshot, "router-a", 1).State == OverviewCurrentDeviceSnapshotState.Waiting,
    "initial-session observed devices can populate Overview before the first context increment, but never after a router switch");

var emptyOverviewInventory = new ClientInventoryState();
emptyOverviewInventory.Update([], "router-a", 1);
OverviewCurrentDeviceSnapshot emptyOverviewDevices = OverviewCurrentDeviceProjection.Create(
    emptyOverviewInventory.DeviceSnapshot, "router-a", 1);
Require(emptyOverviewDevices.State == OverviewCurrentDeviceSnapshotState.Empty &&
    emptyOverviewDevices.Summary == "No devices currently observed" &&
    emptyOverviewDevices.ObservedCount == 0 && emptyOverviewDevices.ObservedCountDisplay == "0",
    "a matching accepted empty inventory remains distinct from the Overview waiting state");

var overviewInventory = new ClientInventoryState();
ClientInfo onlineAlpha = Client("AA:BB:CC:DD:EE:01", "Alpha", "192.168.8.1");
onlineAlpha.ConnectionType = "Ethernet";
ClientInfo onlineAlphaTie = Client("AA:BB:CC:DD:EE:02", "alpha", "192.168.8.2");
ClientInfo unknownCharlie = Client("AA:BB:CC:DD:EE:03", "Charlie", "192.168.8.3");
unknownCharlie.ConnectionType = "5 GHz";
unknownCharlie.WifiNetwork = "Home";
ClientInfo offlineBravo = Client("AA:BB:CC:DD:EE:04", "Bravo", "192.168.8.4");
offlineBravo.ConnectionType = "Ethernet";
ClientInfo unknownName = Client("AA:BB:CC:DD:EE:05", "-", "192.168.8.5");
ClientInfo unknownDelta = Client("AA:BB:CC:DD:EE:06", "Delta", "192.168.8.6");
overviewInventory.Update([onlineAlpha, onlineAlphaTie, unknownCharlie, offlineBravo, unknownName, unknownDelta], "router-a", 1);
overviewInventory.UpdateAuthoritativePresence(new Dictionary<string, bool>
{
    [onlineAlpha.MacAddress] = true,
    [onlineAlphaTie.MacAddress] = true,
    [offlineBravo.MacAddress] = false
});
OverviewCurrentDeviceSnapshot populatedOverviewDevices = OverviewCurrentDeviceProjection.Create(
    overviewInventory.DeviceSnapshot, "router-a", 1);
Require(populatedOverviewDevices.State == OverviewCurrentDeviceSnapshotState.Populated &&
    populatedOverviewDevices.Summary == "5 devices currently observed" &&
    populatedOverviewDevices.ObservedCount == 5 && populatedOverviewDevices.WifiCount == 1 &&
    populatedOverviewDevices.EthernetCount == 1 && populatedOverviewDevices.ObservedDetail == "devices currently observed",
    "Overview retains the authoritative observed total and supported connection aggregates without presenting an arbitrary device preview");
Require(OverviewCurrentDeviceProjection.Create(overviewInventory.DeviceSnapshot, "router-b", 1).State == OverviewCurrentDeviceSnapshotState.Waiting &&
    OverviewCurrentDeviceProjection.Create(overviewInventory.DeviceSnapshot, "router-a", 2).State == OverviewCurrentDeviceSnapshotState.Waiting,
    "wrong router profile or context version never becomes an accepted Overview device snapshot");

overviewInventory.Update([onlineAlpha], "router-a", 1);
overviewInventory.Update([onlineAlpha]);
Require(overviewInventory.DeviceSnapshot.RouterProfileId == "router-a" && overviewInventory.DeviceSnapshot.ContextVersion == 1 &&
    OverviewCurrentDeviceProjection.Create(overviewInventory.DeviceSnapshot, "router-a", 1).State == OverviewCurrentDeviceSnapshotState.Populated,
    "convenience inventory updates retain existing accepted router-context ownership instead of silently erasing it");
var stampedSeedInventory = new ClientInventoryState();
stampedSeedInventory.AddMissing([unknownCharlie], "router-a", 1);
stampedSeedInventory.AddMissing([unknownDelta], "router-a", 1);
Require(stampedSeedInventory.DeviceSnapshot.RouterProfileId == "router-a" && stampedSeedInventory.DeviceSnapshot.ContextVersion == 1 &&
    OverviewCurrentDeviceProjection.Create(stampedSeedInventory.DeviceSnapshot, "router-a", 1).ObservedCount == 2,
    "context-validated missing-client seeding publishes and retains an accepted router-context stamp");
stampedSeedInventory.Clear();
Require(stampedSeedInventory.DeviceSnapshot.RouterProfileId is null && stampedSeedInventory.DeviceSnapshot.ContextVersion == 0 &&
    OverviewCurrentDeviceProjection.Create(stampedSeedInventory.DeviceSnapshot, "router-a", 1).State == OverviewCurrentDeviceSnapshotState.Waiting,
    "clearing an accepted inventory removes its stamp and immediately returns Overview presentation to waiting");
string overviewProjectionSource = File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "RouterPilot", "Presentation", "OverviewCurrentDeviceProjection.cs"));
Require(!overviewProjectionSource.Contains("RouterManager", StringComparison.Ordinal) &&
    !overviewProjectionSource.Contains("Async", StringComparison.Ordinal) &&
    !overviewProjectionSource.Contains("Http", StringComparison.Ordinal) &&
    !overviewProjectionSource.Contains("Ssh", StringComparison.Ordinal) &&
    !overviewProjectionSource.Contains("Refresh", StringComparison.Ordinal) &&
    !overviewProjectionSource.Contains("Mutation", StringComparison.Ordinal),
    "Overview current-device projection is pure and introduces no router, AdGuard, SSH, refresh, or mutation path");
string overviewXaml = File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "RouterPilot", "Views", "OverviewView.xaml"));
int statusStripStart = overviewXaml.IndexOf("x:Name=\"StatusStrip\"", StringComparison.Ordinal);
int statusStripEnd = statusStripStart < 0 ? -1 : overviewXaml.IndexOf("</UniformGrid>", statusStripStart, StringComparison.Ordinal);
string overviewStatusStrip = statusStripStart >= 0 && statusStripEnd > statusStripStart
    ? overviewXaml[statusStripStart..statusStripEnd]
    : string.Empty;
Require(overviewXaml.Contains("x:Name=\"StatusStrip\"", StringComparison.Ordinal) &&
    overviewXaml.Contains("Text=\"CONNECTED DEVICES\"", StringComparison.Ordinal) &&
    overviewStatusStrip.Contains("CurrentDeviceSnapshot.ObservedCountDisplay", StringComparison.Ordinal) &&
    overviewStatusStrip.Contains("WifiUniqueClientTotal", StringComparison.Ordinal) &&
    overviewStatusStrip.Contains("CurrentDeviceSnapshot.EthernetCount", StringComparison.Ordinal) &&
    !overviewStatusStrip.Contains("MacAddress", StringComparison.Ordinal) &&
    !overviewStatusStrip.Contains("CurrentDeviceSnapshot.Preview", StringComparison.Ordinal),
    "Overview status strip uses the accepted device snapshot and supported wired/Wi-Fi aggregates without raw MAC or arbitrary device previews");
string overviewCodeBehind = File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "RouterPilot", "Views", "OverviewView.xaml.cs"));
Require(overviewXaml.Contains("x:Name=\"HealthCentreObservations\"", StringComparison.Ordinal) &&
    overviewCodeBehind.Contains("NetworkHealthCentreProjection.Create(_dashboard)", StringComparison.Ordinal),
    "Overview retains the shared Network Health projection without a separate health page");
inventoryCharacterization.UpdateAuthoritativePresence(new Dictionary<string, bool>
{
    ["aa-bb-cc-dd-ee-10"] = false,
    ["GG:HH:II:JJ:KK:LL"] = true
});
Require(inventoryCharacterization.PresenceSnapshot.Count == 1 &&
    inventoryCharacterization.PresenceSnapshot.TryGetValue("AABBCCDDEE10", out bool explicitOffline) && !explicitOffline &&
    !inventoryCharacterization.PresenceSnapshot.ContainsKey("AABBCCDDEE11"),
    "presence retains only strict identities; an absent identity remains Unknown rather than Offline");
Require(inventoryCharacterization.DeviceSnapshot.Observations[duplicateIdentity].IsOnline == false,
    "typed observation preserves explicit offline presence without treating absence as offline");
inventoryCharacterization.UpdateAuthoritativePresence(new Dictionary<string, bool>
{
    ["AA:BB:CC:DD:EE:10"] = true
});
Require(inventoryCharacterization.DeviceSnapshot.Observations[duplicateIdentity].IsOnline == true,
    "typed observation preserves explicit online presence");
inventoryCharacterization.Clear();
Require(inventoryCharacterization.Snapshot.Count == 0 && inventoryCharacterization.PresenceSnapshot.Count == 0 &&
    inventoryCharacterization.DeviceSnapshot.IsEmpty,
    "clearing shared inventory leaves typed and legacy views coherently empty");

// Current profile lookup remains a normalized-map contract at its consumers.
// ClientProfileService owns raw persisted keys and must not be changed by this phase.
var normalizedProfileLookup = new Dictionary<string, ClientProfile>(StringComparer.OrdinalIgnoreCase)
{
    [ClientIdentity.NormalizeHexMac("aa-bb-cc-dd-ee-20")] = new ClientProfile
    {
        Key = "aa-bb-cc-dd-ee-20",
        Nickname = "Profile-owned name"
    }
};
Require(normalizedProfileLookup.TryGetValue(ClientIdentity.NormalizeHexMac("AA:BB:CC:DD:EE:20"), out ClientProfile? matchedProfile) &&
    matchedProfile.Nickname == "Profile-owned name" && matchedProfile.Key == "aa-bb-cc-dd-ee-20",
    "normalized consumer lookup preserves the existing profile key and user-owned nickname");
ClientDetailsNavigationTarget? separatorVariantProfile = ClientDetailsNavigationPreparation.Resolve(
    "AA:BB:CC:DD:EE:20", new Dictionary<string, ClientInfo>(), normalizedProfileLookup);
Require(ReferenceEquals(separatorVariantProfile?.Profile, matchedProfile!) && separatorVariantProfile.LiveClient is null,
    "existing deep-link profile lookup accepts equivalent MAC separator forms through its normalized consumer map");
var wifiRecommendation = new WifiWeakClientInfo { Name = "Living Room TV", MacAddress = "AA:BB:CC:DD:EE:20" };
var wifiRecommendationInventory = new Dictionary<string, ClientInfo>(StringComparer.OrdinalIgnoreCase)
{
    [ClientIdentity.NormalizeMac("AA:BB:CC:DD:EE:20")] = Client("AA:BB:CC:DD:EE:20", "Living Room TV", "192.0.2.20")
};
ClientDetailsNavigationTarget? wifiRecommendationTarget = WifiRecommendationPresentation.CanOpenDetails(wifiRecommendation.MacAddress)
    ? ClientDetailsNavigationPreparation.Resolve(wifiRecommendation.MacAddress, wifiRecommendationInventory, normalizedProfileLookup)
    : null;
Require(ReferenceEquals(wifiRecommendationTarget?.LiveClient, wifiRecommendationInventory[ClientIdentity.NormalizeMac(wifiRecommendation.MacAddress)]) &&
    wifiRecommendationTarget.Profile is null && !WifiRecommendationPresentation.CanOpenDetails("ambiguous-hostname"),
    "a Wi-Fi recommendation resolves only its current exact MAC to the existing client details target and rejects ambiguous names");

// The context seam deliberately exposes the present defect: reset/serialization
// alone does not stop a prior router refresh from publishing after a switch.
var staleInventory = new ClientInventoryState();
var staleContext = new HarnessActiveRouterContext("router-a", version: 1);
var staleStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var releaseStale = new TaskCompletionSource<IReadOnlyList<ClientInfo>>(TaskCreationOptions.RunContinuationsAsynchronously);
var staleCoordinator = new ClientInventoryCoordinator(staleInventory, staleContext, async _ =>
{
    staleStarted.SetResult();
    return await releaseStale.Task;
});
Task<bool> staleRefresh = staleCoordinator.RefreshAuthoritativeInventoryAsync();
await staleStarted.Task;
staleContext.SwitchTo("router-b", version: 2);
staleInventory.Clear();
staleCoordinator.ResetForRouterSession();
releaseStale.SetResult([Client("AA:BB:CC:DD:EE:30", "Router A client", "192.168.8.30")]);
bool stalePublished = await staleRefresh;
Require(!stalePublished && staleInventory.Snapshot.Count == 0 && staleInventory.DeviceSnapshot.IsEmpty,
    "prior-router inventory refresh cannot publish typed or legacy state after the active router context changes");
Require(OverviewCurrentDeviceProjection.Create(staleInventory.DeviceSnapshot, "router-b", 2).State == OverviewCurrentDeviceSnapshotState.Waiting,
    "a delayed router-A completion cannot produce an accepted Overview device snapshot after router B reset");

var contextBInventory = new ClientInventoryState();
var contextB = new HarnessActiveRouterContext("router-b", version: 2);
var contextBCoordinator = new ClientInventoryCoordinator(contextBInventory, contextB, _ =>
    Task.FromResult<IReadOnlyList<ClientInfo>>([Client("AA:BB:CC:DD:EE:31", "Router B client", "192.168.9.31")]));
Require(await contextBCoordinator.RefreshAuthoritativeInventoryAsync() &&
    contextBInventory.DeviceSnapshot.RouterProfileId == "router-b" &&
    contextBInventory.DeviceSnapshot.ContextVersion == 2 &&
    contextBInventory.DeviceSnapshot.Observations.Keys.Select(identity => identity.CanonicalMac).OrderBy(key => key)
        .SequenceEqual(contextBInventory.Snapshot.Keys.OrderBy(key => key)),
    "current-context refresh publishes one context-stamped typed snapshot equivalent to the legacy map");
Require(OverviewCurrentDeviceProjection.Create(contextBInventory.DeviceSnapshot, "router-b", 2) is
    { State: OverviewCurrentDeviceSnapshotState.Populated, ObservedCount: 1 },
    "a subsequent accepted router-B inventory publishes normally to the Overview projection");

// Slice 01 / Phase 5A: exercise the migrated Known Devices ViewModel itself,
// with an in-memory profile map so the fixture never writes user profiles.
var knownInventory = new ClientInventoryState();
ClientInfo knownCurrent = Client("AA:BB:CC:DD:EE:50", "Router tablet", "192.168.10.50");
knownInventory.Update([knownCurrent], "router-a", 1);
using (KnownDevicesViewModel knownDevices = CreateKnownDevicesViewModel(
    knownInventory,
    new Dictionary<string, ClientProfile>(StringComparer.OrdinalIgnoreCase)
    {
        ["aa-bb-cc-dd-ee-50"] = new ClientProfile
        {
            Key = "aa-bb-cc-dd-ee-50", Nickname = "Kitchen tablet", IsFavorite = true,
            LastKnownName = "Saved tablet", LastKnownIpAddress = "192.168.10.50"
        }
    },
    out ClientsViewModel knownClients))
{
    Require(knownDevices.Devices.Count == 1 && knownDevices.Devices[0].IsOnline &&
        knownDevices.Devices[0].Profile.IsFavorite && knownDevices.Devices[0].Name == "Router tablet",
        "Known Devices ViewModel joins one typed current observation with one matching profile without duplication");

    knownDevices.SelectedDevice = knownDevices.Devices[0];
    Require(knownClients.SelectedClient is not null &&
        ClientIdentity.NormalizeHexMac(knownClients.SelectedClient.MacAddress) == "AABBCCDDEE50" &&
        knownDevices.SelectedDevice.MacKey == "AABBCCDDEE50",
        "Known Devices ViewModel selection retains the existing canonical string-MAC Client Details compatibility path");
}

var filterSortInventory = new ClientInventoryState();
filterSortInventory.Update(
[
    Client("AA:BB:CC:DD:EE:51", "Bravo", "192.168.10.51"),
    Client("AA:BB:CC:DD:EE:52", "Alpha", "192.168.10.52")
], "router-a", 1);
using (KnownDevicesViewModel filterSortDevices = CreateKnownDevicesViewModel(
    filterSortInventory,
    new Dictionary<string, ClientProfile>(StringComparer.OrdinalIgnoreCase)
    {
        ["AA:BB:CC:DD:EE:51"] = new ClientProfile { Key = "AA:BB:CC:DD:EE:51", LastKnownName = "Saved Bravo" },
        ["aa-bb-cc-dd-ee-52"] = new ClientProfile { Key = "aa-bb-cc-dd-ee-52", LastKnownName = "Saved Alpha" },
        ["AA:BB:CC:DD:EE:53"] = new ClientProfile { Key = "AA:BB:CC:DD:EE:53", LastKnownName = "Charlie" }
    },
    out _))
{
    Require(filterSortDevices.Devices.Count == 3 && filterSortDevices.OnlineCount == 2,
        "Known Devices ViewModel includes typed current and profile-only entries exactly once");
    filterSortDevices.SelectedFilter = "Online";
    Require(filterSortDevices.Devices.Count == 2 && filterSortDevices.Devices.All(device => device.IsOnline),
        "Known Devices ViewModel Online filter retains only current typed observations");
    filterSortDevices.SelectedFilter = "Offline";
    Require(filterSortDevices.Devices.Count == 1 && !filterSortDevices.Devices[0].IsOnline &&
        filterSortDevices.Devices[0].Name == "Charlie",
        "Known Devices ViewModel Offline filter retains the profile-only projection");
    filterSortDevices.SelectedFilter = "All";
    filterSortDevices.SearchText = "Bravo";
    Require(filterSortDevices.Devices.Count == 1 && filterSortDevices.Devices[0].Name == "Bravo",
        "Known Devices ViewModel search filtering remains based on the existing projection");
    filterSortDevices.SearchText = string.Empty;
    filterSortDevices.SelectedSort = "Name";
    Require(filterSortDevices.Devices.Select(device => device.Name).SequenceEqual(["Alpha", "Bravo", "Charlie"]),
        "Known Devices ViewModel Name sorting remains the established ordinal-ignore-case projection order");
}

var staleKnownInventory = new ClientInventoryState();
var staleKnownContext = new HarnessActiveRouterContext("router-a", version: 1);
var staleKnownStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var releaseStaleKnown = new TaskCompletionSource<IReadOnlyList<ClientInfo>>(TaskCreationOptions.RunContinuationsAsynchronously);
var staleKnownCoordinator = new ClientInventoryCoordinator(staleKnownInventory, staleKnownContext, async _ =>
{
    staleKnownStarted.SetResult();
    return await releaseStaleKnown.Task;
});
using (KnownDevicesViewModel staleKnownDevices = CreateKnownDevicesViewModel(
    staleKnownInventory,
    new Dictionary<string, ClientProfile>(StringComparer.OrdinalIgnoreCase)
    {
        ["AA:BB:CC:DD:EE:54"] = new ClientProfile { Key = "AA:BB:CC:DD:EE:54", LastKnownName = "Router A remembered" },
        ["AA:BB:CC:DD:EE:55"] = new ClientProfile { Key = "AA:BB:CC:DD:EE:55", LastKnownName = "Router B remembered" }
    },
    out _))
{
    Task<bool> staleKnownRefresh = staleKnownCoordinator.RefreshAuthoritativeInventoryAsync();
    await staleKnownStarted.Task;
    staleKnownContext.SwitchTo("router-b", version: 2);
    staleKnownInventory.Clear();
    staleKnownCoordinator.ResetForRouterSession();
    releaseStaleKnown.SetResult([Client("AA:BB:CC:DD:EE:54", "Router A current", "192.168.10.54")]);
    Require(!await staleKnownRefresh && staleKnownDevices.Devices.Count == 2 &&
        staleKnownDevices.Devices.All(device => !device.IsOnline) &&
        staleKnownDevices.Devices.All(device => device.Name != "Router A current"),
        "Known Devices ViewModel never displays a delayed router-A observation as current after switching to router B");
}

static ClientProfile Profile(string mac, string name) => new()
{
    Key = ClientIdentity.NormalizeMac(mac),
    Nickname = name
};

const string targetMac = "AA:BB:CC:DD:EE:01";
ClientInfo target = Client(targetMac, "Office laptop", "192.168.8.31");

async Task<ClientDetailsNavigationTarget?> ResolveColdAsync(
    ClientInventoryState inventory,
    ClientInventoryCoordinator coordinator,
    IReadOnlyDictionary<string, ClientProfile>? profiles = null,
    string identity = targetMac) =>
    await ClientDetailsNavigationPreparation.ResolveAsync(
        identity,
        inventory,
        coordinator,
        profiles ?? new Dictionary<string, ClientProfile>(StringComparer.OrdinalIgnoreCase));

static KnownDevicesViewModel CreateKnownDevicesViewModel(
    ClientInventoryState inventory,
    IReadOnlyDictionary<string, ClientProfile> profiles,
    out ClientsViewModel clients)
{
    var settings = new SettingsService(System.IO.Path.GetTempPath());
    var displayNames = new ClientDisplayNameService(settings);
    clients = new ClientsViewModel(
        null!, new AdGuardAvailabilityService(), settings, displayNames, null!, null!, null!,
        new DataFreshnessService(), inventory, null!, new DeviceIdentityResolver(), new HarnessMdnsIdentityService());
    var viewModel = new KnownDevicesViewModel(inventory, clients, new DeviceIdentityResolver(), displayNames);
    FieldInfo profilesField = typeof(KnownDevicesViewModel).GetField("_profileMap", BindingFlags.Instance | BindingFlags.NonPublic)!;
    MethodInfo rebuild = typeof(KnownDevicesViewModel).GetMethod("Rebuild", BindingFlags.Instance | BindingFlags.NonPublic)!;
    profilesField.SetValue(viewModel, new Dictionary<string, ClientProfile>(profiles, StringComparer.OrdinalIgnoreCase));
    rebuild.Invoke(viewModel, null);
    return viewModel;
}

foreach (string source in new[] { "ColdAnalyticsDeepLink", "ColdNetworkDeepLink" })
{
    var inventory = new ClientInventoryState();
    int reconciliationCount = 0;
    var coordinator = new ClientInventoryCoordinator(inventory, async _ =>
    {
        reconciliationCount++;
        await Task.Yield();
        return new[] { target };
    });

    ClientDetailsNavigationTarget? result = await ResolveColdAsync(inventory, coordinator);
    Require(reconciliationCount == 1, $"{source} did not perform exactly one shared reconciliation.");
    Require(ReferenceEquals(result?.LiveClient, target), $"{source} did not return the authoritative client object.");
}

var wiredInventory = new ClientInventoryState();
ClientInfo wired = Client("AA:BB:CC:DD:EE:02", "Desk switch", "192.168.8.42");
var wiredCoordinator = new ClientInventoryCoordinator(wiredInventory, _ =>
    Task.FromResult<IReadOnlyList<ClientInfo>>(new[] { wired }));
ClientDetailsNavigationTarget? wiredResult = await ResolveColdAsync(
    wiredInventory, wiredCoordinator, identity: wired.MacAddress);
Require(ReferenceEquals(wiredResult?.LiveClient, wired), "Wired inventory-only client was not resolved.");

const string profileMac = "AA:BB:CC:DD:EE:03";
var profileInventory = new ClientInventoryState();
int profileLoadCount = 0;
var profileCoordinator = new ClientInventoryCoordinator(profileInventory, _ =>
{
    profileLoadCount++;
    return Task.FromResult<IReadOnlyList<ClientInfo>>(Array.Empty<ClientInfo>());
});
var profiles = new Dictionary<string, ClientProfile>(StringComparer.OrdinalIgnoreCase)
{
    [ClientIdentity.NormalizeMac(profileMac)] = Profile(profileMac, "Offline camera")
};
ClientDetailsNavigationTarget? profileResult = await ResolveColdAsync(
    profileInventory, profileCoordinator, profiles, profileMac);
Require(profileResult?.Profile is not null && profileResult.LiveClient is null, "Profile-only client did not use the offline target.");
Require(profileLoadCount == 1, "Cold profile navigation did not perform the shared reconciliation before using the offline target.");

var profiledLiveInventory = new ClientInventoryState();
var profiledLiveCoordinator = new ClientInventoryCoordinator(profiledLiveInventory, _ =>
    Task.FromResult<IReadOnlyList<ClientInfo>>(new[] { target }));
var savedTargetProfile = new Dictionary<string, ClientProfile>(StringComparer.OrdinalIgnoreCase)
{
    [ClientIdentity.NormalizeMac(targetMac)] = Profile(targetMac, "Saved office laptop")
};
ClientDetailsNavigationTarget? profiledLiveResult = await ResolveColdAsync(
    profiledLiveInventory, profiledLiveCoordinator, savedTargetProfile);
Require(ReferenceEquals(profiledLiveResult?.LiveClient, target), "Cold navigation did not replace a saved profile projection with the current live client.");

var unknownInventory = new ClientInventoryState();
var unknownCoordinator = new ClientInventoryCoordinator(unknownInventory, _ =>
    Task.FromResult<IReadOnlyList<ClientInfo>>(Array.Empty<ClientInfo>()));
Require(await ResolveColdAsync(unknownInventory, unknownCoordinator, identity: "AA:BB:CC:DD:EE:99") is null,
    "Unknown MAC produced a navigation target.");

var identityInventory = new ClientInventoryState();
ClientInfo sameNameA = Client("AA:BB:CC:DD:EE:04", "Shared name", "192.168.8.50");
ClientInfo sameNameB = Client("AA:BB:CC:DD:EE:05", "Shared name", "192.168.8.51");
identityInventory.Update(new[] { sameNameA, sameNameB });
var identityCoordinator = new ClientInventoryCoordinator(identityInventory, _ =>
    Task.FromResult<IReadOnlyList<ClientInfo>>(new[] { sameNameA, sameNameB }));
ClientDetailsNavigationTarget? normalized = await ResolveColdAsync(
    identityInventory, identityCoordinator, identity: "aa:bb:cc:dd:ee:04");
Require(ReferenceEquals(normalized?.LiveClient, sameNameA), "MAC normalization or duplicate-name resolution selected the wrong client.");
Require(normalized?.LiveClient?.IpAddress == "192.168.8.50", "A stale or unrelated IP changed MAC-backed resolution.");
Require(normalized?.LiveClient is ClientInfo normalizedClient && normalizedClient.Name == sameNameA.Name && normalizedClient.RouterName == sameNameA.RouterName,
    "Known Device navigation did not preserve the authoritative current-client record.");

var warmInventory = new ClientInventoryState();
int warmLoadCount = 0;
var warmCoordinator = new ClientInventoryCoordinator(warmInventory, _ =>
{
    warmLoadCount++;
    return Task.FromResult<IReadOnlyList<ClientInfo>>(new[] { target });
});
ClientDetailsNavigationTarget? cold = await ResolveColdAsync(warmInventory, warmCoordinator);
ClientDetailsNavigationTarget? warm = await ResolveColdAsync(warmInventory, warmCoordinator);
Require(ReferenceEquals(cold?.LiveClient, warm?.LiveClient) && warmLoadCount == 1,
    "Cold and warm deep links did not reuse the same authoritative client state.");

var concurrentInventory = new ClientInventoryState();
int concurrentLoadCount = 0;
var concurrentCoordinator = new ClientInventoryCoordinator(concurrentInventory, async _ =>
{
    Interlocked.Increment(ref concurrentLoadCount);
    await Task.Delay(25);
    return new[] { target };
});
ClientDetailsNavigationTarget?[] concurrent = await Task.WhenAll(
    ResolveColdAsync(concurrentInventory, concurrentCoordinator),
    ResolveColdAsync(concurrentInventory, concurrentCoordinator));
Require(concurrentLoadCount == 1 && concurrent.All(result => ReferenceEquals(result?.LiveClient, target)),
    "Concurrent deep links did not coalesce authoritative reconciliation.");

var dhcpProjectionSettings = new SettingsService(System.IO.Path.GetTempPath());
var dhcpProjectionInventory = new ClientInventoryState();
var dhcpProjectionNames = new ClientDisplayNameService(dhcpProjectionSettings);
var dhcpProjectionClients = new ClientsViewModel(
    null!, new AdGuardAvailabilityService(), dhcpProjectionSettings, dhcpProjectionNames,
    null!, null!, null!, new DataFreshnessService(), dhcpProjectionInventory, null!,
    new DeviceIdentityResolver(), new HarnessMdnsIdentityService());
MethodInfo? mergeCurrentDhcpLeaseClients = typeof(ClientsViewModel).GetMethod(
    "MergeCurrentDhcpLeaseClients", BindingFlags.Instance | BindingFlags.NonPublic);
Require(mergeCurrentDhcpLeaseClients is not null, "Clients DHCP identity projection is available");
var dhcpProjectedClients = new List<ClientInfo>
{
    Client("AA:BB:CC:DD:EE:10", "Existing wireless identity", "192.168.8.10")
};
mergeCurrentDhcpLeaseClients!.Invoke(dhcpProjectionClients, new object[]
{
    dhcpProjectedClients,
    new[]
    {
        new DhcpLeaseInfo
        {
            MacAddress = "AA:BB:CC:DD:EE:11", IpAddress = "192.168.8.11",
            ClientName = "DHCP-only device", Hostname = "lease-host",
            Expiry = DateTimeOffset.UtcNow.AddMinutes(30)
        },
        new DhcpLeaseInfo
        {
            MacAddress = "AA:BB:CC:DD:EE:12", IpAddress = "192.168.8.12",
            ClientName = "Expired device", Expiry = DateTimeOffset.UtcNow.AddMinutes(-1)
        },
        new DhcpLeaseInfo
        {
            MacAddress = "AA:BB:CC:DD:EE:10", IpAddress = "192.168.8.99",
            ClientName = "Conflicting duplicate"
        }
    }
});
ClientInfo? projectedDhcpClient = dhcpProjectedClients.SingleOrDefault(client =>
    ClientIdentity.MacEquals(client.MacAddress, "AA:BB:CC:DD:EE:11"));
Require(projectedDhcpClient is not null && projectedDhcpClient.IpAddress == "192.168.8.11" &&
    projectedDhcpClient.ConnectionType == "Unknown" && projectedDhcpClient.Name == "DHCP-only device",
    "A current DHCP-only identity becomes selectable without inventing its connection type");
Require(dhcpProjectedClients.Count == 2 &&
    !dhcpProjectedClients.Any(client => ClientIdentity.MacEquals(client.MacAddress, "AA:BB:CC:DD:EE:12")) &&
    dhcpProjectedClients.Single(client => ClientIdentity.MacEquals(client.MacAddress, "AA:BB:CC:DD:EE:10")).IpAddress == "192.168.8.10",
    "Expired DHCP observations are excluded and existing MAC records are not overwritten by a duplicate lease");

string mapDashboardWindowSource = File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "RouterPilot", "Views", "DashboardWindow.xaml.cs"));
int mapNavigationStart = mapDashboardWindowSource.IndexOf("NavigateToClientAndOpenDetailsAsync(string? deviceIdentity)", StringComparison.Ordinal);
int mapNavigationEnd = mapDashboardWindowSource.IndexOf("private bool OpenClientDetailsForNavigationTarget", mapNavigationStart, StringComparison.Ordinal);
string mapNavigation = mapNavigationStart >= 0 && mapNavigationEnd > mapNavigationStart
    ? mapDashboardWindowSource[mapNavigationStart..mapNavigationEnd]
    : string.Empty;
Require(mapNavigation.Contains("SelectDeviceAndOpenDetailsAsync(macKey", StringComparison.Ordinal) &&
    !mapNavigation.Contains("ClientDetailsNavigationPreparation.ResolveAsync", StringComparison.Ordinal),
    "Map details navigation delegates identity matching to the refreshed Clients inventory instead of a stale shared projection");

ClientInfo searchableDevice = new()
{
    Name = "Living Room Speaker", RouterName = "speaker-host", AutomaticName = "livingroom.local",
    MdnsName = "LivingRoom.local", IpAddress = "2001:db8:1::42", MacAddress = "02:11:22:33:44:55"
};
Require(DeviceSearchMatcher.Matches(searchableDevice, "living room") &&
    DeviceSearchMatcher.Matches(searchableDevice, "speaker-host") &&
    DeviceSearchMatcher.Matches(searchableDevice, "livingroom.local"),
    "Shared device search matches friendly names, router hostnames and mDNS aliases");
Require(DeviceSearchMatcher.Matches(searchableDevice, "2001:db8:1::") &&
    DeviceSearchMatcher.Matches(searchableDevice, "0211-2233-4455") &&
    DeviceSearchMatcher.Matches(searchableDevice, "11:22:33"),
    "Shared device search matches partial IPv6 and full/partial MAC values across separator formats");
Require(DeviceSearchMatcher.MatchesFields("speaker-host", "Living Room Speaker", "speaker-host"),
    "The assignment search can include a hostname alias alongside the friendly display name");
Require(DeviceSearchMatcher.MatchesFields("192.0.2", "192.0.2.42") &&
    DeviceSearchMatcher.MatchesFields("AA-BB-CC", "aa:bb:cc:dd:ee:ff"),
    "Shared field matcher handles partial IPv4 and case-insensitive MAC normalization");
Require(ClientFilterService.Apply([searchableDevice], new ClientFilterOptions("021122334455", false, false, false, false), _ => false).Count == 1,
    "Clients & Devices uses the shared matcher for separator-free MAC search");

VpnViewModel deviceSearchViewModel = new();
VpnDeviceEditorItem selectedDevice = new()
{
    Identity = "021122334455", DisplayName = "Living Room Speaker", IpAddress = "192.0.2.42",
    MacAddress = "02:11:22:33:44:55", SearchTerms = "speaker-host livingroom.local", StatusDisplay = "Offline", IsSelected = true
};
VpnDeviceEditorItem unresolvedDevice = new()
{
    Identity = "02AABBCCDDEE", DisplayName = "Unknown device 1", IpAddress = "Unavailable",
    MacAddress = "Unresolved assignment", StatusDisplay = "Preserved", IsUnknownExistingAssignment = true, IsSelected = true
};
deviceSearchViewModel.VpnDeviceEditorItems.Add(selectedDevice);
deviceSearchViewModel.VpnDeviceEditorItems.Add(unresolvedDevice);
deviceSearchViewModel.VpnDeviceEditorSearchText = "speaker-host";
Require(deviceSearchViewModel.VpnDeviceEditorVisibleItems.Count == 2 &&
    deviceSearchViewModel.VpnDeviceEditorVisibleItems.Contains(selectedDevice) &&
    deviceSearchViewModel.VpnDeviceEditorVisibleItems.Contains(unresolvedDevice),
    "VPN device filtering matches hostname aliases and keeps unresolved assignments pinned in view");
deviceSearchViewModel.VpnDeviceEditorSearchText = "no matching device";
deviceSearchViewModel.NotifyVpnDeviceEditorSelectionChanged();
Require(deviceSearchViewModel.VpnDeviceEditorVisibleItems.Count == 1 &&
    deviceSearchViewModel.VpnDeviceEditorVisibleItems[0].IsUnknownExistingAssignment &&
    selectedDevice.IsSelected && unresolvedDevice.IsSelected && deviceSearchViewModel.SelectedVpnDeviceCount == 2,
    "Filtering keeps unresolved assignments visible and does not change the complete selection state");
deviceSearchViewModel.VpnDeviceEditorSearchText = string.Empty;
deviceSearchViewModel.NotifyVpnDeviceEditorSelectionChanged();
Require(deviceSearchViewModel.VpnDeviceEditorVisibleItems.Count == 2 &&
    deviceSearchViewModel.SelectedVpnDeviceCount == 2,
    "Clearing assignment search restores visible devices without losing selections");

VpnTunnelInfo transitioningTunnel = new() { TunnelId = 1, Enabled = true, Protocol = "WireGuard" };
VpnTunnelInfo liveConnectedTunnel = new()
{
    TunnelId = 2, Enabled = true, Protocol = "OpenVPN",
    LiveStatus = new VpnLiveStatusInfo { TunnelId = 2, Enabled = true, Status = 1 }
};
VpnTunnelInfo disconnectedTunnel = new() { TunnelId = 3, Enabled = false, Protocol = "WireGuard" };
VpnViewModel vpnSummary = new();
vpnSummary.Replace([transitioningTunnel, liveConnectedTunnel, disconnectedTunnel], []);
Require(vpnSummary.ConnectedTunnelCount == 1 && vpnSummary.TransitioningTunnelCount == 1 && vpnSummary.DisconnectedTunnelCount == 1,
    "VPN summary separates verified live connection from configured enabled state and disconnected state");
vpnSummary.VpnInventoryLoadCompleted = true;
vpnSummary.VpnSupported = false;
Require(vpnSummary.VpnInventoryAvailabilityDisplay == "VPN inventory unavailable",
    "VPN summary distinguishes unavailable inventory from an empty inventory");
vpnSummary.VpnSupported = true;
vpnSummary.SetVpnInventoryFreshness("Stale");
Require(vpnSummary.VpnInventoryAvailabilityDisplay.Contains("Stale", StringComparison.Ordinal),
    "VPN summary exposes stale inventory freshness without replacing live connection state");
string vpnViewSource = File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "RouterPilot", "Views", "VpnView.xaml.cs"));
int vpnApplyStart = vpnViewSource.IndexOf("private async void ApplyVpnDevices_Click", StringComparison.Ordinal);
int vpnApplyEnd = vpnViewSource.IndexOf("private async void RefreshPiaProviderServers_Click", vpnApplyStart, StringComparison.Ordinal);
string vpnApplySource = vpnApplyStart >= 0 && vpnApplyEnd > vpnApplyStart ? vpnViewSource[vpnApplyStart..vpnApplyEnd] : string.Empty;
Require(vpnApplySource.Contains("profileId == _activeRouter.CurrentProfileId", StringComparison.Ordinal) &&
    vpnApplySource.Contains("contextVersion == _activeRouter.Version", StringComparison.Ordinal) &&
    vpnApplySource.Contains("VpnDeviceEditorItems.Where(item => item.CanEdit && item.IsSelected)", StringComparison.Ordinal),
    "VPN assignment apply retains router-context guards and reads selection from the complete unfiltered editor state");

Console.WriteLine("Wi-Fi capability discovery and staged edit validation, client navigation, shared device search, VPN assignment preservation, and status-summary fixtures passed.");

sealed class StubMacLookupHandler : HttpMessageHandler
{
    public int RequestCount { get; private set; }
    public HttpStatusCode StatusCode { get; init; } = HttpStatusCode.OK;
    public string Body { get; init; } = "{\"success\":true,\"found\":true,\"company\":\"Example Vendor\"}";
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        RequestCount++;
        return Task.FromResult(new HttpResponseMessage(StatusCode)
        {
            Content = new StringContent(Body, System.Text.Encoding.UTF8, "application/json")
        });
    }
}

sealed class HarnessActiveRouterContext : IActiveRouterContext
{
    private RouterProfile _profile;

    public HarnessActiveRouterContext(string profileId, long version)
    {
        _profile = new RouterProfile { Id = profileId };
        Version = version;
    }

    public RouterProfile CurrentProfile => _profile;
    public string CurrentProfileId => _profile.Id;
    public bool TryGetCurrentProfileId(out string profileId)
    {
        profileId = _profile.Id;
        return !string.IsNullOrWhiteSpace(profileId);
    }
    public long Version { get; private set; }
    public void InvalidateSession() => Version++;

    public void SwitchTo(string profileId, long version)
    {
        _profile = new RouterProfile { Id = profileId };
        Version = version;
    }
}

sealed class HarnessWifiMutationTransport : IWifiNetworkMutationTransport
{
    public WifiNetworkCurrentState? Current { get; private set; }
    public int SendCount { get; private set; }
    public bool LoseReplyAfterApplying { get; init; }
    public void ReplaceState(WifiNetworkCurrentState state) => Current = state;

    public HarnessWifiMutationTransport(WifiConfiguredInterface initial, string key) => Current = new WifiNetworkCurrentState
    {
        SafeState = initial,
        Key = key,
        RandomBssid = true,
        Initialized = true
    };

    public Task<WifiNetworkCurrentState?> ReadAsync(string interfaceName, string profileId, long contextVersion, CancellationToken cancellationToken) =>
        Task.FromResult(Current?.SafeState.Name == interfaceName ? Current : null);

    public Task<int> SendAsync(WifiSetConfigPayload payload, CancellationToken cancellationToken)
    {
        SendCount++;
        WifiNetworkCurrentState prior = Current!;
        Current = new WifiNetworkCurrentState
        {
            SafeState = prior.SafeState with
            {
                Ssid = payload.Ssid,
                Security = payload.Encryption,
                Hidden = payload.Hidden ? "Enabled" : "Disabled",
                Enabled = payload.Enabled ? "Enabled" : "Disabled",
                HasPassword = payload.Key.Length > 0
            },
            Key = payload.Key,
            RandomBssid = payload.RandomBssid,
            Initialized = payload.Initialized
        };
        return LoseReplyAfterApplying
            ? Task.FromException<int>(new IOException("Simulated lost RPC response"))
            : Task.FromResult(0);
    }

    public void InvalidateConnection() { }
}

sealed class HarnessMdnsIdentityService : IMdnsIdentityService
{
    public Task<string?> ResolveHostnameAsync(string ipAddress, CancellationToken cancellationToken = default) =>
        Task.FromResult<string?>(null);
}

static class WpfQueryLogSelectionFixture
{
    public static void Verify()
    {
        Exception? failure = null;
        Thread thread = new(() =>
        {
            try
            {
                var model = new SelectionModel { Identity = "192.0.2.40" };
                var options = new ObservableCollection<QueryLogClientFilterOption>
                {
                    new(string.Empty, "All clients"),
                    new("192.0.2.40", "Kitchen speaker"),
                    new("192.0.2.41", "Kitchen speaker (192.0.2.41)")
                };
                var displayTemplate = new DataTemplate();
                var displayText = new FrameworkElementFactory(typeof(TextBlock));
                displayText.SetBinding(TextBlock.TextProperty, new Binding(nameof(QueryLogClientFilterOption.DisplayName)));
                displayTemplate.VisualTree = displayText;
                var combo = new ComboBox
                {
                    ItemsSource = options,
                    SelectedValuePath = "Identity",
                    ItemTemplate = displayTemplate,
                    DataContext = model
                };
                BindingOperations.SetBinding(combo, ComboBox.SelectedValueProperty,
                    new Binding(nameof(SelectionModel.Identity)) { Mode = BindingMode.TwoWay });
                combo.ApplyTemplate();
                combo.UpdateLayout();
                Assert((string?)combo.SelectedValue == "192.0.2.40", "WPF Query Log fixture selects the requested endpoint");
                Assert(options[1].DisplayName == "Kitchen speaker" && combo.ItemTemplate is not null,
                    "WPF Query Log item template renders DisplayName instead of the option type");

                // This is the production reconciliation shape: retain the
                // selected endpoint, remove stale options, then insert/move.
                for (int cycle = 0; cycle < 10; cycle++)
                {
                    options.RemoveAt(2);
                    options.Move(1, 0);
                    options.Move(0, 1);
                    options.Add(new QueryLogClientFilterOption("192.0.2.41", "Kitchen speaker (192.0.2.41)"));
                    combo.UpdateLayout();
                    Assert(model.Identity == "192.0.2.40" && (string?)combo.SelectedValue == "192.0.2.40",
                        "WPF Query Log SelectedValue survives a client-option refresh");
                }
            }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) throw new InvalidOperationException("WPF Query Log selection fixture failed.", failure);
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class SelectionModel : INotifyPropertyChanged
    {
        private string _identity = string.Empty;
        public string Identity
        {
            get => _identity;
            set { if (_identity == value) return; _identity = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Identity))); }
        }
        public event PropertyChangedEventHandler? PropertyChanged;
    }
}

static class WpfPackagePerformanceFixture
{
    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }

    public static void Verify()
    {
        Exception? failure = null;
        Thread thread = new(() =>
        {
            try
            {
                var dispatcher = Dispatcher.CurrentDispatcher;
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));

                string PackageRecord(int index) =>
                    $"Package: package-{index:D5}\nVersion: 1.0.{index % 10}\nStatus: install user installed\nDescription: Representative package record {index:D5}\n";
                string rawInstalled = "__RP_MANAGER:opkg\n" + string.Join('\n', Enumerable.Range(0, 5_000).Reverse().Select(index => PackageRecord(index * 2))) + "\n__RP_EXIT:0";
                string rawAvailable = "__RP_MANAGER:opkg\n" + string.Join('\n', Enumerable.Range(0, 5_000).Reverse().Select(index => PackageRecord(index * 2 + 1))) + "\n__RP_EXIT:0";
                Stopwatch parseTimer = Stopwatch.StartNew();
                PluginInventorySnapshot snapshot = Task.Run(() => PluginPackageParser.Merge(
                    rawInstalled,
                    rawAvailable,
                    string.Empty)).GetAwaiter().GetResult();
                parseTimer.Stop();
                Require(snapshot.Packages.Count == 10_000 && snapshot.Packages[0].Name == "package-00000" &&
                        snapshot.Packages[^1].Name == "package-09999",
                    "10,000 package parser fixture builds and sorts production package models");

                var legacy = new ObservableCollection<PluginPackage>();
                ICollectionView legacyView = CollectionViewSource.GetDefaultView(legacy);
                legacyView.Filter = item => item is PluginPackage package && package.Name.Length > 0;
                int legacyNotifications = 0;
                legacy.CollectionChanged += (_, _) => legacyNotifications++;
                Stopwatch legacyTimer = Stopwatch.StartNew();
                foreach (PluginPackage package in snapshot.Packages)
                    legacy.Add(package);
                legacyTimer.Stop();
                Require(legacyNotifications == 10_000 && legacyView.Cast<object>().Count() == 10_000,
                    "legacy per-item publication reproduces one WPF collection event per package");

                var bulk = new BulkObservableCollection<PluginPackage>();
                ICollectionView bulkView = CollectionViewSource.GetDefaultView(bulk);
                bulkView.Filter = item => item is PluginPackage package && package.Name.Length > 0;
                int bulkNotifications = 0;
                bulk.CollectionChanged += (_, _) => bulkNotifications++;
                Stopwatch bulkTimer = Stopwatch.StartNew();
                bulk.ReplaceAll(snapshot.Packages);
                bulkTimer.Stop();
                Require(bulkNotifications == 1 && bulkView.Cast<object>().Count() == 10_000,
                    "bulk publication emits one reset and retains the full filtered inventory");

                var service = new PackageFixtureService(snapshot);
                var profiles = new PackageFixtureProfiles();
                var viewModel = new PluginPackagesViewModel(service, new PackageFixtureMutation(), profiles);
                Require(service.RequestCount == 0, "constructing the Packages view model does not retrieve inventory");

                var timerState = new PackageDispatcherMetrics();
                var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(15), DispatcherPriority.Background, (_, _) =>
                {
                    long now = Stopwatch.GetTimestamp();
                    if (timerState.LastTick != 0)
                        timerState.MaximumGapMs = Math.Max(timerState.MaximumGapMs, Stopwatch.GetElapsedTime(timerState.LastTick, now).TotalMilliseconds);
                    timerState.LastTick = now;
                    timerState.Beats++;
                    timerState.LoadingGuardObserved |= viewModel.IsLoading && !viewModel.CanLoadPackages &&
                        viewModel.LoadPackagesButtonText.StartsWith("Loading", StringComparison.Ordinal);
                }, dispatcher);
                timerState.LastTick = Stopwatch.GetTimestamp();
                timer.Start();

                async Task RunViewModelFixturesAsync()
                {
                    int collectionEvents = 0;
                    bool loadingHeldThroughPublication = true;
                    viewModel.Packages.CollectionChanged += (_, _) =>
                    {
                        collectionEvents++;
                        loadingHeldThroughPublication &= viewModel.IsLoading;
                    };

                    Task firstLoad = viewModel.RefreshCommand.ExecuteAsync(null);
                    await service.FirstRequestStarted.Task;
                    Task duplicateLoad = viewModel.RefreshCommand.ExecuteAsync(null);
                    await Task.WhenAll(firstLoad, duplicateLoad);
                    double responseToPublicationMs = Stopwatch.GetElapsedTime(service.LastResponseTimestamp).TotalMilliseconds;
                    Require(service.RequestCount == 1 && viewModel.HasLoadedPackages && viewModel.Packages.Count == 10_000,
                        "command prevents duplicate requests and publishes the initial 10,000 package inventory");
                    Require(collectionEvents == 1 && loadingHeldThroughPublication && !viewModel.IsLoading && viewModel.CanLoadPackages,
                        "loading remains active through one batched publication and resets after completion");

                    viewModel.SelectedPackage = viewModel.Packages[5];
                    string selectedName = viewModel.SelectedPackage.Name;
                    await viewModel.RefreshCommand.ExecuteAsync(null);
                    Require(collectionEvents == 2 && viewModel.SelectedPackage?.Name == selectedName,
                        "repeated refresh uses one reset and preserves selected package details");

                    viewModel.SearchText = "package-09999";
                    Stopwatch filterTimer = Stopwatch.StartNew();
                    Require(viewModel.PackagesView.Cast<PluginPackage>().Count() == 1,
                        "search remains correct over 10,000 packages");
                    viewModel.SearchText = string.Empty;
                    viewModel.SelectedFilter = "Installed";
                    Require(viewModel.PackagesView.Cast<PluginPackage>().Count() == 5_000,
                        "installed filter remains correct over 10,000 packages");
                    viewModel.SelectedFilter = "All";
                    filterTimer.Stop();

                    var grid = new DataGrid
                    {
                        ItemsSource = viewModel.PackagesView,
                        EnableRowVirtualization = true,
                        EnableColumnVirtualization = true,
                        CanUserAddRows = false,
                        IsReadOnly = true
                    };
                    Stopwatch layoutTimer = Stopwatch.StartNew();
                    grid.Measure(new System.Windows.Size(960, 540));
                    grid.Arrange(new Rect(0, 0, 960, 540));
                    grid.UpdateLayout();
                    layoutTimer.Stop();
                    Require(grid.EnableRowVirtualization && grid.EnableColumnVirtualization,
                        "large package inventory DataGrid retains row and column virtualization");

                    service.CancelNextRequest = true;
                    Task cancelledLoad = viewModel.RefreshCommand.ExecuteAsync(null);
                    await service.CancellableRequestStarted.Task;
                    profiles.RaiseChanged();
                    await cancelledLoad;
                    Require(!viewModel.IsLoading && !viewModel.HasLoadedPackages,
                        "profile switch cancels the active read and restores the loading control");

                    service.PauseNextRequest = true;
                    Task staleLoad = viewModel.RefreshCommand.ExecuteAsync(null);
                    await service.PausedRequestStarted.Task;
                    profiles.RaiseChanged();
                    service.ReleasePausedRequest.TrySetResult(snapshot);
                    await staleLoad;
                    Require(!viewModel.HasLoadedPackages && viewModel.Packages.Count == 0,
                        "profile switching clears inventory and rejects a delayed previous-profile response");

                    timer.Stop();
                    Require(timerState.LoadingGuardObserved && timerState.Beats >= 2 && timerState.MaximumGapMs < 250,
                        $"dispatcher remains responsive through retrieval/publication (beats={timerState.Beats}, max gap={timerState.MaximumGapMs:F1} ms)");
                    Console.WriteLine($"Package performance (10,000 records): parse/model/sort {parseTimer.Elapsed.TotalMilliseconds:F1} ms; legacy UI adds {legacyTimer.Elapsed.TotalMilliseconds:F1} ms / {legacyNotifications:N0} events; bulk UI publish {bulkTimer.Elapsed.TotalMilliseconds:F1} ms / {bulkNotifications} event; production response-to-publication {responseToPublicationMs:F1} ms; search/filter {filterTimer.Elapsed.TotalMilliseconds:F1} ms; virtualized DataGrid measure/layout {layoutTimer.Elapsed.TotalMilliseconds:F1} ms; dispatcher max gap {timerState.MaximumGapMs:F1} ms.");
                }

                Task fixtureTask = RunViewModelFixturesAsync();
                var frame = new DispatcherFrame();
                _ = fixtureTask.ContinueWith(_ => dispatcher.BeginInvoke(() => frame.Continue = false), TaskScheduler.Default);
                Dispatcher.PushFrame(frame);
                fixtureTask.GetAwaiter().GetResult();
            }
            catch (Exception exception)
            {
                failure = exception;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
            throw new InvalidOperationException("WPF package performance fixture failed.", failure);
    }

    private sealed class PackageDispatcherMetrics
    {
        public long LastTick;
        public int Beats;
        public double MaximumGapMs;
        public bool LoadingGuardObserved;
    }

    private sealed class PackageFixtureService(PluginInventorySnapshot snapshot) : IPluginPackageService
    {
        private int _requestCount;
        private int _pauseNextRequest;
        private int _cancelNextRequest;
        public int RequestCount => Volatile.Read(ref _requestCount);
        public long LastResponseTimestamp;
        public TaskCompletionSource FirstRequestStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource CancellableRequestStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource PausedRequestStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<PluginInventorySnapshot> ReleasePausedRequest { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool PauseNextRequest { set => Interlocked.Exchange(ref _pauseNextRequest, value ? 1 : 0); }
        public bool CancelNextRequest { set => Interlocked.Exchange(ref _cancelNextRequest, value ? 1 : 0); }

        public async Task<PluginInventorySnapshot> LoadAsync(CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _requestCount);
            FirstRequestStarted.TrySetResult();
            if (Interlocked.Exchange(ref _pauseNextRequest, 0) == 1)
            {
                PausedRequestStarted.TrySetResult();
                PluginInventorySnapshot late = await ReleasePausedRequest.Task;
                LastResponseTimestamp = Stopwatch.GetTimestamp();
                return late;
            }

            if (Interlocked.Exchange(ref _cancelNextRequest, 0) == 1)
            {
                CancellableRequestStarted.TrySetResult();
                await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
            }

            await Task.Delay(45, cancellationToken).ConfigureAwait(false);
            LastResponseTimestamp = Stopwatch.GetTimestamp();
            return snapshot;
        }
    }

    private sealed class PackageFixtureMutation : IPluginPackageMutationService
    {
        public Task ExecuteAsync(string operation, string packageName, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class PackageFixtureProfiles : IRouterProfileService
    {
        public event EventHandler? ActiveProfileChanged;
        public IReadOnlyList<RouterProfile> GetProfiles() => Array.Empty<RouterProfile>();
        public RouterProfile? GetActiveProfile() => null;
        public RouterProfile SaveProfile(RouterProfile profile) => profile;
        public bool RemoveInactiveProfile(string profileId) => false;
        public bool SetActiveProfile(string profileId) => false;
        public void RaiseChanged() => ActiveProfileChanged?.Invoke(this, EventArgs.Empty);
    }
}
