using RouterPilot.Models;

namespace RouterPilot.Presentation;

/// <summary>Pure presentation projection. It deliberately owns no I/O, timers or scheduling.</summary>
public static class NetworkHealthViewProjection
{
    /// <summary>Returns the shared actionable checks used by Overview's Attention list.</summary>
    public static IReadOnlyList<NetworkHealthViewCheck> CreateAttentionChecks(NetworkHealthViewSnapshot snapshot) =>
        snapshot.Checks.Where(check => check.AffectsOverall && IsActionable(check)).ToArray();

    /// <summary>Projects accepted core rows for the compact at-a-glance summary.</summary>
    public static IReadOnlyList<NetworkHealthCoreCondition> CreateCoreConditions(NetworkHealthViewSnapshot snapshot)
    {
        List<NetworkHealthCoreCondition> conditions = [];
        AddCondition("Router", "Router");
        AddCondition("Internet", "Internet / WAN");

        NetworkHealthViewCheck? adGuard = snapshot.Checks.FirstOrDefault(check => check.Title == "DNS / AdGuard");
        if (adGuard is { AffectsOverall: true })
            conditions.Add(new("AdGuard", adGuard.Status, adGuard.Severity));

        return conditions;

        void AddCondition(string title, string acceptedRowTitle)
        {
            NetworkHealthViewCheck? check = snapshot.Checks.FirstOrDefault(candidate => candidate.Title == acceptedRowTitle);
            if (check is not null)
                conditions.Add(new(title, check.Status, check.Severity));
        }
    }

    public static NetworkHealthViewSnapshot Create(NetworkHealthViewInput input)
    {
        if (input.RouterFreshness == DataFreshnessState.Loading)
            return new("Initializing", RouterPilotStatus.Pending, "Waiting for the existing router refresh.", []);

        var checks = new List<NetworkHealthViewCheck>
        {
            Router(input), Wan(input), AdGuard(input), Vpn(input), Wifi(input), Dhcp(input), Resources(input), Firmware(input), DataStatistics(input)
        };

        if (checks.Any(check => check.AffectsOverall && check.Status == "Loading") ||
            checks.Any(check => check.Title == "DNS / AdGuard" && check.Status == "Checking"))
            return new("Initializing", RouterPilotStatus.Pending, "Waiting for required health data.", checks);

        bool routerUnavailable = checks[0].Status is "Unavailable" or "Stale";
        bool attention = checks.Any(check => check.AffectsOverall && check.Severity is RouterPilotStatus.Error or RouterPilotStatus.Pending or RouterPilotStatus.Disabled or RouterPilotStatus.NotAvailable);
        return routerUnavailable
            ? new("Unavailable", RouterPilotStatus.Error, "Router status is unavailable or stale.", checks)
            : attention
                ? new("Attention needed", RouterPilotStatus.Pending, "One or more reported checks need attention.", checks)
                : new("Healthy", RouterPilotStatus.Active, "All currently reported required checks are healthy.", checks);
    }

    private static NetworkHealthViewCheck Router(NetworkHealthViewInput x) => x.RouterFreshness switch
    {
        DataFreshnessState.Stale => Check("Router", "Stale", "Last successful refresh: " + x.RouterLastSuccess, RouterPilotStatus.Pending, "overview"),
        DataFreshnessState.Unavailable => Check("Router", "Unavailable", "Router session is unavailable.", RouterPilotStatus.Error, "overview"),
        _ when x.RouterConnected => Check("Router", "Connected", "Last successful refresh: " + x.RouterLastSuccess, RouterPilotStatus.Connected, "overview"),
        _ => Check("Router", "Unavailable", "Router session is unavailable.", RouterPilotStatus.Error, "overview")
    };

    private static NetworkHealthViewCheck Wan(NetworkHealthViewInput x) => x.InternetFreshness switch
    {
        DataFreshnessState.Loading => Check("Internet / WAN", "Loading", "Waiting for WAN data.", RouterPilotStatus.Pending, "network"),
        DataFreshnessState.Stale => Check("Internet / WAN", "Stale", Detail(x.WanIp, x.Gateway, x.ExternalDns), RouterPilotStatus.Pending, "network"),
        DataFreshnessState.Unavailable => Check("Internet / WAN", "Unavailable", "WAN data is unavailable.", RouterPilotStatus.Error, "network"),
        _ when x.InternetConnected => Check("Internet / WAN", "Connected", Detail(x.WanIp, x.Gateway, x.ExternalDns), RouterPilotStatus.Connected, "network"),
        _ => Check("Internet / WAN", "Disconnected", Detail(x.WanIp, x.Gateway, x.ExternalDns), RouterPilotStatus.Error, "network")
    };

    private static NetworkHealthViewCheck AdGuard(NetworkHealthViewInput x)
    {
        if (!x.IncludeAdGuardHomeInRouterHealth)
        {
            return x.AdGuardFreshness == DataFreshnessState.Loading
                ? Check("DNS / AdGuard", "Checking", "AdGuard Home is optional and is excluded from the overall health score.", RouterPilotStatus.Pending, "protection", false)
                : Check("DNS / AdGuard", "Not in use", "AdGuard Home is optional and is not included in the overall health score.", RouterPilotStatus.NotAvailable, "protection", false);
        }

        if (x.AdGuardFreshness == DataFreshnessState.Loading) return Check("DNS / AdGuard", "Loading", "Waiting for AdGuard status.", RouterPilotStatus.Pending, "protection");
        if (x.AdGuardFreshness == DataFreshnessState.Stale) return Check("DNS / AdGuard", "Stale", "AdGuard status has not refreshed.", RouterPilotStatus.Pending, "protection");
        if (x.AdGuardAvailability == AdGuardAvailabilityState.NotConfigured)
            return Check("DNS / AdGuard", "Not configured", "AdGuard Home is not configured for Router Health.", RouterPilotStatus.Error, "protection");
        if (x.AdGuardAvailability == AdGuardAvailabilityState.AuthenticationFailed)
            return Check("DNS / AdGuard", "Authentication failed", "RouterPilot could not authenticate with AdGuard Home.", RouterPilotStatus.Error, "protection");
        if (x.AdGuardAvailability != AdGuardAvailabilityState.Available) return Check("DNS / AdGuard", "Unavailable", "AdGuard Home is configured for Router Health but is currently unavailable.", RouterPilotStatus.Error, "protection");
        if (!x.AdGuardProtectionKnown) return Check("DNS / AdGuard", "Protection state unavailable", "AdGuard Home is running; protection state is not yet available.", RouterPilotStatus.Pending, "protection");
        string state = x.AdGuardPaused ? "Paused" : x.AdGuardProtected ? "Protected" : "Disabled";
        RouterPilotStatus severity = x.AdGuardPaused ? RouterPilotStatus.Pending : x.AdGuardProtected ? RouterPilotStatus.Active : RouterPilotStatus.Disabled;
        return Check("DNS / AdGuard", state, "AdGuard: Running · Filtering: " + state, severity, "protection");
    }

    private static NetworkHealthViewCheck Vpn(NetworkHealthViewInput x)
    {
        if (x.VpnFreshness == DataFreshnessState.Stale) return Check("VPN", "Stale", "VPN status has not refreshed.", RouterPilotStatus.Pending, "vpn");
        if (!x.VpnAvailable) return Check("VPN", "Unavailable", "VPN client backend is unavailable.", RouterPilotStatus.NotAvailable, "vpn", false);
        if (!x.VpnConfigured) return Check("VPN", "Not configured", "No VPN tunnel is configured.", RouterPilotStatus.NotAvailable, "vpn", false);
        if (IsExplicitVpnFailure(x.VpnState))
            return Check("VPN", "Error", string.IsNullOrWhiteSpace(x.VpnDetail) ? x.VpnState : x.VpnDetail, RouterPilotStatus.Error, "vpn");
        bool disconnected = x.VpnState == "Disconnected";
        return Check("VPN", x.VpnState, string.IsNullOrWhiteSpace(x.VpnDetail) ? "VPN tunnel status." : x.VpnDetail,
            x.VpnState == "Connected" ? RouterPilotStatus.Connected : x.VpnState is "Connecting" or "Disconnecting" or "Transitioning" ? RouterPilotStatus.Pending : disconnected ? RouterPilotStatus.Disabled : RouterPilotStatus.NotAvailable, "vpn", false);
    }

    private static bool IsExplicitVpnFailure(string state) =>
        state.Contains("fail", StringComparison.OrdinalIgnoreCase) ||
        state.Contains("error", StringComparison.OrdinalIgnoreCase) ||
        state.Contains("authentication", StringComparison.OrdinalIgnoreCase) ||
        state.Contains("needs attention", StringComparison.OrdinalIgnoreCase) ||
        state.Contains("connection did not complete", StringComparison.OrdinalIgnoreCase);

    private static bool IsActionable(NetworkHealthViewCheck check) =>
        check.Severity is RouterPilotStatus.Error or RouterPilotStatus.Pending or RouterPilotStatus.Disabled &&
        check.Status is not ("Loading" or "Checking" or "Initializing" or "Not configured" or "Not in use" or "Not loaded" or "Unsupported" or "Unknown");

    private static NetworkHealthViewCheck Wifi(NetworkHealthViewInput x) => x.WifiFreshness switch
    {
        DataFreshnessState.Loading => Check("Wi-Fi", "Loading", "Waiting for current wireless activity.", RouterPilotStatus.Pending, "wifi"),
        DataFreshnessState.Stale => Check("Wi-Fi", "Stale", "Wireless operational state has not refreshed.", RouterPilotStatus.Pending, "wifi"),
        DataFreshnessState.Unavailable => Check("Wi-Fi", "Unavailable", "Wireless operational state is unavailable.", RouterPilotStatus.NotAvailable, "wifi"),
        _ when x.WifiRadios == 0 => Check("Wi-Fi", "Unknown", "Wireless operation has not been observed.", RouterPilotStatus.NotAvailable, "wifi", false),
        _ when x.WifiActiveRadios == 0 && x.WifiDisabledRadios == x.WifiRadios => Check("Wi-Fi", "Disabled", "No wireless networks are operational; configured networks are disabled.", RouterPilotStatus.Disabled, "wifi", false),
        _ when x.WifiActiveRadios == 0 => Check("Wi-Fi", "Unknown", "Configured networks exist, but operational state is not confirmed.", RouterPilotStatus.NotAvailable, "wifi", false),
        _ when x.WifiUnknownRadios > 0 => Check("Wi-Fi", "Partial", $"{x.WifiActiveRadios:N0} active networks | {x.WifiClients:N0} connected clients; some network states are unknown.", RouterPilotStatus.Pending, "wifi"),
        _ => Check("Wi-Fi", "Connected", $"{x.WifiActiveRadios:N0} active networks | {x.WifiClients:N0} connected clients.", RouterPilotStatus.Active, "wifi")
    };

    private static NetworkHealthViewCheck Dhcp(NetworkHealthViewInput x) => x.DhcpFreshness switch
    {
        DataFreshnessState.Loading => Check("DHCP", "Loading", "Waiting for DHCP lease data.", RouterPilotStatus.Pending, "dhcp"),
        DataFreshnessState.Stale => Check("DHCP", "Stale", "DHCP lease data has not refreshed.", RouterPilotStatus.Pending, "dhcp"),
        DataFreshnessState.Unavailable => Check("DHCP", "Unavailable", "DHCP data is unavailable.", RouterPilotStatus.NotAvailable, "dhcp"),
        _ when !x.DhcpLoaded => Check("DHCP", "Loading", "Waiting for DHCP lease data.", RouterPilotStatus.Pending, "dhcp"),
        _ => Check("DHCP", "Available", $"Leases: {x.DhcpLeases} · Reservations: {x.DhcpReservations}", RouterPilotStatus.Active, "dhcp")
    };

    private static NetworkHealthViewCheck Resources(NetworkHealthViewInput x)
    {
        string[] values = [x.Cpu, x.Temperature, x.Memory, x.Storage, x.Uptime, x.Load];
        int available = values.Count(IsKnown);
        if (x.RouterFreshness == DataFreshnessState.Loading)
            return Check("Router resources", "Loading", "Waiting for router resource information.", RouterPilotStatus.Pending, "analytics");
        if (x.RouterFreshness == DataFreshnessState.Stale)
            return Check("Router resources", "Stale", "Router resource information has not refreshed.", RouterPilotStatus.Pending, "analytics");
        if (available == 0)
            return Check("Router resources", "Unavailable", "Router resource information is unavailable.", RouterPilotStatus.NotAvailable, "analytics");
        return available == values.Length
            ? Check("Router resources", "Available", Detail(values), RouterPilotStatus.Active, "analytics", false)
            : Check("Router resources", "Partial", Detail(values) + $"; {values.Length - available} value(s) unavailable", RouterPilotStatus.Pending, "analytics");
    }
    private static NetworkHealthViewCheck Firmware(NetworkHealthViewInput x) => x.FirmwareStatus switch
    {
        FirmwareUpdateCheckStatus.UpdateAvailable => Check("Firmware", "Update available", Known(x.RouterFirmwareVersion), RouterPilotStatus.Pending, "router-firmware"),
        FirmwareUpdateCheckStatus.UpToDate => Check("Firmware", "Up to date", Known(x.RouterFirmwareVersion), RouterPilotStatus.Active, "router-firmware"),
        FirmwareUpdateCheckStatus.Pending => Check("Firmware", "Checking", Known(x.RouterFirmwareVersion), RouterPilotStatus.Pending, "router-firmware", false),
        FirmwareUpdateCheckStatus.Error => Check("Firmware", "Error", Known(x.RouterFirmwareVersion), RouterPilotStatus.Error, "router-firmware", false),
        _ => Check("Firmware", "Unavailable", Known(x.RouterFirmwareVersion), RouterPilotStatus.NotAvailable, "router-firmware", false)
    };
    private static NetworkHealthViewCheck DataStatistics(NetworkHealthViewInput x)
    {
        if (!x.DataStatisticsLoaded)
            return Check("Data Statistics", "Not loaded", "Open Analytics to load its existing Data Statistics state.", RouterPilotStatus.NotAvailable, "analytics", false);

        DataStatisticsCapabilityReadFact? fact = x.DataStatisticsCapabilityFact;
        if (fact?.Support == DataStatisticsCapabilitySupport.Unsupported)
            return Check("Data Statistics", "Unsupported", "This router does not expose the required Data Statistics read interface.", RouterPilotStatus.NotAvailable, "analytics", false);
        if (fact?.ReadAvailability == DataStatisticsReadAvailability.TemporarilyUnavailable)
            return Check("Data Statistics", "Temporarily unavailable", "RouterPilot could not read Data Statistics. Try Refresh again.", RouterPilotStatus.NotAvailable, "analytics", false);

        return fact is { Support: DataStatisticsCapabilitySupport.Supported, OperatingState: DataStatisticsOperatingState.EnabledAndDpiActive,
            ReadAvailability: DataStatisticsReadAvailability.Available }
            ? Check("Data Statistics", "Available", "Application traffic classified by the router's DPI engine.", RouterPilotStatus.Active, "analytics", false)
            : fact is { Support: DataStatisticsCapabilitySupport.Supported, OperatingState: DataStatisticsOperatingState.Disabled,
                ReadAvailability: DataStatisticsReadAvailability.NotReadBecauseDisabled }
                ? Check("Data Statistics", "Disabled", "Data Statistics is disabled on the router.", RouterPilotStatus.Disabled, "analytics", false)
                : fact is { Support: DataStatisticsCapabilitySupport.Supported, OperatingState: DataStatisticsOperatingState.DpiInactive,
                    ReadAvailability: DataStatisticsReadAvailability.NotReadBecauseDpiInactive }
                    ? Check("Data Statistics", "DPI inactive", "The router's DPI engine is not currently active.", RouterPilotStatus.Pending, "analytics", false)
                    : Check("Data Statistics", "Unknown", "Data Statistics capability or current read state has not been established.", RouterPilotStatus.NotAvailable, "analytics", false);
    }

    private static NetworkHealthViewCheck Check(string title, string status, string detail, RouterPilotStatus severity, string target, bool affectsOverall = true) => new(title, status, detail, severity, target, affectsOverall);
    private static string Known(string value) => string.IsNullOrWhiteSpace(value) || value == "-" ? "Current firmware version is unavailable." : "Current version: " + value;
    private static bool IsKnown(string value) => !string.IsNullOrWhiteSpace(value) && value != "-" && value != RouterPilotStatusPresentation.NotAvailable;
    private static string Detail(params string[] parts) => string.Join(" · ", parts.Where(value => !string.IsNullOrWhiteSpace(value) && value != "-").ToArray());
}

public sealed record NetworkHealthViewCheck(string Title, string Status, string Detail, RouterPilotStatus Severity, string NavigationTarget, bool AffectsOverall)
{
    public bool HasNavigationTarget => RouterPilot.Services.NetworkHealthNavigationTarget.IsSupported(NavigationTarget);
}
public sealed record NetworkHealthCoreCondition(string Title, string Status, RouterPilotStatus Severity);
public sealed record NetworkHealthViewSnapshot(string OverallStatus, RouterPilotStatus OverallSeverity, string OverallDetail, IReadOnlyList<NetworkHealthViewCheck> Checks);
public sealed record NetworkHealthViewInput(DataFreshnessState RouterFreshness, DataFreshnessState InternetFreshness, DataFreshnessState AdGuardFreshness, DataFreshnessState VpnFreshness, DataFreshnessState WifiFreshness, DataFreshnessState DhcpFreshness, bool RouterConnected, bool InternetConnected, string RouterLastSuccess, string WanIp, string Gateway, string ExternalDns, AdGuardAvailabilityState AdGuardAvailability, bool IncludeAdGuardHomeInRouterHealth, bool AdGuardProtectionKnown, bool AdGuardProtected, bool AdGuardPaused, bool VpnAvailable, bool VpnConfigured, string VpnState, string VpnDetail, int WifiRadios, int WifiActiveRadios, int WifiDisabledRadios, int WifiUnknownRadios, int WifiClients, bool DhcpLoaded, int DhcpLeases, int DhcpReservations, string Cpu, string Temperature, string Memory, string Storage, string Uptime, string Load, string RouterFirmwareVersion, FirmwareUpdateCheckStatus FirmwareStatus, bool DataStatisticsLoaded, DataStatisticsCapabilityReadFact? DataStatisticsCapabilityFact);
