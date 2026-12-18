using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using RouterPilot.Models;

namespace RouterPilot.Services;

/// <summary>Compares the active router's AdGuard Home build with official AdGuard Team releases.</summary>
public sealed class AdGuardHomeMaintenanceService
{
    private static readonly Uri ReleasesUri = new("https://api.github.com/repos/AdguardTeam/AdGuardHome/releases?per_page=100");
    private static readonly TimeSpan AutomaticCheckInterval = TimeSpan.FromHours(24);
    private readonly IRouterManagerProvider? _routerManagerProvider;
    private readonly IActiveRouterContext? _activeRouter;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly HttpClient _client;
    private readonly TimeProvider _timeProvider;
    private readonly object _stateLock = new();
    private long _generation;
    private AdGuardConnectionContext? _context;
    private CancellationTokenSource? _activeCheckCancellation;

    public AdGuardHomeMaintenanceService(
        IRouterManagerProvider? routerManagerProvider,
        IActiveRouterContext? activeRouter = null,
        HttpClient? client = null,
        TimeProvider? timeProvider = null)
    {
        _routerManagerProvider = routerManagerProvider;
        _activeRouter = activeRouter;
        _client = client ?? new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        if (!_client.DefaultRequestHeaders.UserAgent.Any())
            _client.DefaultRequestHeaders.UserAgent.ParseAdd("RouterPilot/3.0");
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public AdGuardHomeMaintenanceSnapshot Current { get; private set; } = AdGuardHomeMaintenanceSnapshot.Empty;
    public event EventHandler? Changed;

    public void ResetForRouterSession()
    {
        AdGuardConnectionContext context = CaptureContext();
        lock (_stateLock)
        {
            Interlocked.Increment(ref _generation);
            _activeCheckCancellation?.Cancel();
            _context = context;
            Current = AdGuardHomeMaintenanceSnapshot.Empty;
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>For the existing manual action; reads the installed version through the selected router session.</summary>
    public Task CheckAsync(CancellationToken cancellationToken = default) =>
        CheckCoreAsync(null, force: true, waitForGate: false, maxAge: null, cancellationToken);

    /// <summary>Manual check using the version already collected by the dashboard, avoiding another router request.</summary>
    public Task CheckAsync(AdGuardStatus installedStatus, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(installedStatus);
        return CheckCoreAsync(installedStatus, force: true, waitForGate: false, maxAge: null, cancellationToken);
    }

    /// <summary>Runs after a successful AdGuard connection and at the existing daily maintenance cadence.</summary>
    public Task CheckAutomaticallyAsync(AdGuardStatus installedStatus, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(installedStatus);
        return CheckCoreAsync(installedStatus, force: false, waitForGate: true, AutomaticCheckInterval, cancellationToken);
    }

    /// <summary>Refreshes the release cache when it is older than the caller's page-entry freshness limit.</summary>
    public Task CheckIfStaleAsync(AdGuardStatus installedStatus, TimeSpan maxAge, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(installedStatus);
        if (maxAge <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(maxAge));
        return CheckCoreAsync(installedStatus, force: false, waitForGate: true, maxAge, cancellationToken);
    }

    private async Task CheckCoreAsync(
        AdGuardStatus? knownStatus,
        bool force,
        bool waitForGate,
        TimeSpan? maxAge,
        CancellationToken cancellationToken)
    {
        AdGuardConnectionContext context = EnsureContext();
        bool entered = waitForGate
            ? await WaitForGateAsync(cancellationToken).ConfigureAwait(false)
            : await _gate.WaitAsync(0, cancellationToken).ConfigureAwait(false);
        if (!entered) return;

        CancellationTokenSource? checkCancellation = null;
        long generation = 0;
        try
        {
            AdGuardConnectionContext currentContext = EnsureContext();
            // The installed version supplied by the caller belongs to the context
            // captured before waiting for the gate. Never re-label that result as
            // belonging to a newly selected router or AdGuard endpoint.
            if (currentContext != context) return;

            if (!force && maxAge is { } age && IsFresh(Current.CheckedAt, age))
                return;

            lock (_stateLock)
            {
                generation = Interlocked.Read(ref _generation);
                checkCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                _activeCheckCancellation = checkCancellation;
            }

            {
                CancellationToken token = checkCancellation!.Token;
                AdGuardHomeMaintenanceSnapshot cached = Current;
                Publish(cached with { UpdateStatus = AdGuardHomeUpdateStatus.Checking, ErrorCategory = null }, context, generation);

                AdGuardStatus? status = knownStatus;
                string? statusError = null;
                if (status is null)
                {
                    if (_routerManagerProvider is null)
                    {
                        statusError = "installed-version-unavailable";
                    }
                    else
                    {
                        try
                        {
                            RouterManager router = await _routerManagerProvider.GetRouterManagerAsync(token).ConfigureAwait(false);
                            status = await router.GetAdGuardStatusAsync(token).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                        catch (Exception exception) { statusError = ClassifyFailure(exception); }
                    }
                }

                bool? running = status?.IsRunning ?? cached.ServiceRunning;
                string? installed;
                AdGuardHomeBuildKind buildKind;
                if (status is null)
                {
                    installed = cached.InstalledVersion;
                    buildKind = cached.IsVendorSpecificBuild
                        ? AdGuardHomeBuildKind.VendorSpecific
                        : cached.ReleaseChannel switch
                        {
                            AdGuardHomeReleaseChannel.Beta => AdGuardHomeBuildKind.Beta,
                            AdGuardHomeReleaseChannel.Prerelease => AdGuardHomeBuildKind.Prerelease,
                            _ when installed is null => AdGuardHomeBuildKind.Unknown,
                            _ => AdGuardHomeBuildKind.UpstreamStable
                        };
                }
                else
                {
                    buildKind = ClassifyInstalledBuild(status.Version, out installed);
                }

                AdGuardHomeReleaseChannel channel = buildKind switch
                {
                    AdGuardHomeBuildKind.Beta => AdGuardHomeReleaseChannel.Beta,
                    AdGuardHomeBuildKind.Prerelease => AdGuardHomeReleaseChannel.Prerelease,
                    AdGuardHomeBuildKind.Unknown => AdGuardHomeReleaseChannel.Unknown,
                    _ => AdGuardHomeReleaseChannel.Stable
                };

                string? latest;
                try
                {
                    latest = await GetLatestVersionAsync(
                        channel is AdGuardHomeReleaseChannel.Beta or AdGuardHomeReleaseChannel.Prerelease
                            ? channel
                            : AdGuardHomeReleaseChannel.Stable,
                        token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                catch (Exception exception)
                {
                    DateTimeOffset attemptedAt = _timeProvider.GetUtcNow();
                    Publish(cached with
                    {
                        InstalledVersion = installed ?? cached.InstalledVersion,
                        ReleaseChannel = channel,
                        ServiceRunning = running,
                        UpdateStatus = AdGuardHomeUpdateStatus.Unavailable,
                        ErrorCategory = ClassifyFailure(exception),
                        CheckedAt = attemptedAt,
                        IsVendorSpecificBuild = buildKind == AdGuardHomeBuildKind.VendorSpecific
                    }, context, generation);
                    return;
                }

                DateTimeOffset now = _timeProvider.GetUtcNow();
                AdGuardHomeUpdateStatus updateStatus = ResolveUpdateStatus(installed, latest, buildKind);
                if (statusError is not null && knownStatus is null)
                    updateStatus = AdGuardHomeUpdateStatus.Unavailable;
                string? error = statusError ?? (updateStatus is AdGuardHomeUpdateStatus.Unavailable or AdGuardHomeUpdateStatus.CompatibilityUnknown
                    ? "version-comparison-unavailable"
                    : null);
                Publish(new AdGuardHomeMaintenanceSnapshot(
                    installed ?? cached.InstalledVersion,
                    latest,
                    channel,
                    running,
                    updateStatus,
                    error,
                    now,
                    IsVendorSpecificBuild: buildKind == AdGuardHomeBuildKind.VendorSpecific,
                    LastSuccessfulCheckAt: now), context, generation);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested || checkCancellation?.IsCancellationRequested == true)
        {
            if (cancellationToken.IsCancellationRequested && IsCurrent(context, generation))
            {
                DateTimeOffset now = _timeProvider.GetUtcNow();
                Publish(Current with
                {
                    UpdateStatus = AdGuardHomeUpdateStatus.Unavailable,
                    ErrorCategory = "cancelled",
                    CheckedAt = now
                }, context, generation);
            }
        }
        finally
        {
            lock (_stateLock)
            {
                if (_activeCheckCancellation is { } active && active == checkCancellation)
                    _activeCheckCancellation = null;
            }
            checkCancellation?.Dispose();
            _gate.Release();
        }
    }

    private async Task<bool> WaitForGateAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    private bool IsFresh(DateTimeOffset? checkedAt, TimeSpan age)
    {
        DateTimeOffset now = _timeProvider.GetUtcNow();
        if (Current.HasCachedVerifiedRelease)
        {
            if (Current.LastSuccessfulCheckAt is { } verifiedAt && now - verifiedAt < age)
                return true;
            return checkedAt is { } failedAt && now - failedAt < TimeSpan.FromMinutes(1);
        }
        return checkedAt is { } attemptAt && now - attemptAt < age;
    }

    private AdGuardConnectionContext EnsureContext()
    {
        AdGuardConnectionContext current = CaptureContext();
        bool changed = false;
        lock (_stateLock)
        {
            if (_context != current)
            {
                Interlocked.Increment(ref _generation);
                _activeCheckCancellation?.Cancel();
                _context = current;
                Current = AdGuardHomeMaintenanceSnapshot.Empty;
                changed = true;
            }
        }
        if (changed) Changed?.Invoke(this, EventArgs.Empty);
        return current;
    }

    private AdGuardConnectionContext CaptureContext()
    {
        if (_activeRouter is null) return AdGuardConnectionContext.Empty;
        RouterProfile profile = _activeRouter.CurrentProfile;
        return new AdGuardConnectionContext(
            profile.Id,
            _activeRouter.Version,
            profile.RouterHost.Trim(),
            profile.AdGuardPort,
            profile.UseAdGuardHttps,
            profile.UseRouterCredentialsForAdGuard,
            profile.AdGuardUsername.Trim());
    }

    private bool IsCurrent(AdGuardConnectionContext context, long generation) =>
        generation == Interlocked.Read(ref _generation) && CaptureContext() == context;

    private void Publish(AdGuardHomeMaintenanceSnapshot value, AdGuardConnectionContext context, long generation)
    {
        if (!IsCurrent(context, generation)) return;
        Current = value;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public static AdGuardHomeUpdateStatus ResolveUpdateStatus(
        string? installed,
        string? latest,
        AdGuardHomeBuildKind buildKind)
    {
        if (!Compare(installed, latest, out int comparison))
            return buildKind is AdGuardHomeBuildKind.VendorSpecific or AdGuardHomeBuildKind.Unknown
                ? AdGuardHomeUpdateStatus.CompatibilityUnknown
                : AdGuardHomeUpdateStatus.Unavailable;
        if (buildKind == AdGuardHomeBuildKind.VendorSpecific)
        {
            bool hasNewerCore = TryParseVersion(installed, out AdGuardHomeVersion? installedCore) &&
                TryParseVersion(latest, out AdGuardHomeVersion? latestCore) &&
                CompareCoreVersion(installedCore!, latestCore!) < 0;
            return hasNewerCore
                ? AdGuardHomeUpdateStatus.NewerUpstreamVersionAvailable
                : AdGuardHomeUpdateStatus.CompatibilityUnknown;
        }
        if (buildKind == AdGuardHomeBuildKind.Unknown)
            return AdGuardHomeUpdateStatus.CompatibilityUnknown;
        return comparison < 0
            ? AdGuardHomeUpdateStatus.UpdateAvailable
            : comparison > 0
                ? AdGuardHomeUpdateStatus.InstalledVersionNewerThanLatest
                : AdGuardHomeUpdateStatus.UpToDate;
    }

    public static bool Compare(string? installed, string? latest, out int comparison)
    {
        comparison = 0;
        if (!TryParseVersion(installed, out AdGuardHomeVersion? current) ||
            !TryParseVersion(latest, out AdGuardHomeVersion? available)) return false;
        comparison = current!.CompareTo(available);
        return true;
    }

    private static int CompareCoreVersion(AdGuardHomeVersion left, AdGuardHomeVersion right)
    {
        int result = left.Major.CompareTo(right.Major);
        if (result != 0) return result;
        result = left.Minor.CompareTo(right.Minor);
        return result != 0 ? result : left.Patch.CompareTo(right.Patch);
    }

    /// <summary>Allows the existing manually confirmed updater only for a recognized upstream build with a newer release.</summary>
    public static bool CanLaunchUpdater(AdGuardHomeUpdateStatus updateStatus, bool routerConnected, bool operationRunning) =>
        updateStatus == AdGuardHomeUpdateStatus.UpdateAvailable && routerConnected && !operationRunning;

    public static AdGuardHomeBuildKind ClassifyInstalledBuild(string? value, out string? normalizedVersion)
    {
        normalizedVersion = NormalizeVersion(value);
        if (normalizedVersion is null || !TryParseVersion(normalizedVersion, out AdGuardHomeVersion? parsed))
            return AdGuardHomeBuildKind.Unknown;
        if (parsed!.Prerelease is null) return AdGuardHomeBuildKind.UpstreamStable;
        if (Regex.IsMatch(parsed.Prerelease, @"^b\.\d+(?:\.\d+)*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            return AdGuardHomeBuildKind.Beta;
        if (Regex.IsMatch(parsed.Prerelease, @"^(?:beta|rc|alpha|preview)[.-]?\d+(?:[.-]\d+)*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            return AdGuardHomeBuildKind.Prerelease;
        return AdGuardHomeBuildKind.VendorSpecific;
    }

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

    public static bool IsPrerelease(string? value) => ClassifyInstalledBuild(value, out _) is AdGuardHomeBuildKind.Beta or AdGuardHomeBuildKind.Prerelease;

    private async Task<string?> GetLatestVersionAsync(AdGuardHomeReleaseChannel channel, CancellationToken token)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, ReleasesUri);
        using HttpResponseMessage response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using Stream stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using JsonDocument document = await JsonDocument.ParseAsync(stream, cancellationToken: token).ConfigureAwait(false);
        return SelectLatestVersion(document.RootElement, channel);
    }

    public static string? SelectLatestStableVersion(JsonElement root) =>
        SelectLatestVersion(root, AdGuardHomeReleaseChannel.Stable);

    public static string? SelectLatestVersion(JsonElement root, AdGuardHomeReleaseChannel channel)
    {
        if (root.ValueKind != JsonValueKind.Array) return null;
        AdGuardHomeVersion? latest = null;
        foreach (JsonElement release in root.EnumerateArray())
        {
            if (release.ValueKind != JsonValueKind.Object) continue;
            if (release.TryGetProperty("draft", out JsonElement draft) && draft.ValueKind == JsonValueKind.True) continue;
            bool isPrerelease = release.TryGetProperty("prerelease", out JsonElement prerelease) && prerelease.ValueKind == JsonValueKind.True;
            bool wantsPrerelease = channel is AdGuardHomeReleaseChannel.Beta or AdGuardHomeReleaseChannel.Prerelease;
            if (isPrerelease != wantsPrerelease) continue;
            if (!release.TryGetProperty("tag_name", out JsonElement tag) || tag.ValueKind != JsonValueKind.String ||
                !TryParseVersion(tag.GetString(), out AdGuardHomeVersion? candidate)) continue;
            if (latest is null || candidate!.CompareTo(latest) > 0) latest = candidate;
        }
        return latest?.ToString();
    }

    private static string? NormalizeVersion(string? raw) => TryParseVersion(raw, out AdGuardHomeVersion? version) ? version!.ToString() : null;

    private static string ClassifyFailure(Exception exception) => exception switch
    {
        HttpRequestException { StatusCode: HttpStatusCode.TooManyRequests } => "rate-limited",
        HttpRequestException { StatusCode: HttpStatusCode.Forbidden } => "rate-limited-or-forbidden",
        HttpRequestException => "release-source-unavailable",
        OperationCanceledException => "timeout",
        _ => "release-response-unavailable"
    };

    private readonly record struct AdGuardConnectionContext(
        string ProfileId,
        long SessionVersion,
        string RouterHost,
        int AdGuardPort,
        bool UseHttps,
        bool UseRouterCredentials,
        string AdGuardUsername)
    {
        public static AdGuardConnectionContext Empty { get; } = new(string.Empty, 0, string.Empty, 0, false, true, string.Empty);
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
