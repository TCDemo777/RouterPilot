using RouterPilot.Models;

namespace RouterPilot.Services;

public interface IPluginPackageService { Task<PluginInventorySnapshot> LoadAsync(CancellationToken cancellationToken = default); }

public sealed class PluginPackageService : IPluginPackageService
{
    private readonly IRouterManagerProvider _provider;
    public PluginPackageService(IRouterManagerProvider provider) => _provider = provider;
    public async Task<PluginInventorySnapshot> LoadAsync(CancellationToken cancellationToken = default)
    {
        RouterManager manager = await _provider.GetRouterManagerAsync(cancellationToken).ConfigureAwait(false);
        // Vendor builds do not consistently expose opkg-call.  These are
        // read-only capability fallbacks; no index refresh or package action
        // is performed while discovering inventory.
        string installed = await manager.RunReadOnlySshCommandAsync("if [ -x /usr/libexec/opkg-call ]; then /usr/libexec/opkg-call list-installed; elif command -v opkg >/dev/null 2>&1; then opkg status; elif command -v apk >/dev/null 2>&1; then apk info -v; fi 2>/dev/null", cancellationToken).ConfigureAwait(false);
        string available = await manager.RunReadOnlySshCommandAsync("if [ -x /usr/libexec/opkg-call ]; then /usr/libexec/opkg-call list-available; elif command -v opkg >/dev/null 2>&1; then opkg list; fi 2>/dev/null", cancellationToken).ConfigureAwait(false);
        string upgradable = await manager.RunReadOnlySshCommandAsync("if command -v opkg >/dev/null 2>&1; then opkg list-upgradable; elif command -v apk >/dev/null 2>&1; then apk version -l '<'; fi 2>/dev/null", cancellationToken).ConfigureAwait(false);
        return PluginPackageParser.Merge(installed, available, upgradable);
    }
}

internal static class PluginPackageParser
{
    public static PluginInventorySnapshot Merge(string installedText, string availableText, string upgradableText)
    {
        Dictionary<string, PackageFields> installed = ParseRecords(installedText, true), available = ParseRecords(availableText, false);
        HashSet<string> updates = ParseUpgradable(upgradableText);
        var merged = new Dictionary<string, PackageFields>(StringComparer.OrdinalIgnoreCase);
        foreach ((string name, PackageFields fields) in installed) merged[name] = fields;
        foreach ((string name, PackageFields fields) in available) merged[name] = merged.TryGetValue(name, out PackageFields? old) ? MergeFields(old, fields) : fields;
        HashSet<string> reverseDependencies = BuildReverseDependencies(installed);
        List<PluginPackage> packages = merged.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase).Select(pair => ToModel(pair.Key, pair.Value, updates.Contains(pair.Key), reverseDependencies)).ToList();
        bool installedOk = IsUsable(installedText), availableOk = IsUsable(availableText), updatesOk = IsUsable(upgradableText);
        // The repository index is independent from the locally installed
        // database.  An offline or unsupported index must not erase a valid
        // installed-package inventory (common on vendor OpenWrt builds).
        PluginInventoryAvailability inventoryStatus = installedOk
            ? PluginInventoryAvailability.Available
            : availableOk
                ? PluginInventoryAvailability.Available
                : PluginInventoryAvailability.Unavailable;
        return new PluginInventorySnapshot(packages, packages.Count(p => p.IsInstalled), packages.Count(p => p.IsAvailable), updatesOk ? updates.Count : null,
            inventoryStatus,
            PluginInventoryFreshness.Unknown,
            installedOk ? null : "Installed package information is unavailable.", availableOk ? null : "Available package information is unavailable.", updatesOk ? null : "Update information is unavailable.", DateTimeOffset.UtcNow);
    }
    private static bool IsUsable(string text) => !string.IsNullOrWhiteSpace(text) && !text.Contains("SSH_", StringComparison.OrdinalIgnoreCase) && !text.Contains("Collected errors", StringComparison.OrdinalIgnoreCase);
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
