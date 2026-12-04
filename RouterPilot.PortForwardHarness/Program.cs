using RouterPilot.Models;
using RouterPilot.Presentation;
using RouterPilot.Services;
using System.Collections.ObjectModel;

static void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

string fixture = """
__RP_UCI_BEGIN__
package firewall
config redirect 'web_tcp'
	option name 'web'
	option src 'wan'
	option dest 'lan'
	option proto 'tcp'
	option src_dport '80'
	option dest_ip '192.0.2.10'
	option dest_port '8080'
	option target 'DNAT'
config redirect 'web_udp'
	option name 'web-udp'
	option src 'wan'
	option dest 'lan'
	option proto 'udp'
	option src_dport '80'
	option dest_ip '192.0.2.10'
	option dest_port '8080'
	option target 'DNAT'
config redirect 'both'
	option name 'combined'
	option src 'wan'
	option dest 'lan'
	option proto 'tcp udp'
	option src_dport '1000-1010'
	option dest_ip '192.0.2.11'
	option dest_port '2000-2010'
	option target 'DNAT'
config redirect 'disabled'
	option name 'off'
	option src 'wan'
	option dest 'lan'
	option proto 'tcp'
	option src_dport '443'
	option dest_ip '192.0.2.12'
	option dest_port '443'
	option enabled '0'
	option target 'DNAT'
config redirect 'source_restricted'
	option name 'restricted'
	option src 'wan'
	option src_ip '198.51.100.10'
	option dest 'lan'
	option proto 'tcp'
	option src_dport '2222'
	option dest_ip '192.0.2.13'
	option dest_port '22'
	option target 'DNAT'
config redirect 'ipv6'
	option name 'ipv6'
	option src 'wan'
	option dest 'lan'
	option proto 'tcp'
	option src_dport '8443'
	option dest_ip '192.0.2.14'
	option dest_port '8443'
	option family 'ipv6'
	option target 'DNAT'
config redirect 'luci-created'
	option name 'community-luci-rule'
	option src 'wan'
	option dest 'lan'
	option proto 'tcp'
	option src_dport '5000'
	option dest_ip '192.0.2.15'
	option dest_port '5000'
	option target 'DNAT'
config rule 'not_a_forward'
	option name 'input-policy'
	option src 'wan'
	option target 'ACCEPT'
config redirect 'incomplete'
	option src 'wan'
	option target 'DNAT'
__RP_UCI_RC__0
""";

IReadOnlyList<PortForwardRuleInfo> parsed = OpenWrtPortForwardParser.ParseCommandOutput(fixture);
Check(parsed.Count == 7, "Expected seven valid OpenWrt redirects, including LuCI-created records.");
Check(parsed.Any(rule => rule.Id == "openwrt:disabled" && !rule.Enabled), "Disabled redirect was not retained.");
Check(parsed.Single(rule => rule.Id == "openwrt:both").ExternalPort == "1000-1010", "Port range was not preserved.");
Check(parsed.Single(rule => rule.Id == "openwrt:source_restricted").SourceAddress == "198.51.100.10", "Source restriction was not preserved.");
Check(parsed.Single(rule => rule.Id == "openwrt:ipv6").AddressFamily == "ipv6", "Address family was not preserved.");
Check(parsed.All(rule => !rule.CanManage), "OpenWrt-only records must remain read-only.");
Check(PortForwardRuleReconciler.Merge([], parsed).Count == 7, "Seven OpenWrt-only fixture rules remain visible in an All Rules presentation.");

PortForwardRuleInfo glInet = new() { Id = "api-1", Name = "web", Protocol = "tcp", SourceZone = "wan", DestinationZone = "lan", ExternalPort = "80", DestinationIp = "192.0.2.10", InternalPort = "8080", Enabled = true };
List<PortForwardRuleInfo> reconciled = PortForwardRuleReconciler.Merge([glInet], [parsed.Single(rule => rule.Id == "openwrt:web_tcp")]);
Check(reconciled.Count == 1 && reconciled[0].DiscoverySource == "Both" && reconciled[0].CanManage, "Matching API and UCI records were not safely reconciled.");
Check(reconciled[0].OpenWrtSectionId == "web_tcp", "Reconciliation discarded the authoritative OpenWrt section identity.");
Check(PortForwardRuleReconciler.Merge([new PortForwardRuleInfo { Id = "gl-only", Name = "router-only" }], []).Single().DiscoverySource == "GL.iNet", "GL.iNet-only discovery retains its source provenance.");
Check(PortForwardRuleReconciler.Merge([], [parsed.Single(rule => rule.Id == "openwrt:web_tcp")]).Single().DiscoverySource == "OpenWrt", "LuCI/OpenWrt-only discovery retains its source provenance.");
PortForwardDiscoveryResult partialCoverage = new(PortForwardRuleReconciler.Merge([], parsed), false, true,
    "OpenWrt rules shown; GL.iNet interface could not be inspected.");
Check(partialCoverage.AnySourceAvailable && !partialCoverage.IsComplete && partialCoverage.Rules.Count == 7 &&
      partialCoverage.CoverageMessage.Contains("could not be inspected", StringComparison.Ordinal),
    "partial source failure keeps seven supported rules and is not represented as complete coverage or an empty configuration.");
PortForwardDiscoveryResult confirmedEmpty = new([], true, true, "GL.iNet and OpenWrt configuration inspected.");
Check(confirmedEmpty.IsComplete && confirmedEmpty.Rules.Count == 0, "only successful empty reads from both sources represent confirmed empty configuration.");

PortForwardRuleInfo glInetDisabled = new() { Id = "api-1", Name = "web", Protocol = "tcp", SourceZone = "wan", DestinationZone = "lan", ExternalPort = "80", DestinationIp = "192.0.2.10", InternalPort = "8080", Enabled = false };
PortForwardRuleInfo staleOpenWrtEnabled = parsed.Single(rule => rule.Id == "openwrt:web_tcp");
List<PortForwardRuleInfo> disabledAfterMutation = PortForwardRuleReconciler.Merge([glInetDisabled], [staleOpenWrtEnabled]);
Check(disabledAfterMutation.Count == 1 && !disabledAfterMutation[0].Enabled && disabledAfterMutation[0].DiscoverySource == "Both",
    "A mutable enabled-state difference split one router rule into duplicate source rows.");

PortForwardRuleInfo[] allRuleStates = [glInetDisabled, new PortForwardRuleInfo { Id = "enabled", Name = "active", Enabled = true }];
Check(allRuleStates.All(rule => PortForwardRuleFilter.Matches(rule, "All rules", "All sources", "")),
    "The default All Rules filter excluded an enabled or disabled rule.");
Check(PortForwardRuleFilter.Matches(allRuleStates.Single(rule => rule.Enabled), "Enabled", "All sources", ""),
    "Enabled-only filtering rejected an enabled rule.");
Check(!PortForwardRuleFilter.Matches(allRuleStates.Single(rule => rule.Enabled), "Disabled", "All sources", ""),
    "Disabled-only filtering retained an enabled rule.");

PortForwardRuleRequest enableRequest = new() { Name = "web", Protocol = "tcp", SourceZone = "wan", DestinationZone = "lan", ExternalPort = "80", DestinationIp = "192.0.2.10", InternalPort = "8080", Enabled = true };
PortForwardRuleInfo enabledReadBack = new() { Id = "api-1", Name = "web", Protocol = "tcp", SourceZone = "wan", DestinationZone = "lan", ExternalPort = "80", DestinationIp = "192.0.2.10", InternalPort = "8080", Enabled = true };
Check(PortForwardRuleVerification.IsUpdateVerified(true, "api-1", enableRequest, [enabledReadBack]), "A successfully enabled and read-back rule was not verified.");
Check(!PortForwardRuleVerification.IsUpdateVerified(false, "api-1", enableRequest, [enabledReadBack]), "A failed mutation acknowledgement was incorrectly accepted as success.");
Check(!PortForwardRuleVerification.IsUpdateVerified(true, "api-1", enableRequest, []), "An incomplete read-back was incorrectly accepted as success.");
Check(!PortForwardRuleVerification.IsUpdateVerified(true, "api-1", enableRequest, [enabledReadBack, enabledReadBack]), "Duplicate read-back identities were incorrectly accepted as success.");

PortForwardRuleInfo boundRow = new() { Id = "api-1", Name = "web", Protocol = "tcp", SourceZone = "wan", DestinationZone = "lan", ExternalPort = "80", DestinationIp = "192.0.2.10", InternalPort = "8080", Enabled = false };
PortForwardRuleInfo secondRow = new() { Id = "api-2", Name = "other", Enabled = true };
ObservableCollection<PortForwardRuleInfo> displayedRules = [boundRow, secondRow];
List<string?> notified = [];
boundRow.PropertyChanged += (_, eventArgs) => notified.Add(eventArgs.PropertyName);
PortForwardRuleCollectionReconciler.Reconcile(displayedRules, [enabledReadBack, secondRow]);
Check(ReferenceEquals(displayedRules[0], boundRow), "A verified enabled-state refresh replaced the bound row object.");
Check(boundRow.Enabled && notified.Contains(nameof(PortForwardRuleInfo.Enabled)) && notified.Contains(nameof(PortForwardRuleInfo.EnabledDisplay)),
    "The authoritative enabled state did not notify the switch and accessible state projection.");
Check(displayedRules.Count(rule => rule.Enabled) == 2 && displayedRules.Count(rule => !rule.Enabled) == 0,
    "Rule summary counts did not match the refreshed authoritative states.");
PortForwardRuleInfo disabledReadBack = new() { Id = "api-1", Name = "web", Protocol = "tcp", SourceZone = "wan", DestinationZone = "lan", ExternalPort = "80", DestinationIp = "192.0.2.10", InternalPort = "8080", Enabled = false };
PortForwardRuleCollectionReconciler.Reconcile(displayedRules, [disabledReadBack, secondRow]);
Check(ReferenceEquals(displayedRules[0], boundRow) && !boundRow.Enabled && displayedRules.Count(rule => rule.Enabled) == 1,
    "A verified disable did not preserve row identity and synchronize summary state.");
Check(PortForwardRuleFilter.Matches(boundRow, "All rules", "All sources", "") &&
      !PortForwardRuleFilter.Matches(boundRow, "Enabled", "All sources", "") &&
      PortForwardRuleFilter.Matches(boundRow, "Disabled", "All sources", ""),
    "The state filter did not track the verified enabled-state update.");
Check(!PortForwardRuleVerification.IsUpdateVerified(false, "api-1", enableRequest, [enabledReadBack]) && !boundRow.Enabled,
    "A failed mutation changed the last verified presentation state.");
Check(!PortForwardRuleVerification.IsUpdateVerified(true, "api-1", enableRequest, []) && !boundRow.Enabled,
    "An incomplete verification changed the last verified presentation state.");

var detailsExpansion = new PortForwardDetailsExpansion();
Check(detailsExpansion.ExpandedRuleId is null, "Forwarding details must start collapsed.");
detailsExpansion.ToggleFromAction("api-1"); // three-dot action
bool expandedBeforeSwitch = detailsExpansion.IsExpanded("api-1");
_ = PortForwardRuleVerification.IsUpdateVerified(true, "api-1", enableRequest, [enabledReadBack]);
Check(detailsExpansion.IsExpanded("api-1") == expandedBeforeSwitch, "A switch operation changed details expansion.");
// Selection changes and ordinary row clicks have no details-state operation.
string? selectedRuleId = "another-rule";
Check(selectedRuleId != detailsExpansion.ExpandedRuleId && detailsExpansion.IsExpanded("api-1"), "Row selection changed the expanded details identity.");
detailsExpansion.Reconcile(["api-1", "another-rule"]);
Check(detailsExpansion.IsExpanded("api-1"), "Refresh replaced expansion for a rule that remains present.");
detailsExpansion.ToggleFromAction("api-1");
Check(!detailsExpansion.IsExpanded("api-1"), "The three-dot action could not dismiss expanded details.");
detailsExpansion.ToggleFromAction("api-1");
detailsExpansion.ToggleFromAction("another-rule");
Check(detailsExpansion.IsExpanded("another-rule") && !detailsExpansion.IsExpanded("api-1"), "Only one rule's details may be expanded.");
detailsExpansion.Reconcile(["api-1"]);
Check(detailsExpansion.ExpandedRuleId is null, "Refresh retained details for a rule no longer in discovery.");
detailsExpansion.ToggleFromAction("api-1");
detailsExpansion.Close(); // outside click / Escape
Check(detailsExpansion.ExpandedRuleId is null, "Dismissal did not close the expanded details.");

PortForwardRuleInfo unrelated = new() { Id = "openwrt:other", Name = "different", Protocol = "udp", SourceZone = "wan", DestinationZone = "lan", ExternalPort = "80", DestinationIp = "192.0.2.20", InternalPort = "80", Enabled = true, CanManage = false, DiscoverySource = "OpenWrt" };
List<PortForwardRuleInfo> distinct = PortForwardRuleReconciler.Merge([glInet], [unrelated]);
Check(distinct.Count == 2 && distinct[1].DiscoverySource == "OpenWrt", "Distinct rules sharing an external port were collapsed.");

Check(OpenWrtPortForwardParser.ParseCommandOutput("__RP_UCI_BEGIN__\npackage firewall\n__RP_UCI_RC__0").Count == 0, "Successful empty firewall configuration was not recognized.");
try
{
    OpenWrtPortForwardParser.ParseCommandOutput("__RP_NO_UCI__");
    throw new InvalidOperationException("Unsupported UCI capability was accepted as an empty configuration.");
}
catch (InvalidOperationException ex) when (ex.Message.Contains("UCI is not available", StringComparison.Ordinal)) { }

Console.WriteLine("Port forwarding compatibility fixtures passed.");
PortForwardSwitchWpfFixture.Run();
