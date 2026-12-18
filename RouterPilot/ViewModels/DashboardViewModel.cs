using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using RouterPilot.Models;
using RouterPilot.Presentation;
using RouterPilot.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using LiveChartsCore;
using LiveChartsCore.Kernel;
using LiveChartsCore.Painting;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using SkiaSharp;

namespace RouterPilot.ViewModels
{
    public partial class DashboardViewModel : ObservableObject
    {
        private sealed record TimedTrafficPoint(DateTimeOffset TimestampUtc, double MegabitsPerSecond);

        private readonly IClientDisplayNameService _displayNames;
        private readonly ClientInventoryState? _clientInventory;
        private readonly IActiveRouterContext? _activeRouter;
        private const int TrafficHistoryCapacity = 60;
        private const int HealthHistoryCapacity = 60;
        private const int TrafficSampleIntervalSeconds = 2;
        private static readonly TimeSpan OverviewTrafficWindow = TimeSpan.FromMinutes(2);
        private const double OverviewTrafficMinimumScaleMbps = 0.25d;
        private const int QueryHistoryCapacity = 120;
        private string _queryHistoryTimeUnits = "hours";
        private readonly ObservableCollection<WifiSignalMapPoint> _wifiSignalMapPoints = new();
        private readonly ObservableCollection<double> _wifi24Distribution = [0];
        private readonly ObservableCollection<double> _wifi5Distribution = [0];
        private readonly ObservableCollection<double> _wifi6Distribution = [0];
        private readonly ObservableCollection<double> _wifiUnknownDistribution = [0];
        private readonly PieSeries<double> _wifi24BandSeries;
        private readonly PieSeries<double> _wifi5BandSeries;
        private readonly PieSeries<double> _wifi6BandSeries;
        private readonly PieSeries<double> _wifiUnknownBandSeries;
        private readonly ObservableCollection<TimedTrafficPoint> _overviewDownloadHistory = new();
        private readonly ObservableCollection<TimedTrafficPoint> _overviewUploadHistory = new();
        private readonly ObservableCollection<TimedTrafficPoint> _overviewLatestDownload = new();
        private readonly ObservableCollection<TimedTrafficPoint> _overviewLatestUpload = new();
        // Stable chart coordinates are elapsed seconds from the first sample in
        // the active router context. LiveCharts caches point mappings, so a
        // mapping that subtracts a changing "now" value collapses old geometry
        // at the right edge instead of moving it through the rolling window.
        private DateTimeOffset? _overviewTrafficTimelineOriginUtc;
        private double _overviewTrafficTimelineEndSeconds;
        private double _overviewTrafficScaleMaxMbps = OverviewTrafficMinimumScaleMbps;

        //
        // Router
        //

        [ObservableProperty]
        private bool routerConnected;

        [ObservableProperty]
        private bool headerRouterConnecting;

        [ObservableProperty]
        private NetworkHealthSnapshot networkHealth = NetworkHealthSnapshot.Loading;

        [ObservableProperty]
        private RouterAdvancedSnapshot advancedRouterSnapshot = RouterAdvancedSnapshot.Unknown;

        [ObservableProperty]
        private NetworkHealthViewSnapshot networkHealthView = new(
            "Initializing",
            RouterPilotStatus.Pending,
            "Waiting for the existing router refresh.",
            []);

        public TrafficProcessingSnapshot TrafficProcessing => TrafficProcessingProjection.Create(AdvancedRouterSnapshot);
        public string TrafficAccelerationSummary => TrafficProcessingProjection.AccelerationSummary(TrafficProcessing);
        public string AdvancedNetworkModeDisplay => AdvancedRouterSnapshot.NetworkMode switch
        {
            "router" => "Router",
            "ap" or "access_point" or "access-point" => "Access Point",
            "extender" => "Extender",
            "wds" => "WDS",
            "Unknown" or "" => "Unknown",
            var value => value
        };
        public string AdvancedIoTDisplay => FormatObservedBoolean(AdvancedRouterSnapshot.IoTEnabled);
        public string AdvancedGuestDisplay => FormatObservedBoolean(AdvancedRouterSnapshot.GuestEnabled);
        public string AdvancedNatDisplay => FormatObservedBoolean(AdvancedRouterSnapshot.NatMasquerade);
        public string AdvancedNatIpv6Display => FormatObservedBoolean(AdvancedRouterSnapshot.NatMasqueradeIpv6);
        public string AdvancedSqmDisplay => FormatObservedBoolean(AdvancedRouterSnapshot.SqmEnabled);
        public string AdvancedSqmQueueDisplay => FormatQueueDiscipline(AdvancedRouterSnapshot.SqmQueueDiscipline);
        public string AdvancedSqmDownloadDisplay => FormatBandwidth(AdvancedRouterSnapshot.SqmDownload);
        public string AdvancedSqmUploadDisplay => FormatBandwidth(AdvancedRouterSnapshot.SqmUpload);
        public string AdvancedDpiDisplay => FormatDpi(AdvancedRouterSnapshot.DpiConfigured, AdvancedRouterSnapshot.DpiRunning);
        public string AdvancedSqmDetails =>
            $"Download shaping: {FormatObservedText(AdvancedRouterSnapshot.SqmDownload)} • Upload shaping: {FormatObservedText(AdvancedRouterSnapshot.SqmUpload)}";

        private static string FormatObservedBoolean(bool? value) => value switch
        {
            true => "Enabled",
            false => "Disabled",
            _ => "Unknown"
        };

        private static string FormatObservedText(string value) =>
            string.IsNullOrWhiteSpace(value) || value == "Unknown" ? "Unavailable" : value;

        private static string FormatQueueDiscipline(string value) => value.Trim().ToLowerInvariant() switch
        {
            "cake" => "CAKE",
            "fq_codel" or "fq-codel" => "FQ-CoDel",
            "" or "unknown" => "Unknown",
            var other => other
        };

        private static string FormatBandwidth(string value)
        {
            if (!long.TryParse(value, out long kbit) || kbit < 0)
                return FormatObservedText(value);
            if (kbit % 1000 == 0)
                return $"{kbit / 1000} Mbps";
            return $"{kbit / 1000d:0.###} Mbps";
        }

        private static string FormatRuntime(bool? value) => value switch
        {
            true => "Running",
            false => "Stopped",
            _ => "Unknown"
        };

        private static string FormatDpi(bool? configured, bool? running)
        {
            string configuredText = configured switch { true => "Enabled", false => "Disabled", _ => "Unknown" };
            string runtimeText = FormatRuntime(running);
            return configured is null ? runtimeText : $"{configuredText} · {runtimeText}";
        }

        public string NetworkHealthViewColour =>
            RouterPilotStatusPresentation.Colour(NetworkHealthView.OverallSeverity);

        public IReadOnlyList<NetworkHealthCoreCondition> OverviewCoreConditions =>
            NetworkHealthViewProjection.CreateCoreConditions(NetworkHealthView);

        [ObservableProperty]
        private OverviewCurrentDeviceSnapshot currentDeviceSnapshot = OverviewCurrentDeviceSnapshot.Waiting;

        public string NetworkHealthColour => RouterPilotStatusPresentation.Colour(NetworkHealth.OverallState switch
        {
            NetworkHealthState.Healthy => RouterPilotStatus.Active,
            NetworkHealthState.Critical => RouterPilotStatus.Error,
            NetworkHealthState.Attention => RouterPilotStatus.Pending,
            _ => RouterPilotStatus.NotAvailable
        });

        public string NetworkHealthInternetSummary => InternetStatusText;

        partial void OnAdvancedRouterSnapshotChanged(RouterAdvancedSnapshot value)
        {
            OnPropertyChanged(nameof(TrafficProcessing));
            OnPropertyChanged(nameof(TrafficAccelerationSummary));
            OnPropertyChanged(nameof(AdvancedNetworkModeDisplay));
            OnPropertyChanged(nameof(AdvancedIoTDisplay));
            OnPropertyChanged(nameof(AdvancedGuestDisplay));
            OnPropertyChanged(nameof(AdvancedNatDisplay));
            OnPropertyChanged(nameof(AdvancedNatIpv6Display));
            OnPropertyChanged(nameof(AdvancedSqmDisplay));
            OnPropertyChanged(nameof(AdvancedSqmQueueDisplay));
            OnPropertyChanged(nameof(AdvancedSqmDownloadDisplay));
            OnPropertyChanged(nameof(AdvancedSqmUploadDisplay));
            OnPropertyChanged(nameof(AdvancedDpiDisplay));
        }
        public string NetworkHealthWanSummary => InternetConnected ? "Connected" : "Unavailable";
        public string NetworkHealthPublicIpSummary => PublicIpStatus == PublicIpStatus.Available ? "Available" : "Unavailable";
        public string NetworkHealthAdGuardSummary => AdGuardStatusText;
        public string NetworkHealthRouterSummary => $"CPU {CpuUsageDisplay} • Memory {MemoryUsage}";
        public string NetworkHealthVpnSummary => IsVpnConnected ? $"{VpnSummary.ProfileName} • {VpnSummary.Location}" : "Disconnected";

        [ObservableProperty]
        private string routerModel = "-";

        [ObservableProperty]
        private string firmwareVersion = "-";

        // OpenWrt's board release and the GL.iNet firmware release are
        // separate values. Keep both so UI surfaces cannot label the former
        // as the installed vendor firmware.
        [ObservableProperty]
        private string routerFirmwareVersion = "-";

        [ObservableProperty]
        private string routerKernelVersion = "-";

        [ObservableProperty]
        private string routerArchitecture = "-";

        // Cached state supplied by FirmwareUpdateService; the dashboard never initiates
        // firmware I/O and only uses this confirmed result for presentation/scoring.
        [ObservableProperty]
        private FirmwareUpdateCheckStatus firmwareUpdateStatus = FirmwareUpdateCheckStatus.NotAvailable;

        [ObservableProperty]
        private string firmwareLatestVersion = string.Empty;

        public bool FirmwareUpdateAvailable => FirmwareUpdateStatus == FirmwareUpdateCheckStatus.UpdateAvailable;

        [ObservableProperty]
        private string hostname = "-";

        [ObservableProperty]
        private string uptime = "-";

        [ObservableProperty]
        private string cpuUsage = "-";

        [ObservableProperty]
        private double? temperatureCelsius;

        /// <summary>Theme-independent, user-facing presentation of native Celsius telemetry.</summary>
        public string Temperature => _temperatureDisplay.Format(TemperatureCelsius);

        [ObservableProperty]
        private string loadAverage = "-";

        [ObservableProperty]
        private double cpuPercentage;

        [ObservableProperty]
        private bool cpuUtilisationPending;

        [ObservableProperty]
        private string memoryUsage = "-";

        [ObservableProperty]
        private string memoryTotal = "-";

        // These are presentation copies of the existing RouterInfo memory snapshot.
        // They do not initiate router reads or participate in metric sampling.
        [ObservableProperty]
        private string memoryUsed = "-";

        [ObservableProperty]
        private string memoryAvailable = "-";

        [ObservableProperty]
        private string memoryBuffered = "-";

        [ObservableProperty]
        private string memoryCache = "-";

        [ObservableProperty]
        private double memoryPercentage;

        public bool HasMemoryDetails =>
            IsKnownMemoryDetail(MemoryTotal) || IsKnownMemoryDetail(MemoryUsed) || IsKnownMemoryDetail(MemoryAvailable) ||
            IsKnownMemoryDetail(MemoryBuffered) || IsKnownMemoryDetail(MemoryCache);

        public string MemoryDetailsText =>
            $"Used: {MemoryUsed}\nAvailable: {MemoryAvailable}\nBuffered: {MemoryBuffered}\nCached: {MemoryCache}";

        /// <summary>
        /// Applies one already-normalized router memory observation as a single
        /// presentation generation. Consumers never see a new percentage with
        /// detail values from the preceding router refresh.
        /// </summary>
        public void ApplyMemoryTelemetry(RouterInfo info)
        {
            ArgumentNullException.ThrowIfNull(info);
            ApplyMemoryTelemetry(
                info.MemoryUsage,
                info.MemoryUsagePercentage,
                info.MemoryTotal,
                info.MemoryUsed,
                info.MemoryAvailable,
                info.MemoryBuffered,
                info.MemoryCache);
        }

        public void ClearMemoryTelemetry() =>
            ApplyMemoryTelemetry("-", null, "-", "-", "-", "-", "-");

#pragma warning disable MVVMTK0034 // Deliberately batch generated-property backing fields before raising notifications.
        private void ApplyMemoryTelemetry(
            string usage,
            double? usagePercentage,
            string total,
            string used,
            string available,
            string buffered,
            string cached)
        {
            double percentage = usagePercentage is double value && double.IsFinite(value)
                ? Math.Clamp(value, 0, 100)
                : 0;
            bool usageChanged = memoryUsage != usage;
            bool totalChanged = memoryTotal != total;
            bool usedChanged = memoryUsed != used;
            bool availableChanged = memoryAvailable != available;
            bool bufferedChanged = memoryBuffered != buffered;
            bool cachedChanged = memoryCache != cached;
            bool percentageChanged = memoryPercentage != percentage;

            memoryUsage = usage;
            memoryTotal = total;
            memoryUsed = used;
            memoryAvailable = available;
            memoryBuffered = buffered;
            memoryCache = cached;
            memoryPercentage = percentage;

            if (usageChanged) OnPropertyChanged(nameof(MemoryUsage));
            if (totalChanged) OnPropertyChanged(nameof(MemoryTotal));
            if (usedChanged) OnPropertyChanged(nameof(MemoryUsed));
            if (availableChanged) OnPropertyChanged(nameof(MemoryAvailable));
            if (bufferedChanged) OnPropertyChanged(nameof(MemoryBuffered));
            if (cachedChanged) OnPropertyChanged(nameof(MemoryCache));
            if (percentageChanged) OnPropertyChanged(nameof(MemoryPercentage));

            if (totalChanged || usedChanged || availableChanged || bufferedChanged || cachedChanged)
                NotifyMemoryDetailsChanged();

            if (percentageChanged && MemoryUsage != "-")
            {
                AddHistoryPoint(MemoryHistory, percentage);
                UpdateSparklineAxis(MemoryHistory, MemorySparklineYAxes[0]);
                OnPropertyChanged(nameof(HasMemoryTrend));
                OnPropertyChanged(nameof(IsMemoryTrendCollecting));
            }

            if (usageChanged || totalChanged || usedChanged || availableChanged || bufferedChanged || cachedChanged || percentageChanged)
            {
                NotifyResourceHealthChanged();
                OnPropertyChanged(nameof(NetworkHealthRouterSummary));
            }
        }
#pragma warning restore MVVMTK0034

        private static bool IsKnownMemoryDetail(string? value) =>
            !string.IsNullOrWhiteSpace(value) && value != "-";

        [ObservableProperty]
        private string storageUsage = "-";

        [ObservableProperty]
        private double storagePercentage;

        [ObservableProperty]
        private string storageUsed = "-";

        [ObservableProperty]
        private string storageAvailable = "-";

        [ObservableProperty]
        private string storageTotal = "-";

        [ObservableProperty]
        private string storageMountPoint = "-";

        private DashboardHealthProjection CurrentHealthProjection => DashboardHealthProjection.Create(new DashboardHealthInput(
            RouterConnected,
            InternetConnected,
            IsAdGuardAvailable,
            IsAdGuardExpectedForOverallHealth,
            CpuPercentage,
            CpuUtilisationPending,
            MemoryPercentage,
            StoragePercentage,
            FirmwareUpdateAvailable,
            FirmwareUpdateStatus,
            FirmwareLatestVersion));

        [ObservableProperty]
        private bool includeAdGuardHomeInRouterHealth;

        public bool IsAdGuardExpectedForOverallHealth => IncludeAdGuardHomeInRouterHealth;

        public int RouterHealthScore => CurrentHealthProjection.Score;
        public string RouterHealthState => CurrentHealthProjection.State;
        public string RouterHealthSummary => CurrentHealthProjection.Summary;
        public string RouterHealthColour => CurrentHealthProjection.Colour;
        public IReadOnlyList<string> RouterHealthAttentionReasons => CurrentHealthProjection.AttentionReasons;
        public IReadOnlyList<string> RouterHealthHealthyConditions => CurrentHealthProjection.HealthyConditions;

        public string RouterHealthAttentionText => string.Join(Environment.NewLine, RouterHealthAttentionReasons.Select(reason => $"• {reason}"));
        public string RouterHealthHealthyText => string.Join(Environment.NewLine, RouterHealthHealthyConditions.Select(condition => $"• {condition}"));

        public string RouterLastRebootEstimate
        {
            get
            {
                if (!TryParseUptime(Uptime, out TimeSpan uptime)) return RouterPilotStatusPresentation.NotAvailable;
                return $"Approximately {DateTimeOffset.Now - uptime:dd MMM yyyy HH:mm}";
            }
        }

        private static bool TryParseUptime(string? value, out TimeSpan uptime)
        {
            uptime = default;
            if (string.IsNullOrWhiteSpace(value) || value == "-") return false;
            Match day = Regex.Match(value, @"(?<value>\d+)\s*day", RegexOptions.IgnoreCase);
            Match hour = Regex.Match(value, @"(?<value>\d+)\s*hour", RegexOptions.IgnoreCase);
            Match minute = Regex.Match(value, @"(?<value>\d+)\s*min", RegexOptions.IgnoreCase);
            if (day.Success || hour.Success || minute.Success)
            {
                uptime = TimeSpan.FromDays(day.Success ? int.Parse(day.Groups["value"].Value) : 0)
                    + TimeSpan.FromHours(hour.Success ? int.Parse(hour.Groups["value"].Value) : 0)
                    + TimeSpan.FromMinutes(minute.Success ? int.Parse(minute.Groups["value"].Value) : 0);
                return uptime > TimeSpan.Zero;
            }
            return TimeSpan.TryParse(value, out uptime);
        }

        public string CpuHealthText =>
            CpuPercentage >= 90
                ? "High usage"
                : CpuPercentage >= 70
                    ? "Elevated"
                    : CpuPercentage > 0
                        ? "Healthy"
                        : CpuUtilisationPending
                            ? RouterPilotStatusPresentation.Pending
                            : RouterPilotStatusPresentation.NotAvailable;

        public string CpuHealthColour =>
            CpuPercentage >= 90
                ? RouterPilotStatusPresentation.Colour(RouterPilotStatus.Error)
                : CpuPercentage >= 70
                    ? RouterPilotStatusPresentation.Colour(RouterPilotStatus.Pending)
                    : CpuPercentage > 0
                        ? RouterPilotStatusPresentation.Colour(RouterPilotStatus.Active)
                        : RouterPilotStatusPresentation.Colour(
                            CpuUtilisationPending
                                ? RouterPilotStatus.Pending
                                : RouterPilotStatus.NotAvailable);

        public string CpuUsageDisplay => CpuUtilisationPending
            ? RouterPilotStatusPresentation.Pending
            : CpuPercentage >= 0 && CpuUsage != "-"
                ? CpuUsage
                : RouterPilotStatusPresentation.NotAvailable;

        public string MemoryHealthText =>
            MemoryPercentage >= 90
                ? "High usage"
                : MemoryPercentage >= 75
                    ? "Elevated"
                    : MemoryPercentage > 0
                        ? "Healthy"
                        : RouterPilotStatusPresentation.NotAvailable;

        public string MemoryHealthColour =>
            MemoryPercentage >= 90
                ? RouterPilotStatusPresentation.Colour(RouterPilotStatus.Error)
                : MemoryPercentage >= 75
                    ? RouterPilotStatusPresentation.Colour(RouterPilotStatus.Pending)
                    : MemoryPercentage > 0
                        ? RouterPilotStatusPresentation.Colour(RouterPilotStatus.Active)
                        : RouterPilotStatusPresentation.Colour(RouterPilotStatus.NotAvailable);

        public string StorageHealthText =>
            StoragePercentage >= 90
                ? "Nearly full"
                : StoragePercentage >= 75
                    ? "Elevated"
                    : StoragePercentage > 0
                        ? "Healthy"
                        : RouterPilotStatusPresentation.NotAvailable;

        public string StorageHealthColour =>
            StoragePercentage >= 90
                ? RouterPilotStatusPresentation.Colour(RouterPilotStatus.Error)
                : StoragePercentage >= 75
                    ? RouterPilotStatusPresentation.Colour(RouterPilotStatus.Pending)
                    : StoragePercentage > 0
                        ? RouterPilotStatusPresentation.Colour(RouterPilotStatus.Active)
                        : RouterPilotStatusPresentation.Colour(RouterPilotStatus.NotAvailable);

        public string StorageTelemetryDisplay => StorageUsage is not (null or "-") ? "Available" : "Unknown";
        public string ExternalStorageDisplay => !ExternalStorageInventoryLoaded
            ? "Unknown"
            : ExternalStorage.Count > 0 ? "Available" : "No external storage currently observed";
        public string FileSharingDisplay => !FileSharingInventoryLoaded ? "Unknown" : SambaShares.Count > 0 ? "Configured" : "No shares configured";
        public string FileSharingSharesDisplay => !FileSharingInventoryLoaded ? "—" : SambaShares.Count.ToString("N0");
        public ObservableCollection<MountedStorageInfo> ExternalStorage { get; } = new();
        public ObservableCollection<StorageDeviceInfo> AttachedStorage { get; } = new();
        public ObservableCollection<SambaShareInfo> SambaShares { get; } = new();
        public bool FileSharingInventoryLoaded { get; private set; }
        public string ExternalStorageInventoryDisplay => !ExternalStorageInventoryLoaded ? "Unknown" : ExternalStorage.Count.ToString("N0");
        public bool ExternalStorageInventoryLoaded { get; private set; }

        public void UpdateExternalStorage(IEnumerable<MountedStorageInfo>? storage, bool loaded, IEnumerable<StorageDeviceInfo>? attached = null, IEnumerable<SambaShareInfo>? shares = null, bool fileSharingLoaded = false)
        {
            ExternalStorage.Clear();
            foreach (MountedStorageInfo item in storage ?? Enumerable.Empty<MountedStorageInfo>()) ExternalStorage.Add(item);
            AttachedStorage.Clear();
            foreach (StorageDeviceInfo item in attached ?? Enumerable.Empty<StorageDeviceInfo>()) AttachedStorage.Add(item);
            SambaShares.Clear();
            foreach (SambaShareInfo item in shares ?? Enumerable.Empty<SambaShareInfo>()) SambaShares.Add(item);
            FileSharingInventoryLoaded = fileSharingLoaded;
            ExternalStorageInventoryLoaded = loaded;
            OnPropertyChanged(nameof(ExternalStorageInventoryDisplay));
            OnPropertyChanged(nameof(ExternalStorageInventoryLoaded));
            OnPropertyChanged(nameof(FileSharingDisplay)); OnPropertyChanged(nameof(FileSharingSharesDisplay));
        }

        public string TemperatureHealthText =>
            RouterTemperatureHealth.Text(RouterModel, TemperatureCelsius);

        public string TemperatureHealthColour =>
            RouterTemperatureHealth.Colour(RouterModel, TemperatureCelsius);

        public string TemperatureHealthToolTip =>
            RouterTemperatureHealth.ToolTip(RouterModel, TemperatureCelsius);


        //
        // AdGuard summary
        //

        [ObservableProperty]
        private bool adGuardRunning;

        [ObservableProperty]
        private AdGuardAvailabilityState adGuardAvailability =
            AdGuardAvailabilityState.Unavailable;

        [ObservableProperty]
        private AdGuardMaintenanceState adGuardMaintenanceState;

        [ObservableProperty]
        private bool adGuardProtectionEnabled;

        [ObservableProperty]
        private bool adGuardProtectionPaused;

        [ObservableProperty]
        private bool adGuardProtectionStatusKnown;

        [ObservableProperty]
        private string adGuardProtectionRemaining = "";

        [ObservableProperty]
        private string adGuardVersion = "-";

        [ObservableProperty]
        private string adGuardProcess = "-";

        [ObservableProperty]
        private string adGuardService = "-";

        [ObservableProperty]
        private string adGuardQueries = "-";

        [ObservableProperty]
        private string adGuardBlocked = "-";

        [ObservableProperty]
        private string adGuardBlockRate = "-";

        public double? AdGuardAverageProcessingTimeSeconds { get; private set; }
        private int _adGuardStatisticsQueries;
        private int _adGuardStatisticsBlocked;
        private bool _hasAdGuardStatistics;
        private DateTimeOffset? _adGuardStatisticsLastSuccessUtc;
        private bool _hasCompatibleBlockedHistory;
        private bool? _activitySeriesUsesBlockedHistory;
        private double _adGuardActivityScaleUpperBound;
        private StackedColumnSeries<AdGuardTimePoint>? _allowedActivitySeries;
        private StackedColumnSeries<AdGuardTimePoint>? _blockedActivitySeries;
        private ColumnSeries<AdGuardTimePoint>? _totalActivitySeries;

        public string AdGuardAverageProcessingMillisecondsDisplay =>
            AdGuardAverageProcessingTimeSeconds is double seconds && double.IsFinite(seconds) && seconds >= 0
                ? $"{seconds * 1000d:0.##} ms"
                : RouterPilotStatusPresentation.NotAvailable;
        public string AdGuardAllowedQueriesDisplay => _hasAdGuardStatistics
            ? (_adGuardStatisticsQueries - _adGuardStatisticsBlocked).ToString("N0")
            : RouterPilotStatusPresentation.NotAvailable;
        public string AdGuardAllowedPercentageDisplay => _hasAdGuardStatistics && _adGuardStatisticsQueries > 0
            ? $"{(double)(_adGuardStatisticsQueries - _adGuardStatisticsBlocked) / _adGuardStatisticsQueries * 100d:0.0}% allowed"
            : RouterPilotStatusPresentation.NotAvailable;
        public string AdGuardStatisticsPeriodDisplay => "Current AdGuard Home reporting window";

        private long? _adGuardPreviousQueries;
        private long? _adGuardPreviousBlocked;
        private long _adGuardSessionQueries;
        private long _adGuardSessionBlocked;
        private DateTime? _adGuardSessionStarted;
        private int _adGuardSessionSamples;
        public ObservableCollection<string> AdGuardSessionEvents { get; } = new();
        public string AdGuardSessionQueriesDisplay => _adGuardSessionSamples == 0 ? "—" : _adGuardSessionQueries.ToString("N0");
        public string AdGuardSessionBlockedDisplay => _adGuardSessionSamples == 0 ? "—" : _adGuardSessionBlocked.ToString("N0");
        public string AdGuardSessionAllowedDisplay => _adGuardSessionSamples == 0 ? "—" : (_adGuardSessionQueries - _adGuardSessionBlocked).ToString("N0");
        public string AdGuardSessionBlockRateDisplay => _adGuardSessionSamples == 0 ? "—" : _adGuardSessionQueries == 0 ? "0.0%" : $"{(double)_adGuardSessionBlocked / _adGuardSessionQueries * 100:0.0}%";
        public double AdGuardSessionBlockRatePercent => _adGuardSessionSamples == 0 || _adGuardSessionQueries == 0
            ? 0d
            : Math.Clamp((double)_adGuardSessionBlocked / _adGuardSessionQueries * 100d, 0d, 100d);
        public bool HasAdGuardSessionData => IsAdGuardAvailable && _adGuardSessionSamples > 0;
        public string AdGuardSessionInsight => !HasAdGuardSessionData
            ? "DNS session data is unavailable until a valid protection observation is received."
            : _adGuardSessionQueries == 0
                ? "No DNS requests were observed in this session."
                : $"{AdGuardSessionBlockRatePercent:0.#}% of observed DNS requests were blocked.";
        public string AdGuardSessionSamplesDisplay => _adGuardSessionSamples.ToString("N0");
        public string AdGuardSessionDurationDisplay => _adGuardSessionStarted is null ? "—" : FormatSessionDuration(DateTime.Now - _adGuardSessionStarted.Value);
        public string AdGuardSessionHistoryDisplay => AdGuardSessionEvents.Count == 0 ? "No Protection state changes observed this session." : string.Join("\n", AdGuardSessionEvents);


        //
        // AdGuard graph and rankings
        //

        public ObservableCollection<AdGuardTimePoint>
            AdGuardQueryHistory
        {
            get;
        } = new();

        public ISeries[] QueryHistorySeries { get; }

        // Dedicated series preserve the existing Overview and Analytics line charts.
        public ISeries[] AdGuardActivitySeries { get; private set; } = [];
        public Axis[] AdGuardActivityXAxes { get; }
        public Axis[] AdGuardActivityYAxes { get; }
        public Paint AdGuardActivityLegendTextPaint { get; private set; } = new SolidColorPaint(SKColors.Black);
        public Paint AdGuardActivityTooltipTextPaint { get; private set; } = new SolidColorPaint(SKColors.Black);
        public Paint AdGuardActivityTooltipBackgroundPaint { get; private set; } = new SolidColorPaint(SKColors.White);
        public bool HasAdGuardQueryHistory => AdGuardQueryHistory.Count > 0;
        public bool HasAdGuardAggregateStatistics => _hasAdGuardStatistics;
        public DateTimeOffset? AdGuardStatisticsLastSuccessUtc => _adGuardStatisticsLastSuccessUtc;
        public bool HasStaleAdGuardStatistics =>
            !IsAdGuardAvailable && _hasAdGuardStatistics && _adGuardStatisticsLastSuccessUtc is not null;
        public string AdGuardStatisticsFreshnessDisplay => HasStaleAdGuardStatistics
            ? "Stale • last updated " + _adGuardStatisticsLastSuccessUtc!.Value.LocalDateTime.ToString("HH:mm:ss")
            : string.Empty;
        public bool HasCompatibleBlockedHistory => _hasCompatibleBlockedHistory;
        public string AdGuardHistoryLimitationText => !HasAdGuardQueryHistory || _hasCompatibleBlockedHistory
            ? string.Empty
            : "AdGuard did not return compatible blocked-history buckets; showing total DNS queries only.";
        public string AdGuardHistoryPeriodDisplay
        {
            get
            {
                if (AdGuardQueryHistory.Count == 0)
                    return "Historical DNS activity unavailable";

                string unit = _queryHistoryTimeUnits.Trim().ToLowerInvariant();
                DateTime first = AdGuardQueryHistory[0].Timestamp;
                DateTime last = AdGuardQueryHistory[^1].Timestamp;
                string range = first.Date == last.Date
                    ? $"{first:dd MMM HH:mm}–{last:HH:mm}"
                    : $"{first:dd MMM HH:mm}–{last:dd MMM HH:mm}";
                return $"{AdGuardQueryHistory.Count:N0} {unit} buckets · {range}";
            }
        }

        public Axis[] QueryHistoryXAxes { get; }

        public Axis[] QueryHistoryYAxes { get; }

        public Axis[] OverviewQueryHistoryYAxes { get; }

        public ObservableCollection<AdGuardRankedItem>
            TopClients
        {
            get;
        } = new();

        public ObservableCollection<AdGuardRankedItem>
            TopQueriedDomains
        {
            get;
        } = new();

        public ObservableCollection<AdGuardRankedItem>
            TopBlockedDomains
        {
            get;
        } = new();

        public IReadOnlyList<AdGuardRankedItem> TopBlockedDomainsPreview => TopBlockedDomains.Take(5).ToArray();
        public IReadOnlyList<AdGuardRankedItem> TopQueriedDomainsPreview => TopQueriedDomains.Take(5).ToArray();
        public IReadOnlyList<AdGuardRankedItem> TopClientsPreview => TopClients.Take(5).ToArray();

        public bool HasMostBlockedDomain =>
            IsAdGuardAvailable && TopBlockedDomains.Count > 0;

        public string MostBlockedDomainName =>
            TopBlockedDomains.FirstOrDefault()?.Name ??
            RouterPilotStatusPresentation.NotAvailable;

        public string MostBlockedDomainCountDisplay =>
            TopBlockedDomains.FirstOrDefault() is { } item
                ? $"{item.Count:N0} blocked"
                : RouterPilotStatusPresentation.NotAvailable;


        //
        // Internet
        //

        [ObservableProperty]
        private bool internetConnected;

        [ObservableProperty]
        private string wanIp = "-";

        [ObservableProperty]
        private string publicIp = "Unavailable";

        [ObservableProperty]
        private PublicIpStatus publicIpStatus = PublicIpStatus.Unknown;

        public string PublicIpDisplay => PublicIpStatus switch
        {
            PublicIpStatus.Loading => "Refreshing…",
            PublicIpStatus.Available when !string.IsNullOrWhiteSpace(PublicIp) => PublicIp,
            _ => "Unavailable"
        };

        [ObservableProperty]
        private string gateway = "-";

        [ObservableProperty]
        private string externalDns = "-";

        [ObservableProperty]
        private string routerLanAddress = "-";

        public DnsResolverPathPresentation DnsResolverPath =>
            DnsResolverPathPresentation.Create(
                ExternalDns,
                RouterLanAddress,
                InternetConnected);

        [ObservableProperty]
        private string latency = "-";

        [ObservableProperty]
        private string wifi24Ssid = "-";

        [ObservableProperty]
        private string wifi24Channel = "-";

        [ObservableProperty]
        private string wifi24Clients = "0 clients";

        [ObservableProperty]
        private string wifi24Status = RouterPilotStatusPresentation.NotAvailable;

        [ObservableProperty]
        private string wifi5Ssid = "-";

        [ObservableProperty]
        private string wifi5Channel = "-";

        [ObservableProperty]
        private string wifi5Clients = "0 clients";

        [ObservableProperty]
        private string wifi5Status = RouterPilotStatusPresentation.NotAvailable;

        [ObservableProperty]
        private string wanInterface = "-";

        [ObservableProperty]
        private string currentDownload = "0 Mbps";

        [ObservableProperty]
        private string currentUpload = "0 Mbps";

        [ObservableProperty]
        private string peakDownload = "0 Mbps";

        [ObservableProperty]
        private string peakUpload = "0 Mbps";

        [ObservableProperty]
        private string averageDownload = "0 Mbps";

        [ObservableProperty]
        private string averageUpload = "0 Mbps";

        public ObservableCollection<double> DownloadHistory { get; } = new();

        public ObservableCollection<double> UploadHistory { get; } = new();

        public ObservableCollection<double> CpuHistory { get; } = new();

        public ObservableCollection<double> MemoryHistory { get; } = new();

        [ObservableProperty] private string internetReliabilityAvailability = "Insufficient history";
        [ObservableProperty] private string internetReliabilityStatus = "Checking";
        [ObservableProperty] private string internetReliabilityUptime = "-";
        [ObservableProperty] private string internetReliabilityOutages = "-";
        [ObservableProperty] private string internetReliabilityDowntime = "-";
        [ObservableProperty] private string internetReliabilityObserved = "-";
        [ObservableProperty] private string internetReliabilityLongestOutage = "-";
        [ObservableProperty] private string internetReliabilityLastOutage = "No outages observed";

        public ISeries[] CpuSparklineSeries { get; }

        public ISeries[] MemorySparklineSeries { get; }

        public Axis[] SparklineXAxes { get; }

        public Axis[] CpuSparklineYAxes { get; }

        public Axis[] MemorySparklineYAxes { get; }

        public bool HasCpuTrend => CpuHistory.Count >= 2;

        public bool HasMemoryTrend => MemoryHistory.Count >= 2;

        public bool IsCpuTrendCollecting => !HasCpuTrend;

        public bool IsMemoryTrendCollecting => !HasMemoryTrend;

        public ISeries[] NetworkTrafficSeries { get; }

        public Axis[] NetworkTrafficXAxes { get; }

        public Axis[] NetworkTrafficYAxes { get; }
        public SolidColorPaint NetworkTrafficLegendTextPaint { get; private set; } = new(SKColor.Parse("#475569"));

        // Overview has its own time-aware presentation so Analytics retains
        // its established chart configuration and interaction.
        public ISeries[] OverviewNetworkTrafficSeries { get; }
        public Axis[] OverviewNetworkTrafficXAxes { get; }
        public Axis[] OverviewNetworkTrafficYAxes { get; }
        public int OverviewNetworkTrafficSampleCount => _overviewDownloadHistory.Count;
        public DateTimeOffset? OverviewNetworkTrafficOldestTimestampUtc => _overviewDownloadHistory.FirstOrDefault()?.TimestampUtc;
        public DateTimeOffset? OverviewNetworkTrafficNewestTimestampUtc => _overviewDownloadHistory.LastOrDefault()?.TimestampUtc;
        public double OverviewNetworkTrafficDurationSeconds =>
            OverviewNetworkTrafficOldestTimestampUtc is { } oldest && OverviewNetworkTrafficNewestTimestampUtc is { } newest
                ? (newest - oldest).TotalSeconds
                : 0d;
        public double OverviewNetworkTrafficOldestCoordinateSeconds =>
            OverviewNetworkTrafficOldestTimestampUtc is { } oldest ? OverviewTrafficCoordinateSeconds(oldest) : 0d;
        public double OverviewNetworkTrafficNewestCoordinateSeconds =>
            OverviewNetworkTrafficNewestTimestampUtc is { } newest ? OverviewTrafficCoordinateSeconds(newest) : 0d;
        public double OverviewNetworkTrafficRollingWindowSeconds => OverviewTrafficWindow.TotalSeconds;

        private readonly TemperatureDisplayService _temperatureDisplay;

        public DashboardViewModel(
            IClientDisplayNameService? displayNames = null,
            TemperatureDisplayService? temperatureDisplay = null,
            ClientInventoryState? clientInventory = null,
            IActiveRouterContext? activeRouter = null)
        {
            _displayNames = displayNames ?? new PassthroughClientDisplayNameService();
            _displayNames.Changed += (_, _) => RebuildLanClients();
            _clientInventory = clientInventory;
            _activeRouter = activeRouter;
            if (_clientInventory is not null)
            {
                _clientInventory.Changed += (_, _) => RefreshCurrentDeviceSnapshot();
                RefreshCurrentDeviceSnapshot();
            }
            _temperatureDisplay = temperatureDisplay ?? new TemperatureDisplayService();
            _temperatureDisplay.UnitChanged += (_, _) =>
            {
                OnPropertyChanged(nameof(Temperature));
                OnPropertyChanged(nameof(NetworkHealthRouterSummary));
            };
            QueryHistorySeries = new ISeries[]
            {
                new LineSeries<AdGuardTimePoint>
                {
                    Name = "Queries",
                    Values = AdGuardQueryHistory,
                    Mapping = (point, index) =>
                        new Coordinate(index, point.Queries),
                    GeometrySize = 0,
                    LineSmoothness = 0.35,
                    XToolTipLabelFormatter = point =>
                        point.Model is { } model
                            ? $"Time: {model.FormatTimeLabel(_queryHistoryTimeUnits)}"
                            : "Time: -",
                    YToolTipLabelFormatter = point =>
                        point.Model is { } model
                            ? $"Queries: {model.Queries:N0}"
                            : "Queries: 0"
                }
            };

            QueryHistoryXAxes = new Axis[]
            {
                new Axis
                {
                    MinStep = 1,
                    Labeler = FormatQueryHistoryAxisLabel
                }
            };

            QueryHistoryYAxes = new Axis[]
            {
                new Axis
                {
                    Name = "Queries",
                    MinLimit = 0
                }
            };

            OverviewQueryHistoryYAxes = new Axis[]
            {
                new Axis { MinLimit = 0 }
            };

            AdGuardActivityXAxes = new Axis[]
            {
                new Axis { MinStep = 1, Labeler = FormatQueryHistoryAxisLabel }
            };
            AdGuardActivityYAxes = new Axis[]
            {
                new Axis { MinLimit = 0, MinStep = 1, Labeler = FormatQueryCountAxisLabel }
            };
            _allowedActivitySeries = new StackedColumnSeries<AdGuardTimePoint>
            {
                Name = "Allowed queries",
                Values = AdGuardQueryHistory,
                StackGroup = 0,
                Mapping = (point, index) => new Coordinate(index,
                    IsCompatibleHistoryPoint(point) ? point.Queries - point.Blocked : double.NaN),
                XToolTipLabelFormatter = point => point.Model is AdGuardTimePoint model
                    ? $"Time: {model.FormatTimeLabel(_queryHistoryTimeUnits)}"
                    : "Time unavailable",
                YToolTipLabelFormatter = point => point.Model is AdGuardTimePoint model && IsCompatibleHistoryPoint(model)
                    ? $"Allowed: {model.Queries - model.Blocked:N0}"
                    : "Allowed count unavailable"
            };
            _blockedActivitySeries = new StackedColumnSeries<AdGuardTimePoint>
            {
                Name = "Blocked queries",
                Values = AdGuardQueryHistory,
                StackGroup = 0,
                Mapping = (point, index) => new Coordinate(index,
                    IsCompatibleHistoryPoint(point) ? point.Blocked : double.NaN),
                XToolTipLabelFormatter = point => point.Model is AdGuardTimePoint model
                    ? $"Time: {model.FormatTimeLabel(_queryHistoryTimeUnits)}"
                    : "Time unavailable",
                YToolTipLabelFormatter = point => point.Model is AdGuardTimePoint model && IsCompatibleHistoryPoint(model)
                    ? $"Blocked: {model.Blocked:N0}"
                    : "Blocked count unavailable"
            };
            _totalActivitySeries = new ColumnSeries<AdGuardTimePoint>
            {
                Name = "DNS queries",
                Values = AdGuardQueryHistory,
                Mapping = (point, index) => new Coordinate(index,
                    point.Queries >= 0 ? point.Queries : double.NaN),
                XToolTipLabelFormatter = point => point.Model is AdGuardTimePoint model
                    ? $"Time: {model.FormatTimeLabel(_queryHistoryTimeUnits)}"
                    : "Time unavailable",
                YToolTipLabelFormatter = point => point.Model is AdGuardTimePoint model && model.Queries >= 0
                    ? $"Queries: {model.Queries:N0}"
                    : "Query count unavailable"
            };
            ThemeService.ThemeChanged += DashboardViewModel_ThemeChanged;
            UpdateAdGuardActivityChartTheme();

            NetworkTrafficSeries = new ISeries[]
            {
                new LineSeries<double>
                {
                    Name = "Download",
                    Values = DownloadHistory,
                    GeometrySize = 0,
                    LineSmoothness = 0.35,
                    YToolTipLabelFormatter = point =>
                        $"Download: {point.Model:0.00} Mbps"
                },
                new LineSeries<double>
                {
                    Name = "Upload",
                    Values = UploadHistory,
                    GeometrySize = 0,
                    LineSmoothness = 0.35,
                    YToolTipLabelFormatter = point =>
                        $"Upload: {point.Model:0.00} Mbps"
                }
            };

            OverviewNetworkTrafficSeries = new ISeries[]
            {
                new LineSeries<TimedTrafficPoint>
                {
                    Name = "Download",
                    Values = _overviewDownloadHistory,
                    Mapping = (point, _) => new Coordinate(OverviewTrafficCoordinateSeconds(point.TimestampUtc), point.MegabitsPerSecond),
                    GeometrySize = 0,
                    LineSmoothness = 0.18,
                    EnableNullSplitting = true,
                    Stroke = new SolidColorPaint(SKColor.Parse("#2563EB")) { StrokeThickness = 2.5f },
                    Fill = new SolidColorPaint(new SKColor(37, 99, 235, 38))
                },
                new LineSeries<TimedTrafficPoint>
                {
                    Name = "Upload",
                    Values = _overviewUploadHistory,
                    Mapping = (point, _) => new Coordinate(OverviewTrafficCoordinateSeconds(point.TimestampUtc), point.MegabitsPerSecond),
                    GeometrySize = 0,
                    LineSmoothness = 0.18,
                    EnableNullSplitting = true,
                    Stroke = new SolidColorPaint(SKColor.Parse("#F97316")) { StrokeThickness = 2.5f },
                    Fill = null
                },
                new ScatterSeries<TimedTrafficPoint>
                {
                    Values = _overviewLatestDownload,
                    Mapping = (point, _) => new Coordinate(OverviewTrafficCoordinateSeconds(point.TimestampUtc), point.MegabitsPerSecond),
                    GeometrySize = 7,
                    Fill = new SolidColorPaint(SKColor.Parse("#2563EB")),
                    Stroke = new SolidColorPaint(SKColor.Parse("#EFF6FF")) { StrokeThickness = 1.5f }
                },
                new ScatterSeries<TimedTrafficPoint>
                {
                    Values = _overviewLatestUpload,
                    Mapping = (point, _) => new Coordinate(OverviewTrafficCoordinateSeconds(point.TimestampUtc), point.MegabitsPerSecond),
                    GeometrySize = 7,
                    Fill = new SolidColorPaint(SKColor.Parse("#F97316")),
                    Stroke = new SolidColorPaint(SKColor.Parse("#FFF7ED")) { StrokeThickness = 1.5f }
                }
            };

            WifiSignalMapSeries = [new ScatterSeries<WifiSignalMapPoint> { Name = "Observed devices", Values = _wifiSignalMapPoints, GeometrySize = 14, Mapping = (point, _) => new Coordinate(point.BandPosition, point.SignalDbm), XToolTipLabelFormatter = point => point.Model is WifiSignalMapPoint item ? $"{item.Name} · {item.Band} · {item.Ssid}" : "Observed device", YToolTipLabelFormatter = point => point.Model is WifiSignalMapPoint item ? $"Signal: {item.Signal} ({item.SignalQuality})" : "Signal unavailable" }];
            WifiSignalMapXAxes = [new Axis { MinLimit = 0.5, MaxLimit = 3.5, MinStep = 1, ForceStepToMin = true, Labeler = value => value switch { 1 => "2.4 GHz", 2 => "5 GHz", 3 => "6 GHz", _ => "Unknown" } }];
            WifiSignalMapYAxes = [new Axis { Name = "Observed RSSI (dBm)", MinLimit = -90, MaxLimit = -30, MinStep = 10, ForceStepToMin = true, Labeler = value => $"{value:0} dBm" }];
            _wifi24BandSeries = new PieSeries<double> { Name = "2.4 GHz", Values = _wifi24Distribution, InnerRadius = 55 };
            _wifi5BandSeries = new PieSeries<double> { Name = "5 GHz", Values = _wifi5Distribution, InnerRadius = 55 };
            _wifi6BandSeries = new PieSeries<double> { Name = "6 GHz", Values = _wifi6Distribution, InnerRadius = 55 };
            _wifiUnknownBandSeries = new PieSeries<double> { Name = "Unknown", Values = _wifiUnknownDistribution, InnerRadius = 55 };
            WifiBandDistributionSeries = [];

            NetworkTrafficXAxes = new Axis[]
            {
                new Axis
                {
                    MinLimit = 0,
                    MaxLimit = TrafficHistoryCapacity,
                    MinStep = 15,
                    ForceStepToMin = true,
                    Labeler = FormatTrafficTimeLabel
                }
            };

            NetworkTrafficYAxes = new Axis[]
            {
                new Axis
                {
                    MinLimit = 0
                }
            };

            OverviewNetworkTrafficXAxes =
            [
                new Axis
                {
                    MinLimit = -OverviewTrafficWindow.TotalSeconds,
                    MaxLimit = 0,
                    MinStep = 30,
                    ForceStepToMin = true,
                    Labeler = FormatOverviewTrafficTimeLabel,
                    ShowSeparatorLines = false
                }
            ];
            OverviewNetworkTrafficYAxes =
            [
                new Axis
                {
                    MinLimit = 0,
                    MaxLimit = OverviewTrafficMinimumScaleMbps,
                    // Three labels (minimum, midpoint, maximum) stay legible
                    // in the fixed-height Overview dashboard card.
                    MinStep = OverviewTrafficMinimumScaleMbps / 2d,
                    ForceStepToMin = true,
                    Labeler = FormatOverviewTrafficScaleLabel,
                    TextSize = 10
                }
            ];
            UpdateNetworkTrafficChartTheme();

            SparklineXAxes = new Axis[]
            {
                new Axis { IsVisible = false, ShowSeparatorLines = false }
            };

            CpuSparklineYAxes = [CreateSparklineYAxis()];
            MemorySparklineYAxes = [CreateSparklineYAxis()];

            CpuSparklineSeries = new ISeries[]
            {
                new LineSeries<double>
                {
                    Values = CpuHistory,
                    GeometrySize = 0,
                    LineSmoothness = 0.35,
                    Fill = null
                }
            };

            MemorySparklineSeries = new ISeries[]
            {
                new LineSeries<double>
                {
                    Values = MemoryHistory,
                    GeometrySize = 0,
                    LineSmoothness = 0.35,
                    Fill = null
                }
            };
        }

        public string DnsServer
        {
            get => ExternalDns;
            set => ExternalDns = value;
        }


        //
        // Dashboard
        //

        [ObservableProperty]
        private string statusMessage = "Ready";

        [ObservableProperty]
        private string lastRefresh = "-";

        [ObservableProperty]
        private string dataFreshnessFooter = "Loading";

        [ObservableProperty]
        private string dataFreshnessColour = RouterPilotStatusPresentation.Colour(RouterPilotStatus.Pending);

        [ObservableProperty]
        private string dataFreshnessTooltip = "Waiting for subsystem refresh information.";

        // Presentation-only: connectivity has not yet been determined by the
        // first established dashboard refresh.
        [ObservableProperty]
        private bool isInitialising = true;

        [ObservableProperty]
        private bool isDashboardRefreshing;

        [ObservableProperty]
        private VpnSummaryState vpnSummary = new();


        //
        // Status text
        //

        public string RouterStatusText =>
            IsInitialising
                ? "Initializing"
                : RouterPilotStatusPresentation.Text(
                RouterConnected
                    ? RouterPilotStatus.Connected
                    : RouterPilotStatus.Error);

        public string CurrentRouterProfileName
        {
            get
            {
                try { return _activeRouter?.CurrentProfile.DisplayName ?? string.Empty; }
                catch (InvalidOperationException) { return string.Empty; }
            }
        }

        public bool HasActiveRouterProfile => !string.IsNullOrWhiteSpace(CurrentRouterProfileName);

        public string HeaderRouterDisplayName
        {
            get
            {
                string model = RouterModel?.Trim() ?? string.Empty;
                if (!string.IsNullOrWhiteSpace(model) && model is not ("-" or "Connection Failed" or "Unknown"))
                    return model.StartsWith("GL-", StringComparison.OrdinalIgnoreCase) ? $"GL.iNet {model}" : model;

                string hostname = Hostname?.Trim() ?? string.Empty;
                if (!string.IsNullOrWhiteSpace(hostname) && hostname != "-") return hostname;

                string profileName = CurrentRouterProfileName.Trim();
                return profileName.Equals("Home", StringComparison.OrdinalIgnoreCase) ||
                       profileName.Equals("My Router", StringComparison.OrdinalIgnoreCase)
                    ? string.Empty
                    : profileName;
            }
        }

        public string HeaderRouterConnectionTooltip => !HasActiveRouterProfile
            ? "No router configured"
            : HeaderRouterConnecting || IsInitialising
                ? "Connecting or reconnecting to the router"
                : RouterConnected ? "Router connected" : "Router disconnected";

        public void NotifyActiveRouterProfileChanged()
        {
            OnPropertyChanged(nameof(CurrentRouterProfileName));
            OnPropertyChanged(nameof(HasActiveRouterProfile));
            OnPropertyChanged(nameof(HeaderRouterDisplayName));
            OnPropertyChanged(nameof(HeaderRouterConnectionTooltip));
        }

        private void NotifyHeaderRouterState()
        {
            OnPropertyChanged(nameof(HeaderRouterDisplayName));
            OnPropertyChanged(nameof(HeaderRouterConnectionTooltip));
            OnPropertyChanged(nameof(HasActiveRouterProfile));
        }

        public string RouterStatusColour =>
            RouterPilotStatusPresentation.Colour(
                IsInitialising
                    ? RouterPilotStatus.Pending
                    :
                RouterConnected
                    ? RouterPilotStatus.Connected
                    : RouterPilotStatus.Error);

        private RouterPilotStatus AdGuardStatus => AdGuardMaintenanceState switch
        {
            AdGuardMaintenanceState.Restarting => RouterPilotStatus.Pending,
            AdGuardMaintenanceState.Failed => RouterPilotStatus.Error,
            _ => AdGuardAvailability switch
            {
                AdGuardAvailabilityState.Connecting => RouterPilotStatus.Pending,
                AdGuardAvailabilityState.Available when AdGuardRunning => RouterPilotStatus.Active,
                AdGuardAvailabilityState.Available or AdGuardAvailabilityState.AuthenticationFailed => RouterPilotStatus.Error,
                _ => RouterPilotStatus.NotAvailable
            }
        };

        public string AdGuardStatusText =>
            RouterPilotStatusPresentation.Text(AdGuardStatus);

        public string AdGuardStatusSubtitle =>
            AdGuardMaintenanceState == AdGuardMaintenanceState.Restarting
                ? "Restarting AdGuard Home"
                : "DNS filtering";

        public bool IsAdGuardAvailable =>
            AdGuardAvailability == AdGuardAvailabilityState.Available;

        public string AdGuardVersionDisplay => IsAdGuardAvailable ? AdGuardVersion : RouterPilotStatusPresentation.NotAvailable;
        public string AdGuardServiceDisplay => IsAdGuardAvailable ? AdGuardStatusText : RouterPilotStatusPresentation.NotAvailable;
        public string AdGuardQueriesDisplay => IsAdGuardAvailable
            ? AdGuardQueries
            : HasStaleAdGuardStatistics ? AdGuardQueries + " (stale)" : RouterPilotStatusPresentation.NotAvailable;
        public string AdGuardBlockedDisplay => IsAdGuardAvailable
            ? AdGuardBlocked
            : HasStaleAdGuardStatistics ? AdGuardBlocked + " (stale)" : RouterPilotStatusPresentation.NotAvailable;
        public string AdGuardBlockRateDisplay => IsAdGuardAvailable
            ? AdGuardBlockRate
            : HasStaleAdGuardStatistics ? AdGuardBlockRate + " (stale)" : RouterPilotStatusPresentation.NotAvailable;
        public string AdGuardLiveStatusText => RouterPilotStatusPresentation.Text(
            IsAdGuardAvailable
                ? RouterPilotStatus.Active
                : RouterPilotStatus.NotAvailable);
        public string TopClientsEmptyText => IsAdGuardAvailable ? "No client ranking data yet." : RouterPilotStatusPresentation.NotAvailable;
        public string TopBlockedDomainsEmptyText => IsAdGuardAvailable ? "No blocked-domain data yet." : RouterPilotStatusPresentation.NotAvailable;
        public string TopQueriedDomainsEmptyText => IsAdGuardAvailable ? "No requested-domain data yet." : RouterPilotStatusPresentation.NotAvailable;

        public string AdGuardAvailabilityMessage => AdGuardAvailability switch
        {
            AdGuardAvailabilityState.Connecting => HasStaleAdGuardStatistics
                ? "Reconnecting to AdGuard Home; showing the last statistics observation."
                : "Connecting to AdGuard Home...",
            AdGuardAvailabilityState.Available => string.Empty,
            AdGuardAvailabilityState.NotConfigured =>
                "AdGuard Home is not configured. Router monitoring remains active.",
            AdGuardAvailabilityState.AuthenticationFailed =>
                "AdGuard Home authentication failed. Router monitoring remains active.",
            _ => HasStaleAdGuardStatistics
                ? "AdGuard Home is unavailable; showing stale statistics from the last successful refresh."
                : "AdGuard Home is unavailable. Router monitoring remains active."
        };

        public string AdGuardStatusColour =>
            RouterPilotStatusPresentation.Colour(AdGuardStatus);

        public string AdGuardProtectionStatusText =>
            !IsAdGuardAvailable || !AdGuardProtectionStatusKnown
                ? RouterPilotStatusPresentation.Text(RouterPilotStatus.NotAvailable)
                : AdGuardProtectionEnabled
                    ? RouterPilotStatusPresentation.Text(RouterPilotStatus.Active)
                    : AdGuardProtectionPaused
                        ? RouterPilotStatusPresentation.Text(RouterPilotStatus.Pending)
                        : RouterPilotStatusPresentation.Text(RouterPilotStatus.Disabled);

        public string AdGuardProtectionStatusColour =>
            !IsAdGuardAvailable || !AdGuardProtectionStatusKnown
                ? RouterPilotStatusPresentation.Colour(RouterPilotStatus.NotAvailable)
                : AdGuardProtectionEnabled
                    ? RouterPilotStatusPresentation.Colour(RouterPilotStatus.Active)
                    : AdGuardProtectionPaused
                        ? RouterPilotStatusPresentation.Colour(RouterPilotStatus.Pending)
                        : RouterPilotStatusPresentation.Colour(RouterPilotStatus.Disabled);

        /// <summary>
        /// Canonical presentation of the router's Internet route.  A connected
        /// VPN tunnel alone is not route evidence; the tunnel detail is shown
        /// separately on Overview.
        /// </summary>
        public string InternetRouteStatusText =>
            IsInitialising
                ? "Initializing"
                : !InternetConnected
                ? RouterPilotStatusPresentation.Text(RouterPilotStatus.Error)
                : VpnInternetRoutePresentation.UsesDefaultVpnRoute(VpnSummary)
                    ? "Connected via VPN"
                : RouterPilotStatusPresentation.Text(RouterPilotStatus.Connected);

        public string InternetStatusText => InternetRouteStatusText;

        public string InternetStatusColour =>
            RouterPilotStatusPresentation.Colour(
                IsInitialising
                    ? RouterPilotStatus.Pending
                    : InternetConnected
                    ? RouterPilotStatus.Connected
                    : RouterPilotStatus.Error);

        public string VpnStatusText => VpnSummary.State;

        public string VpnCompactFooterStatusText => VpnSummary.State switch
        {
            "Connected" when !string.IsNullOrWhiteSpace(VpnSummary.Location) => $"VPN: {VpnSummary.Location}",
            "Connected" => "VPN: On",
            "Connecting" => "VPN: Connecting",
            "Disconnecting" => "VPN: Disconnecting",
            "Transitioning" => "VPN: Transitioning",
            _ => "VPN: Off"
        };

        public string VpnFooterStatusText => VpnSummary.State == "Connected" && !string.IsNullOrWhiteSpace(VpnSummary.Location)
            ? $"Connected • {VpnSummary.Location}"
            : VpnSummary.State;

        public bool IsVpnConnected => string.Equals(VpnSummary.State, "Connected", StringComparison.Ordinal);

        public string VpnContextLine => !IsVpnConnected
            ? string.Empty
            : !string.IsNullOrWhiteSpace(VpnSummary.Protocol) && !string.IsNullOrWhiteSpace(VpnSummary.Location)
                ? $"VPN tunnel connected \u2022 {VpnSummary.Protocol} \u2022 {VpnSummary.Location}"
                : !string.IsNullOrWhiteSpace(VpnSummary.Location)
                    ? $"VPN tunnel connected \u2022 {VpnSummary.Location}"
                    : !string.IsNullOrWhiteSpace(VpnSummary.Protocol)
                        ? $"VPN tunnel connected \u2022 {VpnSummary.Protocol}"
                        : "VPN tunnel connected";

        public string VpnDnsContext => IsVpnConnected
            ? "VPN active \u2014 router DNS shown"
            : string.Empty;

        public string VpnStatusColour => RouterPilotStatusPresentation.Colour(VpnSummary.State switch
        {
            "Connected" => RouterPilotStatus.Connected,
            "Connecting" or "Disconnecting" or "Transitioning" => RouterPilotStatus.Pending,
            "Disconnected" => RouterPilotStatus.Disabled,
            _ => RouterPilotStatus.NotAvailable
        });

        public string VpnStatusDetail => VpnSummary.State == "Connected"
            ? !string.IsNullOrWhiteSpace(VpnSummary.Location) ? VpnSummary.Location
                : !string.IsNullOrWhiteSpace(VpnSummary.ProfileName) ? VpnSummary.ProfileName
                : VpnSummary.TunnelName
            : VpnSummary.IsConfigured ? VpnSummary.TunnelName : string.Empty;

        public string VpnProtocolDisplay => VpnSummary.Protocol;

        public string VpnNetworkSummary => VpnSummary.State == "Connected"
            ? !string.IsNullOrWhiteSpace(VpnSummary.Location) ? $"VPN tunnel connected \u2022 {VpnSummary.Location}"
                : string.IsNullOrWhiteSpace(VpnSummary.Protocol) ? "VPN tunnel connected" : $"VPN tunnel connected \u2022 {VpnSummary.Protocol}"
            : VpnSummary.State;

        public string OverallStatusColour =>
            RouterPilotStatusPresentation.Colour(
                RouterConnected && InternetConnected && AdGuardRunning
                    ? RouterPilotStatus.Active
                    : RouterPilotStatus.Error);



        public ObservableCollection<WifiRadioInfo> WifiNetworks { get; } = new();
        public IReadOnlyList<WifiRadioInfo> ActiveWifiNetworks => WifiNetworks.Where(network => network.IsOperational).ToArray();
        public IReadOnlyList<WifiRadioInfo> InactiveWifiNetworks => WifiNetworks.Where(network => !network.IsOperational).ToArray();
        public int ActiveWifiNetworkCount => ActiveWifiNetworks.Count;
        public string ActiveWifiNetworkSummary => WifiNetworks.Count == 0
            ? string.IsNullOrWhiteSpace(WifiRefreshError) ? "Wi-Fi status not yet observed" : "Wi-Fi status unavailable"
            : ActiveWifiNetworkCount > 0
                ? $"{ActiveWifiNetworkCount:N0} active network{(ActiveWifiNetworkCount == 1 ? string.Empty : "s")} · {WifiUniqueClientTotal:N0} connected clients"
                : WifiNetworks.All(network => network.StatusDisplay == RouterPilotStatusPresentation.Disabled)
                    ? "No active networks · 0 connected clients"
                    : "Operational network status unavailable";
        public string ActiveWifiBandsSummary => string.Join(" · ", ActiveWifiNetworks
            .Select(network => network.Band)
            .Where(band => band.StartsWith("2.4", StringComparison.OrdinalIgnoreCase) ||
                           band.StartsWith("5", StringComparison.OrdinalIgnoreCase) ||
                           band.StartsWith("6", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(band => band, StringComparer.OrdinalIgnoreCase));
        public ObservableCollection<WifiSignalQualitySummary> WifiSignalQuality { get; } = new();
        public ObservableCollection<WifiWeakClientInfo> WeakWifiClients { get; } = new();
        public ISeries[] WifiSignalMapSeries { get; }
        public IEnumerable<WifiSignalMapPoint> WifiSignalMapPoints => _wifiSignalMapPoints;
        public Axis[] WifiSignalMapXAxes { get; }
        public Axis[] WifiSignalMapYAxes { get; }
        public ISeries[] WifiBandDistributionSeries { get; private set; } = [];
        public int WifiClientsWithSignal { get; private set; }
        public int WifiClientsWithoutSignal => Math.Max(0, WifiUniqueClientTotal - WifiClientsWithSignal);
        public string WifiMapDiagnosticSummary => $"{WifiUniqueClientTotal} wireless devices · {_wifiSignalMapPoints.Count} plotted · {WifiClientsWithoutSignal} signal unavailable";
        public int WifiClientTotal { get; private set; }
        public bool HasWifiNetworks => WifiNetworks.Count > 0;
        public bool HasWeakWifiClients => WeakWifiClients.Count > 0;
        public bool HasWifiClients => WifiClientTotal > 0;
        public bool HasWifiSignalData => WifiClientsWithSignal > 0;
        public int WifiUniqueClientTotal { get; private set; }
        public int Wifi24ClientTotal { get; private set; }
        public int Wifi5ClientTotal { get; private set; }
        public int Wifi6ClientTotal { get; private set; }
        public int WifiGuestClientTotal { get; private set; }
        public string WifiSignalAvailabilityDisplay =>
            $"Signal available for {WifiClientsWithSignal} of {WifiClientTotal} Wi-Fi client{(WifiClientTotal == 1 ? string.Empty : "s")}";
        public string WifiSignalEmptyMessage => !HasWifiClients
            ? "No Wi-Fi clients connected"
            : !HasWifiSignalData
                ? "Signal data unavailable for current Wi-Fi clients"
                : "No weak Wi-Fi clients detected";

        public RouterCapabilities RouterCapabilities { get; } = new();

        public IEnumerable<WifiRadioInfo> GuestWifiNetworks => WifiNetworks
            .Where(network => network.IsVerifiedGuestNetwork);

        public bool HasGuestWifiNetworks => WifiNetworks.Any(network => network.IsVerifiedGuestNetwork);

        public ObservableCollection<DhcpConfigurationInfo> DhcpConfigurations { get; } = new();
        public ObservableCollection<DhcpLeaseInfo> DhcpLeases { get; } = new();
        public ObservableCollection<DhcpReservationInfo> DhcpReservations { get; } = new();
        public ObservableCollection<DhcpNetworkScopeInfo> DhcpNetworkScopes { get; } = new();
        public ObservableCollection<DhcpScopeCapacityInfo> DhcpScopeCapacities { get; } = new();
        public ObservableCollection<DhcpLeaseInfo> UnreservedDhcpLeases { get; } = new();
        public ObservableCollection<PortForwardRuleInfo> PortForwardRules { get; } = new();
        public ObservableCollection<LanClientInfo> LanClients { get; } = new();
        private LanClientInfo? selectedMapClient;
        public LanClientInfo? SelectedMapClient { get => selectedMapClient; set { if (SetProperty(ref selectedMapClient, value)) OnPropertyChanged(nameof(MapSelectionDisplay)); } }
        public string MapSelectionDisplay => SelectedMapClient is null ? "Select a device or network item to view details." : $"{SelectedMapClient.Name} · {SelectedMapClient.ConnectionType} · {(SelectedMapClient.IsOnline ? "Online" : "Offline")}";
        public void ClearMapSelection() => SelectedMapClient = null;
        [ObservableProperty] private int lanConnectedCount;
        [ObservableProperty] private bool lanIsLoading;
        [ObservableProperty] private string lanStatus = string.Empty;
        [ObservableProperty] private bool portForwardIsLoading;
        [ObservableProperty] private string portForwardStatus = string.Empty;
        private bool portForwardDiscoveryAttempted;
        private bool portForwardGlInetAvailable;
        private bool portForwardOpenWrtAvailable;
        public bool PortForwardingSupported => portForwardDiscoveryAttempted
            ? portForwardGlInetAvailable || portForwardOpenWrtAvailable
            : RouterCapabilities.PortForwarding.Read;
        public bool PortForwardingCoverageComplete => portForwardDiscoveryAttempted
            && portForwardGlInetAvailable && portForwardOpenWrtAvailable;
        public string PortForwardingCoverageStatusDisplay => !portForwardDiscoveryAttempted || PortForwardIsLoading
            ? "Inspecting GL.iNet and OpenWrt configurations…"
            : PortForwardingCoverageComplete
                ? "GL.iNet and OpenWrt configurations inspected"
                : !PortForwardingSupported
                    ? "Forwarding discovery unavailable"
                    : "Forwarding discovery is incomplete";
        public bool PortForwardingWriteSupported => RouterCapabilities.PortForwarding.Write && !PortForwardIsLoading;
        public bool PortForwardingMutationAvailable => RouterCapabilities.PortForwarding.Write;
        public string PortForwardingLoadState => PortForwardIsLoading
            ? "Inspecting firewall configuration"
            : !portForwardDiscoveryAttempted ? "Not yet inspected"
            : portForwardGlInetAvailable && portForwardOpenWrtAvailable ? "Complete source coverage"
            : PortForwardingSupported ? "Partial source coverage" : "Configuration unavailable";
        public string PortForwardingSummaryDetail => !PortForwardingSupported
            ? "Neither the GL.iNet interface nor OpenWrt firewall configuration could be read."
            : portForwardGlInetAvailable && portForwardOpenWrtAvailable && PortForwardRules.Count == 0
                ? "Both configuration sources were inspected; no port forwarding rules are configured."
            : !portForwardGlInetAvailable && portForwardOpenWrtAvailable && PortForwardRules.Count == 0
                ? "OpenWrt returned no redirects; GL.iNet discovery is unavailable, so coverage is partial."
            : portForwardGlInetAvailable && !portForwardOpenWrtAvailable && PortForwardRules.Count == 0
                ? "No rules were returned by the GL.iNet interface. OpenWrt/LuCI coverage is unavailable."
            : portForwardGlInetAvailable && !portForwardOpenWrtAvailable
                ? "GL.iNet rules are shown; OpenWrt/LuCI coverage is unavailable. Configured mappings do not prove external reachability."
            : !portForwardGlInetAvailable && portForwardOpenWrtAvailable
                ? "OpenWrt rules are shown; GL.iNet coverage is unavailable. OpenWrt-discovered rules are read-only."
                : "Configured mappings do not prove external reachability.";

        // Firewall & Inbound Access is intentionally limited to the authoritative
        // aggregate port-forward snapshot currently available in RouterPilot.
        // Other firewall/UPnP/DMZ surfaces remain unknown until a stable,
        // read-only source is available; absence is never treated as disabled.
        public string ExposureTelemetryDisplay => PortForwardingSupported ? "Available" : "Unknown";
        public string FirewallEngineDisplay => "—";
        public string StaticPortForwardCountDisplay => PortForwardingSupported ? PortForwardRules.Count.ToString("N0") : "—";
        public string EnabledStaticPortForwardCountDisplay => PortForwardingSupported ? PortForwardRules.Count(rule => rule.Enabled).ToString("N0") : "—";
        public string DisabledStaticPortForwardCountDisplay => PortForwardingSupported ? PortForwardRules.Count(rule => !rule.Enabled).ToString("N0") : "—";
        public string WanLanForwardingDisplay => !PortForwardingSupported
            ? "Unknown"
            : PortForwardRules.Any(rule => rule.Enabled &&
                string.Equals(rule.SourceZone, "wan", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(rule.DestinationZone, "lan", StringComparison.OrdinalIgnoreCase))
                ? "Configured"
                : "Not configured";
        public string UpnpDisplay => "Unknown";
        public string UpnpMappingCountDisplay => "—";
        public string DmzDisplay => "Unknown";
        public string WanRemoteAdministrationDisplay => "Unknown";

        partial void OnPortForwardIsLoadingChanged(bool value)
        {
            OnPropertyChanged(nameof(PortForwardingWriteSupported));
            OnPropertyChanged(nameof(PortForwardingLoadState));
            OnPropertyChanged(nameof(PortForwardingCoverageStatusDisplay));
        }

        public void SetPortForwardingCapabilities(bool read, bool write)
        {
            RouterCapabilities.PortForwarding.Read = read;
            RouterCapabilities.PortForwarding.Write = write;
            OnPropertyChanged(nameof(PortForwardingSupported));
            OnPropertyChanged(nameof(PortForwardingCoverageComplete));
            OnPropertyChanged(nameof(PortForwardingCoverageStatusDisplay));
            OnPropertyChanged(nameof(PortForwardingWriteSupported));
            OnPropertyChanged(nameof(PortForwardingMutationAvailable));
            OnPropertyChanged(nameof(PortForwardingLoadState));
            OnPropertyChanged(nameof(PortForwardingSummaryDetail));
            NotifyExposureSummary();
        }

        public void SetPortForwardingDiscovery(PortForwardDiscoveryResult result)
        {
            portForwardDiscoveryAttempted = true;
            portForwardGlInetAvailable = result.GlInetAvailable;
            portForwardOpenWrtAvailable = result.OpenWrtAvailable;
            RouterCapabilities.PortForwarding.Read = result.AnySourceAvailable;
            RouterCapabilities.PortForwarding.Write = result.GlInetMutationAvailable;
            OnPropertyChanged(nameof(PortForwardingSupported));
            OnPropertyChanged(nameof(PortForwardingCoverageComplete));
            OnPropertyChanged(nameof(PortForwardingCoverageStatusDisplay));
            OnPropertyChanged(nameof(PortForwardingWriteSupported));
            OnPropertyChanged(nameof(PortForwardingLoadState));
            OnPropertyChanged(nameof(PortForwardingSummaryDetail));
            OnPropertyChanged(nameof(StaticPortForwardCountDisplay));
            OnPropertyChanged(nameof(EnabledStaticPortForwardCountDisplay));
            OnPropertyChanged(nameof(DisabledStaticPortForwardCountDisplay));
            NotifyExposureSummary();
        }

        public void SetPortForwardingDiscoveryUnavailable()
        {
            portForwardDiscoveryAttempted = true;
            portForwardGlInetAvailable = false;
            portForwardOpenWrtAvailable = false;
            SetPortForwardingCapabilities(false, false);
            OnPropertyChanged(nameof(PortForwardingSummaryDetail));
        }
        public ObservableCollection<string> DhcpWarnings { get; } = new();

        [ObservableProperty]
        private bool dhcpLoaded;

        public string DhcpStatusDisplay => !DhcpLoaded
            ? RouterPilotStatusPresentation.Pending
            : DhcpConfigurations.Count == 0
            ? RouterPilotStatusPresentation.NotAvailable
            : DhcpConfigurations.Any(configuration => configuration.Enabled)
                ? RouterPilotStatusPresentation.Active
                : RouterPilotStatusPresentation.Disabled;

        public string DhcpStatusColour => RouterPilotStatusPresentation.Colour(
            !DhcpLoaded ? RouterPilotStatus.Pending :
            DhcpConfigurations.Count == 0 ? RouterPilotStatus.NotAvailable :
            DhcpConfigurations.Any(configuration => configuration.Enabled) ? RouterPilotStatus.Active : RouterPilotStatus.Disabled);

        public bool HasDhcpLeases => DhcpLeases.Count > 0;
        public bool HasDhcpReservations => DhcpReservations.Count > 0;
        public bool HasUnreservedDhcpLeases => UnreservedDhcpLeases.Count > 0;
        public int UnreservedDhcpLeaseCount => UnreservedDhcpLeases.Count;
        public bool DhcpReservationValidationReady { get; private set; }

        [ObservableProperty]
        private bool dhcpReservationMutationInProgress;

        public bool CanManageDhcpReservations =>
            RouterCapabilities.Dhcp.ReservationsWrite && !DhcpReservationMutationInProgress;

        [ObservableProperty]
        private string wifiRefreshError = string.Empty;

        public void UpdateWifiRadios(IEnumerable<WifiRadioInfo> radios)
        {
            List<WifiRadioInfo> networkList = radios?.ToList() ?? new List<WifiRadioInfo>();
            HashSet<string> expandedNetworks = WifiNetworks
                .Where(network => network.IsExpanded)
                .Select(WifiNetworkIdentity)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            foreach (WifiRadioInfo network in networkList)
            {
                network.IsExpanded = expandedNetworks.Contains(WifiNetworkIdentity(network));
            }

            WifiNetworks.Clear();
            foreach (WifiRadioInfo network in networkList
                         .OrderByDescending(r => r.ClientCount)
                         .ThenBy(r => r.Band)
                         .ThenBy(r => r.Ssid, StringComparer.OrdinalIgnoreCase))
            {
                WifiNetworks.Add(network);
            }

            RouterCapabilities.WiFi.Read = networkList.Count > 0;
            // The same successful AP configuration read carries the network
            // association used for guest discovery; a guest AP need not exist
            // for the read capability itself to be available.
            RouterCapabilities.WiFi.GuestRead = networkList.Count > 0;
            RouterCapabilities.WiFi.ClientRead = networkList.Any(network => network.ClientCount > 0);
            RouterCapabilities.WiFi.SignalRead = networkList
                .SelectMany(network => network.Clients)
                .Any(client => !string.Equals(client.Signal, "-", StringComparison.Ordinal));
            RouterCapabilities.WiFi.ChannelWidthRead = networkList
                .Any(network => !string.Equals(network.ChannelWidth, "N/A", StringComparison.Ordinal));
            List<WifiRadioInfo> activeNetworks = networkList.Where(network => network.IsOperational).ToList();
            UpdateWifiIntelligence(activeNetworks);
            RebuildLanClients();
            ReevaluatePortForwardIntelligence();
            OnPropertyChanged(nameof(GuestWifiNetworks));
            OnPropertyChanged(nameof(HasGuestWifiNetworks));
            OnPropertyChanged(nameof(HasWifiNetworks));
            OnPropertyChanged(nameof(ActiveWifiNetworks));
            OnPropertyChanged(nameof(InactiveWifiNetworks));
            OnPropertyChanged(nameof(ActiveWifiNetworkCount));
            OnPropertyChanged(nameof(ActiveWifiNetworkSummary));
            OnPropertyChanged(nameof(ActiveWifiBandsSummary));

            WifiRadioInfo? radio24 = activeNetworks.FirstOrDefault(r => r.Band.StartsWith("2.4", StringComparison.OrdinalIgnoreCase));
            WifiRadioInfo? radio5 = activeNetworks.FirstOrDefault(r => r.Band.StartsWith("5", StringComparison.OrdinalIgnoreCase));

            Wifi24Ssid = radio24?.Ssid ?? "Not detected";
            Wifi24Channel = radio24 == null ? "-" : $"Channel {radio24.Channel}";
            Wifi24Clients = $"{activeNetworks.Where(r => r.Band.StartsWith("2.4", StringComparison.OrdinalIgnoreCase)).Sum(r => r.ClientCount)} clients";
            Wifi24Status = radio24?.StatusDisplay ?? RouterPilotStatusPresentation.NotAvailable;

            Wifi5Ssid = radio5?.Ssid ?? "Not detected";
            Wifi5Channel = radio5 == null ? "-" : $"Channel {radio5.Channel}";
            Wifi5Clients = $"{activeNetworks.Where(r => r.Band.StartsWith("5", StringComparison.OrdinalIgnoreCase)).Sum(r => r.ClientCount)} clients";
            Wifi5Status = radio5?.StatusDisplay ?? RouterPilotStatusPresentation.NotAvailable;
        }

        public void ClearWifiRadiosForRouterSwitch() => UpdateWifiRadios([]);

        private void UpdateWifiIntelligence(IEnumerable<WifiRadioInfo> networks)
        {
            List<WifiRadioInfo> activeNetworks = networks.ToList();
            List<(WifiRadioInfo Network, WifiClientInfo Client, int Signal)> clients = activeNetworks
                .SelectMany(network => network.Clients.Select(client => (Network: network, Client: client, Signal: ParseWifiSignal(client.Signal))))
                .ToList();

            WifiClientTotal = clients.Count;
            List<(WifiRadioInfo Network, WifiClientInfo Client, int Signal)> uniqueClients = clients
                .GroupBy(item => WifiClientIdentity(item.Network, item.Client), StringComparer.OrdinalIgnoreCase)
                .Select(group => group.First())
                .ToList();
            WifiUniqueClientTotal = uniqueClients.Count;
            Wifi24ClientTotal = uniqueClients.Count(item => item.Network.Band.StartsWith("2.4", StringComparison.OrdinalIgnoreCase));
            Wifi5ClientTotal = uniqueClients.Count(item => item.Network.Band.StartsWith("5", StringComparison.OrdinalIgnoreCase));
            Wifi6ClientTotal = uniqueClients.Count(item => item.Network.Band.StartsWith("6", StringComparison.OrdinalIgnoreCase));
            WifiGuestClientTotal = uniqueClients.Count(item => item.Network.IsVerifiedGuestNetwork);
            _wifi24Distribution[0] = Wifi24ClientTotal;
            _wifi5Distribution[0] = Wifi5ClientTotal;
            _wifi6Distribution[0] = Wifi6ClientTotal;
            _wifiUnknownDistribution[0] = uniqueClients.Count - Wifi24ClientTotal - Wifi5ClientTotal - Wifi6ClientTotal;
            List<ISeries> activeBandSeries = [];
            if (activeNetworks.Any(network => network.Band.StartsWith("2.4", StringComparison.OrdinalIgnoreCase))) activeBandSeries.Add(_wifi24BandSeries);
            if (activeNetworks.Any(network => network.Band.StartsWith("5", StringComparison.OrdinalIgnoreCase))) activeBandSeries.Add(_wifi5BandSeries);
            if (activeNetworks.Any(network => network.Band.StartsWith("6", StringComparison.OrdinalIgnoreCase))) activeBandSeries.Add(_wifi6BandSeries);
            if (_wifiUnknownDistribution[0] > 0) activeBandSeries.Add(_wifiUnknownBandSeries);
            if (!WifiBandDistributionSeries.SequenceEqual(activeBandSeries))
            {
                WifiBandDistributionSeries = activeBandSeries.ToArray();
                OnPropertyChanged(nameof(WifiBandDistributionSeries));
            }
            _wifiSignalMapPoints.Clear();
            foreach ((WifiRadioInfo network, WifiClientInfo client, int signal) in uniqueClients.Where(item => item.Signal != int.MinValue))
            {
                double band = network.Band.StartsWith("2.4", StringComparison.OrdinalIgnoreCase) ? 1 : network.Band.StartsWith("5", StringComparison.OrdinalIgnoreCase) ? 2 : network.Band.StartsWith("6", StringComparison.OrdinalIgnoreCase) ? 3 : 3.25;
                _wifiSignalMapPoints.Add(new WifiSignalMapPoint(client.Name, network.Band, network.Ssid, client.DisplayIpAddress, client.DisplaySignal, client.SignalQuality, band, signal, client.WirelessGeneration, client.RxLinkRate, client.TxLinkRate, client.DisplayMacAddress, client.Channel, client.ChannelWidth));
            }
            List<(WifiRadioInfo Network, WifiClientInfo Client, int Signal)> samples = clients
                .Where(item => item.Signal != int.MinValue)
                .ToList();
            WifiClientsWithSignal = samples.Count;

            string[] qualities = ["Excellent", "Good", "Fair", "Poor"];
            WifiSignalQuality.Clear();
            foreach (string quality in qualities)
            {
                WifiSignalQuality.Add(new WifiSignalQualitySummary
                {
                    Quality = quality,
                    Count = samples.Count(item => item.Client.SignalQuality == quality)
                });
            }

            WeakWifiClients.Clear();
            foreach ((WifiRadioInfo network, WifiClientInfo client, int signal) in samples
                         .Where(item => item.Client.SignalQuality is "Fair" or "Poor")
                         .OrderBy(item => item.Signal))
            {
                WeakWifiClients.Add(new WifiWeakClientInfo
                {
                    Name = client.Name,
                    Band = network.Band,
                    Ssid = network.Ssid,
                    Signal = client.Signal,
                    SignalQuality = client.SignalQuality,
                    SignalDbm = signal
                });
            }

            OnPropertyChanged(nameof(WifiClientsWithSignal));
            OnPropertyChanged(nameof(WifiClientsWithoutSignal));
            OnPropertyChanged(nameof(WifiMapDiagnosticSummary));
            OnPropertyChanged(nameof(WifiClientTotal));
            OnPropertyChanged(nameof(WifiSignalAvailabilityDisplay));
            OnPropertyChanged(nameof(HasWeakWifiClients));
            OnPropertyChanged(nameof(HasWifiClients));
            OnPropertyChanged(nameof(HasWifiSignalData));
            OnPropertyChanged(nameof(WifiSignalEmptyMessage));
            OnPropertyChanged(nameof(WifiUniqueClientTotal));
            OnPropertyChanged(nameof(Wifi24ClientTotal));
            OnPropertyChanged(nameof(Wifi5ClientTotal));
            OnPropertyChanged(nameof(Wifi6ClientTotal));
            OnPropertyChanged(nameof(WifiGuestClientTotal));
        }

        private static string WifiClientIdentity(WifiRadioInfo network, WifiClientInfo client)
        {
            string mac = new string((client.MacAddress ?? string.Empty)
                .Where(Uri.IsHexDigit)
                .Select(char.ToUpperInvariant)
                .ToArray());
            return mac.Length == 12
                ? "mac:" + mac
                : $"network:{network.Interface}|{client.IpAddress}|{client.Name}";
        }

        private static string WifiNetworkIdentity(WifiRadioInfo network) =>
            $"{network.Radio}|{network.Interface}|{network.Ssid}|{network.NetworkAssociation}";

        private static int ParseWifiSignal(string? value)
        {
            string numeric = (value ?? string.Empty)
                .Replace("dBm", string.Empty, StringComparison.OrdinalIgnoreCase)
                .Trim();
            return int.TryParse(numeric, out int signal) ? signal : int.MinValue;
        }

        public void UpdateDhcpSnapshot(
            DhcpSnapshot snapshot,
            IReadOnlyDictionary<string, ClientProfile> profiles)
        {
            ApplyObservedLeaseNames(snapshot.Reservations, snapshot.Leases);
            _displayNames.UpdateRouterReservations(snapshot.Reservations);
            ApplyDhcpProfileCorrelation(snapshot.Leases, profiles);
            ApplyDhcpProfileCorrelation(snapshot.Reservations, profiles);

            ReplaceDhcpCollection(DhcpConfigurations, snapshot.Configurations);
            ReplaceDhcpCollection(DhcpLeases, snapshot.Leases);
            ReplaceDhcpCollection(DhcpReservations, snapshot.Reservations);
            ReplaceDhcpCollection(DhcpNetworkScopes, snapshot.Scopes);
            ReplaceDhcpCollection(DhcpWarnings, snapshot.Warnings);
            ReplaceDhcpCollection(DhcpScopeCapacities, BuildDhcpScopeCapacities(snapshot.Scopes, snapshot.Leases, snapshot.Reservations));
            ReplaceDhcpCollection(UnreservedDhcpLeases, BuildUnreservedDhcpLeases(snapshot.Leases, snapshot.Reservations));
            RebuildLanClients();

            RouterCapabilities.Dhcp.Read = snapshot.Configurations.Count > 0;
            RouterCapabilities.Dhcp.ActiveLeases = true;
            RouterCapabilities.Dhcp.ReservationsRead = snapshot.Reservations.Count > 0 || snapshot.Configurations.Count > 0;
            DhcpReservationValidationReady = snapshot.Configurations.Count > 0 &&
                snapshot.Scopes.Any(scope => scope.DhcpEnabled && scope.Status == "Active" &&
                    scope.NetworkAddress is not null && scope.BroadcastAddress is not null && scope.RouterAddress is not null) &&
                snapshot.Reservations is not null;
            UpdateDhcpReservationWriteCapability();
            OnPropertyChanged(nameof(DhcpReservationValidationReady));
            OnPropertyChanged(nameof(CanManageDhcpReservations));
            DhcpLoaded = true;
            OnPropertyChanged(nameof(DhcpStatusDisplay));
            OnPropertyChanged(nameof(DhcpStatusColour));
            OnPropertyChanged(nameof(HasDhcpLeases));
            OnPropertyChanged(nameof(HasDhcpReservations));
            OnPropertyChanged(nameof(HasUnreservedDhcpLeases));
            OnPropertyChanged(nameof(UnreservedDhcpLeaseCount));
            ReevaluatePortForwardIntelligence();
        }

        /// <summary>Builds map nodes from already-loaded DHCP and Wi-Fi snapshots.</summary>
        private void RebuildLanClients()
        {
            string? selectedMac = SelectedMapClient is { } selected && ClientIdentity.IsMacKey(selected.MacAddress)
                ? ClientIdentity.NormalizeMac(selected.MacAddress)
                : null;
            Dictionary<string, LanClientInfo> clients = new(StringComparer.OrdinalIgnoreCase);
            foreach (DhcpLeaseInfo lease in DhcpLeases.Where(IsCurrentDhcpLease))
            {
                string mac = ClientIdentity.NormalizeMac(lease.MacAddress);
                if (!ClientIdentity.IsMacKey(mac)) continue;
                clients[mac] = new LanClientInfo
                {
                    Name = _displayNames.Resolve(lease.MacAddress, lease.IpAddress,
                        string.IsNullOrWhiteSpace(lease.ClientName) ? lease.Hostname : lease.ClientName),
                    IpAddress = lease.IpAddress,
                    MacAddress = lease.MacAddress,
                    ConnectionType = "LAN / unknown attachment",
                    InterfaceDisplay = "Network attachment not reported",
                    Interface = "Unknown",
                    IsStaticReservation = lease.IsStatic,
                    IsOnline = true
                };
            }
            foreach (WifiRadioInfo radio in WifiNetworks)
            foreach (WifiClientInfo client in radio.Clients)
            {
                string mac = ClientIdentity.NormalizeMac(client.MacAddress);
                if (!ClientIdentity.IsMacKey(mac)) continue;
                clients[mac] = new LanClientInfo
                {
                    Name = _displayNames.Resolve(client.MacAddress, client.IpAddress,
                        string.IsNullOrWhiteSpace(client.Name) ? "Unknown device" : client.Name),
                    IpAddress = client.IpAddress,
                    MacAddress = client.MacAddress,
                    ConnectionType = "Wi-Fi",
                    InterfaceDisplay = string.Join(" · ", new[] { radio.Band, radio.Ssid }.Where(value => !string.IsNullOrWhiteSpace(value) && value != "-")),
                    Interface = radio.Interface,
                    IsOnline = true
                };
            }
            LanClients.Clear();
            foreach (LanClientInfo client in clients.Values.OrderBy(client => client.Name, StringComparer.OrdinalIgnoreCase)) LanClients.Add(client);
            SelectedMapClient = selectedMac is null ? null : LanClients.FirstOrDefault(client => ClientIdentity.MacEquals(client.MacAddress, selectedMac));
        }

        private static IEnumerable<DhcpScopeCapacityInfo> BuildDhcpScopeCapacities(
            IEnumerable<DhcpNetworkScopeInfo> scopes,
            IEnumerable<DhcpLeaseInfo> leases,
            IEnumerable<DhcpReservationInfo> reservations)
        {
            List<DhcpLeaseInfo> currentLeases = leases.Where(IsCurrentDhcpLease).ToList();
            List<DhcpReservationInfo> enabledReservations = reservations.Where(reservation => reservation.Enabled).ToList();

            return scopes.Where(scope => scope.DhcpEnabled).Select(scope =>
            {
                int activeLeaseCount = currentLeases
                    .Where(lease => IsInDynamicRange(scope, lease.IpAddress))
                    .Select(lease => lease.IpAddress.Trim())
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Count();

                int reservationCount = enabledReservations.Count(reservation =>
                    ParseIpv4(reservation.IpAddress) is IPAddress address && scope.ContainsAddress(address));
                int reservationsInDynamicRange = enabledReservations.Count(reservation => IsInDynamicRange(scope, reservation.IpAddress));

                return new DhcpScopeCapacityInfo
                {
                    Scope = scope,
                    ActiveLeaseCount = activeLeaseCount,
                    EnabledReservationCount = reservationCount,
                    EnabledReservationsInDynamicRangeCount = reservationsInDynamicRange
                };
            });
        }

        private static IEnumerable<DhcpLeaseInfo> BuildUnreservedDhcpLeases(
            IEnumerable<DhcpLeaseInfo> leases,
            IEnumerable<DhcpReservationInfo> reservations)
        {
            List<DhcpReservationInfo> enabledReservations = reservations.Where(reservation => reservation.Enabled).ToList();
            return leases.Where(IsCurrentDhcpLease)
                .Where(lease => !enabledReservations.Any(reservation => ClientIdentity.MacEquals(reservation.MacAddress, lease.MacAddress)))
                .ToList();
        }

        private static bool IsCurrentDhcpLease(DhcpLeaseInfo lease) =>
            lease.IsStatic || lease.Expiry is null || lease.Expiry > DateTimeOffset.UtcNow;

        private static bool IsInDynamicRange(DhcpNetworkScopeInfo scope, string? address)
        {
            IPAddress? parsedAddress = ParseIpv4(address);
            IPAddress? start = ParseIpv4(scope.DynamicRangeStart);
            IPAddress? end = ParseIpv4(scope.DynamicRangeEnd);
            if (parsedAddress is null || start is null || end is null) return false;

            uint value = ToIpv4UInt(parsedAddress);
            return value >= ToIpv4UInt(start) && value <= ToIpv4UInt(end);
        }

        private static IPAddress? ParseIpv4(string? value) =>
            IPAddress.TryParse(value, out IPAddress? address) && address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork
                ? address
                : null;

        private static uint ToIpv4UInt(IPAddress address)
        {
            byte[] bytes = address.GetAddressBytes();
            return ((uint)bytes[0] << 24) | ((uint)bytes[1] << 16) | ((uint)bytes[2] << 8) | bytes[3];
        }

        public void ReevaluatePortForwardIntelligence()
        {
            PortForwardRuleIntelligence.Evaluate(
                PortForwardRules,
                DhcpLeases,
                DhcpReservations,
                WifiNetworks,
                DhcpLoaded);
            OnPropertyChanged(nameof(PortForwardRules));
            NotifyExposureSummary();
        }

        private void NotifyExposureSummary()
        {
            OnPropertyChanged(nameof(ExposureTelemetryDisplay));
            OnPropertyChanged(nameof(FirewallEngineDisplay));
            OnPropertyChanged(nameof(StaticPortForwardCountDisplay));
            OnPropertyChanged(nameof(EnabledStaticPortForwardCountDisplay));
            OnPropertyChanged(nameof(DisabledStaticPortForwardCountDisplay));
            OnPropertyChanged(nameof(WanLanForwardingDisplay));
            OnPropertyChanged(nameof(PortForwardingSummaryDetail));
            OnPropertyChanged(nameof(UpnpDisplay));
            OnPropertyChanged(nameof(UpnpMappingCountDisplay));
            OnPropertyChanged(nameof(DmzDisplay));
            OnPropertyChanged(nameof(WanRemoteAdministrationDisplay));
        }

        private static void ApplyDhcpProfileCorrelation(
            IEnumerable<DhcpLeaseInfo> leases,
            IReadOnlyDictionary<string, ClientProfile> profiles)
        {
            foreach (DhcpLeaseInfo lease in leases)
            {
                if (!profiles.TryGetValue(ClientIdentity.NormalizeMac(lease.MacAddress), out ClientProfile? profile)) continue;
                lease.ProfileId = profile.Key;
                lease.IsFavourite = profile.IsFavorite;
                if (string.IsNullOrWhiteSpace(lease.ConfiguredName) && IsUnavailableDhcpName(lease.Hostname) && !string.IsNullOrWhiteSpace(profile.Nickname)) lease.ClientName = profile.Nickname;
                if (!string.IsNullOrWhiteSpace(profile.Category)) lease.DeviceType = profile.Category;
            }
        }

        private static void ApplyObservedLeaseNames(
            IEnumerable<DhcpReservationInfo> reservations,
            IEnumerable<DhcpLeaseInfo> leases)
        {
            Dictionary<string, DhcpLeaseInfo> leasesByMac = leases
                .Where(lease => ClientIdentity.IsMacKey(lease.MacAddress))
                .GroupBy(lease => ClientIdentity.NormalizeMac(lease.MacAddress), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);

            foreach (DhcpReservationInfo reservation in reservations)
            {
                // Never replace a configured UCI/GL.iNet name.  An observed
                // lease name is presentation-only and is accepted solely on an
                // exact MAC match, the same identity used by View client.
                if (!string.IsNullOrWhiteSpace(reservation.ConfiguredName) ||
                    !IsUnavailableDhcpName(reservation.Hostname) ||
                    !leasesByMac.TryGetValue(ClientIdentity.NormalizeMac(reservation.MacAddress), out DhcpLeaseInfo? lease))
                    continue;

                string observedName = !IsUnavailableDhcpName(lease.ClientName)
                    ? lease.ClientName
                    : lease.Hostname;
                if (!IsUnavailableDhcpName(observedName)) reservation.Hostname = observedName;
            }
        }

        private static void ApplyDhcpProfileCorrelation(
            IEnumerable<DhcpReservationInfo> reservations,
            IReadOnlyDictionary<string, ClientProfile> profiles)
        {
            foreach (DhcpReservationInfo reservation in reservations)
            {
                if (!profiles.TryGetValue(ClientIdentity.NormalizeMac(reservation.MacAddress), out ClientProfile? profile)) continue;
                reservation.ProfileId = profile.Key;
                reservation.IsFavourite = profile.IsFavorite;
                if (string.IsNullOrWhiteSpace(reservation.ConfiguredName) && !string.IsNullOrWhiteSpace(profile.Nickname)) reservation.Hostname = profile.Nickname;
                if (!string.IsNullOrWhiteSpace(profile.Category)) reservation.DeviceType = profile.Category;
            }
        }

        private void RefreshCurrentDeviceSnapshot()
        {
            if (_clientInventory is null || _activeRouter is null ||
                !_activeRouter.TryGetCurrentProfileId(out string profileId))
            {
                CurrentDeviceSnapshot = OverviewCurrentDeviceSnapshot.Waiting;
                return;
            }

            CurrentDeviceSnapshot = OverviewCurrentDeviceProjection.Create(
                _clientInventory.DeviceSnapshot,
                profileId,
                _activeRouter.Version);
        }

        private static bool IsUnavailableDhcpName(string? value) =>
            string.IsNullOrWhiteSpace(value) || value == "—" || value == "-" ||
            value.Equals("Unknown device", StringComparison.OrdinalIgnoreCase);

        private static void ReplaceDhcpCollection<T>(ObservableCollection<T> target, IEnumerable<T> values)
        {
            target.Clear();
            foreach (T value in values) target.Add(value);
        }

        //
        // Collection updates
        //

        public void UpdateNetworkTraffic(
            double downloadMbps,
            double uploadMbps,
            double peakDownloadMbps,
            double peakUploadMbps,
            double averageDownloadMbps,
            double averageUploadMbps,
            string interfaceName,
            DateTimeOffset capturedAtUtc)
        {
            if (Application.Current?.Dispatcher is { } dispatcher &&
                !dispatcher.CheckAccess())
            {
                dispatcher.Invoke(
                    () => UpdateNetworkTraffic(
                        downloadMbps,
                        uploadMbps,
                        peakDownloadMbps,
                        peakUploadMbps,
                        averageDownloadMbps,
                        averageUploadMbps,
                        interfaceName,
                        capturedAtUtc));
                return;
            }

            WanInterface = string.IsNullOrWhiteSpace(interfaceName)
                ? "-"
                : interfaceName;

            CurrentDownload = FormatTrafficRate(downloadMbps);
            CurrentUpload = FormatTrafficRate(uploadMbps);
            PeakDownload = FormatTrafficRate(peakDownloadMbps);
            PeakUpload = FormatTrafficRate(peakUploadMbps);
            AverageDownload = FormatTrafficRate(averageDownloadMbps);
            AverageUpload = FormatTrafficRate(averageUploadMbps);

            AddTrafficPoint(DownloadHistory, downloadMbps);
            AddTrafficPoint(UploadHistory, uploadMbps);
            UpdateOverviewNetworkTraffic(downloadMbps, uploadMbps, capturedAtUtc);
        }

        public void ClearNetworkTraffic()
        {
            if (Application.Current?.Dispatcher is { } dispatcher &&
                !dispatcher.CheckAccess())
            {
                dispatcher.Invoke(ClearNetworkTraffic);
                return;
            }

            WanInterface = "-";
            CurrentDownload = "0 Mbps";
            CurrentUpload = "0 Mbps";
            PeakDownload = "0 Mbps";
            PeakUpload = "0 Mbps";
            AverageDownload = "0 Mbps";
            AverageUpload = "0 Mbps";
            DownloadHistory.Clear();
            UploadHistory.Clear();
            _overviewDownloadHistory.Clear();
            _overviewUploadHistory.Clear();
            _overviewLatestDownload.Clear();
            _overviewLatestUpload.Clear();
            _overviewTrafficTimelineOriginUtc = null;
            _overviewTrafficTimelineEndSeconds = 0;
            _overviewTrafficScaleMaxMbps = OverviewTrafficMinimumScaleMbps;
            UpdateOverviewTrafficAxes(DateTimeOffset.UtcNow);
        }

        private static void AddTrafficPoint(
            ObservableCollection<double> collection,
            double value)
        {
            collection.Add(Math.Max(0, value));

            while (collection.Count > TrafficHistoryCapacity)
            {
                collection.RemoveAt(0);
            }
        }

        private void UpdateOverviewNetworkTraffic(
            double downloadMbps,
            double uploadMbps,
            DateTimeOffset capturedAtUtc)
        {
            DateTimeOffset timestamp = capturedAtUtc.ToUniversalTime();
            _overviewTrafficTimelineOriginUtc ??= timestamp;
            AddOverviewTrafficPoint(_overviewDownloadHistory, _overviewLatestDownload, timestamp, downloadMbps);
            AddOverviewTrafficPoint(_overviewUploadHistory, _overviewLatestUpload, timestamp, uploadMbps);
            UpdateOverviewTrafficAxes(timestamp);
        }

        private void AddOverviewTrafficPoint(
            ObservableCollection<TimedTrafficPoint> history,
            ObservableCollection<TimedTrafficPoint> latest,
            DateTimeOffset timestamp,
            double megabitsPerSecond)
        {
            if (history.LastOrDefault() is TimedTrafficPoint previous &&
                (timestamp - previous.TimestampUtc).TotalSeconds > TrafficSampleIntervalSeconds * 1.5d)
            {
                // An explicit NaN breaks the line across an observed polling
                // gap. It is a missing-data marker, not a traffic sample.
                history.Add(new TimedTrafficPoint(
                    previous.TimestampUtc.AddSeconds(TrafficSampleIntervalSeconds),
                    double.NaN));
            }

            TimedTrafficPoint point = new(timestamp, Math.Max(0, megabitsPerSecond));
            history.Add(point);
            latest.Clear();
            latest.Add(point);

            DateTimeOffset earliest = timestamp - OverviewTrafficWindow;
            while (history.Count > 0 && history[0].TimestampUtc < earliest)
            {
                history.RemoveAt(0);
            }
        }

        private void UpdateOverviewTrafficAxes(DateTimeOffset timestamp)
        {
            _overviewTrafficTimelineEndSeconds = Math.Max(
                _overviewTrafficTimelineEndSeconds,
                OverviewTrafficCoordinateSeconds(timestamp));

            double observedMaximum = _overviewDownloadHistory
                .Concat(_overviewUploadHistory)
                .Where(point => double.IsFinite(point.MegabitsPerSecond))
                .Select(point => point.MegabitsPerSecond)
                .DefaultIfEmpty(0d)
                .Max();
            double target = NiceTrafficScale(Math.Max(OverviewTrafficMinimumScaleMbps, observedMaximum * 1.15d));
            _overviewTrafficScaleMaxMbps = target > _overviewTrafficScaleMaxMbps
                ? target
                : Math.Max(target, _overviewTrafficScaleMaxMbps * 0.90d);

            Axis yAxis = OverviewNetworkTrafficYAxes[0];
            yAxis.MaxLimit = _overviewTrafficScaleMaxMbps;
            yAxis.MinStep = _overviewTrafficScaleMaxMbps / 2d;
            Axis xAxis = OverviewNetworkTrafficXAxes[0];
            xAxis.MinLimit = _overviewTrafficTimelineEndSeconds - OverviewTrafficWindow.TotalSeconds;
            xAxis.MaxLimit = _overviewTrafficTimelineEndSeconds;
            OnPropertyChanged(nameof(OverviewNetworkTrafficXAxes));
            OnPropertyChanged(nameof(OverviewNetworkTrafficYAxes));
        }

        private static double NiceTrafficScale(double value)
        {
            if (value <= OverviewTrafficMinimumScaleMbps)
            {
                return OverviewTrafficMinimumScaleMbps;
            }

            double magnitude = Math.Pow(10d, Math.Floor(Math.Log10(Math.Max(value, 0.0001d))));
            double normalized = value / magnitude;
            double rounded = normalized <= 1d ? 1d : normalized <= 2d ? 2d : normalized <= 5d ? 5d : 10d;
            return rounded * magnitude;
        }

        private double OverviewTrafficCoordinateSeconds(DateTimeOffset timestampUtc) =>
            _overviewTrafficTimelineOriginUtc is { } origin
                ? (timestampUtc - origin).TotalSeconds
                : 0d;

        private string FormatOverviewTrafficTimeLabel(double coordinateSeconds)
        {
            int secondsAgo = Math.Max(0, (int)Math.Round(_overviewTrafficTimelineEndSeconds - coordinateSeconds));
            return secondsAgo switch
            {
                120 => "2m ago",
                90 => "90s ago",
                60 => "1m ago",
                30 => "30s ago",
                0 => "Now",
                _ => string.Empty
            };
        }

        private static string FormatOverviewTrafficScaleLabel(double megabitsPerSecond) =>
            megabitsPerSecond >= 1d
                ? $"{megabitsPerSecond:0.#} Mbps"
                : $"{megabitsPerSecond * 1000d:0} Kbps";

        private static string FormatTrafficTimeLabel(double sampleIndex)
        {
            int secondsAgo = Math.Max(
                0,
                (int)Math.Round(
                    (TrafficHistoryCapacity - sampleIndex) *
                    TrafficSampleIntervalSeconds));

            return secondsAgo switch
            {
                120 => "2m ago",
                60 => "1m ago",
                0 => "Now",
                _ => $"{secondsAgo}s ago"
            };
        }

        private static string FormatSessionDuration(TimeSpan duration) =>
            duration.TotalHours >= 1 ? $"{duration.TotalHours:0.#} hours" : $"{Math.Max(0, duration.TotalMinutes):0} minutes";

        private static string FormatTrafficRate(double megabitsPerSecond)
        {
            if (megabitsPerSecond >= 1000)
            {
                return $"{megabitsPerSecond / 1000d:0.00} Gbps";
            }

            if (megabitsPerSecond >= 1)
            {
                return $"{megabitsPerSecond:0.0} Mbps";
            }

            return $"{megabitsPerSecond * 1000d:0} Kbps";
        }

        private void RecordAdGuardSessionStatistics(AdGuardStatistics statistics)
        {
            if (statistics.TotalQueries < 0 || statistics.BlockedQueries < 0 || statistics.BlockedQueries > statistics.TotalQueries)
                return;
            if (_adGuardPreviousQueries is null || _adGuardPreviousBlocked is null)
            {
                _adGuardPreviousQueries = statistics.TotalQueries;
                _adGuardPreviousBlocked = statistics.BlockedQueries;
                _adGuardSessionStarted ??= DateTime.Now;
                _adGuardSessionSamples = Math.Max(1, _adGuardSessionSamples);
                NotifyAdGuardSession();
                return;
            }
            if (statistics.TotalQueries < _adGuardPreviousQueries || statistics.BlockedQueries < _adGuardPreviousBlocked)
            {
                AddAdGuardSessionEvent("Protection statistics baseline reset");
                _adGuardPreviousQueries = statistics.TotalQueries;
                _adGuardPreviousBlocked = statistics.BlockedQueries;
                return;
            }
            _adGuardSessionQueries += statistics.TotalQueries - _adGuardPreviousQueries.Value;
            _adGuardSessionBlocked += statistics.BlockedQueries - _adGuardPreviousBlocked.Value;
            _adGuardPreviousQueries = statistics.TotalQueries;
            _adGuardPreviousBlocked = statistics.BlockedQueries;
            _adGuardSessionStarted ??= DateTime.Now;
            _adGuardSessionSamples++;
            NotifyAdGuardSession();
        }

        private void AddAdGuardSessionEvent(string message)
        {
            AdGuardSessionEvents.Insert(0, $"{DateTime.Now:g}  {message}");
            while (AdGuardSessionEvents.Count > 100) AdGuardSessionEvents.RemoveAt(AdGuardSessionEvents.Count - 1);
            NotifyAdGuardSession();
        }

        private void NotifyAdGuardSession()
        {
            OnPropertyChanged(nameof(AdGuardSessionQueriesDisplay));
            OnPropertyChanged(nameof(AdGuardSessionBlockedDisplay));
            OnPropertyChanged(nameof(AdGuardSessionAllowedDisplay));
            OnPropertyChanged(nameof(AdGuardSessionBlockRateDisplay));
            OnPropertyChanged(nameof(AdGuardSessionBlockRatePercent));
            OnPropertyChanged(nameof(HasAdGuardSessionData));
            OnPropertyChanged(nameof(AdGuardSessionInsight));
            OnPropertyChanged(nameof(AdGuardSessionSamplesDisplay));
            OnPropertyChanged(nameof(AdGuardSessionDurationDisplay));
            OnPropertyChanged(nameof(AdGuardSessionHistoryDisplay));
        }

        public void UpdateAdGuardStatistics(
            AdGuardStatistics statistics)
        {
            if (Application.Current?.Dispatcher is { } dispatcher &&
                !dispatcher.CheckAccess())
            {
                dispatcher.Invoke(
                    () => UpdateAdGuardStatistics(statistics));
                return;
            }

            RecordAdGuardSessionStatistics(statistics);
            _adGuardStatisticsLastSuccessUtc = DateTimeOffset.UtcNow;
            OnPropertyChanged(nameof(AdGuardStatisticsLastSuccessUtc));
            OnPropertyChanged(nameof(HasStaleAdGuardStatistics));
            OnPropertyChanged(nameof(AdGuardStatisticsFreshnessDisplay));
            AdGuardAverageProcessingTimeSeconds = statistics.AverageProcessingTimeSeconds;
            OnPropertyChanged(nameof(AdGuardAverageProcessingTimeSeconds));
            OnPropertyChanged(nameof(AdGuardAverageProcessingMillisecondsDisplay));
            _hasAdGuardStatistics = statistics.TotalQueries >= 0 &&
                                    statistics.BlockedQueries >= 0 &&
                                    statistics.BlockedQueries <= statistics.TotalQueries;
            OnPropertyChanged(nameof(HasAdGuardAggregateStatistics));
            _adGuardStatisticsQueries = statistics.TotalQueries;
            _adGuardStatisticsBlocked = statistics.BlockedQueries;
            OnPropertyChanged(nameof(AdGuardAllowedQueriesDisplay));
            OnPropertyChanged(nameof(AdGuardAllowedPercentageDisplay));
            _hasCompatibleBlockedHistory = statistics.HasCompatibleBlockedHistory;
            OnPropertyChanged(nameof(HasCompatibleBlockedHistory));
            OnPropertyChanged(nameof(AdGuardHistoryLimitationText));
            string timeUnits =
                string.IsNullOrWhiteSpace(
                    statistics.QueryHistoryTimeUnits)
                    ? "hours"
                    : statistics.QueryHistoryTimeUnits;

            List<AdGuardTimePoint> incomingHistory =
                statistics.QueryHistory
                    .TakeLast(QueryHistoryCapacity)
                    .Select(point => new AdGuardTimePoint
                    {
                        Timestamp = NormalizeQueryHistoryTimestamp(
                            point.Timestamp,
                            timeUnits),
                        Queries = point.Queries,
                        Blocked = point.Blocked
                    })
                    .ToList();

            UpdateQueryHistory(incomingHistory, timeUnits);
            UpdateAdGuardActivitySeries();
            UpdateAdGuardActivityAxes();
            OnPropertyChanged(nameof(HasAdGuardQueryHistory));
            OnPropertyChanged(nameof(AdGuardHistoryPeriodDisplay));

            ReplaceCollection(
                TopClients,
                statistics.TopClients);

            ReplaceCollection(
                TopQueriedDomains,
                statistics.TopQueriedDomains);

            ReplaceCollection(
                TopBlockedDomains,
                statistics.TopBlockedDomains);
            NotifyAdGuardRankings();
        }

        public void UpdateRankingsFromQueryLog(
            IEnumerable<QueryLogEntry> entries,
            bool onlyWhenEmpty = true)
        {
            List<QueryLogEntry> snapshot =
                entries?.ToList() ??
                new List<QueryLogEntry>();

            if (snapshot.Count == 0)
            {
                return;
            }

            if (!onlyWhenEmpty ||
                TopClients.Count == 0)
            {
                ReplaceCollection(
                    TopClients,
                    snapshot
                        .Where(entry =>
                            !string.IsNullOrWhiteSpace(entry.Client))
                        .GroupBy(
                            entry => entry.Client,
                            StringComparer.OrdinalIgnoreCase)
                        .Select(group =>
                            new
                            {
                                Name = group.Key,
                                Count = group.Count()
                            })
                        .OrderByDescending(item => item.Count)
                        .ThenBy(item => item.Name)
                        .Take(10)
                        .Select(item =>
                            CreateRankedItem(
                                item.Name,
                                item.Count)));
            }

            if (!onlyWhenEmpty ||
                TopQueriedDomains.Count == 0)
            {
                ReplaceCollection(
                    TopQueriedDomains,
                    snapshot
                        .Where(entry =>
                            !string.IsNullOrWhiteSpace(entry.Domain))
                        .GroupBy(
                            entry => entry.Domain,
                            StringComparer.OrdinalIgnoreCase)
                        .Select(group =>
                            new
                            {
                                Name = group.Key,
                                Count = group.Count()
                            })
                        .OrderByDescending(item => item.Count)
                        .ThenBy(item => item.Name)
                        .Take(10)
                        .Select(item =>
                            CreateRankedItem(
                                item.Name,
                                item.Count)));
            }

            if (!onlyWhenEmpty ||
                TopBlockedDomains.Count == 0)
            {
                ReplaceCollection(
                    TopBlockedDomains,
                    snapshot
                        .Where(entry =>
                            entry.IsBlocked &&
                            !string.IsNullOrWhiteSpace(entry.Domain))
                        .GroupBy(
                            entry => entry.Domain,
                            StringComparer.OrdinalIgnoreCase)
                        .Select(group =>
                            new
                            {
                                Name = group.Key,
                                Count = group.Count()
                            })
                        .OrderByDescending(item => item.Count)
                        .ThenBy(item => item.Name)
                        .Take(10)
                        .Select(item =>
                            CreateRankedItem(
                                item.Name,
                                item.Count)));
            }

            NotifyAdGuardRankings();
        }

        private void NotifyAdGuardRankings()
        {
            OnPropertyChanged(nameof(HasMostBlockedDomain));
            OnPropertyChanged(nameof(MostBlockedDomainName));
            OnPropertyChanged(nameof(MostBlockedDomainCountDisplay));
            OnPropertyChanged(nameof(TopBlockedDomainsPreview));
            OnPropertyChanged(nameof(TopQueriedDomainsPreview));
            OnPropertyChanged(nameof(TopClientsPreview));
        }

        private static AdGuardRankedItem CreateRankedItem(
            string name,
            int count)
        {
            var item =
                new AdGuardRankedItem();

            // RouterPilot has used different display-property names for this
            // model during development. Set whichever one exists without
            // introducing another compile-time dependency.
            Type itemType =
                typeof(AdGuardRankedItem);

            string[] namePropertyCandidates =
            {
                "Name",
                "Domain",
                "Label",
                "Value",
                "Client"
            };

            foreach (string propertyName in namePropertyCandidates)
            {
                var property =
                    itemType.GetProperty(propertyName);

                if (property?.CanWrite == true &&
                    property.PropertyType == typeof(string))
                {
                    property.SetValue(item, name);
                    break;
                }
            }

            string[] countPropertyCandidates =
            {
                "Count",
                "Queries",
                "Total",
                "ValueCount"
            };

            foreach (string propertyName in countPropertyCandidates)
            {
                var property =
                    itemType.GetProperty(propertyName);

                if (property?.CanWrite != true)
                {
                    continue;
                }

                if (property.PropertyType == typeof(int))
                {
                    property.SetValue(item, count);
                    break;
                }

                if (property.PropertyType == typeof(long))
                {
                    property.SetValue(item, (long)count);
                    break;
                }
            }

            return item;
        }

        public void ClearAdGuardStatistics()
        {
            if (Application.Current?.Dispatcher is { } dispatcher &&
                !dispatcher.CheckAccess())
            {
                dispatcher.Invoke(ClearAdGuardStatistics);
                return;
            }

            AdGuardQueryHistory.Clear();
            _hasAdGuardStatistics = false;
            _adGuardStatisticsLastSuccessUtc = null;
            OnPropertyChanged(nameof(HasAdGuardAggregateStatistics));
            OnPropertyChanged(nameof(AdGuardStatisticsLastSuccessUtc));
            OnPropertyChanged(nameof(HasStaleAdGuardStatistics));
            OnPropertyChanged(nameof(AdGuardStatisticsFreshnessDisplay));
            _adGuardStatisticsQueries = 0;
            _adGuardStatisticsBlocked = 0;
            OnPropertyChanged(nameof(AdGuardAllowedQueriesDisplay));
            OnPropertyChanged(nameof(AdGuardAllowedPercentageDisplay));
            _hasCompatibleBlockedHistory = false;
            OnPropertyChanged(nameof(HasCompatibleBlockedHistory));
            OnPropertyChanged(nameof(AdGuardHistoryLimitationText));
            _activitySeriesUsesBlockedHistory = null;
            UpdateAdGuardActivitySeries();
            _adGuardActivityScaleUpperBound = 0;
            UpdateAdGuardActivityAxes();
            OnPropertyChanged(nameof(HasAdGuardQueryHistory));
            OnPropertyChanged(nameof(AdGuardHistoryPeriodDisplay));
            TopClients.Clear();
            TopQueriedDomains.Clear();
            TopBlockedDomains.Clear();
            NotifyAdGuardRankings();

            _adGuardPreviousQueries = null;
            _adGuardPreviousBlocked = null;
            _adGuardSessionQueries = 0;
            _adGuardSessionBlocked = 0;
            _adGuardSessionStarted = null;
            _adGuardSessionSamples = 0;
            AdGuardSessionEvents.Clear();
            NotifyAdGuardSession();

            AdGuardAverageProcessingTimeSeconds = null;
            OnPropertyChanged(nameof(AdGuardAverageProcessingTimeSeconds));
            OnPropertyChanged(nameof(AdGuardAverageProcessingMillisecondsDisplay));

            AdGuardProtectionEnabled = false;
            AdGuardProtectionPaused = false;
            AdGuardProtectionStatusKnown = false;
            AdGuardProtectionRemaining = "";
        }

        private string FormatQueryHistoryAxisLabel(double pointIndex)
        {
            int index = (int)Math.Round(pointIndex);

            return index >= 0 &&
                   index < AdGuardQueryHistory.Count
                ? AdGuardQueryHistory[index]
                    .FormatTimeLabel(_queryHistoryTimeUnits)
                : string.Empty;
        }

        private static bool IsCompatibleHistoryPoint(AdGuardTimePoint point) =>
            point.Queries >= 0 && point.Blocked >= 0 && point.Blocked <= point.Queries;

        private static string FormatQueryCountAxisLabel(double value)
        {
            if (!double.IsFinite(value) || value < 0) return string.Empty;
            if (value >= 1_000_000) return $"{value / 1_000_000d:0.#}M";
            if (value >= 1_000) return $"{value / 1_000d:0.#}k";
            return value.ToString("0");
        }

        private void UpdateAdGuardActivityChartTheme()
        {
            if (Application.Current?.Dispatcher is { } dispatcher && !dispatcher.CheckAccess())
            {
                dispatcher.BeginInvoke(UpdateAdGuardActivityChartTheme);
                return;
            }

            bool dark = ThemeService.IsDarkActive;
            SKColor text = SKColor.Parse(dark ? "#CBD5E1" : "#475569");
            SKColor mutedText = SKColor.Parse(dark ? "#AAB4C4" : "#64748B");
            SKColor grid = SKColor.Parse(dark ? "#55343A46" : "#66CBD5E1");

            QueryHistoryXAxes[0].LabelsPaint = new SolidColorPaint(text);
            QueryHistoryXAxes[0].NamePaint = new SolidColorPaint(text);
            QueryHistoryXAxes[0].SeparatorsPaint = new SolidColorPaint(grid) { StrokeThickness = 1 };
            QueryHistoryYAxes[0].LabelsPaint = new SolidColorPaint(text);
            QueryHistoryYAxes[0].NamePaint = new SolidColorPaint(text);
            QueryHistoryYAxes[0].SeparatorsPaint = new SolidColorPaint(grid) { StrokeThickness = 1 };
            OverviewQueryHistoryYAxes[0].LabelsPaint = new SolidColorPaint(text);
            OverviewQueryHistoryYAxes[0].SeparatorsPaint = new SolidColorPaint(grid) { StrokeThickness = 1 };

            AdGuardActivityXAxes[0].LabelsPaint = new SolidColorPaint(text);
            AdGuardActivityXAxes[0].NamePaint = new SolidColorPaint(text);
            AdGuardActivityXAxes[0].SeparatorsPaint = null;
            AdGuardActivityYAxes[0].LabelsPaint = new SolidColorPaint(text);
            AdGuardActivityYAxes[0].NamePaint = new SolidColorPaint(text);
            AdGuardActivityYAxes[0].SeparatorsPaint = new SolidColorPaint(grid) { StrokeThickness = 1 };

            AdGuardActivityLegendTextPaint = new SolidColorPaint(text);
            AdGuardActivityTooltipTextPaint = new SolidColorPaint(text);
            AdGuardActivityTooltipBackgroundPaint = new SolidColorPaint(
                SKColor.Parse(dark ? "#FF22262F" : "#FFFFFFFF"));

            if (_allowedActivitySeries is not null)
                _allowedActivitySeries.Fill = new SolidColorPaint(SKColor.Parse(dark ? "#4F8DFF" : "#2563EB"));
            if (_blockedActivitySeries is not null)
                _blockedActivitySeries.Fill = new SolidColorPaint(SKColor.Parse(dark ? "#37C871" : "#16A34A"));
            if (_totalActivitySeries is not null)
                _totalActivitySeries.Fill = new SolidColorPaint(SKColor.Parse(dark ? "#4F8DFF" : "#2563EB"));

            OnPropertyChanged(nameof(QueryHistoryXAxes));
            OnPropertyChanged(nameof(QueryHistoryYAxes));
            OnPropertyChanged(nameof(OverviewQueryHistoryYAxes));
            OnPropertyChanged(nameof(AdGuardActivityXAxes));
            OnPropertyChanged(nameof(AdGuardActivityYAxes));
            OnPropertyChanged(nameof(AdGuardActivityLegendTextPaint));
            OnPropertyChanged(nameof(AdGuardActivityTooltipTextPaint));
            OnPropertyChanged(nameof(AdGuardActivityTooltipBackgroundPaint));
        }

        private void DashboardViewModel_ThemeChanged(object? sender, EventArgs e)
        {
            UpdateAdGuardActivityChartTheme();
            UpdateNetworkTrafficChartTheme();
            OnPropertyChanged(nameof(NetworkHealthViewColour));
            OnPropertyChanged(nameof(NetworkHealthColour));
            OnPropertyChanged(nameof(CpuHealthColour));
            OnPropertyChanged(nameof(MemoryHealthColour));
            OnPropertyChanged(nameof(StorageHealthColour));
            OnPropertyChanged(nameof(TemperatureHealthColour));
            OnPropertyChanged(nameof(RouterStatusColour));
            OnPropertyChanged(nameof(AdGuardStatusColour));
            OnPropertyChanged(nameof(InternetStatusColour));
            OnPropertyChanged(nameof(VpnStatusColour));
            OnPropertyChanged(nameof(DhcpStatusColour));
            OnPropertyChanged(nameof(DataFreshnessColour));
        }

        private void UpdateNetworkTrafficChartTheme()
        {
            if (Application.Current?.Dispatcher is { } dispatcher && !dispatcher.CheckAccess())
            {
                dispatcher.BeginInvoke(UpdateNetworkTrafficChartTheme);
                return;
            }

            bool dark = ThemeService.IsDarkActive;
            var text = SKColor.Parse(dark ? "#CBD5E1" : "#475569");
            var grid = SKColor.Parse(dark ? "#55343A46" : "#66CBD5E1");
            NetworkTrafficLegendTextPaint = new SolidColorPaint(text);
            NetworkTrafficXAxes[0].LabelsPaint = new SolidColorPaint(text);
            NetworkTrafficXAxes[0].NamePaint = new SolidColorPaint(text);
            NetworkTrafficXAxes[0].SeparatorsPaint = new SolidColorPaint(grid) { StrokeThickness = 1 };
            NetworkTrafficYAxes[0].LabelsPaint = new SolidColorPaint(text);
            NetworkTrafficYAxes[0].NamePaint = new SolidColorPaint(text);
            NetworkTrafficYAxes[0].SeparatorsPaint = new SolidColorPaint(grid) { StrokeThickness = 1 };
            OverviewNetworkTrafficXAxes[0].LabelsPaint = new SolidColorPaint(text);
            OverviewNetworkTrafficYAxes[0].LabelsPaint = new SolidColorPaint(text);
            OverviewNetworkTrafficYAxes[0].SeparatorsPaint = new SolidColorPaint(grid) { StrokeThickness = 1 };
            OnPropertyChanged(nameof(NetworkTrafficLegendTextPaint));
            OnPropertyChanged(nameof(NetworkTrafficXAxes));
            OnPropertyChanged(nameof(NetworkTrafficYAxes));
            OnPropertyChanged(nameof(OverviewNetworkTrafficXAxes));
            OnPropertyChanged(nameof(OverviewNetworkTrafficYAxes));
        }

        private void UpdateAdGuardActivityAxes()
        {
            int count = AdGuardQueryHistory.Count;
            AdGuardActivityXAxes[0].MinStep = Math.Max(1d, Math.Ceiling(count / 6d));
            if (count == 0) return;

            double peak = AdGuardQueryHistory
                .Where(point => point.Queries >= 0)
                .Select(point => (double)point.Queries)
                .DefaultIfEmpty(0)
                .Max();

            if (_adGuardActivityScaleUpperBound <= 0 ||
                peak > _adGuardActivityScaleUpperBound * 0.85d ||
                peak < _adGuardActivityScaleUpperBound * 0.45d)
            {
                _adGuardActivityScaleUpperBound = NiceAxisUpperBound(peak);
            }

            AdGuardActivityYAxes[0].MinLimit = 0;
            AdGuardActivityYAxes[0].MaxLimit = _adGuardActivityScaleUpperBound;
            AdGuardActivityYAxes[0].MinStep = Math.Max(1d, Math.Ceiling(_adGuardActivityScaleUpperBound / 4d));
        }

        private static double NiceAxisUpperBound(double maximum)
        {
            if (!double.IsFinite(maximum) || maximum <= 0) return 10;
            double target = maximum * 1.1d;
            double magnitude = Math.Pow(10, Math.Floor(Math.Log10(target)));
            double normalized = target / magnitude;
            double step = normalized <= 1 ? 1 : normalized <= 2 ? 2 : normalized <= 5 ? 5 : 10;
            return step * magnitude;
        }

        private void UpdateAdGuardActivitySeries()
        {
            if (_activitySeriesUsesBlockedHistory == _hasCompatibleBlockedHistory) return;
            _activitySeriesUsesBlockedHistory = _hasCompatibleBlockedHistory;
            AdGuardActivitySeries = _hasCompatibleBlockedHistory
                ? [_allowedActivitySeries!, _blockedActivitySeries!]
                : [_totalActivitySeries!];
            OnPropertyChanged(nameof(AdGuardActivitySeries));
        }

        private void UpdateQueryHistory(
            IReadOnlyList<AdGuardTimePoint> incomingHistory,
            string timeUnits)
        {
            if (!CanUpdateQueryHistoryIncrementally(
                    incomingHistory,
                    timeUnits,
                    out int existingOverlapIndex))
            {
                RebuildQueryHistory(incomingHistory, timeUnits);
                return;
            }

            for (int index = 0;
                 index < existingOverlapIndex;
                 index++)
            {
                AdGuardQueryHistory.RemoveAt(0);
            }

            int overlapCount = AdGuardQueryHistory.Count;

            for (int index = 0; index < overlapCount; index++)
            {
                AdGuardTimePoint current = AdGuardQueryHistory[index];
                AdGuardTimePoint incoming = incomingHistory[index];

                if (current.Queries != incoming.Queries)
                {
                    AdGuardQueryHistory[index] = incoming;
                }
            }

            for (int index = overlapCount;
                 index < incomingHistory.Count;
                 index++)
            {
                AdGuardQueryHistory.Add(incomingHistory[index]);
            }

            _queryHistoryTimeUnits = timeUnits;
        }

        private bool CanUpdateQueryHistoryIncrementally(
            IReadOnlyList<AdGuardTimePoint> incomingHistory,
            string timeUnits,
            out int existingOverlapIndex)
        {
            existingOverlapIndex = -1;

            if (!string.Equals(
                    _queryHistoryTimeUnits,
                    timeUnits,
                    StringComparison.OrdinalIgnoreCase) ||
                AdGuardQueryHistory.Count == 0 ||
                incomingHistory.Count == 0 ||
                !HasValidQueryHistoryChronology(AdGuardQueryHistory, timeUnits) ||
                !HasValidQueryHistoryChronology(incomingHistory, timeUnits))
            {
                return false;
            }

            DateTime incomingStart = incomingHistory[0].Timestamp;
            existingOverlapIndex = AdGuardQueryHistory
                .Select((point, index) => (point, index))
                .Where(item => item.point.Timestamp == incomingStart)
                .Select(item => item.index)
                .DefaultIfEmpty(-1)
                .First();

            if (existingOverlapIndex < 0)
                return false;

            int overlapCount =
                AdGuardQueryHistory.Count - existingOverlapIndex;

            if (overlapCount > incomingHistory.Count)
                return false;

            for (int index = 0; index < overlapCount; index++)
            {
                if (AdGuardQueryHistory[existingOverlapIndex + index].Timestamp !=
                    incomingHistory[index].Timestamp)
                {
                    return false;
                }
            }

            return true;
        }

        private void RebuildQueryHistory(
            IReadOnlyList<AdGuardTimePoint> incomingHistory,
            string timeUnits)
        {
            AdGuardQueryHistory.Clear();

            foreach (AdGuardTimePoint point in incomingHistory)
                AdGuardQueryHistory.Add(point);

            _queryHistoryTimeUnits = timeUnits;
        }

        private static bool HasValidQueryHistoryChronology(
            IReadOnlyList<AdGuardTimePoint> history,
            string timeUnits)
        {
            for (int index = 1; index < history.Count; index++)
            {
                if (history[index].Timestamp <= history[index - 1].Timestamp ||
                    history[index].Timestamp != AddQueryHistoryBucket(
                        history[index - 1].Timestamp,
                        timeUnits))
                {
                    return false;
                }
            }

            return true;
        }

        private static DateTime NormalizeQueryHistoryTimestamp(
            DateTime timestamp,
            string timeUnits)
        {
            return timeUnits.ToLowerInvariant() switch
            {
                "second" or "seconds" => new DateTime(
                    timestamp.Year, timestamp.Month, timestamp.Day,
                    timestamp.Hour, timestamp.Minute, timestamp.Second,
                    timestamp.Kind),
                "minute" or "minutes" => new DateTime(
                    timestamp.Year, timestamp.Month, timestamp.Day,
                    timestamp.Hour, timestamp.Minute, 0,
                    timestamp.Kind),
                "day" or "days" => new DateTime(
                    timestamp.Year, timestamp.Month, timestamp.Day,
                    0, 0, 0, timestamp.Kind),
                "month" or "months" => new DateTime(
                    timestamp.Year, timestamp.Month, 1,
                    0, 0, 0, timestamp.Kind),
                _ => new DateTime(
                    timestamp.Year, timestamp.Month, timestamp.Day,
                    timestamp.Hour, 0, 0, timestamp.Kind)
            };
        }

        private static DateTime AddQueryHistoryBucket(
            DateTime timestamp,
            string timeUnits)
        {
            return timeUnits.ToLowerInvariant() switch
            {
                "second" or "seconds" => timestamp.AddSeconds(1),
                "minute" or "minutes" => timestamp.AddMinutes(1),
                "day" or "days" => timestamp.AddDays(1),
                "month" or "months" => timestamp.AddMonths(1),
                _ => timestamp.AddHours(1)
            };
        }

        private static void ReplaceCollection<T>(
            ObservableCollection<T> destination,
            IEnumerable<T> source)
        {
            destination.Clear();

            List<T> items = source
                .Take(5)
                .ToList();

            int maximumCount = items
                .OfType<AdGuardRankedItem>()
                .Select(item => item.Count)
                .DefaultIfEmpty(0)
                .Max();

            int rank = 1;

            foreach (T item in items)
            {
                if (item is AdGuardRankedItem rankedItem)
                {
                    rankedItem.Rank = rank;
                    rankedItem.RelativePercent =
                        maximumCount <= 0
                            ? 0
                            : Math.Max(4, rankedItem.Count * 100d / maximumCount);
                    rank++;
                }

                destination.Add(item);
            }
        }


        //
        // Refresh indicators
        //

        public void RefreshStatusIndicators()
        {
            OnPropertyChanged(nameof(RouterStatusText));
            OnPropertyChanged(nameof(RouterStatusColour));
            OnPropertyChanged(nameof(AdGuardStatusText));
            OnPropertyChanged(nameof(AdGuardStatusColour));
            OnPropertyChanged(nameof(AdGuardProtectionStatusText));
            OnPropertyChanged(nameof(AdGuardProtectionStatusColour));
            OnPropertyChanged(nameof(InternetStatusText));
            OnPropertyChanged(nameof(InternetRouteStatusText));
            OnPropertyChanged(nameof(InternetStatusColour));
            OnPropertyChanged(nameof(VpnStatusText));
            OnPropertyChanged(nameof(VpnCompactFooterStatusText));
            OnPropertyChanged(nameof(VpnFooterStatusText));
            OnPropertyChanged(nameof(VpnStatusColour));
            OnPropertyChanged(nameof(VpnStatusDetail));
            OnPropertyChanged(nameof(VpnProtocolDisplay));
            OnPropertyChanged(nameof(VpnNetworkSummary));
            OnPropertyChanged(nameof(IsVpnConnected));
            OnPropertyChanged(nameof(VpnContextLine));
            OnPropertyChanged(nameof(VpnDnsContext));
            OnPropertyChanged(nameof(OverallStatusColour));
            NotifyRouterHealthChanged();
        }


        //
        // Convert CPU text to progress value
        //

        partial void OnCpuUsageChanged(
            string value)
        {
            if (double.TryParse(
                value.Replace("%", ""),
                System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture,
                out double result))
            {
                CpuPercentage =
                    double.IsFinite(result) && result >= 0 && result <= 100
                        ? result
                        : 0;
            }
            else
            {
                CpuPercentage = 0;
            }

            OnPropertyChanged(nameof(CpuUsageDisplay));
        }


        partial void OnMemoryUsedChanged(string value) =>
            NotifyMemoryDetailsChanged();

        partial void OnMemoryTotalChanged(string value) =>
            NotifyMemoryDetailsChanged();

        partial void OnMemoryAvailableChanged(string value) =>
            NotifyMemoryDetailsChanged();

        partial void OnMemoryBufferedChanged(string value) =>
            NotifyMemoryDetailsChanged();

        partial void OnMemoryCacheChanged(string value) =>
            NotifyMemoryDetailsChanged();

        private void NotifyMemoryDetailsChanged()
        {
            OnPropertyChanged(nameof(HasMemoryDetails));
            OnPropertyChanged(nameof(MemoryDetailsText));
        }


        //
        // Status property updates
        //

        partial void OnRouterConnectedChanged(
            bool value)
        {
            if (value) HeaderRouterConnecting = false;
            OnPropertyChanged(nameof(CurrentRouterProfileName));
            NotifyHeaderRouterState();
            RefreshStatusIndicators();
            UpdateDhcpReservationWriteCapability();
            OnPropertyChanged(nameof(CanManageDhcpReservations));
        }

        partial void OnIsInitialisingChanged(bool value)
        {
            NotifyHeaderRouterState();
            RefreshStatusIndicators();
        }

        partial void OnHeaderRouterConnectingChanged(bool value) => NotifyHeaderRouterState();

        partial void OnRouterModelChanged(string value) => NotifyHeaderRouterState();

        partial void OnHostnameChanged(string value) => NotifyHeaderRouterState();

        partial void OnNetworkHealthChanged(NetworkHealthSnapshot value) => OnPropertyChanged(nameof(NetworkHealthColour));

        partial void OnNetworkHealthViewChanged(NetworkHealthViewSnapshot value)
        {
            OnPropertyChanged(nameof(NetworkHealthViewColour));
            OnPropertyChanged(nameof(OverviewCoreConditions));
        }

        partial void OnVpnSummaryChanged(VpnSummaryState value)
        {
            RefreshStatusIndicators();
        }

        partial void OnPublicIpChanged(string value) => OnPropertyChanged(nameof(PublicIpDisplay));

        partial void OnPublicIpStatusChanged(PublicIpStatus value) => OnPropertyChanged(nameof(PublicIpDisplay));

        partial void OnDhcpReservationMutationInProgressChanged(bool value) =>
            OnPropertyChanged(nameof(CanManageDhcpReservations));

        private void UpdateDhcpReservationWriteCapability() =>
            RouterCapabilities.Dhcp.ReservationsWrite =
                DhcpReservationValidationReady && RouterConnected;

        partial void OnAdGuardRunningChanged(
            bool value)
        {
            RefreshStatusIndicators();
        }

        partial void OnAdGuardAvailabilityChanged(
            AdGuardAvailabilityState value)
        {
            OnPropertyChanged(nameof(AdGuardAvailabilityMessage));
            OnPropertyChanged(nameof(IsAdGuardAvailable));
            OnPropertyChanged(nameof(AdGuardVersionDisplay));
            OnPropertyChanged(nameof(AdGuardServiceDisplay));
            OnPropertyChanged(nameof(AdGuardQueriesDisplay));
            OnPropertyChanged(nameof(AdGuardBlockedDisplay));
            OnPropertyChanged(nameof(AdGuardBlockRateDisplay));
            OnPropertyChanged(nameof(HasStaleAdGuardStatistics));
            OnPropertyChanged(nameof(AdGuardStatisticsFreshnessDisplay));
            OnPropertyChanged(nameof(HasAdGuardSessionData));
            OnPropertyChanged(nameof(AdGuardSessionInsight));
            OnPropertyChanged(nameof(AdGuardLiveStatusText));
            OnPropertyChanged(nameof(TopClientsEmptyText));
            OnPropertyChanged(nameof(TopBlockedDomainsEmptyText));
            OnPropertyChanged(nameof(TopQueriedDomainsEmptyText));
            NotifyAdGuardRankings();
            RefreshStatusIndicators();
            NotifyRouterHealthChanged();
        }

        partial void OnIncludeAdGuardHomeInRouterHealthChanged(bool value) =>
            NotifyRouterHealthChanged();

        partial void OnAdGuardMaintenanceStateChanged(AdGuardMaintenanceState value)
        {
            OnPropertyChanged(nameof(IsAdGuardAvailable));
            OnPropertyChanged(nameof(AdGuardAvailabilityMessage));
            OnPropertyChanged(nameof(AdGuardStatusSubtitle));
            RefreshStatusIndicators();
        }

        partial void OnAdGuardVersionChanged(string value) =>
            OnPropertyChanged(nameof(AdGuardVersionDisplay));

        partial void OnAdGuardServiceChanged(string value) =>
            OnPropertyChanged(nameof(AdGuardServiceDisplay));

        partial void OnAdGuardQueriesChanged(string value) =>
            OnPropertyChanged(nameof(AdGuardQueriesDisplay));

        partial void OnAdGuardBlockedChanged(string value) =>
            OnPropertyChanged(nameof(AdGuardBlockedDisplay));

        partial void OnAdGuardBlockRateChanged(string value) =>
            OnPropertyChanged(nameof(AdGuardBlockRateDisplay));

        partial void OnAdGuardProtectionEnabledChanged(
            bool value)
        {
            RefreshStatusIndicators();
        }

        partial void OnInternetConnectedChanged(
            bool value)
        {
            OnPropertyChanged(nameof(DnsResolverPath));
            RefreshStatusIndicators();
        }

        partial void OnExternalDnsChanged(string value) =>
            OnPropertyChanged(nameof(DnsResolverPath));

        partial void OnRouterLanAddressChanged(string value) =>
            OnPropertyChanged(nameof(DnsResolverPath));

        partial void OnAdGuardProtectionPausedChanged(
            bool value)
        {
            RefreshStatusIndicators();
        }

        partial void OnAdGuardProtectionStatusKnownChanged(
            bool value)
        {
            RefreshStatusIndicators();
        }

        public void UpdateStorageUsage(string? rawStorage)
        {
            StorageUsage = string.IsNullOrWhiteSpace(rawStorage)
                ? "-"
                : rawStorage.Trim();
            OnPropertyChanged(nameof(StorageTelemetryDisplay));

            StoragePercentage = 0;
            StorageUsed = "-";
            StorageAvailable = "-";
            StorageTotal = "-";
            StorageMountPoint = "-";

            if (string.IsNullOrWhiteSpace(rawStorage))
            {
                NotifyResourceHealthChanged();
                return;
            }

            string[] lines = rawStorage
                .Replace("\r", string.Empty)
                .Split(
                    '\n',
                    StringSplitOptions.RemoveEmptyEntries |
                    StringSplitOptions.TrimEntries);

            string? candidate = lines
                .FirstOrDefault(line =>
                    line.Contains("/overlay", StringComparison.OrdinalIgnoreCase) ||
                    line.EndsWith(" /", StringComparison.OrdinalIgnoreCase))
                ?? lines.LastOrDefault();

            if (string.IsNullOrWhiteSpace(candidate))
            {
                NotifyResourceHealthChanged();
                return;
            }

            string[] parts = candidate.Split(
                ' ',
                StringSplitOptions.RemoveEmptyEntries |
                StringSplitOptions.TrimEntries);

            int percentIndex = Array.FindIndex(
                parts,
                part => part.EndsWith("%", StringComparison.Ordinal));

            if (percentIndex >= 0 &&
                double.TryParse(
                    parts[percentIndex].TrimEnd('%'),
                    out double percent))
            {
                StoragePercentage = Math.Clamp(percent, 0, 100);

                // Typical df output:
                // Filesystem 1K-blocks Used Available Use% Mounted-on
                if (percentIndex >= 3)
                {
                    StorageTotal = FormatStorageSize(parts[percentIndex - 3]);
                    StorageUsed = FormatStorageSize(parts[percentIndex - 2]);
                    StorageAvailable = FormatStorageSize(parts[percentIndex - 1]);
                }

                if (percentIndex + 1 < parts.Length)
                    StorageMountPoint = string.Join(" ", parts.Skip(percentIndex + 1));

                StorageUsage = $"{StoragePercentage:0.#}% used";
            }

            NotifyResourceHealthChanged();
        }

        private static string FormatStorageSize(string value)
        {
            if (!double.TryParse(value, out double number))
            {
                return value;
            }

            // df commonly reports 1K blocks.
            double bytes = number * 1024d;
            string[] units = { "B", "KB", "MB", "GB", "TB" };
            int unit = 0;

            while (bytes >= 1024d && unit < units.Length - 1)
            {
                bytes /= 1024d;
                unit++;
            }

            return $"{bytes:0.#} {units[unit]}";
        }

        private void NotifyResourceHealthChanged()
        {
            OnPropertyChanged(nameof(CpuHealthText));
            OnPropertyChanged(nameof(CpuHealthColour));
            OnPropertyChanged(nameof(MemoryHealthText));
            OnPropertyChanged(nameof(MemoryHealthColour));
            OnPropertyChanged(nameof(StorageHealthText));
            OnPropertyChanged(nameof(StorageHealthColour));
            OnPropertyChanged(nameof(TemperatureHealthText));
            OnPropertyChanged(nameof(TemperatureHealthColour));
            OnPropertyChanged(nameof(TemperatureHealthToolTip));
            NotifyRouterHealthChanged();
        }

        private void NotifyRouterHealthChanged()
        {
            OnPropertyChanged(nameof(RouterHealthScore));
            OnPropertyChanged(nameof(RouterHealthState));
            OnPropertyChanged(nameof(RouterHealthSummary));
            OnPropertyChanged(nameof(RouterHealthColour));
            OnPropertyChanged(nameof(RouterHealthAttentionReasons));
            OnPropertyChanged(nameof(RouterHealthHealthyConditions));
            OnPropertyChanged(nameof(RouterHealthAttentionText));
            OnPropertyChanged(nameof(RouterHealthHealthyText));
            OnPropertyChanged(nameof(RouterLastRebootEstimate));
        }

        partial void OnCpuPercentageChanged(double value)
        {
            if (!CpuUtilisationPending && CpuUsage != "-" && double.IsFinite(value))
            {
                AddHistoryPoint(CpuHistory, value);
                UpdateSparklineAxis(CpuHistory, CpuSparklineYAxes[0]);
                OnPropertyChanged(nameof(HasCpuTrend));
                OnPropertyChanged(nameof(IsCpuTrendCollecting));
            }

            NotifyResourceHealthChanged();
            OnPropertyChanged(nameof(CpuUsageDisplay));
        }

        partial void OnCpuUtilisationPendingChanged(bool value)
        {
            NotifyResourceHealthChanged();
            OnPropertyChanged(nameof(CpuUsageDisplay));
        }

        partial void OnMemoryPercentageChanged(double value)
        {
            if (MemoryUsage != "-" && double.IsFinite(value))
            {
                AddHistoryPoint(MemoryHistory, value);
                UpdateSparklineAxis(MemoryHistory, MemorySparklineYAxes[0]);
                OnPropertyChanged(nameof(HasMemoryTrend));
                OnPropertyChanged(nameof(IsMemoryTrendCollecting));
            }

            NotifyResourceHealthChanged();
        }

        partial void OnStoragePercentageChanged(double value)
        {
            NotifyResourceHealthChanged();
        }

        partial void OnTemperatureCelsiusChanged(double? value)
        {
            OnPropertyChanged(nameof(Temperature));
            NotifyResourceHealthChanged();
            OnPropertyChanged(nameof(NetworkHealthRouterSummary));
        }

        partial void OnUptimeChanged(string value) => OnPropertyChanged(nameof(RouterLastRebootEstimate));

        partial void OnFirmwareUpdateStatusChanged(FirmwareUpdateCheckStatus value)
        {
            OnPropertyChanged(nameof(FirmwareUpdateAvailable));
            NotifyRouterHealthChanged();
        }

        partial void OnFirmwareLatestVersionChanged(string value) => NotifyRouterHealthChanged();

        private static void AddHistoryPoint(ObservableCollection<double> collection, double value)
        {
            collection.Add(Math.Clamp(value, 0, 100));
            while (collection.Count > HealthHistoryCapacity)
            {
                collection.RemoveAt(0);
            }
        }

        private static Axis CreateSparklineYAxis() => new()
        {
            IsVisible = false,
            ShowSeparatorLines = false,
            MinLimit = 0,
            MaxLimit = 100
        };

        // Overview sparklines intentionally use the visible samples' local range.
        // This affects only their shape, never the sampled values or Analytics axes.
        private static void UpdateSparklineAxis(
            IEnumerable<double> samples,
            Axis axis)
        {
            double[] values = samples.Where(double.IsFinite).ToArray();
            if (values.Length < 2) return;

            double minimum = values.Min();
            double maximum = values.Max();
            double range = maximum - minimum;
            double padding = Math.Max(1d, range * 0.2d);

            axis.MinLimit = Math.Max(0d, minimum - padding);
            axis.MaxLimit = Math.Min(100d, maximum + padding);

            // A flat, truthful series still needs a drawable local range.
            if (axis.MaxLimit - axis.MinLimit < 1d)
            {
                axis.MinLimit = Math.Max(0d, minimum - 0.5d);
                axis.MaxLimit = Math.Min(100d, maximum + 0.5d);
            }
        }

    }
}
