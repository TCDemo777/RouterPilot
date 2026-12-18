using System.IO;
using System.Diagnostics;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using RouterPilot.Models;

namespace RouterPilot.Services;

/// <summary>Compares router-authoritative Tailscale versions with both official and Admon updater releases.</summary>
public sealed class TailscaleMaintenanceService
{
    private static readonly TimeSpan AutomaticCheckInterval = TimeSpan.FromHours(24);
    private static readonly Uri ReleasesUri = new("https://api.github.com/repos/tailscale/tailscale/releases?per_page=20");
    private static readonly Uri CommunityVersionUri = new("https://app.gl-i.net/tailscale/releases/latest/version.txt");
    private readonly ITailscaleStatusService _tailscaleStatusService;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly HttpClient _client;
    private readonly IRouterPilotDevLog? _developerLog;
    private long _generation;
    private string? _failedUpdaterTarget;

    /// <summary>Injectable HTTP client for deterministic version-source tests.</summary>
    public TailscaleMaintenanceService(
        ITailscaleStatusService tailscaleStatusService,
        HttpClient? client = null,
        IRouterPilotDevLog? developerLog = null)
    {
        _tailscaleStatusService = tailscaleStatusService ?? throw new ArgumentNullException(nameof(tailscaleStatusService));
        _client = client ?? CreateClient();
        _developerLog = developerLog;
    }

    public TailscaleMaintenanceSnapshot Current { get; private set; } = TailscaleMaintenanceSnapshot.Empty;
    public event EventHandler? Changed;

    public void ResetForRouterSession()
    {
        Interlocked.Increment(ref _generation);
        _failedUpdaterTarget = null;
        Current = TailscaleMaintenanceSnapshot.Empty;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public async Task CheckAsync(CancellationToken cancellationToken = default) =>
        await CheckCoreAsync(updaterWasRun: false, commandReportedSuccess: null, cancellationToken);

    /// <summary>Refreshes the read-only version information no more than once per day.</summary>
    public Task CheckAutomaticallyAsync(CancellationToken cancellationToken = default)
    {
        if (Current.CheckedAt is { } checkedAt &&
            DateTimeOffset.UtcNow - checkedAt < AutomaticCheckInterval)
            return Task.CompletedTask;

        return CheckAsync(cancellationToken);
    }

    /// <summary>Refreshes authoritative versions after the interactive updater exits; never starts or repeats the update.</summary>
    public async Task CheckAfterUpdaterAsync(bool? commandReportedSuccess, CancellationToken cancellationToken = default)
    {
        string? attemptedTarget = Current.CommunityUpdaterVersion;
        await CheckCoreAsync(updaterWasRun: true, commandReportedSuccess, cancellationToken);
        TailscaleMaintenanceSnapshot current = Current;
        if (attemptedTarget is not null && current.CommunityUpdaterVersion == attemptedTarget &&
            current.UpdateStatus is TailscaleUpdateStatus.InstallationFailed or TailscaleUpdateStatus.InstallationUnverified)
            _failedUpdaterTarget = attemptedTarget;
    }

    private async Task CheckCoreAsync(bool updaterWasRun, bool? commandReportedSuccess, CancellationToken cancellationToken)
    {
        if (updaterWasRun)
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        else if (!await _gate.WaitAsync(0, cancellationToken).ConfigureAwait(false))
            return;
        long generation = Interlocked.Read(ref _generation);
        try
        {
            Publish(Current with { UpdateStatus = TailscaleUpdateStatus.Checking, ErrorCategory = null }, generation);
            TailscaleStatus status;
            try { status = await _tailscaleStatusService.GetStatusAsync(cancellationToken).ConfigureAwait(false); }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch { status = TailscaleStatus.Unavailable("Router communication is unavailable."); }

            string? installed = DisplayVersion(status.Version);
            string? installedDaemonBinary = DisplayVersion(status.InstalledDaemonBinaryVersion);
            string? runningDaemon = DisplayVersion(status.RunningDaemonVersion);
            string? latestOfficial = null;
            string? communityVersion = null;
            string? officialError = null;
            string? communityError = null;

            try { latestOfficial = await GetLatestOfficialAsync(cancellationToken).ConfigureAwait(false); }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch { officialError = "official-release-unavailable"; }

            try { communityVersion = await GetCommunityUpdaterVersionAsync(cancellationToken).ConfigureAwait(false); }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch { communityError = "community-updater-release-unavailable"; }

            TailscaleUpdateStatus updateStatus = ResolveUpdateStatus(
                installed, latestOfficial, communityVersion, status.State,
                updaterWasRun, commandReportedSuccess, _failedUpdaterTarget, out string? errorCategory);
            string? integrityWarning = GetVersionIntegrityWarning(installed, installedDaemonBinary, runningDaemon, status.State);

            if (_failedUpdaterTarget is not null &&
                (communityVersion != _failedUpdaterTarget || updateStatus != TailscaleUpdateStatus.InstallationFailed))
                _failedUpdaterTarget = null;

            errorCategory ??= communityError ?? officialError;
            Publish(new TailscaleMaintenanceSnapshot(installed, latestOfficial, status.State, updateStatus,
                errorCategory, DateTimeOffset.UtcNow, communityVersion, installedDaemonBinary, runningDaemon, integrityWarning), generation);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            Publish(Current with { UpdateStatus = TailscaleUpdateStatus.Unavailable, ErrorCategory = "cancelled", CheckedAt = DateTimeOffset.UtcNow }, generation);
        }
        finally { _gate.Release(); }
    }

    public static TailscaleUpdateStatus ResolveUpdateStatus(
        string? installed,
        string? latestOfficial,
        string? communityUpdaterVersion,
        TailscaleState serviceState,
        bool updaterWasRun,
        bool? commandReportedSuccess,
        string? failedUpdaterTarget,
        out string? errorCategory)
    {
        errorCategory = null;
        if (serviceState == TailscaleState.NotInstalled)
        {
            errorCategory = updaterWasRun ? "installation-not-detected" : "tailscale-not-installed";
            return updaterWasRun ? TailscaleUpdateStatus.InstallationUnverified : TailscaleUpdateStatus.Unavailable;
        }

        if (!TryParseVersion(installed, out Version? installedVersion))
        {
            errorCategory = updaterWasRun ? "post-update-cli-version-unverified" : "installed-cli-version-unavailable";
            return updaterWasRun ? TailscaleUpdateStatus.InstallationUnverified : TailscaleUpdateStatus.Unavailable;
        }

        if (!TryParseVersion(communityUpdaterVersion, out Version? communityVersion))
        {
            errorCategory = "community-updater-release-unavailable";
            return updaterWasRun ? TailscaleUpdateStatus.InstallationUnverified : TailscaleUpdateStatus.Unavailable;
        }

        if (!CompareUpdaterVersions(installed, communityUpdaterVersion, out int communityComparison))
        {
            errorCategory = "installed-or-community-version-unavailable";
            return updaterWasRun ? TailscaleUpdateStatus.InstallationUnverified : TailscaleUpdateStatus.Unavailable;
        }

        if (communityComparison < 0)
        {
            if (updaterWasRun || string.Equals(failedUpdaterTarget, communityUpdaterVersion, StringComparison.Ordinal))
            {
                errorCategory = commandReportedSuccess == false ? "updater-command-failed-version-unchanged" : "updater-completion-version-unchanged";
                return TailscaleUpdateStatus.InstallationFailed;
            }
            return TailscaleUpdateStatus.UpdateAvailable;
        }

        if (TryParseVersion(latestOfficial, out Version? officialVersion) &&
            installedVersion!.CompareTo(officialVersion) < 0 && communityVersion!.CompareTo(officialVersion) < 0)
        {
            errorCategory = "community-updater-behind-official";
            return TailscaleUpdateStatus.CommunityUpdaterBehindOfficial;
        }

        return TailscaleUpdateStatus.UpToDate;
    }

    public static string? GetVersionIntegrityWarning(
        string? cliVersion,
        string? installedDaemonBinaryVersion,
        string? runningDaemonVersion,
        TailscaleState serviceState)
    {
        if (TryParseVersion(installedDaemonBinaryVersion, out _) &&
            CompareUpdaterVersions(cliVersion, installedDaemonBinaryVersion, out int binaryComparison) && binaryComparison != 0)
            return "Installed CLI and daemon binaries report different versions.";

        if (serviceState is TailscaleState.Connected or TailscaleState.NeedsLogin)
        {
            if (!TryParseVersion(runningDaemonVersion, out _))
                return "Tailscale is running, but its daemon version could not be verified.";
            if (CompareUpdaterVersions(cliVersion, runningDaemonVersion, out int runningComparison) && runningComparison != 0)
                return "The running Tailscale daemon does not match the installed CLI version.";
        }

        return null;
    }

    public static bool Compare(string? installed, string? latest, out int comparison)
    {
        return CompareUpdaterVersions(installed, latest, out comparison);
    }

    public static bool CompareUpdaterVersions(string? installed, string? available, out int comparison)
    {
        comparison = 0;
        if (!TryParseVersion(installed, out Version? current) || !TryParseVersion(available, out Version? target)) return false;
        comparison = current!.CompareTo(target);
        if (comparison != 0) return true;

        int? installedBuild = CommunityBuildNumber(installed);
        int? targetBuild = CommunityBuildNumber(available);
        comparison = (installedBuild, targetBuild) switch
        {
            (int currentBuild, int targetBuildNumber) => currentBuild.CompareTo(targetBuildNumber),
            (null, not null) => -1,
            (not null, null) => 1,
            _ => 0
        };
        return true;
    }

    /// <summary>Allows an update only when the Admon updater channel has a newer verified target.</summary>
    public static bool CanLaunchUpdater(TailscaleUpdateStatus updateStatus, bool routerConnected, bool operationRunning) =>
        updateStatus == TailscaleUpdateStatus.UpdateAvailable && routerConnected && !operationRunning;

    public static bool TryParseVersion(string? value, out Version? version) =>
        TryParseVersionCore(value, allowCommunityTinySuffix: true, out version);

    public static string? SelectLatestStableVersion(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Array) return null;
        foreach (JsonElement release in root.EnumerateArray())
        {
            if (release.ValueKind != JsonValueKind.Object ||
                release.TryGetProperty("draft", out JsonElement draft) && draft.ValueKind == JsonValueKind.True ||
                release.TryGetProperty("prerelease", out JsonElement prerelease) && prerelease.ValueKind == JsonValueKind.True) continue;
            if (release.TryGetProperty("tag_name", out JsonElement tag) && tag.ValueKind == JsonValueKind.String && TryParseOfficialVersion(tag.GetString(), out _))
                return NormalizeVersion(tag.GetString());
        }
        return null;
    }

    public static string? ParseCommunityVersion(string? value) =>
        TryParseVersionCore(value, allowCommunityTinySuffix: true, out Version? version) ?
            "v" + version + ExtractCommunityBuildSuffix(value) : null;

    private async Task<string?> GetLatestOfficialAsync(CancellationToken token)
    {
        string operation = _developerLog?.CreateOperationId("TailscaleOfficialRelease") ?? "TailscaleOfficialRelease";
        Stopwatch timer = Stopwatch.StartNew();
        _developerLog?.Write(RouterPilotDevLogCategory.VPN, operation,
            "OfficialRelease.Request started endpoint=GitHubReleases",
            RouterPilotDevLogLevel.Debug);

        try
        {
            using HttpRequestMessage request = new(HttpMethod.Get, ReleasesUri);
            request.Headers.UserAgent.ParseAdd("RouterPilot/3.0");
            using HttpResponseMessage response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            string rateLimit = response.Headers.TryGetValues("X-RateLimit-Remaining", out IEnumerable<string>? values)
                ? values.FirstOrDefault() ?? "unknown"
                : "unknown";
            _developerLog?.Write(RouterPilotDevLogCategory.VPN, operation,
                $"OfficialRelease.HTTP status={(int)response.StatusCode} rateLimitRemaining={rateLimit} durationMs={timer.ElapsedMilliseconds}",
                response.IsSuccessStatusCode ? RouterPilotDevLogLevel.Debug : RouterPilotDevLogLevel.Warn,
                timer.ElapsedMilliseconds,
                response.IsSuccessStatusCode ? "ResponseReceived" : "HttpFailure");
            response.EnsureSuccessStatusCode();

            await using Stream stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            using JsonDocument document = await JsonDocument.ParseAsync(stream, cancellationToken: token).ConfigureAwait(false);
            string? version = SelectLatestStableVersion(document.RootElement);
            if (version is null)
            {
                _developerLog?.Write(RouterPilotDevLogCategory.VPN, operation,
                    "OfficialRelease.Parse completed but no parseable stable release tag was found.",
                    RouterPilotDevLogLevel.Warn,
                    timer.ElapsedMilliseconds,
                    "NoStableRelease");
                return null;
            }

            _developerLog?.Write(RouterPilotDevLogCategory.VPN, operation,
                $"OfficialRelease.Parse selectedVersion={version} durationMs={timer.ElapsedMilliseconds}",
                RouterPilotDevLogLevel.Info,
                timer.ElapsedMilliseconds,
                "Success");
            return version;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            _developerLog?.Write(RouterPilotDevLogCategory.VPN, operation,
                $"OfficialRelease.Request cancelled durationMs={timer.ElapsedMilliseconds}",
                RouterPilotDevLogLevel.Warn,
                timer.ElapsedMilliseconds,
                "Cancelled");
            throw;
        }
        catch (Exception exception)
        {
            _developerLog?.Write(RouterPilotDevLogCategory.VPN, operation,
                $"OfficialRelease.Request failed exception={exception.GetType().Name} category={DiagnosticRedactor.FailureCategory(exception)} durationMs={timer.ElapsedMilliseconds}",
                RouterPilotDevLogLevel.Warn,
                timer.ElapsedMilliseconds,
                "Failed");
            throw;
        }
    }

    private async Task<string?> GetCommunityUpdaterVersionAsync(CancellationToken token)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, CommunityVersionUri);
        using HttpResponseMessage response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        string content = (await response.Content.ReadAsStringAsync(token).ConfigureAwait(false)).Trim();
        return ParseCommunityVersion(content);
    }

    private static string? DisplayVersion(string? raw) => string.IsNullOrWhiteSpace(raw) ? null : raw.Trim();
    private static string? NormalizeVersion(string? raw) => TryParseOfficialVersion(raw, out Version? version) ? "v" + version : null;
    private static bool TryParseOfficialVersion(string? value, out Version? version) =>
        TryParseVersionCore(value, allowCommunityTinySuffix: false, out version);

    private static bool TryParseVersionCore(string? value, bool allowCommunityTinySuffix, out Version? version)
    {
        version = null;
        if (string.IsNullOrWhiteSpace(value)) return false;
        string suffix = allowCommunityTinySuffix ? @"(?:-tiny\.by\.admon\.\d+)?" : string.Empty;
        Match match = Regex.Match(value.Trim(), $@"^v?(?<version>\d+\.\d+\.\d+(?:\.\d+)?){suffix}$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
        return match.Success && Version.TryParse(match.Groups["version"].Value, out version) && version is not null;
    }

    private static string ExtractCommunityBuildSuffix(string? value)
    {
        Match match = Regex.Match(value?.Trim() ?? string.Empty, @"(-tiny\.by\.admon\.\d+)$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
        return match.Success ? match.Groups[1].Value : string.Empty;
    }

    private static int? CommunityBuildNumber(string? value)
    {
        Match match = Regex.Match(value?.Trim() ?? string.Empty, @"-tiny\.by\.admon\.(?<build>\d+)$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
        return match.Success && int.TryParse(match.Groups["build"].Value, out int build) ? build : null;
    }

    private static HttpClient CreateClient()
    {
        HttpClient client = new() { Timeout = TimeSpan.FromSeconds(10) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("RouterPilot/3.0");
        return client;
    }

    private void Publish(TailscaleMaintenanceSnapshot value, long generation)
    {
        if (generation != Interlocked.Read(ref _generation)) return;
        Current = value;
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
