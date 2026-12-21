using System;
using System.ComponentModel;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using RouterPilot.Models;

namespace RouterPilot.Services;

public sealed class FirmwareUpdateService : INotifyPropertyChanged
{
    private static readonly TimeSpan AutomaticCheckInterval = TimeSpan.FromHours(24);
    private readonly SettingsService _settingsService;
    private readonly IRouterManagerProvider _routerManagerProvider;
    private readonly NotificationService _notificationService;
    private readonly TimelineService _timelineService;
    private readonly GlInetFirmwareCatalogService _catalogService;
    private readonly IActiveRouterContext _activeRouter;
    private readonly SemaphoreSlim _checkGate = new(1, 1);
    private FirmwareUpdateCheck _current;
    private bool _isChecking;
    private bool _hasAuthoritativeCurrentVersion;

    public FirmwareUpdateService(SettingsService settingsService,
        IRouterManagerProvider routerManagerProvider,
        NotificationService notificationService,
        TimelineService timelineService,
        GlInetFirmwareCatalogService catalogService,
        IActiveRouterContext activeRouter)
    {
        _settingsService = settingsService;
        _routerManagerProvider = routerManagerProvider;
        _notificationService = notificationService;
        _timelineService = timelineService;
        _catalogService = catalogService;
        _activeRouter = activeRouter;
        _current = LoadForActiveProfile();
    }

    public FirmwareUpdateCheck Current => _current;
    public bool IsChecking => _isChecking;
    public event PropertyChangedEventHandler? PropertyChanged;

    public async Task<(string? Notes, DateTimeOffset? Date)> GetReleaseNotesAsync(string model, string version, CancellationToken cancellationToken = default)
    {
        GlInetFirmwareRelease? release = await _catalogService.GetReleaseAsync(model, version, cancellationToken: cancellationToken);
        return (release?.ReleaseNotes, release?.ReleaseDate);
    }

    public void ResetForRouterSession()
    {
        // Do not carry a prior profile's result into a new router session.
        // Existing global v3.0.5 storage is intentionally not reused because
        // it lacks a trustworthy router identity.
        _current = LoadForActiveProfile();
        _hasAuthoritativeCurrentVersion = false;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Current)));
    }

    public Task CheckAutomaticallyAsync(RouterManager router,
        CancellationToken cancellationToken = default)
    {
        if (_current.LastChecked is { } checkedAt &&
            DateTimeOffset.UtcNow - checkedAt < AutomaticCheckInterval)
        {
            return Task.CompletedTask;
        }

        // CheckFirmwareUpdateAsync is the authoritative GL.iNet firmware source.
        // Do not compare its version against LuCI/OpenWrt release information.
        return CheckAsync(router, null, null, _activeRouter.CurrentProfileId, _activeRouter.Version, cancellationToken);
    }

    public async Task CheckManuallyAsync(string? knownCurrentVersion = null,
        string? knownModel = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            string profileId = _activeRouter.CurrentProfileId;
            long routerContextVersion = _activeRouter.Version;
            RouterManager router = await _routerManagerProvider.GetRouterManagerAsync(cancellationToken);
            if (!IsCurrentRouter(profileId, routerContextVersion)) return;
            await CheckAsync(router, knownCurrentVersion, knownModel, profileId, routerContextVersion, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            string profileId = _activeRouter.TryGetCurrentProfileId(out string currentProfileId) ? currentProfileId : string.Empty;
            long routerContextVersion = _activeRouter.Version;
            var failed = new FirmwareUpdateCheck
            {
                RouterProfileId = profileId,
                CurrentVersion = _current.CurrentVersion,
                Status = FirmwareUpdateCheckStatus.Error,
                LastChecked = DateTimeOffset.UtcNow,
                ErrorCategory = ClassifyFailure(exception)
            };
            if (profileId.Length > 0)
                await PersistAsync(failed, profileId, routerContextVersion);
            await RecordFailureAsync(failed, profileId);
        }
    }

    private async Task CheckAsync(RouterManager router, string? knownCurrentVersion, string? knownModel,
        string profileId, long routerContextVersion, CancellationToken cancellationToken)
    {
        await _checkGate.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            if (!IsCurrentRouter(profileId, routerContextVersion)) return;
            System.Diagnostics.Debug.WriteLine("Firmware update check started (GL.iNet read-only RPC).");
            SetChecking(true);
            FirmwareUpdateCheck result = await router.CheckFirmwareUpdateAsync(cancellationToken);
            if (!IsCurrentRouter(profileId, routerContextVersion)) return;
            result.RouterProfileId = profileId;
            result.RouterModel = GlInetFirmwareCatalogService.NormalizeModel(
                !string.IsNullOrWhiteSpace(knownModel) ? knownModel : result.RouterModel);
            if (string.IsNullOrWhiteSpace(result.CurrentVersion))
                result.CurrentVersion = knownCurrentVersion ?? string.Empty;

            if (!string.IsNullOrWhiteSpace(knownModel))
            {
                try
                {
                    // The router RPC remains the primary source. The public
                    // catalog is only a fallback when the router supplied an
                    // explicit branch and the catalog entry has that same
                    // branch. This blocks an OP25/custom/partner build from
                    // being compared to a numerically newer generic release.
                    GlInetFirmwareRelease? release = await _catalogService.GetLatestAsync(knownModel, cancellationToken: cancellationToken);
                    if (!IsCurrentRouter(profileId, routerContextVersion)) return;
                    if (release is not null && FirmwareBranchIdentity.Matches(result.CurrentBranch, release.Branch))
                    {
                        result.LatestVersion = release.Version;
                        result.LatestBranch = release.Branch ?? string.Empty;
                        result.ReleaseChannel = release.Stage;
                        result.ReleaseDate = release.ReleaseDate;
                        result.DownloadUrl = release.DownloadUrl;
                        result.ReleaseNotes = release.ReleaseNotes;
                        result.Status = RouterManager.TryCompareFirmwareVersions(result.CurrentVersion, result.LatestVersion, out int comparison)
                            ? comparison < 0 ? FirmwareUpdateCheckStatus.UpdateAvailable : FirmwareUpdateCheckStatus.UpToDate
                            : FirmwareUpdateCheckStatus.Error;
                        result.ErrorCategory = result.Status == FirmwareUpdateCheckStatus.Error ? "version-comparison-unavailable" : null;
                        System.Diagnostics.Debug.WriteLine($"GL.iNet public firmware lookup completed for model family {GlInetFirmwareCatalogService.NormalizeModel(knownModel)}: {result.Status}.");
                    }
                    else if (release is not null && result.Status != FirmwareUpdateCheckStatus.UpdateAvailable)
                    {
                        result.Status = FirmwareUpdateCheckStatus.NotAvailable;
                        result.ErrorCategory = FirmwareBranchIdentity.IsConfirmed(result.CurrentBranch)
                            ? "catalog-branch-mismatch"
                            : "branch-unconfirmed";
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    System.Diagnostics.Debug.WriteLine($"GL.iNet public firmware lookup failed ({ClassifyFailure(exception)}).");
                    if (result.Status == FirmwareUpdateCheckStatus.Error || string.IsNullOrWhiteSpace(result.LatestVersion))
                    {
                        result.Status = FirmwareUpdateCheckStatus.Error;
                        result.ErrorCategory = "catalog-" + ClassifyFailure(exception);
                    }
                }
            }

            FirmwareUpdateCheck previous = _current;
            await PersistAsync(result, profileId, routerContextVersion);
            if (!IsCurrentRouter(profileId, routerContextVersion)) return;
            System.Diagnostics.Debug.WriteLine($"Firmware update check completed: {result.Status}; current={(!string.IsNullOrWhiteSpace(result.CurrentVersion) ? "available" : "missing")}; latest={(!string.IsNullOrWhiteSpace(result.LatestVersion) ? "available" : "not returned") }.");

            // A persisted value may predate the authoritative GL.iNet firmware
            // source. The first successful result establishes this session's
            // baseline; only later GL.iNet A → B transitions are changes.
            bool recordFirmwareChange = _hasAuthoritativeCurrentVersion &&
                !string.IsNullOrWhiteSpace(previous.CurrentVersion) &&
                !string.IsNullOrWhiteSpace(result.CurrentVersion) &&
                !string.Equals(previous.CurrentVersion, result.CurrentVersion, StringComparison.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(result.CurrentVersion))
            {
                _hasAuthoritativeCurrentVersion = true;
            }

            if (recordFirmwareChange)
            {
                bool completedAdvertisedUpdate = string.Equals(previous.LatestVersion, result.CurrentVersion,
                    StringComparison.OrdinalIgnoreCase);
                await _timelineService.AddAsync(new TimelineEvent
                {
                    Category = TimelineCategory.Firmware,
                    EventType = completedAdvertisedUpdate ? TimelineEventType.FirmwareUpdateCompleted : TimelineEventType.FirmwareChanged,
                    Title = completedAdvertisedUpdate ? "Firmware update completed" : "Router firmware changed",
                    Message = $"{previous.CurrentVersion} → {result.CurrentVersion}.",
                    Severity = TimelineSeverity.Success,
                    Source = "Firmware check",
                    DeduplicationKey = $"firmware-changed:{profileId}:{previous.CurrentVersion}:{result.CurrentVersion}"
                });
            }

            if (result.Status == FirmwareUpdateCheckStatus.UpdateAvailable)
            {
                AppSettings settings = _settingsService.Load();
                await _timelineService.AddAsync(new TimelineEvent
                {
                    Category = TimelineCategory.Firmware,
                    EventType = TimelineEventType.FirmwareUpdateAvailable,
                    Title = "Router firmware update available",
                    Message = $"Current: {result.CurrentVersion}; latest: {result.LatestVersion}.",
                    Severity = TimelineSeverity.Information,
                    Source = "Firmware check",
                    DeduplicationKey = $"firmware-update:{profileId}:{result.LatestVersion}"
                });
                settings.LastNotifiedFirmwareVersionsByProfile ??= new(StringComparer.Ordinal);
                if (settings.LastNotifiedFirmwareVersionsByProfile.TryGetValue(profileId, out string? notifiedVersion) &&
                    string.Equals(notifiedVersion, result.LatestVersion,
                        StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                bool delivered = await _notificationService.AddAsync(new AppNotification
                {
                    Title = "Router firmware update available",
                    Message = $"Current: {result.CurrentVersion}; latest: {result.LatestVersion}.",
                    Severity = NotificationSeverity.Information,
                    Category = NotificationCategory.Firmware,
                    EventType = NotificationEventType.FirmwareUpdateAvailable,
                    DeduplicationKey = $"FirmwareUpdate-{profileId}-{result.LatestVersion}"
                });

                if (delivered)
                {
                    settings.LastNotifiedFirmwareVersionsByProfile[profileId] = result.LatestVersion;
                    settings.FirmwareUpdateChecksByProfile[profileId] = result;
                    _settingsService.Save(settings);
                }
            }
            else if (result.Status == FirmwareUpdateCheckStatus.UpToDate)
            {
                AppSettings settings = _settingsService.Load();
                settings.LastNotifiedFirmwareVersionsByProfile ??= new(StringComparer.Ordinal);
                if (settings.LastNotifiedFirmwareVersionsByProfile.Remove(profileId))
                {
                    settings.FirmwareUpdateChecksByProfile[profileId] = result;
                    _settingsService.Save(settings);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            System.Diagnostics.Debug.WriteLine($"Firmware update check failed ({ClassifyFailure(exception)}).");
            var failed = new FirmwareUpdateCheck
            {
                CurrentVersion = knownCurrentVersion ?? _current.CurrentVersion,
                Status = FirmwareUpdateCheckStatus.Error,
                LastChecked = DateTimeOffset.UtcNow,
                ErrorCategory = ClassifyFailure(exception)
            };
            if (IsCurrentRouter(profileId, routerContextVersion))
            {
                await PersistAsync(failed, profileId, routerContextVersion);
                await RecordFailureAsync(failed, profileId);
            }
        }
        finally
        {
            SetChecking(false);
            _checkGate.Release();
        }
    }

    private Task PersistAsync(FirmwareUpdateCheck result, string profileId, long routerContextVersion)
    {
        if (!IsCurrentRouter(profileId, routerContextVersion)) return Task.CompletedTask;
        _current = result;
        AppSettings settings = _settingsService.Load();
        settings.FirmwareUpdateChecksByProfile ??= new(StringComparer.Ordinal);
        settings.FirmwareUpdateChecksByProfile[profileId] = result;
        _settingsService.Save(settings);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Current)));
        return Task.CompletedTask;
    }

    private FirmwareUpdateCheck LoadForActiveProfile()
    {
        if (!_activeRouter.TryGetCurrentProfileId(out string profileId))
            return new FirmwareUpdateCheck();
        AppSettings settings = _settingsService.Load();
        if (settings.FirmwareUpdateChecksByProfile is not null &&
            settings.FirmwareUpdateChecksByProfile.TryGetValue(profileId, out FirmwareUpdateCheck? cached) &&
            string.Equals(cached.RouterProfileId, profileId, StringComparison.Ordinal))
            return cached;
        return new FirmwareUpdateCheck { RouterProfileId = profileId };
    }

    private bool IsCurrentRouter(string profileId, long routerContextVersion) =>
        _activeRouter.Version == routerContextVersion &&
        string.Equals(_activeRouter.CurrentProfileId, profileId, StringComparison.Ordinal);

    private async Task RecordFailureAsync(FirmwareUpdateCheck failed, string profileId)
    {
        await _timelineService.AddAsync(new TimelineEvent
        {
            Category = TimelineCategory.Firmware,
            EventType = TimelineEventType.FirmwareCheckFailed,
            Title = "Firmware check failed",
            Message = "RouterPilot could not check for firmware updates.",
            Severity = TimelineSeverity.Error,
            Source = "Firmware check",
            DeduplicationKey = $"firmware-check-failed:{profileId}:{failed.ErrorCategory}:{DateTimeOffset.UtcNow:yyyyMMddHH}"
        });
    }

    private void SetChecking(bool checking)
    {
        _isChecking = checking;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsChecking)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Current)));
    }

    private static string ClassifyFailure(Exception exception) => exception switch
    {
        HttpRequestException => "network",
        TaskCanceledException => "timeout",
        _ => "router-rpc"
    };
}
