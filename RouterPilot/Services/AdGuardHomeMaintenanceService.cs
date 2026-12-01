using System.Net.Http;
using System.Text.Json;
using System.IO;
using System.Text.RegularExpressions;
using RouterPilot.Models;

namespace RouterPilot.Services;

/// <summary>Combines the router-authoritative installed version with its matching official AdGuard Home release channel.</summary>
public sealed class AdGuardHomeMaintenanceService
{
    private static readonly Uri ReleasesUri = new("https://api.github.com/repos/AdguardTeam/AdGuardHome/releases?per_page=20");
    private readonly IRouterManagerProvider _routerManagerProvider;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly HttpClient _client = new() { Timeout = TimeSpan.FromSeconds(10) };
    private long _generation;

    public AdGuardHomeMaintenanceService(IRouterManagerProvider routerManagerProvider)
    {
        _routerManagerProvider = routerManagerProvider;
        _client.DefaultRequestHeaders.UserAgent.ParseAdd("RouterPilot/2.4");
    }

    public AdGuardHomeMaintenanceSnapshot Current { get; private set; } = AdGuardHomeMaintenanceSnapshot.Empty;
    public event EventHandler? Changed;

    public void ResetForRouterSession()
    {
        Interlocked.Increment(ref _generation);
        Current = AdGuardHomeMaintenanceSnapshot.Empty;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public async Task CheckAsync(CancellationToken cancellationToken = default)
    {
        if (!await _gate.WaitAsync(0, cancellationToken).ConfigureAwait(false)) return;
        long generation = Interlocked.Read(ref _generation);
        try
        {
            Publish(Current with { UpdateStatus = AdGuardHomeUpdateStatus.Checking, ErrorCategory = null }, generation);
            string? installed = null;
            bool? running = null;
            try
            {
                RouterManager router = await _routerManagerProvider.GetRouterManagerAsync(cancellationToken).ConfigureAwait(false);
                AdGuardStatus status = await router.GetAdGuardStatusAsync(cancellationToken).ConfigureAwait(false);
                installed = NormalizeVersion(status.Version);
                running = status.IsRunning;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch { /* The official check can still complete; expose unavailable installed version. */ }

            AdGuardHomeReleaseChannel channel = IsPrerelease(installed)
                ? AdGuardHomeReleaseChannel.Beta
                : AdGuardHomeReleaseChannel.Stable;
            string? latest;
            try { latest = await GetLatestVersionAsync(channel, cancellationToken).ConfigureAwait(false); }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch
            {
                Publish(new AdGuardHomeMaintenanceSnapshot(installed, null, channel, running, AdGuardHomeUpdateStatus.Unavailable, "official-release-unavailable", DateTimeOffset.UtcNow), generation);
                return;
            }

            AdGuardHomeUpdateStatus state = Compare(installed, latest, out int comparison)
                ? comparison < 0 ? AdGuardHomeUpdateStatus.UpdateAvailable : AdGuardHomeUpdateStatus.UpToDate
                : AdGuardHomeUpdateStatus.Unavailable;
            Publish(new AdGuardHomeMaintenanceSnapshot(installed, latest, channel, running, state,
                state == AdGuardHomeUpdateStatus.Unavailable ? "version-unavailable" : null, DateTimeOffset.UtcNow), generation);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            Publish(Current with { UpdateStatus = AdGuardHomeUpdateStatus.Unavailable, ErrorCategory = "cancelled", CheckedAt = DateTimeOffset.UtcNow }, generation);
        }
        finally { _gate.Release(); }
    }

    public static bool Compare(string? installed, string? latest, out int comparison)
    {
        comparison = 0;
        if (!TryParseVersion(installed, out AdGuardHomeVersion? current) || !TryParseVersion(latest, out AdGuardHomeVersion? available)) return false;
        comparison = current!.CompareTo(available);
        return true;
    }

    /// <summary>Allows a mutation only after an authoritative comparison found a newer official release.</summary>
    public static bool CanLaunchUpdater(AdGuardHomeUpdateStatus updateStatus, bool routerConnected, bool operationRunning) =>
        updateStatus == AdGuardHomeUpdateStatus.UpdateAvailable && routerConnected && !operationRunning;

    public static bool TryParseVersion(string? value, out AdGuardHomeVersion? version)
    {
        version = null;
        if (string.IsNullOrWhiteSpace(value)) return false;
        Match match = Regex.Match(value, @"(?<![\d])v?(\d+)\.(\d+)\.(\d+)(?:-([0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?", RegexOptions.CultureInvariant);
        if (!match.Success ||
            !int.TryParse(match.Groups[1].Value, out int major) ||
            !int.TryParse(match.Groups[2].Value, out int minor) ||
            !int.TryParse(match.Groups[3].Value, out int patch)) return false;
        version = new AdGuardHomeVersion(major, minor, patch, match.Groups[4].Success ? match.Groups[4].Value : null);
        return true;
    }

    public static bool IsPrerelease(string? value) =>
        TryParseVersion(value, out AdGuardHomeVersion? version) && version!.IsPrerelease;

    private async Task<string?> GetLatestVersionAsync(AdGuardHomeReleaseChannel channel, CancellationToken token)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, ReleasesUri);
        using HttpResponseMessage response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using Stream stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using JsonDocument document = await JsonDocument.ParseAsync(stream, cancellationToken: token).ConfigureAwait(false);
        return SelectLatestVersion(document.RootElement, channel);
    }

    public static string? SelectLatestStableVersion(JsonElement root)
        => SelectLatestVersion(root, AdGuardHomeReleaseChannel.Stable);

    public static string? SelectLatestVersion(JsonElement root, AdGuardHomeReleaseChannel channel)
    {
        if (root.ValueKind != JsonValueKind.Array) return null;
        foreach (JsonElement release in root.EnumerateArray())
        {
            if (release.ValueKind != JsonValueKind.Object ||
                release.TryGetProperty("draft", out JsonElement draft) && draft.GetBoolean()) continue;
            bool isPrerelease = release.TryGetProperty("prerelease", out JsonElement prerelease) && prerelease.GetBoolean();
            if (isPrerelease != (channel == AdGuardHomeReleaseChannel.Beta)) continue;
            if (release.TryGetProperty("tag_name", out JsonElement tag) && tag.ValueKind == JsonValueKind.String && TryParseVersion(tag.GetString(), out _))
                return NormalizeVersion(tag.GetString());
        }
        return null;
    }

    private static string? NormalizeVersion(string? raw) => TryParseVersion(raw, out AdGuardHomeVersion? version) ? version!.ToString() : null;
    private void Publish(AdGuardHomeMaintenanceSnapshot value, long generation)
    {
        if (generation != Interlocked.Read(ref _generation)) return;
        Current = value;
        Changed?.Invoke(this, EventArgs.Empty);
    }
}

public sealed record AdGuardHomeVersion(int Major, int Minor, int Patch, string? Prerelease) : IComparable<AdGuardHomeVersion>
{
    public bool IsPrerelease => !string.IsNullOrEmpty(Prerelease);

    public int CompareTo(AdGuardHomeVersion? other)
    {
        if (other is null) return 1;
        int core = Major.CompareTo(other.Major);
        if (core != 0) return core;
        core = Minor.CompareTo(other.Minor);
        if (core != 0) return core;
        core = Patch.CompareTo(other.Patch);
        if (core != 0) return core;
        if (!IsPrerelease) return other.IsPrerelease ? 1 : 0;
        if (!other.IsPrerelease) return -1;
        string[] left = Prerelease!.Split('.');
        string[] right = other.Prerelease!.Split('.');
        for (int index = 0; index < Math.Min(left.Length, right.Length); index++)
        {
            bool leftNumeric = int.TryParse(left[index], out int leftNumber);
            bool rightNumeric = int.TryParse(right[index], out int rightNumber);
            int part = leftNumeric && rightNumeric ? leftNumber.CompareTo(rightNumber)
                : leftNumeric ? -1 : rightNumeric ? 1
                : string.CompareOrdinal(left[index], right[index]);
            if (part != 0) return part;
        }
        return left.Length.CompareTo(right.Length);
    }

    public override string ToString() => "v" + Major + "." + Minor + "." + Patch + (IsPrerelease ? "-" + Prerelease : string.Empty);
}
