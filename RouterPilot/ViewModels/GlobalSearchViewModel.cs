using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using RouterPilot.Models;
using RouterPilot.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace RouterPilot.ViewModels
{
    public partial class GlobalSearchViewModel : ObservableObject
    {
        private const int ResultLimit = 12;
        private readonly IRouterManagerProvider _routerManagerProvider;
        private readonly PassLockService _passLock;
        private readonly List<ClientInfo> _clients = new();
        private readonly List<QueryLogEntry> _logs = new();
        private readonly ClientProfileService _clientProfiles = new();
        private DashboardViewModel? _dashboard;

        public ObservableCollection<GlobalSearchResult> Results { get; } = new();

        [ObservableProperty]
        private string searchText = string.Empty;

        [ObservableProperty]
        private string statusMessage =
            "Enter at least two characters to search clients and recent DNS activity.";

        [ObservableProperty]
        private bool isLoading;

        public GlobalSearchViewModel(IRouterManagerProvider routerManagerProvider, PassLockService passLock)
        {
            _routerManagerProvider = routerManagerProvider;
            _passLock = passLock;
            _passLock.Locked += (_, _) => RebuildFromCurrentState();
        }

        public void Attach(DashboardViewModel dashboard)
        {
            _dashboard = dashboard;
            ApplyUnifiedSearch();
        }

        public void RebuildFromCurrentState()
        {
            if (_dashboard is not null) ApplyUnifiedSearch();
        }

        [RelayCommand]
        public async Task RefreshIndexAsync()
        {
            if (_dashboard is not null)
            {
                ApplyUnifiedSearch();
                return;
            }
            if (IsLoading)
            {
                return;
            }

            IsLoading = true;
            StatusMessage = "Refreshing search index...";

            try
            {
                RouterManager routerManager =
                    await _routerManagerProvider.GetRouterManagerAsync();
                List<ClientInfo> clients =
                    await routerManager.GetAdGuardClientsAsync();

                List<QueryLogEntry> logs =
                    await routerManager.GetQueryLogAsync();

                _clients.Clear();
                _clients.AddRange(clients);

                _logs.Clear();
                _logs.AddRange(logs);

                ApplySearch();

                StatusMessage =
                    $"Search index updated: {_clients.Count} clients and " +
                    $"{_logs.Count} recent queries.";
            }
            catch (Exception ex)
            {
                StatusMessage = OperationFailurePolicy.UserMessage(
                    ex,
                    "Global search refresh",
                    "Unable to refresh global search. Check the router connection and try again.");
            }
            finally
            {
                IsLoading = false;
            }
        }

        partial void OnSearchTextChanged(string value)
        {
            if (_dashboard is not null) ApplyUnifiedSearch();
            else ApplySearch();
        }

        private void ApplyUnifiedSearch()
        {
            Results.Clear();
            string search = SearchText.Trim();
            if (search.Length < 2) { StatusMessage = "Enter at least two characters to search RouterPilot."; return; }
            if (_dashboard is null) { StatusMessage = "Search is not ready."; return; }
            string mac = ClientIdentity.NormalizeHexMac(search);
            var candidates = new List<GlobalSearchResult>();
            candidates.AddRange(_dashboard.DhcpLeases.Select(item => Result("Client", Name(item.ClientName, item.Hostname), $"Client • {item.IpAddress}", $"{item.ClientName} {item.Hostname} {item.IpAddress} {ClientIdentity.NormalizeHexMac(item.MacAddress)} {item.DeviceType}", "clients", ClientIdentity.NormalizeHexMac(item.MacAddress), "#3367D6")));
            HashSet<string> currentClientMacs = _dashboard.DhcpLeases.Select(item => ClientIdentity.NormalizeHexMac(item.MacAddress)).Where(value => value.Length == 12).ToHashSet(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, ClientProfile> profiles = _clientProfiles.Load();
            if (_clientProfiles.LastLoadSucceeded)
            {
                candidates.AddRange(profiles.Values.Where(profile => ClientIdentity.NormalizeHexMac(profile.Key).Length == 12 && !currentClientMacs.Contains(ClientIdentity.NormalizeHexMac(profile.Key))).Select(profile =>
                {
                    string macKey = ClientIdentity.NormalizeHexMac(profile.Key);
                    string title = !string.IsNullOrWhiteSpace(profile.Nickname) ? profile.Nickname : !string.IsNullOrWhiteSpace(profile.LastKnownName) ? profile.LastKnownName : macKey;
                    string subtitle = profile.LastSeenUtc == default ? "Known Device" : $"Known Device • Last observed {profile.LastSeenUtc.ToLocalTime():d}";
                    return Result("Known Device", title, subtitle, $"{profile.Nickname} {profile.LastKnownName} {profile.LastKnownIpAddress} {macKey} {profile.Category}", "known-device", macKey, "#3367D6");
                }));
            }
            foreach (PortForwardRuleInfo rule in _dashboard.PortForwardRules)
            {
                string terms = PortForwardTerms(rule);
                GlobalSearchResult candidate = Result("Port Forward", string.IsNullOrWhiteSpace(rule.Name) ? "Port forward" : rule.Name, $"Port Forward • {rule.Protocol.ToUpperInvariant()} • {rule.ExternalPort}", terms, "port-forward", rule.Id, "#B26A00");
                candidates.Add(candidate);
            }
            candidates.AddRange(_dashboard.DhcpReservations.Select(item => Result("DHCP Reservation", Name(item.Hostname), $"DHCP Reservation • {item.IpAddress}", $"{item.Hostname} {item.IpAddress} {ClientIdentity.NormalizeHexMac(item.MacAddress)}", "dhcp", ClientIdentity.NormalizeHexMac(item.MacAddress), "#16803C")));
            candidates.AddRange(_dashboard.WifiNetworks.Select(item => Result("Wi-Fi Network", item.Ssid, $"Wi-Fi Network • {item.Band}", $"{item.Ssid} {item.Band} {item.Interface} {item.GuestClassificationDisplay}", "wifi", $"{item.Radio}:{item.Interface}:{item.Ssid}", "#6A4FB3")));
            candidates.AddRange(Pages.Select(item => Result("Page", item.Title, item.Subtitle, item.Terms, item.Target, item.Target, "#687386")));
            candidates.AddRange(Commands.Select(item => Result("Command", item.Title, item.Subtitle, item.Terms, item.Target, item.Target, "#3367D6")));
            if (!PassLockSearchPolicy.CanExpose(_passLock, PassLockArea.WirelessNetworks))
                candidates.RemoveAll(item => item.Category == "Wi-Fi Network");
            if (!PassLockSearchPolicy.CanExpose(_passLock, PassLockArea.PortForwarding))
                candidates.RemoveAll(item => item.Category == "Port Forward");
            List<GlobalSearchResult> matches = candidates.Where(item => Match(item.SearchTerms, search, mac)).GroupBy(item => item.Category + ":" + item.EntityId, StringComparer.OrdinalIgnoreCase).Select(item => item.First()).OrderByDescending(item => Rank(item, search, mac)).ThenBy(item => item.Title, StringComparer.OrdinalIgnoreCase).ToList();
            foreach (GlobalSearchResult result in matches.Take(ResultLimit)) Results.Add(result);
            StatusMessage = Results.Count == 0 ? "No results." : $"{Results.Count} results found.";
        }

        private static GlobalSearchResult Result(string type, string title, string subtitle, string terms, string target, string id, string colour) => new() { Category = type, Title = title, Subtitle = subtitle, Detail = string.Empty, BadgeText = type, BadgeColour = colour, SearchTerms = terms, NavigationTarget = target, EntityId = id };
        private static bool Match(string terms, string search, string mac) => DeviceSearchMatcher.MatchesFields(search, terms) || terms.Contains(NormalisePortToken(search), StringComparison.OrdinalIgnoreCase) || (mac.Length >= 2 && terms.Contains(mac, StringComparison.OrdinalIgnoreCase));
        private static int Rank(GlobalSearchResult item, string search, string mac) => item.Category == "Port Forward" && item.SearchTerms.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains("port:" + NormalisePortToken(search), StringComparer.OrdinalIgnoreCase) ? 6 : string.Equals(item.Title, search, StringComparison.OrdinalIgnoreCase) ? 5 : item.Title.StartsWith(search, StringComparison.OrdinalIgnoreCase) ? 4 : item.Title.Contains(search, StringComparison.OrdinalIgnoreCase) ? 3 : item.SearchTerms.Contains(mac, StringComparison.OrdinalIgnoreCase) ? 2 : 1;
        private static string Name(params string?[] values) => values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value) && value != "-" && !string.Equals(value, "Unknown device", StringComparison.OrdinalIgnoreCase)) ?? "Device";
        private static string PortForwardTerms(PortForwardRuleInfo rule) => string.Join(' ', new[] { rule.Name, rule.Protocol, rule.DestinationIp }.Concat(PortTokens(rule.ExternalPort)).Concat(PortTokens(rule.InternalPort)));
        private static IEnumerable<string> PortTokens(string? value)
        {
            string full = NormalisePortToken(value);
            if (full.Length == 0) yield break;
            yield return full;
            yield return "port:" + full;
            foreach (string endpoint in full.Split('-', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                yield return endpoint;
                yield return "port:" + endpoint;
            }
        }
        private static string NormalisePortToken(string? value) => (value ?? string.Empty).Trim().Replace('–', '-').Replace('—', '-').Replace(':', '-');
        private static readonly (string Title, string Subtitle, string Terms, string Target)[] Pages = [
            ("Overview", "Page", "overview home dashboard", "overview"),
            ("Traffic Processing", "Network overview", "sqm cake traffic shaping bandwidth shaping dpi traffic processing flow offload flow offloading software offload hardware offload network acceleration hardware acceleration fast path traffic statistics visibility", "network"),
            ("Home Network Report", "Maintenance · Reports", "network report home network report privacy-safe report", "maintenance-reports"),
            ("Clients", "Page", "clients devices", "clients"),
            ("Known Clients", "Clients page", "known clients devices history", "clients"),
            ("Network", "Page", "network internet wan latency gateway dns dhcp dhcpv4 dhcpv6 ipv6 ip6 router advertisement ra guest guest network guest wifi lan lan configuration subnet bridge vlan mtu network map network mode access point repeater drop-in gateway iot", "network"),
            ("Router", "Router page", "router telemetry overview ports ethernet wifi wi-fi wireless multi-wan multiwan failover dns performance temperature thermal storage external storage usb samba smb nas file sharing", "router"),
            ("Wi-Fi", "Router page", "wifi wi-fi wireless guest guest network radio bss", "wifi"),
            ("Multi-WAN", "Router page", "multi-wan multiwan wan failover default route", "router"),
            ("Port Forwarding", "Network page", "port forwarding port forward forwarded ports nat", "port-forward"),
            ("DHCP / LAN", "Network page", "dhcp dhcpv4 dhcpv6 lan subnet bridge vlan", "dhcp"),
            ("IPv6", "Network page", "ipv6 ip6 router advertisement ra prefix delegation", "network"),
            ("Storage & File Sharing", "Router page", "storage external storage usb disk samba smb nas file sharing shares", "router"),
            ("VPN", "VPN page", "vpn openvpn wireguard tailscale tunnel vpn dashboard client server", "vpn"),
            ("Protection", "Page", "dns adguard protection", "protection"),
            ("Data Statistics", "Page", "data statistics traffic bandwidth analytics", "analytics"),
            ("Maintenance", "Page", "maintenance", "maintenance-overview"),
            ("Maintenance Status", "Maintenance · Health", "maintenance health status router services service status processes", "maintenance-health"),
            ("Maintenance Services", "Maintenance · Health", "maintenance services service state running processes", "maintenance-health"),
            ("Configuration Snapshot", "Maintenance · Snapshots", "configuration snapshot router snapshot configuration changes router changes change detection compare router before update after update change journal observable changes known good", "maintenance-snapshots"),
            ("Router Firmware", "Router · Firmware", "firmware upgrade pre upgrade post upgrade upgrade check lifecycle OpenWrt system version", "router-firmware"),
            ("Maintenance History", "Activity & Logs · Maintenance", "router logs logs system log syslog logread events event timeline maintenance history maintenance log", "maintenance-logs"),
            ("Support Toolkit", "Maintenance · Support", "support support toolkit privacy-safe support diagnostics", "maintenance-support"),
            ("About", "Page", "about version information", "about"),
            ("Activity & Logs", "Page", "timeline recent activity router events session history activity log notifications diagnostics developer maintenance history", "timeline"),
            ("Notification History", "Activity & Logs · Notifications", "notification notifications alerts issued history", "activity-notifications"),
            ("Developer Diagnostics", "Activity & Logs · Dev only", "developer log devlog diagnostics trace debug errors", "activity-dev"),
            ("System Event History", "Activity & Logs · Router & System", "system event history router system", "activity-system")
        ];

        // Commands map only to established navigation targets; they do not
        // create router actions or a second navigation backend.
        private static readonly (string Title, string Subtitle, string Terms, string Target)[] Commands = [
            ("Open Overview", "Command", "open overview home dashboard", "overview"),
            ("Open Devices", "Command", "open devices clients", "clients"),
            ("Open DNS & Protection", "Command", "open dns protection adguard", "protection"),
            ("Open Analytics", "Command", "open analytics network activity data statistics", "analytics"),
            ("Open Activity", "Command", "open activity timeline events", "timeline"),
            ("Open Wi-Fi", "Command", "open wifi wireless", "wifi"),
            ("Open VPN", "Command", "open vpn", "vpn"),
            ("Open Maintenance", "Command", "open maintenance", "maintenance-overview"),
            ("Open Settings", "Command", "open settings preferences", "settings"),
            ("Open Network Map", "Command", "open network map topology", "network-map")
        ];

        private void ApplySearch()
        {
            Results.Clear();

            string search =
                SearchText.Trim();

            if (search.Length < 2)
            {
                StatusMessage =
                    "Enter at least two characters to search clients and recent DNS activity.";
                return;
            }

            IEnumerable<GlobalSearchResult> clients =
                _clients
                    .Where(client =>
                        Contains(client.Name, search) ||
                        Contains(client.IpAddress, search) ||
                        Contains(client.MacAddress, search))
                    .Take(25)
                    .Select(client =>
                        new GlobalSearchResult
                        {
                            Category = "Client",
                            Title = client.Name,
                            Subtitle =
                                $"{client.IpAddress} · {client.MacAddress}",
                            Detail =
                                $"{client.TotalQueries:N0} queries · " +
                                $"{client.BlockedQueries:N0} blocked · " +
                                $"{client.BlockRate:F1}% block rate",
                            BadgeText = "Client",
                            BadgeColour = "#3367D6"
                        });

            IEnumerable<GlobalSearchResult> domains =
                _logs
                    .Where(entry =>
                        Contains(entry.Domain, search) ||
                        Contains(entry.Client, search))
                    .GroupBy(
                        entry => entry.Domain,
                        StringComparer.OrdinalIgnoreCase)
                    .Select(group =>
                    {
                        int total = group.Count();
                        int blocked =
                            group.Count(entry => entry.IsBlocked);

                        return new GlobalSearchResult
                        {
                            Category = "Domain",
                            Title = group.Key,
                            Subtitle =
                                $"{total:N0} recent queries · " +
                                $"{blocked:N0} blocked",
                            Detail =
                                string.Join(
                                    ", ",
                                    group
                                        .Select(entry => entry.Client)
                                        .Where(value =>
                                            !string.IsNullOrWhiteSpace(value))
                                        .Distinct(
                                            StringComparer.OrdinalIgnoreCase)
                                        .Take(5)),
                            BadgeText =
                                blocked == total && total > 0
                                    ? "Blocked"
                                    : blocked == 0
                                        ? "Allowed"
                                        : "Mixed",
                            BadgeColour =
                                blocked == total && total > 0
                                    ? "#C62828"
                                    : blocked == 0
                                        ? "#16803C"
                                        : "#B26A00"
                        };
                    })
                    .Take(50);

            foreach (GlobalSearchResult result in
                     clients.Concat(domains)
                            .OrderBy(result => result.Category)
                            .ThenBy(result => result.Title))
            {
                Results.Add(result);
            }

            StatusMessage =
                Results.Count == 0
                    ? "No matching clients or domains found."
                    : $"{Results.Count} results found.";
        }

        private static bool Contains(
            string? value,
            string search)
        {
            return !string.IsNullOrWhiteSpace(value) &&
                   value.Contains(
                       search,
                       StringComparison.OrdinalIgnoreCase);
        }
    }
}
