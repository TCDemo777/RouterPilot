using RouterPilot.Models;

namespace RouterPilot.Services;

public interface IPluginPackageService { Task<PluginInventorySnapshot> LoadAsync(CancellationToken cancellationToken = default); }

public sealed class PluginPackageService : IPluginPackageService
{
    private readonly IRouterManagerProvider _provider;
    private readonly PluginPackageLoadGate _loadGate = new();
    public PluginPackageService(IRouterManagerProvider provider) => _provider = provider;
    public Task<PluginInventorySnapshot> LoadAsync(CancellationToken cancellationToken = default) =>
        _loadGate.RunAsync(LoadCoreAsync, cancellationToken);

    private async Task<PluginInventorySnapshot> LoadCoreAsync(CancellationToken cancellationToken)
    {
        RouterManager manager = await _provider.GetRouterManagerAsync(cancellationToken).ConfigureAwait(false);
        // Vendor builds do not consistently expose opkg-call.  These are
        // read-only capability fallbacks; no index refresh or package action
        // is performed while discovering inventory.
        string installed = await manager.RunReadOnlySshCommandAsync(BuildProbeCommand("installed"), cancellationToken).ConfigureAwait(false);
        string available = await manager.RunReadOnlySshCommandAsync(BuildProbeCommand("available"), cancellationToken).ConfigureAwait(false);
        string upgradable = await manager.RunReadOnlySshCommandAsync(BuildProbeCommand("upgradable"), cancellationToken).ConfigureAwait(false);
        // Parsing, dependency analysis, sorting and model construction are
        // CPU-only work. Keep it off the WPF dispatcher even when a router
        // read happens to complete synchronously from a cached session.
        return await Task.Run(
            () => PluginPackageParser.Merge(installed, available, upgradable),
            cancellationToken).ConfigureAwait(false);
    }

    internal static string BuildProbeCommand(string operation) => operation switch
    {
        "installed" => "if [ -x /usr/libexec/opkg-call ]; then printf '__RP_MANAGER:opkg-call\\n'; /usr/libexec/opkg-call list-installed 2>&1; printf '__RP_EXIT:%s\\n' \"$?\"; elif command -v opkg >/dev/null 2>&1; then printf '__RP_MANAGER:opkg\\n'; opkg status 2>&1; printf '__RP_EXIT:%s\\n' \"$?\"; elif command -v apk >/dev/null 2>&1; then printf '__RP_MANAGER:apk\\n'; apk info -v 2>&1; printf '__RP_EXIT:%s\\n' \"$?\"; else printf '__RP_MANAGER:unsupported\\n'; fi",
        "available" => "if [ -x /usr/libexec/opkg-call ]; then printf '__RP_MANAGER:opkg-call\\n'; /usr/libexec/opkg-call list-available 2>&1; printf '__RP_EXIT:%s\\n' \"$?\"; elif command -v opkg >/dev/null 2>&1; then printf '__RP_MANAGER:opkg\\n'; opkg list 2>&1; printf '__RP_EXIT:%s\\n' \"$?\"; else printf '__RP_MANAGER:unsupported\\n'; fi",
        "upgradable" => "if command -v opkg >/dev/null 2>&1; then printf '__RP_MANAGER:opkg\\n'; opkg list-upgradable 2>&1; printf '__RP_EXIT:%s\\n' \"$?\"; elif command -v apk >/dev/null 2>&1; then printf '__RP_MANAGER:apk\\n'; apk version -l '<' 2>&1; printf '__RP_EXIT:%s\\n' \"$?\"; else printf '__RP_MANAGER:unsupported\\n'; fi",
        _ => throw new ArgumentOutOfRangeException(nameof(operation))
    };
}

/// <summary>Rejects overlapping package inventory requests at the service boundary.</summary>
internal sealed class PluginPackageLoadGate
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<T> RunAsync<T>(Func<CancellationToken, Task<T>> operation, CancellationToken cancellationToken)
    {
        if (!await _gate.WaitAsync(0, cancellationToken).ConfigureAwait(false))
            throw new InvalidOperationException("A package inventory request is already running.");

        try
        {
            return await operation(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }
}

internal static class PluginPackageParser
{
    public static PluginInventorySnapshot Merge(string installedText, string availableText, string upgradableText)
    {
        Dictionary<string, PackageFields> installed = ParseRecords(ProbeOutput(installedText), true), available = ParseRecords(ProbeOutput(availableText), false);
        HashSet<string> updates = ParseUpgradable(ProbeOutput(upgradableText));
        var merged = new Dictionary<string, PackageFields>(StringComparer.OrdinalIgnoreCase);
        foreach ((string name, PackageFields fields) in installed) merged[name] = fields;
        foreach ((string name, PackageFields fields) in available) merged[name] = merged.TryGetValue(name, out PackageFields? old) ? MergeFields(old, fields) : fields;
        HashSet<string> reverseDependencies = BuildReverseDependencies(installed);
        List<PluginPackage> packages = merged.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase).Select(pair => ToModel(pair.Key, pair.Value, updates.Contains(pair.Key), reverseDependencies)).ToList();
        int installedCount = 0;
        int availableCount = 0;
        foreach (PluginPackage package in packages)
        {
            if (package.IsInstalled) installedCount++;
            if (package.IsAvailable) availableCount++;
        }
        PluginInventoryAvailability installedStatus = GetProbeStatus(installedText, installed.Count);
        PluginInventoryAvailability indexStatus = GetProbeStatus(availableText, available.Count);
        bool installedOk = installedStatus == PluginInventoryAvailability.Available;
        bool availableOk = indexStatus == PluginInventoryAvailability.Available;
        // The repository index is independent from the locally installed
        // database.  An offline or unsupported index must not erase a valid
        // installed-package inventory (common on vendor OpenWrt builds).
        PluginInventoryAvailability inventoryStatus = installedOk || availableOk
            ? PluginInventoryAvailability.Available
            : installedStatus == PluginInventoryAvailability.Unknown ? indexStatus : installedStatus;
        bool updatesOk = GetProbeStatus(upgradableText, updates.Count) == PluginInventoryAvailability.Available;
        return new PluginInventorySnapshot(packages, installedCount, availableCount, updatesOk ? updates.Count : null,
            inventoryStatus,
            PluginInventoryFreshness.Unknown,
            installedOk ? null : DescribeProbeFailure(installedStatus, "Installed package information"), availableOk ? null : DescribeProbeFailure(indexStatus, "Package repository index"), updatesOk ? null : "Update information is unavailable.", DateTimeOffset.UtcNow)
        { InstalledStatus = installedStatus, IndexStatus = indexStatus };
    }
    private static PluginInventoryAvailability GetProbeStatus(string text, int parsedCount)
    {
        if (text.Contains("__RP_MANAGER:unsupported", StringComparison.Ordinal)) return PluginInventoryAvailability.Unsupported;
        string? manager = text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault(line => line.StartsWith("__RP_MANAGER:", StringComparison.Ordinal));
        if (manager is null)
            return parsedCount > 0 ? PluginInventoryAvailability.Available : string.IsNullOrWhiteSpace(text) ? PluginInventoryAvailability.Unknown : PluginInventoryAvailability.Failed;
        string? exit = text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault(line => line.StartsWith("__RP_EXIT:", StringComparison.Ordinal));
        if (exit is null || !int.TryParse(exit[10..], out int code) || code != 0)
            return text.Contains("permission denied", StringComparison.OrdinalIgnoreCase) ? PluginInventoryAvailability.PermissionDenied : PluginInventoryAvailability.Unavailable;
        string payload = ProbeOutput(text);
        if (!string.IsNullOrWhiteSpace(payload) && parsedCount == 0)
            return PluginInventoryAvailability.Failed;
        return PluginInventoryAvailability.Available;
    }

    private static string DescribeProbeFailure(PluginInventoryAvailability status, string subject) => status switch
    {
        PluginInventoryAvailability.Unsupported => $"{subject} is not supported by this package manager.",
        PluginInventoryAvailability.PermissionDenied => $"Permission was denied while reading {subject.ToLowerInvariant()}.",
        PluginInventoryAvailability.Unknown => $"{subject} has not been loaded yet.",
        PluginInventoryAvailability.Failed => $"{subject} returned malformed or incomplete output.",
        _ => $"{subject} is currently unavailable."
    };

    private static string ProbeOutput(string text) => string.Join('\n', text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
        .Where(line => !line.StartsWith("__RP_MANAGER:", StringComparison.Ordinal) && !line.StartsWith("__RP_EXIT:", StringComparison.Ordinal)));
    private static Dictionary<string, PackageFields> ParseRecords(string text, bool installed)
    {
        var result = new Dictionary<string, PackageFields>(StringComparer.OrdinalIgnoreCase); PackageFields current = new() { Installed = installed, Available = !installed };
        void Commit() { if (!string.IsNullOrWhiteSpace(current.Name)) result[current.Name] = current; current = new PackageFields { Installed = installed, Available = !installed }; }
        foreach (string raw in text.Split(new[] { '\r', '\n' }, StringSplitOptions.None))
        { string line = raw.Trim(); if (line.Length == 0) { Commit(); continue; } int colon = line.IndexOf(':'); if (colon <= 0) continue; string key = line[..colon].Trim().ToLowerInvariant(), value = line[(colon + 1)..].Trim(); if (key is "package" or "name") { if (!string.IsNullOrWhiteSpace(current.Name) && !string.Equals(current.Name, value, StringComparison.OrdinalIgnoreCase)) Commit(); current = current with { Name = value }; } else if (key is "version" or "installed-version") current = current with { Version = value }; else if (key is "architecture" or "arch") current = current with { Architecture = value }; else if (key is "status") current = current with { Status = value }; else if (key is "depends" or "dependencies") current = current with { Dependencies = value }; else if (key is "installed-time" or "installed time") current = current with { InstalledTime = value }; else if (key is "description" or "desc") current = current with { Description = value }; }
        Commit();
        // apk info -v emits one package per line.  It intentionally has no
        // repository metadata, but remains an authoritative installed list.
        if (result.Count == 0 && installed)
            foreach (string line in text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string value = line.Trim();
                int split = value.LastIndexOf('-');
                if (split <= 0 || split == value.Length - 1 || value.Any(char.IsWhiteSpace)) continue;
                result[value[..split]] = new PackageFields(Name: value[..split], Version: value[(split + 1)..], Installed: true);
            }
        return result;
    }
    private static HashSet<string> ParseUpgradable(string text) => new(text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Where(line => line.Contains(" - ", StringComparison.Ordinal) && !line.StartsWith("Collected errors", StringComparison.OrdinalIgnoreCase)).Select(line => line.Split(" - ", 2)[0].Trim()), StringComparer.OrdinalIgnoreCase);
    private static PackageFields MergeFields(PackageFields a, PackageFields b) => a with { Available = true, AvailableVersion = b.Version, Architecture = string.IsNullOrWhiteSpace(a.Architecture) ? b.Architecture : a.Architecture, Status = string.IsNullOrWhiteSpace(a.Status) ? b.Status : a.Status, Dependencies = string.IsNullOrWhiteSpace(a.Dependencies) ? b.Dependencies : a.Dependencies, Description = string.IsNullOrWhiteSpace(a.Description) ? b.Description : a.Description };
    private static HashSet<string> BuildReverseDependencies(IReadOnlyDictionary<string, PackageFields> installed)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (PackageFields package in installed.Values)
            foreach (string dependency in package.Dependencies.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                string name = dependency.Split([' ', '(', ':'], StringSplitOptions.RemoveEmptyEntries)[0];
                if (installed.ContainsKey(name)) result.Add(name);
            }
        return result;
    }
    private static PluginPackage ToModel(string name, PackageFields f, bool update, ISet<string> reverseDependencies) => new() { Name = name, InstalledVersion = f.Installed ? f.Version : string.Empty, AvailableVersion = f.Available ? (f.AvailableVersion.Length == 0 ? f.Version : f.AvailableVersion) : string.Empty, Architecture = f.Architecture, Status = f.Status, Dependencies = f.Dependencies, InstalledTime = f.InstalledTime, Description = f.Description, IsInstalled = f.Installed, IsAvailable = f.Available, IsUpgradable = update, MutationSafety = Classify(name, f, reverseDependencies.Contains(name)) };
    private static PluginMutationSafety Classify(string name, PackageFields fields, bool hasReverseDependencies)
    {
        string value = name.ToLowerInvariant();
        if (value is "base-files" or "busybox" or "libc" or "opkg" or "procd" || value.StartsWith("kernel", StringComparison.Ordinal) || value.StartsWith("kmod-", StringComparison.Ordinal) || value.Contains("firewall", StringComparison.Ordinal) || value.Contains("dnsmasq", StringComparison.Ordinal) || value.Contains("dropbear", StringComparison.Ordinal) || value.Contains("tailscale", StringComparison.Ordinal) || value.Contains("adguard", StringComparison.Ordinal) || value.StartsWith("gl-", StringComparison.Ordinal)) return PluginMutationSafety.BlockedSystem;
        if (hasReverseDependencies) return PluginMutationSafety.BlockedDependencyRisk;
        return PluginMutationSafety.Allowed;
    }
    private sealed record PackageFields(string Name = "", string Version = "", string AvailableVersion = "", string Architecture = "", string Status = "", string Dependencies = "", string InstalledTime = "", string Description = "", bool Installed = false, bool Available = false);
}
