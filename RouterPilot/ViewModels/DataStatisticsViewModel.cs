using System;
using System.ComponentModel;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiveChartsCore;
using LiveChartsCore.Kernel;
using LiveChartsCore.Measure;
using LiveChartsCore.Painting;
using LiveChartsCore.SkiaSharpView.Painting;
using SkiaSharp;
using LiveChartsCore.SkiaSharpView;
using RouterPilot.Models;
using RouterPilot.Services;
using RouterPilot.Presentation;
using RouterPilot.Controls;

namespace RouterPilot.ViewModels;

public sealed partial class DataStatisticsViewModel : ObservableObject, IDisposable
{
    private const int ChartApplicationLimit = 10;
    private const int DistributionApplicationLimit = 10;
    private const int RecentTrafficSampleLimit = 5;
    private static readonly TimeSpan HistorySampleInterval = TimeSpan.FromSeconds(10);
    private static readonly string[] ApplicationChartPalette =
    [
        "#4F8EF7", "#26A69A", "#F0A12B", "#A56BD6", "#E36A7A",
        "#2D9CDB", "#7DAD3C", "#D97A3A", "#6878D5", "#C65B9E"
    ];
    private readonly Dictionary<string, string> _applicationChartColorById = new(StringComparer.Ordinal);
    private readonly Dictionary<ISeries, ScatterSeries<ApplicationTrafficChartPoint?>> _applicationHoverMarkers = new();
    private readonly DataStatisticsService _dataStatisticsService;
    private readonly ClientInventoryState _clientInventory;
    private readonly ClientProfileService _clientProfiles;
    private readonly IActiveRouterContext _activeRouter;
    private readonly IRouterProfileService? _routerProfiles;
    private readonly PassLockService? _passLockService;
    private readonly object _routerSessionCancellationGate = new();
    private CancellationTokenSource _routerSessionCancellation = new();
    private readonly SemaphoreSlim _applicationPreloadGate = new(1, 1);
    private readonly object _backgroundPreloadCancellationGate = new();
    private CancellationTokenSource? _backgroundPreloadCancellation;
    private readonly object _applicationStateCancellationGate = new();
    private CancellationTokenSource? _applicationStateLoadCancellation;
    private Task? _applicationStateLoadTask;
    private bool _applicationStateLoadIsApplicationOwned;
    private DataStatisticsContextStamp? _applicationStateLoadContext;
    private DataStatisticsContextStamp? _verifiedAccessStateContext;
    private DateTimeOffset? _accessStateVerifiedAtUtc;
    private long _diagnosticOperationSequence;
    private int _diagnosticOutstandingOperations;
    private readonly ConcurrentQueue<ApplicationProtectionStateChangedEventArgs> _protectionStateChangeQueue = new();
    private int _protectionStateDrainScheduled;
    private bool _batchingProtectionPresentation;
    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    private readonly SemaphoreSlim _periodChangeGate = new(1, 1);
    private readonly SemaphoreSlim _detailGate = new(1, 1);
    private readonly CancellationTokenSource _disposeCancellation = new();
    private bool _loaded;
    private DataStatisticsCapabilityReadFact? _currentCapabilityFact;
    private bool _fullTableLoaded;
    private long? _topAppsPeriodSeconds;
    private long _reportingPeriodGeneration;
    private string? _routerReportedPeriodToken;
    private bool _suppressPeriodSelectionChange;
    private bool _periodChangeInProgress;
    private bool _applicationAxisHasDateBoundary;
    private bool _disposed;
    private readonly TrafficSessionAccumulator _trafficSession = new();
    private readonly ObservableCollection<TrafficSessionSample> _sessionTrafficPoints = new();
    private DateTime? _lastHistorySampleUtc;

    public Paint TrafficLegendTextPaint { get; private set; } = new SolidColorPaint(SKColors.Black);
    public Paint TrafficTooltipTextPaint { get; private set; } = new SolidColorPaint(SKColors.Black);
    public ApplicationTrafficChartTooltip TrafficChartTooltip { get; } = new();

    [ObservableProperty] private bool isLoading;
    [ObservableProperty] private string statusTitle = "Data Statistics";
    [ObservableProperty] private string statusDetail = "Open this section to read the router's current application traffic statistics.";
    [ObservableProperty] private RouterPilotStatus status = RouterPilotStatus.Pending;
    [ObservableProperty] private string currentPeriod = "Current period unavailable";
    [ObservableProperty] private string selectedApplicationReportingPeriod = "Past Hour";
    [ObservableProperty] private string applicationReportingPeriodStatus = string.Empty;
    [ObservableProperty] private string dpiLibrary = "Unavailable";
    [ObservableProperty] private string allApplicationsSearchText = string.Empty;
    [ObservableProperty] private string selectedApplicationFilter = "All";
    [ObservableProperty] private string fullTablePeriod = "Current period unavailable";
    [ObservableProperty] private string fullTableError = string.Empty;
    [ObservableProperty] private string fullTablePeriodWarning = string.Empty;
    [ObservableProperty] private ApplicationTrafficRow? aggregate;
    [ObservableProperty] private bool isDetailLoading;
    [ObservableProperty] private string detailError = string.Empty;
    [ObservableProperty] private string detailPeriodWarning = string.Empty;
    [ObservableProperty] private ApplicationTrafficDetail? selectedDetail;
    [ObservableProperty] private string currentDownload = "—";
    [ObservableProperty] private string currentUpload = "—";
    [ObservableProperty] private string sessionDownloaded = "—";
    [ObservableProperty] private string sessionUploaded = "—";
    [ObservableProperty] private string sessionTotal = "—";
    [ObservableProperty] private string peakDownload = "—";
    [ObservableProperty] private string peakUpload = "—";
    [ObservableProperty] private string trafficSamples = "—";
    [ObservableProperty] private string trafficLastUpdated = "—";
    [ObservableProperty] private string trafficSource = "—";

    [ObservableProperty] private bool isLoadingApplicationAccessStates;
    [ObservableProperty] private string applicationAccessStateStatus = string.Empty;
    public string ApplicationAccessStateActionText => IsLoadingApplicationAccessStates ? "Cancel" : "Load Access States";

    public ObservableCollection<ApplicationTrafficStat> TopApps { get; } = new();
    public BatchObservableCollection<ApplicationTrafficRow> AllApplications { get; } = new();
    public IReadOnlyList<string> ApplicationFilters { get; } = ["All", "Allowed", "Blocked", "Unknown"];
    public IReadOnlyList<string> ApplicationReportingPeriods { get; } = ["Past Hour", "Past Day", "Past Week"];
    public bool IsAllApplicationFilterSelected => SelectedApplicationFilter == "All";
    public bool IsAllowedApplicationFilterSelected => SelectedApplicationFilter == "Allowed";
    public bool IsBlockedApplicationFilterSelected => SelectedApplicationFilter == "Blocked";
    public bool IsUnknownApplicationFilterSelected => SelectedApplicationFilter == "Unknown";
    public ObservableCollection<ApplicationTrafficDistributionItem> ApplicationDistribution { get; } = new();
    public ObservableCollection<ApplicationChartLegendItem> ApplicationChartLegend { get; } = new();
    public ICollectionView AllApplicationsView { get; }
    public ObservableCollection<ApplicationDeviceTraffic> DetailDevices { get; } = new();
    public ICollectionView DetailDevicesView { get; }
    public ISeries[] TrafficSeries { get; private set; } = [];
    public ISeries[] SessionTrafficSeries { get; }
    public ISeries[] DetailTrafficSeries { get; private set; } = [];
    public Axis[] TrafficXAxes { get; }
    public Axis[] TrafficYAxes { get; }
    public Axis[] SessionTrafficXAxes { get; }
    public Axis[] SessionTrafficYAxes { get; }
    public IAsyncRelayCommand RefreshCommand { get; }
    public IRelayCommand ResetTrafficSessionCommand { get; }
    public IReadOnlyList<TrafficSessionSample> TrafficHistory => _trafficSession.History;
    public IReadOnlyList<TrafficSessionSample> RecentTrafficSamples =>
        _trafficSession.GetMostRecentHistory(RecentTrafficSampleLimit);

    public bool HasTopApps => TopApps.Count > 0;
    public bool HasApplicationDistribution => ApplicationDistribution.Count > 0;
    public bool HasApplicationTrafficVisuals => HasTopApps || HasApplicationDistribution;
    public bool HasApplicationTrafficCard => Status == RouterPilotStatus.Active || HasApplicationTrafficVisuals;
    public bool CanChangeApplicationReportingPeriod => Status == RouterPilotStatus.Active && !IsLoading;
    public bool HasMostActiveApplication => ApplicationDistribution.Count > 0;
    public string MostActiveApplicationName => ApplicationDistribution.FirstOrDefault()?.Name ?? "Unavailable";
    public string MostActiveApplicationTraffic => ApplicationDistribution.FirstOrDefault()?.TotalDisplay ?? "Unavailable";
    public bool HasSessionTrafficHistory => _trafficSession.History.Count >= 2;
    public bool HasLoaded => _loaded;
    public DataStatisticsCapabilityReadFact? CurrentCapabilityFact => _currentCapabilityFact;
    public bool HasNoTopApps => !IsLoading && Status == RouterPilotStatus.Active && TopApps.Count == 0;
    public string TopAppsEmptyText => "No application traffic is available for the current period.";
    public bool HasAllApplications => !AllApplicationsView.IsEmpty;
    public bool HasNoAllApplications => _fullTableLoaded && !IsLoading &&
        string.IsNullOrWhiteSpace(FullTableError) && AllApplicationsView.IsEmpty;
    public bool HasAggregate => Aggregate is not null;
    public bool HasFullTablePeriodWarning => !string.IsNullOrWhiteSpace(FullTablePeriodWarning);
    public bool HasApplicationReportingPeriodStatus => !string.IsNullOrWhiteSpace(ApplicationReportingPeriodStatus);
    public bool HasApplicationSearch => _fullTableLoaded;
    public string AggregateTotalTraffic => Aggregate is null ? "Unavailable" : FormatBytes(Aggregate.TotalBytes);
    public string AggregateDownload => Aggregate is null ? "Unavailable" : FormatBytes(Aggregate.DownloadBytes);
    public string AggregateUpload => Aggregate is null ? "Unavailable" : FormatBytes(Aggregate.UploadBytes);
    public string ApplicationCountDisplay => AllApplications.Count.ToString("N0");
    public string DetectedApplicationsDisplay => SummarizeApplications(AllApplications).Detected.ToString("N0");
    public string AllowedApplicationsDisplay => SummarizeApplications(AllApplications).Allowed.ToString("N0");
    public string BlockedApplicationsDisplay => SummarizeApplications(AllApplications).Blocked.ToString("N0");
    public string UnknownApplicationsDisplay => SummarizeApplications(AllApplications).Unknown.ToString("N0");
    public string ApplicationAccessSummary
    {
        get
        {
            int total = AllApplications.Count;
            if (total == 0)
                return "Access states: no applications available";

            int verified = AllApplications.Count(row =>
                row.ProtectionStateAvailability == ApplicationProtectionStateAvailability.Available && row.IsBlocked.HasValue);
            int unavailable = AllApplications.Count(row =>
                row.ProtectionStateAvailability == ApplicationProtectionStateAvailability.Unavailable);
            return $"Access states: {verified:N0} of {total:N0} verified · {unavailable:N0} unavailable";
        }
    }
    public string AllApplicationsEmptyText => AllApplications.Count == 0
        ? "No application traffic is available for the current period."
        : "No applications match the current search or filter.";
    public bool HasDetail => SelectedDetail is not null;
    public bool HasDetailArea => HasDetail || !string.IsNullOrWhiteSpace(DetailError);
    public bool HasDetailPeriodWarning => !string.IsNullOrWhiteSpace(DetailPeriodWarning);
    public bool HasDetailDevices => !DetailDevicesView.IsEmpty;
    public bool HasNoDetailDevices => HasDetail && !IsDetailLoading && string.IsNullOrWhiteSpace(DetailError) && DetailDevicesView.IsEmpty;
    public string DetailPeriod => SelectedDetail is null ? "Current period unavailable" : FormatPeriod(SelectedDetail.PeriodSeconds);
    public string DetailDownload => SelectedDetail is null ? "Unavailable" : FormatBytes(SelectedDetail.TotalDownloadBytes);
    public string DetailUpload => SelectedDetail is null ? "Unavailable" : FormatBytes(SelectedDetail.TotalUploadBytes);
    public string DetailTotal => SelectedDetail is null ? "Unavailable" : FormatBytes(SelectedDetail.TotalBytes);
    public string DetailBlockState => SelectedDetail?.IsBlocked switch { true => "Blocked", false => "Not blocked", _ => "Status unavailable" };
    public string TrafficSessionStatus => _trafficSession.SampleCount > 0
        ? $"{_trafficSession.SampleCount} traffic sample(s) observed."
        : _trafficSession.StartedUtc is not null
            ? "Baseline captured. Waiting for the next traffic sample…"
            : "Waiting for the first traffic sample…";

    public DataStatisticsViewModel(DataStatisticsService dataStatisticsService, ClientInventoryState clientInventory,
        ClientProfileService clientProfiles, IActiveRouterContext activeRouter, IRouterProfileService? routerProfiles = null,
        PassLockService? passLockService = null)
    {
        _dataStatisticsService = dataStatisticsService;
        _clientInventory = clientInventory;
        _clientProfiles = clientProfiles;
        _activeRouter = activeRouter;
        _routerProfiles = routerProfiles;
        _passLockService = passLockService;
        if (_routerProfiles is not null)
            _routerProfiles.ActiveProfileChanged += ActiveRouterProfileChanged;
        if (_passLockService is not null)
            _passLockService.Locked += PassLockService_Locked;
        RefreshCommand = new AsyncRelayCommand(RefreshAsync, () => !IsLoading && !_disposed);
        ResetTrafficSessionCommand = new RelayCommand(ResetTrafficSession);
        AllApplicationsView = CollectionViewSource.GetDefaultView(AllApplications);
        AllApplicationsView.SortDescriptions.Add(
            new SortDescription(nameof(ApplicationTrafficRow.TotalBytes), ListSortDirection.Descending));
        AllApplicationsView.Filter = FilterApplication;
        AllApplications.CollectionChanged += (_, _) => NotifyFullTablePresentationChanged();
        _dataStatisticsService.ApplicationProtectionStateChanged += ApplicationProtectionStateChanged;
        DetailDevicesView = CollectionViewSource.GetDefaultView(DetailDevices);
        DetailDevicesView.SortDescriptions.Add(new SortDescription(nameof(ApplicationDeviceTraffic.TotalBytes), ListSortDirection.Descending));
        DetailDevices.CollectionChanged += (_, _) => NotifyDetailPresentationChanged();
        TrafficXAxes =
        [
            new Axis
            {
                Name = "Time",
                Labeler = FormatApplicationTimeLabel,
                MinStep = TimeSpan.FromMinutes(15).TotalSeconds,
                TextSize = 11,
                CrosshairPaint = new SolidColorPaint(SKColor.Parse("#804F8EF7")) { StrokeThickness = 1 },
                CrosshairSnapEnabled = true
            }
        ];
        TrafficYAxes =
        [
            new Axis
            {
                Name = "Traffic per bucket",
                MinLimit = 0,
                Labeler = value => FormatBytes((long)Math.Max(0, value)),
                TextSize = 11
            }
        ];
        SessionTrafficXAxes =
        [
            new Axis
            {
                Name = "Observed time",
                Labeler = FormatTimeLabel,
                MinStep = TimeSpan.FromMinutes(1).Ticks,
                TextSize = 11
            }
        ];
        SessionTrafficYAxes =
        [
            new Axis
            {
                Name = "Rate",
                MinLimit = 0,
                Labeler = value => FormatRate((long)Math.Max(0, value)),
                TextSize = 11
            }
        ];
        // These instances deliberately outlive individual observations. Replacing
        // them on every sample made LiveCharts recreate the visual tree and
        // replay its update animation, which presented as chart flicker.
        SessionTrafficSeries =
        [
            new LineSeries<TrafficSessionSample>
            {
                Name = "Download", Values = _sessionTrafficPoints,
                Mapping = (sample, _) => new Coordinate(sample.TimestampUtc.Ticks, sample.DownloadBytesPerSecond),
                GeometrySize = 0, LineSmoothness = 0,
                XToolTipLabelFormatter = point => point.Model is TrafficSessionSample sample ? $"Observed: {sample.TimestampUtc.ToLocalTime():t}" : "Observed: -",
                YToolTipLabelFormatter = point => point.Model is TrafficSessionSample sample ? $"Download: {FormatRate(sample.DownloadBytesPerSecond)}" : "Download: 0 B/s"
            },
            new LineSeries<TrafficSessionSample>
            {
                Name = "Upload", Values = _sessionTrafficPoints,
                Mapping = (sample, _) => new Coordinate(sample.TimestampUtc.Ticks, sample.UploadBytesPerSecond),
                GeometrySize = 0, LineSmoothness = 0,
                XToolTipLabelFormatter = point => point.Model is TrafficSessionSample sample ? $"Observed: {sample.TimestampUtc.ToLocalTime():t}" : "Observed: -",
                YToolTipLabelFormatter = point => point.Model is TrafficSessionSample sample ? $"Upload: {FormatRate(sample.UploadBytesPerSecond)}" : "Upload: 0 B/s"
            }
        ];
        ThemeService.ThemeChanged += ThemeService_ThemeChanged;
        UpdateTrafficChartTheme();
    }

    public Task EnsureLoadedAsync() => _loaded ? Task.CompletedTask : RefreshAsync();

    public Task EnsureLoadedAsync(CancellationToken activationToken) =>
        _loaded || activationToken.IsCancellationRequested
            ? Task.CompletedTask
            : RefreshAsync(waitForGate: true, activationToken, onlyIfNotLoaded: true);

    /// <summary>
    /// Loads the active router's application statistics and access states without
    /// tying the operation to an Analytics view instance. This is a one-shot
    /// startup/profile-connect preload, not a polling loop.
    /// </summary>
    public async Task PreloadApplicationDataAsync()
    {
        if (_disposed || _passLockService is null ||
            _passLockService.RequiresUnlock(PassLockArea.AnalyticsApplications))
        {
            DevelopmentCrashDiagnostics.Write("DataStatistics.Preload.Skipped", $"disposed={_disposed} passLockServiceAvailable={_passLockService is not null} authorizationRequired={_passLockService?.RequiresUnlock(PassLockArea.AnalyticsApplications) ?? true}");
            return;
        }

        try
        {
            await _applicationPreloadGate.WaitAsync(_disposeCancellation.Token);
        }
        catch (OperationCanceledException) when (_disposeCancellation.IsCancellationRequested)
        {
            return;
        }

        CancellationTokenSource? preloadCancellation = null;
        long routerSession = _activeRouter.Version;
        string routerProfileId = _activeRouter.CurrentProfileId;
        DataStatisticsContextStamp context = new(routerProfileId, routerSession);
        try
        {
            if (_disposed || _passLockService.RequiresUnlock(PassLockArea.AnalyticsApplications) ||
                string.IsNullOrWhiteSpace(routerProfileId))
                return;

            if (_loaded && _fullTableLoaded && HasFreshAccessStateFor(context))
            {
                DevelopmentCrashDiagnostics.Write("DataStatistics.Preload.Reused", $"routerSession={routerSession} rows={AllApplications.Count}");
                return;
            }

            preloadCancellation = CreateRouterScopedCancellationSource();
            lock (_backgroundPreloadCancellationGate)
                _backgroundPreloadCancellation = preloadCancellation;
            DevelopmentCrashDiagnostics.Write("DataStatistics.Preload.Begin", $"routerSession={routerSession} loaded={_loaded} fullTableLoaded={_fullTableLoaded} rows={AllApplications.Count}");

            await EnsureLoadedAsync(preloadCancellation.Token);
            if (!IsCurrentContext(context) || preloadCancellation.IsCancellationRequested ||
                _passLockService.RequiresUnlock(PassLockArea.AnalyticsApplications))
            {
                DevelopmentCrashDiagnostics.Write("DataStatistics.Preload.StaleOrLocked", $"routerSession={routerSession} currentSession={_activeRouter.Version} tokenCanceled={preloadCancellation.IsCancellationRequested}");
                return;
            }

            if (_verifiedAccessStateContext != context)
                await LoadApplicationAccessStatesAsync(forceAuthoritativeRead: true,
                    activationToken: preloadCancellation.Token, applicationOwned: true);
            DevelopmentCrashDiagnostics.Write("DataStatistics.Preload.End", $"routerSession={routerSession} loaded={_loaded} fullTableLoaded={_fullTableLoaded} accessVerified={_verifiedAccessStateContext == context} rows={AllApplications.Count} tokenCanceled={preloadCancellation.IsCancellationRequested}");
        }
        catch (OperationCanceledException) when (preloadCancellation?.IsCancellationRequested == true || _disposeCancellation.IsCancellationRequested)
        {
            DevelopmentCrashDiagnostics.Write("DataStatistics.Preload.Canceled", $"routerSession={routerSession} currentSession={_activeRouter.Version} rows={AllApplications.Count}");
        }
        catch (Exception exception)
        {
            DevelopmentCrashDiagnostics.WriteException($"DataStatistics.Preload.Failed routerSession={routerSession}", exception);
        }
        finally
        {
            if (preloadCancellation is not null)
            {
                lock (_backgroundPreloadCancellationGate)
                {
                    if (ReferenceEquals(_backgroundPreloadCancellation, preloadCancellation))
                        _backgroundPreloadCancellation = null;
                    preloadCancellation.Dispose();
                }
            }
            _applicationPreloadGate.Release();
        }
    }

    private CancellationTokenSource CreateRouterScopedCancellationSource(CancellationToken additionalToken = default)
    {
        lock (_routerSessionCancellationGate)
        {
            if (_disposed)
            {
                var canceled = new CancellationTokenSource();
                canceled.Cancel();
                return canceled;
            }
            return additionalToken.CanBeCanceled
                ? CancellationTokenSource.CreateLinkedTokenSource(
                    _disposeCancellation.Token, _routerSessionCancellation.Token, additionalToken)
                : CancellationTokenSource.CreateLinkedTokenSource(
                    _disposeCancellation.Token, _routerSessionCancellation.Token);
        }
    }

    private void RotateRouterSessionCancellation()
    {
        lock (_routerSessionCancellationGate)
        {
            if (_disposed)
                return;
            CancellationTokenSource previous = _routerSessionCancellation;
            _routerSessionCancellation = new CancellationTokenSource();
            previous.Cancel();
            previous.Dispose();
        }
    }

    private void CancelBackgroundPreload()
    {
        lock (_backgroundPreloadCancellationGate)
            _backgroundPreloadCancellation?.Cancel();
    }

    private void PassLockService_Locked(object? sender, EventArgs e)
    {
        if (_passLockService?.RequiresUnlock(PassLockArea.AnalyticsApplications) != true)
            return;
        DevelopmentCrashDiagnostics.Write("DataStatistics.Preload.PassLockCanceled", $"loading={IsLoading} accessVerificationLoading={IsLoadingApplicationAccessStates}");
        CancelBackgroundPreload();
        CancelApplicationAccessStateLoad();
    }

    /// <summary>
    /// Accepts a traffic counter observation from the dashboard's existing
    /// refresh stream.  Data Statistics is a lazy tab, so it must not be the
    /// owner of a second polling loop; keeping the accumulator here lets the
    /// session card update even while the tab is not active.
    /// </summary>
    public void ObserveTrafficSnapshot(NetworkTrafficSnapshot snapshot)
    {
        if (_disposed || snapshot is null || !snapshot.IsValid)
            return;

        bool retainHistory = _lastHistorySampleUtc is null ||
            snapshot.CapturedAtUtc - _lastHistorySampleUtc.Value >= HistorySampleInterval;
        TrafficSessionSample? sample = _trafficSession.Add(new NetworkTrafficObservation(
            snapshot.ReceivedBytes,
            snapshot.TransmittedBytes,
            snapshot.CapturedAtUtc,
            snapshot.InterfaceName), retainHistory);
        _lastHistorySampleUtc = sample is null
            ? null
            : retainHistory
                ? sample.Value.TimestampUtc
                : _lastHistorySampleUtc;
        UpdateTrafficPresentation(sample);
    }

    public void ResetForRouterSession()
    {
        CancelBackgroundPreload();
        RotateRouterSessionCancellation();
        CancelApplicationAccessStateLoad();
        ApplicationAccessStateStatus = string.Empty;
        _trafficSession.Reset();
        _sessionTrafficPoints.Clear();
        _lastHistorySampleUtc = null;
        UpdateTrafficPresentation(null);
        _loaded = false;
        _verifiedAccessStateContext = null;
        _accessStateVerifiedAtUtc = null;
        _routerReportedPeriodToken = null;
        ApplicationReportingPeriodStatus = string.Empty;
        _suppressPeriodSelectionChange = true;
        try { SelectedApplicationReportingPeriod = "Past Hour"; }
        finally { _suppressPeriodSelectionChange = false; }
        SetCurrentCapabilityFact(null);
        TopApps.Clear();
        TrafficSeries = [];
        ClearApplicationChartSeries();
        _sessionTrafficPoints.Clear();
        ApplicationDistribution.Clear();
        ClearFullTable();
        DetailDevices.Clear();
        DetailTrafficSeries = [];
        SelectedDetail = null;
        Status = RouterPilotStatus.Pending;
        StatusTitle = "Data Statistics";
        StatusDetail = "Loading statistics for the selected router.";
        CurrentPeriod = "Current period unavailable";
        NotifyPresentationChanged();
        NotifyDetailPresentationChanged();
    }

    private Task RefreshAsync() => RefreshAsync(waitForGate: false);

    private async Task RefreshAsync(bool waitForGate, CancellationToken activationToken = default, bool onlyIfNotLoaded = false)
    {
        if (_disposed)
            return;
        long operationId = Interlocked.Increment(ref _diagnosticOperationSequence);
        DevelopmentCrashDiagnostics.Write("DataStatistics.Inventory.Request", $"operation={operationId} waitForGate={waitForGate} onlyIfNotLoaded={onlyIfNotLoaded} loaded={_loaded} activationTokenCanCancel={activationToken.CanBeCanceled} activationTokenCanceled={activationToken.IsCancellationRequested} outstanding={Volatile.Read(ref _diagnosticOutstandingOperations)}");
        using CancellationTokenSource linkedCancellation = CreateRouterScopedCancellationSource(activationToken);
        CancellationToken operationToken = linkedCancellation.Token;
        try
        {
            if (waitForGate)
                await _refreshGate.WaitAsync(operationToken);
            else if (!await _refreshGate.WaitAsync(0))
                return;
        }
        catch (OperationCanceledException) when (operationToken.IsCancellationRequested)
        {
            DevelopmentCrashDiagnostics.Write("DataStatistics.Inventory.GateCanceled", $"operation={operationId} disposed={_disposed} activationTokenCanceled={activationToken.IsCancellationRequested}");
            return;
        }

        if (onlyIfNotLoaded && _loaded)
        {
            DevelopmentCrashDiagnostics.Write("DataStatistics.Inventory.Coalesced", $"operation={operationId} loaded=true");
            _refreshGate.Release();
            return;
        }

        int outstanding = Interlocked.Increment(ref _diagnosticOutstandingOperations);
        DevelopmentCrashDiagnostics.Write("DataStatistics.Inventory.Begin", $"operation={operationId} outstanding={outstanding} routerSession={_activeRouter.Version} tokenCanCancel={operationToken.CanBeCanceled} tokenCanceled={operationToken.IsCancellationRequested}");
        try
        {
            long reportingPeriodGeneration = Interlocked.Read(ref _reportingPeriodGeneration);
            string routerProfileId = _activeRouter.CurrentProfileId;
            long routerSession = _activeRouter.Version;
            IsLoading = true;
            RefreshCommand.NotifyCanExecuteChanged();
            DataStatisticsReadResult readResult = await _dataStatisticsService
                .ReadAsync(operationToken);
            DevelopmentCrashDiagnostics.Write("DataStatistics.Inventory.CapabilityReadComplete", $"operation={operationId} tokenCanceled={operationToken.IsCancellationRequested} resultType={readResult.GetType().Name}");
            DataStatisticsCapabilityReadFact? capabilityFact = readResult.CapabilityFact;
            if (_activeRouter.Version != routerSession ||
                !string.Equals(_activeRouter.CurrentProfileId, routerProfileId, StringComparison.Ordinal) ||
                reportingPeriodGeneration != Interlocked.Read(ref _reportingPeriodGeneration) ||
                capabilityFact is { Context: var context } &&
                (context.Version != routerSession || !string.Equals(context.RouterProfileId, routerProfileId, StringComparison.Ordinal)))
                return;
            SetCurrentCapabilityFact(capabilityFact);
            _loaded = true;
            OnPropertyChanged(nameof(HasLoaded));
            Apply(capabilityFact);
            if (capabilityFact?.TrafficSnapshot is { IsValid: true } traffic)
            {
                System.Diagnostics.Debug.WriteLine($"Traffic sample: source={traffic.InterfaceName}; rx={traffic.ReceivedBytes}; tx={traffic.TransmittedBytes}; at={traffic.CapturedAtUtc:O}; priorSamples={_trafficSession.SampleCount}.");
                bool retainHistory = _lastHistorySampleUtc is null ||
                    traffic.CapturedAtUtc - _lastHistorySampleUtc.Value >= HistorySampleInterval;
                TrafficSessionSample? sample = _trafficSession.Add(new NetworkTrafficObservation(
                    traffic.ReceivedBytes, traffic.TransmittedBytes, traffic.CapturedAtUtc, traffic.InterfaceName), retainHistory);
                _lastHistorySampleUtc = sample is null
                    ? null
                    : retainHistory
                        ? sample.Value.TimestampUtc
                        : _lastHistorySampleUtc;
                System.Diagnostics.Debug.WriteLine(sample is { } accepted
                    ? $"Traffic delta accepted: rxTotal={_trafficSession.DownloadedBytes}; txTotal={_trafficSession.UploadedBytes}; sample={accepted.TimestampUtc:O}."
                    : "Traffic baseline captured or re-established.");
                UpdateTrafficPresentation(sample);
            }
            else
            {
                System.Diagnostics.Debug.WriteLine("Traffic session sample unavailable; accumulator unchanged.");
                UpdateTrafficPresentation(null);
            }
            if (capabilityFact is
                {
                    Support: DataStatisticsCapabilitySupport.Supported,
                    OperatingState: DataStatisticsOperatingState.EnabledAndDpiActive,
                    ReadAvailability: DataStatisticsReadAvailability.Available
                })
            {
                await RefreshFullTableAsync(capabilityFact.Snapshot?.PeriodSeconds, reportingPeriodGeneration, operationToken);
                if (operationToken.IsCancellationRequested)
                {
                    _loaded = false;
                    OnPropertyChanged(nameof(HasLoaded));
                    return;
                }
                if (SelectedDetail is not null)
                    await OpenApplicationDetailAsync(SelectedDetail.ApplicationId, SelectedDetail.ApplicationName);
            }
        }
        catch (OperationCanceledException) when (operationToken.IsCancellationRequested)
        {
            DevelopmentCrashDiagnostics.Write("DataStatistics.Inventory.Canceled", $"operation={operationId} activationTokenCanceled={activationToken.IsCancellationRequested} disposed={_disposed} rows={AllApplications.Count}");
            _loaded = false;
            OnPropertyChanged(nameof(HasLoaded));
        }
        catch (Exception exception)
        {
            DevelopmentCrashDiagnostics.WriteException($"DataStatistics.Inventory.Failed operation={operationId}", exception);
            TopApps.Clear();
            TrafficSeries = [];
            ClearApplicationChartSeries();
            _sessionTrafficPoints.Clear();
            ApplicationDistribution.Clear();
            ClearFullTable();
            Status = RouterPilotStatus.Error;
            StatusTitle = "Data Statistics temporarily unavailable";
            StatusDetail = OperationFailurePolicy.UserMessage(
                exception,
                "Data Statistics refresh",
                "RouterPilot could not read Data Statistics. Check the router connection and try again.");
            NotifyPresentationChanged();
            UpdateTrafficPresentation(null);
        }
        finally
        {
            IsLoading = false;
            RefreshCommand.NotifyCanExecuteChanged();
            _refreshGate.Release();
            outstanding = Interlocked.Decrement(ref _diagnosticOutstandingOperations);
            DevelopmentCrashDiagnostics.Write("DataStatistics.Inventory.End", $"operation={operationId} outstanding={outstanding} loaded={_loaded} disposed={_disposed} tokenCanceled={operationToken.IsCancellationRequested} rows={AllApplications.Count}");
        }
    }

    private void ResetTrafficSession()
    {
        if (_disposed) return;
        _trafficSession.Reset();
        _lastHistorySampleUtc = null;
        TrafficLastUpdated = "—";
        TrafficSource = "—";
        UpdateTrafficPresentation(null);
    }

    private void UpdateTrafficPresentation(TrafficSessionSample? sample)
    {
        CurrentDownload = sample is { } value ? FormatRate(value.DownloadBytesPerSecond) : "—";
        CurrentUpload = sample is { } upload ? FormatRate(upload.UploadBytesPerSecond) : "—";
        SessionDownloaded = _trafficSession.SampleCount > 0 ? FormatBytes(_trafficSession.DownloadedBytes) : "—";
        SessionUploaded = _trafficSession.SampleCount > 0 ? FormatBytes(_trafficSession.UploadedBytes) : "—";
        SessionTotal = _trafficSession.SampleCount > 0
            ? FormatBytes(_trafficSession.DownloadedBytes + _trafficSession.UploadedBytes)
            : "—";
        PeakDownload = _trafficSession.SampleCount > 0 ? FormatRate(_trafficSession.PeakDownloadBytesPerSecond) : "—";
        PeakUpload = _trafficSession.SampleCount > 0 ? FormatRate(_trafficSession.PeakUploadBytesPerSecond) : "—";
        TrafficSamples = _trafficSession.SampleCount > 0 ? _trafficSession.SampleCount.ToString() : "—";
        TrafficLastUpdated = sample is { } current ? current.TimestampUtc.ToLocalTime().ToString("g") : TrafficLastUpdated;
        TrafficSource = sample is { } source && !string.IsNullOrWhiteSpace(source.InterfaceName) ? source.InterfaceName : TrafficSource;
        OnPropertyChanged(nameof(TrafficHistory));
        OnPropertyChanged(nameof(RecentTrafficSamples));
        OnPropertyChanged(nameof(TrafficSessionStatus));
        if (sample is { } accepted)
            _sessionTrafficPoints.Add(accepted);
        OnPropertyChanged(nameof(HasSessionTrafficHistory));
    }

    private static string FormatRate(long bytesPerSecond) => TrafficRateFormatter.Format(bytesPerSecond);

    private void SetCurrentCapabilityFact(DataStatisticsCapabilityReadFact? capabilityFact)
    {
        if (ReferenceEquals(_currentCapabilityFact, capabilityFact)) return;
        _currentCapabilityFact = capabilityFact;
        OnPropertyChanged(nameof(CurrentCapabilityFact));
    }

    private void Apply(DataStatisticsCapabilityReadFact? capabilityFact)
    {
        TopApps.Clear();
        TrafficSeries = [];
        ClearApplicationChartSeries();
        ApplicationDistribution.Clear();
        _topAppsPeriodSeconds = null;
        ClearFullTable();
        DataStatisticsStatus? routerStatus = capabilityFact?.Status;
        DpiLibrary = FormatDpiLibrary(routerStatus);

        switch (capabilityFact)
        {
            case
            {
                Support: DataStatisticsCapabilitySupport.Supported,
                OperatingState: DataStatisticsOperatingState.EnabledAndDpiActive,
                ReadAvailability: DataStatisticsReadAvailability.Available
            }:
                Status = RouterPilotStatus.Active;
                StatusTitle = "Data Statistics active";
                StatusDetail = "Application traffic classified by the router's DPI engine.";
                DataStatisticsSnapshot snapshot = capabilityFact.Snapshot ?? new DataStatisticsSnapshot();
                _topAppsPeriodSeconds = snapshot.PeriodSeconds;
                CurrentPeriod = FormatPeriod(snapshot.PeriodSeconds);
                _routerReportedPeriodToken = GetTopAppsPeriodToken(snapshot.PeriodSeconds);
                if (_routerReportedPeriodToken is { } reportedPeriod)
                    SynchronizeReportingPeriodSelection(reportedPeriod);
                foreach (ApplicationTrafficStat app in snapshot.TopApps)
                {
                    TopApps.Add(app);
                    ApplicationProtectionStateReadResult? cachedState = app.IsBlocked is bool appBlocked
                        ? _dataStatisticsService.CacheObservedApplicationProtectionState(
                            capabilityFact.Context.RouterProfileId, capabilityFact.Context.Version,
                            app.ApplicationId, app.ApplicationName, appBlocked, capabilityFact.ProtectionRevision)
                        : _dataStatisticsService.GetCachedApplicationProtectionState(capabilityFact.Context, app.ApplicationName);
                    if (cachedState is not null)
                    {
                        app.IsBlocked = cachedState.IsBlocked;
                        app.ProtectionStateAvailability = cachedState.Availability;
                        app.ProtectionStateRevision = cachedState.Revision;
                    }
                }
                TrafficSeries = BuildTrafficSeries(snapshot.TopApps);
                UpdateApplicationTrafficAxes(snapshot.TopApps, snapshot.PeriodSeconds);
                break;

            case
            {
                Support: DataStatisticsCapabilitySupport.Supported,
                OperatingState: DataStatisticsOperatingState.Disabled
            }:
                Status = RouterPilotStatus.Disabled;
                StatusTitle = "Data Statistics is disabled";
                StatusDetail = "Data Statistics is disabled on the router.";
                CurrentPeriod = "Current period unavailable";
                break;

            case
            {
                Support: DataStatisticsCapabilitySupport.Supported,
                OperatingState: DataStatisticsOperatingState.DpiInactive
            }:
                Status = RouterPilotStatus.Pending;
                StatusTitle = "Data Statistics is unavailable";
                StatusDetail = "The router's DPI engine is not currently active.";
                CurrentPeriod = "Current period unavailable";
                break;

            case { Support: DataStatisticsCapabilitySupport.Unsupported }:
                Status = RouterPilotStatus.Disabled;
                StatusTitle = "Data Statistics is not available";
                StatusDetail = "This router does not expose the required Data Statistics read interface.";
                CurrentPeriod = "Current period unavailable";
                break;

            default:
                Status = RouterPilotStatus.Error;
                StatusTitle = "Data Statistics temporarily unavailable";
                StatusDetail = "RouterPilot could not read Data Statistics. Try Refresh again.";
                CurrentPeriod = "Current period unavailable";
                break;
        }

        NotifyPresentationChanged();
    }

    private async Task RefreshFullTableAsync(long? topAppsPeriodSeconds, long reportingPeriodGeneration,
        CancellationToken cancellationToken = default)
    {
        long operationId = Interlocked.Increment(ref _diagnosticOperationSequence);
        DataStatisticsContextStamp? context = _currentCapabilityFact?.Context;
        if (context is null || !IsCurrentContext(context))
        {
            DevelopmentCrashDiagnostics.Write("DataStatistics.ApplicationInventory.Skip", $"operation={operationId} reason=no-current-context");
            return;
        }
        int outstanding = Interlocked.Increment(ref _diagnosticOutstandingOperations);
        DevelopmentCrashDiagnostics.Write("DataStatistics.ApplicationInventory.Begin", $"operation={operationId} periodGeneration={reportingPeriodGeneration} topPeriodSeconds={topAppsPeriodSeconds?.ToString() ?? "unavailable"} outstanding={outstanding} tokenCanceled={cancellationToken.IsCancellationRequested}");
        try
        {
            FullApplicationStatisticsReadResult result = await _dataStatisticsService
                .ReadFullApplicationsAsync(cancellationToken.CanBeCanceled ? cancellationToken : _disposeCancellation.Token);
            if (!IsCurrentContext(context) || reportingPeriodGeneration != Interlocked.Read(ref _reportingPeriodGeneration))
            {
                DevelopmentCrashDiagnostics.Write("DataStatistics.ApplicationInventory.Stale", $"operation={operationId} contextCurrent={IsCurrentContext(context)} periodGeneration={reportingPeriodGeneration} currentPeriodGeneration={Interlocked.Read(ref _reportingPeriodGeneration)}");
                return;
            }
            _fullTableLoaded = true;
            ApplyFullTable(result, topAppsPeriodSeconds);
            DevelopmentCrashDiagnostics.Write("DataStatistics.ApplicationInventory.Published", $"operation={operationId} rowCount={AllApplications.Count} periodGeneration={reportingPeriodGeneration}");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested || _disposeCancellation.IsCancellationRequested)
        {
            DevelopmentCrashDiagnostics.Write("DataStatistics.ApplicationInventory.Canceled", $"operation={operationId} tokenCanceled={cancellationToken.IsCancellationRequested} disposed={_disposed}");
        }
        catch (Exception exception)
        {
            DevelopmentCrashDiagnostics.WriteException($"DataStatistics.ApplicationInventory.Failed operation={operationId}", exception);
            _fullTableLoaded = true;
            FullTableError = "All application statistics are temporarily unavailable.";
            NotifyFullTablePresentationChanged();
        }
        finally
        {
            outstanding = Interlocked.Decrement(ref _diagnosticOutstandingOperations);
            DevelopmentCrashDiagnostics.Write("DataStatistics.ApplicationInventory.End", $"operation={operationId} outstanding={outstanding} rows={AllApplications.Count} tokenCanceled={cancellationToken.IsCancellationRequested}");
        }
    }

    private void ApplyFullTable(FullApplicationStatisticsReadResult result, long? topAppsPeriodSeconds)
    {
        // A newly published inventory may contain a different set of applications
        // or reporting-period measurements, so its policies must be checked once
        // for this context before the verification is considered reusable.
        _verifiedAccessStateContext = null;
        _accessStateVerifiedAtUtc = null;
        Aggregate = null;
        FullTableError = string.Empty;
        FullTablePeriodWarning = string.Empty;

        if (result.Availability == FullApplicationStatisticsAvailability.Unsupported)
        {
            ClearApplicationRows();
            FullTableError = "All application statistics are not available on this router.";
            NotifyFullTablePresentationChanged();
            return;
        }

        if (result.Availability != FullApplicationStatisticsAvailability.Available || result.Snapshot is null)
        {
            ClearApplicationRows();
            FullTableError = "All application statistics are temporarily unavailable.";
            NotifyFullTablePresentationChanged();
            return;
        }

        FullApplicationStatisticsSnapshot snapshot = result.Snapshot;
        if (!ArePeriodsStrictlyAligned(topAppsPeriodSeconds, snapshot.Period))
        {
            ClearApplicationRows();
            ApplicationDistribution.Clear();
            Aggregate = null;
            TopApps.Clear();
            TrafficSeries = [];
            ClearApplicationChartSeries();
            FullTablePeriod = FormatFullTablePeriod(snapshot.Period);
            FullTablePeriodWarning = "The router returned different reporting periods for application traffic and inventory. Data is hidden until both responses match.";
            NotifyPresentationChanged();
            NotifyFullTablePresentationChanged();
            return;
        }
        Aggregate = snapshot.Aggregate;
        FullTablePeriod = FormatFullTablePeriod(snapshot.Period);
        ApplicationTrafficRow[] rows = snapshot.Applications.ToArray();
        foreach (ApplicationTrafficRow oldRow in AllApplications)
            oldRow.PropertyChanged -= ApplicationRow_PropertyChanged;
        _batchingProtectionPresentation = true;
        foreach (ApplicationTrafficRow app in rows)
        {
            app.PropertyChanged += ApplicationRow_PropertyChanged;
            DataStatisticsContextStamp? context = _currentCapabilityFact?.Context;
            if (context is not null)
            {
                ApplicationProtectionStateReadResult? cachedState = app.IsBlocked is bool appBlocked
                    ? _dataStatisticsService.CacheObservedApplicationProtectionState(context.RouterProfileId,
                        context.Version, app.ApplicationId, app.ApplicationName, appBlocked, result.ProtectionRevision)
                    : _dataStatisticsService.GetCachedApplicationProtectionState(context, app.ApplicationName);
                if (cachedState is not null)
                {
                    app.IsBlocked = cachedState.IsBlocked;
                    app.ProtectionStateAvailability = cachedState.Availability;
                    app.ProtectionStateRevision = cachedState.Revision;
                }
            }
        }
        _batchingProtectionPresentation = false;
        AllApplications.ReplaceRange(rows);

        BuildApplicationDistribution(snapshot.Applications);

        if (GetTopAppsPeriodToken(topAppsPeriodSeconds) is { } alignedPeriod)
            SynchronizeReportingPeriodSelection(alignedPeriod);
        AllApplicationsView.Refresh();
        NotifyFullTablePresentationChanged();
    }

    private void ClearFullTable()
    {
        _fullTableLoaded = false;
        ClearApplicationRows();
        ApplicationDistribution.Clear();
        Aggregate = null;
        FullTablePeriod = "Current period unavailable";
        FullTableError = string.Empty;
        FullTablePeriodWarning = string.Empty;
        NotifyFullTablePresentationChanged();
    }

    private void ClearApplicationRows()
    {
        foreach (ApplicationTrafficRow row in AllApplications)
            row.PropertyChanged -= ApplicationRow_PropertyChanged;
        AllApplications.ReplaceRange([]);
    }

    public async Task OpenApplicationDetailAsync(string applicationId, string applicationName)
    {
        if (_disposed || string.IsNullOrWhiteSpace(applicationId) || string.IsNullOrWhiteSpace(applicationName) ||
            !await _detailGate.WaitAsync(0))
            return;

        DataStatisticsContextStamp? context = _currentCapabilityFact?.Context;
        if (context is null || !IsCurrentContext(context))
        {
            _detailGate.Release();
            return;
        }

        try
        {
            IsDetailLoading = true;
            DetailError = string.Empty;
            ApplicationTrafficDetailReadResult result = await _dataStatisticsService
                .ReadApplicationDetailAsync(applicationId, applicationName, _disposeCancellation.Token, context);
            if (!IsCurrentContext(context))
                return;
            if (result.Availability != ApplicationTrafficDetailAvailability.Available || result.Detail is null)
            {
                DetailDevices.Clear();
                DetailTrafficSeries = [];
                DetailError = result.Availability == ApplicationTrafficDetailAvailability.Unsupported
                    ? "Application details are not available on this router."
                    : "Application details are temporarily unavailable.";
                NotifyDetailPresentationChanged();
                return;
            }

            SelectedDetail = result.Detail;
            DetailPeriodWarning = !ArePeriodsAligned(_topAppsPeriodSeconds, PeriodToken(result.Detail.PeriodSeconds))
                ? "Application detail period differs from the current Top Apps period."
                : string.Empty;
            DetailDevices.Clear();
            var profiles = _clientProfiles.Load();
            foreach (ApplicationDeviceTraffic device in result.Detail.Devices)
            {
                device.DisplayName = ResolveDeviceDisplayName(device, profiles);
                DetailDevices.Add(device);
            }
            DetailTrafficSeries = BuildDetailTrafficSeries(result.Detail);
            NotifyDetailPresentationChanged();
        }
        catch (OperationCanceledException) when (_disposeCancellation.IsCancellationRequested)
        {
        }
        catch
        {
            DetailError = "Application details are temporarily unavailable.";
            NotifyDetailPresentationChanged();
        }
        finally
        {
            IsDetailLoading = false;
            _detailGate.Release();
        }
    }

    /// <summary>
    /// Synchronises the table's access policies from the active router. This is an
    /// explicit read-only operation: it never applies UI state back to the router.
    /// </summary>
    public Task LoadApplicationAccessStatesAsync(bool forceAuthoritativeRead = true,
        CancellationToken activationToken = default, bool applicationOwned = false)
    {
        DevelopmentCrashDiagnostics.Write("DataStatistics.AccessVerification.Request", $"forceAuthoritativeRead={forceAuthoritativeRead} disposed={_disposed} loading={IsLoadingApplicationAccessStates} activationTokenCanCancel={activationToken.CanBeCanceled} activationTokenCanceled={activationToken.IsCancellationRequested} outstanding={Volatile.Read(ref _diagnosticOutstandingOperations)}");
        if (_disposed || activationToken.IsCancellationRequested)
            return Task.CompletedTask;
        if (IsLoadingApplicationAccessStates)
        {
            DataStatisticsContextStamp requestedContext = new(_activeRouter.CurrentProfileId, _activeRouter.Version);
            lock (_applicationStateCancellationGate)
            {
                if (_applicationStateLoadIsApplicationOwned && _applicationStateLoadContext == requestedContext)
                {
                    DevelopmentCrashDiagnostics.Write("DataStatistics.AccessVerification.JoinApplicationOwned", $"tokenCanceled={activationToken.IsCancellationRequested}");
                    return _applicationStateLoadTask ?? Task.CompletedTask;
                }
            }
            CancelApplicationAccessStateLoad();
            if (!activationToken.CanBeCanceled)
                return Task.CompletedTask;
            Task restart = RestartApplicationAccessStateLoadAsync(forceAuthoritativeRead, activationToken, applicationOwned);
            _applicationStateLoadTask = restart;
            return restart;
        }

        Task load = LoadApplicationAccessStatesCoreAsync(forceAuthoritativeRead, activationToken, applicationOwned);
        _applicationStateLoadTask = load;
        return load;
    }

    private async Task RestartApplicationAccessStateLoadAsync(bool forceAuthoritativeRead, CancellationToken activationToken,
        bool applicationOwned)
    {
        long operationId = Interlocked.Increment(ref _diagnosticOperationSequence);
        DevelopmentCrashDiagnostics.Write("DataStatistics.AccessVerification.WaitPrevious.Begin", $"operation={operationId} previousTaskPresent={_applicationStateLoadTask is not null} tokenCanceled={activationToken.IsCancellationRequested}");
        Task? previous = _applicationStateLoadTask;
        if (previous is not null)
        {
            try { await previous; }
            catch (OperationCanceledException) { }
        }
        if (_disposed || activationToken.IsCancellationRequested)
        {
            DevelopmentCrashDiagnostics.Write("DataStatistics.AccessVerification.WaitPrevious.End", $"operation={operationId} restarted=false disposed={_disposed} tokenCanceled={activationToken.IsCancellationRequested}");
            return;
        }
        Task next = LoadApplicationAccessStatesCoreAsync(forceAuthoritativeRead, activationToken, applicationOwned);
        _applicationStateLoadTask = next;
        DevelopmentCrashDiagnostics.Write("DataStatistics.AccessVerification.WaitPrevious.End", $"operation={operationId} restarted=true tokenCanceled={activationToken.IsCancellationRequested}");
        await next;
    }

    private async Task LoadApplicationAccessStatesCoreAsync(bool forceAuthoritativeRead, CancellationToken activationToken,
        bool applicationOwned)
    {
        long operationId = Interlocked.Increment(ref _diagnosticOperationSequence);

        DataStatisticsContextStamp? context = _currentCapabilityFact?.Context;
        if (_disposed || context is null || !IsCurrentContext(context))
        {
            DevelopmentCrashDiagnostics.Write("DataStatistics.AccessVerification.Skip", $"operation={operationId} disposed={_disposed} hasContext={context is not null} contextCurrent={(context is not null && IsCurrentContext(context))}");
            return;
        }

        var applications = TopApps.Select(row => (row.ApplicationId, row.ApplicationName))
            .Concat(AllApplicationsView.OfType<ApplicationTrafficRow>().Select(row => (row.ApplicationId, row.ApplicationName)))
            .Concat(AllApplications.Select(row => (row.ApplicationId, row.ApplicationName)))
            .Where(app => !string.IsNullOrWhiteSpace(app.ApplicationId) && !string.IsNullOrWhiteSpace(app.ApplicationName))
            .GroupBy(app => ApplicationProtectionIdentity.NormalizeName(app.ApplicationName), StringComparer.Ordinal)
            .Select(group => group.First())
            .ToArray();
        if (applications.Length == 0)
        {
            DevelopmentCrashDiagnostics.Write("DataStatistics.AccessVerification.Skip", $"operation={operationId} reason=no-applications");
            ApplicationAccessStateStatus = "No applications are available to check.";
            return;
        }

        var batch = CreateRouterScopedCancellationSource(activationToken);
        lock (_applicationStateCancellationGate)
        {
            _applicationStateLoadCancellation = batch;
            _applicationStateLoadIsApplicationOwned = applicationOwned;
            _applicationStateLoadContext = context;
        }
        IsLoadingApplicationAccessStates = true;
        ApplicationAccessStateStatus = $"Checking access state for {applications.Length} applications…";
        int outstanding = Interlocked.Increment(ref _diagnosticOutstandingOperations);
        DevelopmentCrashDiagnostics.Write("DataStatistics.AccessVerification.Begin", $"operation={operationId} applicationCount={applications.Length} outstanding={outstanding} maxParallel=3 tokenCanCancel={batch.Token.CanBeCanceled} routerSession={context.Version}");
        var results = new ConcurrentDictionary<(string ApplicationId, string ApplicationName), ApplicationProtectionStateReadResult>();

        try
        {
            _batchingProtectionPresentation = true;
            foreach (var app in applications)
                if (!HasKnownProtectionState(app.ApplicationName))
                    ApplyProtectionStateToRows(app.ApplicationName, null,
                        ApplicationProtectionStateAvailability.Loading, 0, refreshPresentation: false);
            _batchingProtectionPresentation = false;
            RefreshApplicationViewForProtectionChanges();
            NotifyFullTablePresentationChanged();

            await Parallel.ForEachAsync(applications, new ParallelOptions
            {
                CancellationToken = batch.Token,
                MaxDegreeOfParallelism = 3
            }, async (app, token) =>
            {
                if (!IsCurrentContext(context))
                {
                    batch.Cancel();
                    return;
                }
                ApplicationProtectionStateReadResult result;
                using (var requestTimeout = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    requestTimeout.CancelAfter(TimeSpan.FromSeconds(15));
                    try
                    {
                        result = await _dataStatisticsService.ReadApplicationProtectionStateAsync(
                            app.ApplicationId, app.ApplicationName, requestTimeout.Token, context, publishStateChange: false,
                            forceAuthoritativeRead: forceAuthoritativeRead)
                            .ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (!token.IsCancellationRequested)
                    {
                        DevelopmentCrashDiagnostics.Write("DataStatistics.AccessVerification.RequestTimeout", $"operation={operationId} completedCount={results.Count} applicationLabel=omitted");
                        result = _dataStatisticsService.RecordApplicationProtectionStateUnavailable(
                            context, app.ApplicationId, app.ApplicationName);
                    }
                    catch (Exception exception) when (!token.IsCancellationRequested)
                    {
                        DevelopmentCrashDiagnostics.WriteException($"DataStatistics.AccessVerification.RequestFailed operation={operationId} completedCount={results.Count} applicationLabel=omitted", exception);
                        result = _dataStatisticsService.RecordApplicationProtectionStateUnavailable(
                            context, app.ApplicationId, app.ApplicationName);
                    }
                }
                if (IsCurrentContext(context))
                    results[app] = result;
            }).ConfigureAwait(true);

            if (!batch.IsCancellationRequested && !_disposed && IsCurrentContext(context))
            {
                // Publish the completed batch once on the WPF dispatcher. The
                // per-request service reads run concurrently off-thread; queueing
                // one UI notification per application delayed completed status
                // and left temporary "Checking" rows visible after preload.
                _batchingProtectionPresentation = true;
                try
                {
                    foreach (var (application, result) in results)
                        ApplyProtectionStateToRows(application.ApplicationName, result.IsBlocked,
                            result.Availability, result.Revision, refreshPresentation: false);
                }
                finally
                {
                    _batchingProtectionPresentation = false;
                }
                RefreshApplicationViewForProtectionChanges();
                NotifyFullTablePresentationChanged();
                _verifiedAccessStateContext = context;
                _accessStateVerifiedAtUtc = DateTimeOffset.UtcNow;
                int known = results.Values.Count(result => result.IsBlocked.HasValue);
                ApplicationAccessStateStatus = results.Count == applications.Length
                    ? $"Access state checked: {known} verified, {results.Count - known} unavailable."
                    : $"Access state checked for {results.Count} of {applications.Length}; results are partial.";
            }
        }
        catch (OperationCanceledException) when (batch.IsCancellationRequested)
        {
            DevelopmentCrashDiagnostics.Write("DataStatistics.AccessVerification.Canceled", $"operation={operationId} completedCount={results.Count} applicationCount={applications.Length} disposed={_disposed} routerSessionCurrent={IsCurrentContext(context)}");
            if (IsCurrentContext(context) && !_disposed)
            {
                _batchingProtectionPresentation = true;
                foreach (ApplicationTrafficRow row in AllApplications.Where(row =>
                             row.ProtectionStateAvailability == ApplicationProtectionStateAvailability.Loading))
                    row.ProtectionStateAvailability = ApplicationProtectionStateAvailability.Awaiting;
                foreach (ApplicationTrafficStat row in TopApps.Where(row =>
                             row.ProtectionStateAvailability == ApplicationProtectionStateAvailability.Loading))
                    row.ProtectionStateAvailability = ApplicationProtectionStateAvailability.Awaiting;
                _batchingProtectionPresentation = false;
                RefreshApplicationViewForProtectionChanges();
                NotifyFullTablePresentationChanged();
                ApplicationAccessStateStatus = "Access-state check cancelled.";
            }
        }
        catch (Exception exception)
        {
            DevelopmentCrashDiagnostics.WriteException($"DataStatistics.AccessVerification.Failed operation={operationId} completedCount={results.Count} applicationCount={applications.Length}", exception);
            if (IsCurrentContext(context) && !_disposed)
            {
                _batchingProtectionPresentation = true;
                foreach (var app in applications)
                {
                    if (!results.ContainsKey(app))
                        _ = _dataStatisticsService.RecordApplicationProtectionStateUnavailable(
                            context, app.ApplicationId, app.ApplicationName);
                }
                _batchingProtectionPresentation = false;
                RefreshApplicationViewForProtectionChanges();
                NotifyFullTablePresentationChanged();
                ApplicationAccessStateStatus = $"Access state checked for {results.Count} of {applications.Length}; some results are unavailable.";
            }
        }
        finally
        {
            _batchingProtectionPresentation = false;
            lock (_applicationStateCancellationGate)
            {
                if (ReferenceEquals(_applicationStateLoadCancellation, batch))
                {
                    _applicationStateLoadCancellation = null;
                    _applicationStateLoadIsApplicationOwned = false;
                    _applicationStateLoadContext = null;
                    _applicationStateLoadTask = null;
                }
                batch.Dispose();
            }
            if (!_disposed)
                IsLoadingApplicationAccessStates = false;
            outstanding = Interlocked.Decrement(ref _diagnosticOutstandingOperations);
            DevelopmentCrashDiagnostics.Write("DataStatistics.AccessVerification.End", $"operation={operationId} outstanding={outstanding} completedCount={results.Count} applicationCount={applications.Length} activationTokenCanceled={activationToken.IsCancellationRequested} disposed={_disposed} loading={IsLoadingApplicationAccessStates}");
        }
    }

    public void CancelApplicationAccessStateLoad(bool viewOwnedOnly = false)
    {
        lock (_applicationStateCancellationGate)
        {
            CancellationTokenSource? cancellation = _applicationStateLoadCancellation;
            if (viewOwnedOnly && _applicationStateLoadIsApplicationOwned)
            {
                DevelopmentCrashDiagnostics.Write("DataStatistics.AccessVerification.CancelSkippedApplicationOwned", $"loading={IsLoadingApplicationAccessStates} outstanding={Volatile.Read(ref _diagnosticOutstandingOperations)}");
                return;
            }
            DevelopmentCrashDiagnostics.Write("DataStatistics.AccessVerification.CancelRequested", $"hasCancellationSource={cancellation is not null} alreadyCanceled={cancellation?.IsCancellationRequested ?? false} loading={IsLoadingApplicationAccessStates} applicationOwned={_applicationStateLoadIsApplicationOwned} outstanding={Volatile.Read(ref _diagnosticOutstandingOperations)}");
            cancellation?.Cancel();
        }
    }

    /// <summary>
    /// Refreshes access policy only on an actual Applications-view activation. There
    /// is intentionally no independent timer or background polling loop.
    /// </summary>
    public Task RefreshApplicationAccessStatesOnActivationAsync(CancellationToken activationToken = default) =>
        HasFreshAccessStateFor(new DataStatisticsContextStamp(_activeRouter.CurrentProfileId, _activeRouter.Version))
            ? Task.CompletedTask
            : LoadApplicationAccessStatesAsync(forceAuthoritativeRead: true, activationToken);

    private bool HasFreshAccessStateFor(DataStatisticsContextStamp context) =>
        _verifiedAccessStateContext == context && _accessStateVerifiedAtUtc is { } verifiedAt &&
        DateTimeOffset.UtcNow - verifiedAt < TimeSpan.FromMinutes(5);

    public void ReportActivationFailure(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        if (_disposed)
            return;
        Status = RouterPilotStatus.Error;
        StatusTitle = "Application statistics temporarily unavailable";
        StatusDetail = OperationFailurePolicy.UserMessage(exception, "Applications activation",
            "RouterPilot could not finish loading Applications. Try again when the router is available.");
        ApplicationAccessStateStatus = "Application access-state verification is temporarily unavailable.";
        NotifyPresentationChanged();
        OnPropertyChanged(nameof(ApplicationAccessStateStatus));
    }

    private bool HasKnownProtectionState(string applicationName) =>
        AllApplications.Any(row => ApplicationProtectionIdentity.MatchesName(row.ApplicationName, applicationName) && row.IsBlocked.HasValue) ||
        TopApps.Any(row => ApplicationProtectionIdentity.MatchesName(row.ApplicationName, applicationName) && row.IsBlocked.HasValue);

    private void RefreshApplicationViewForProtectionChanges()
    {
        // Access state is not part of the default All/search filter. Avoid a
        // collection-view reset there so the virtualized grid keeps its scroll.
        if (!string.Equals(SelectedApplicationFilter, "All", StringComparison.Ordinal))
            AllApplicationsView.Refresh();
    }

    private void ActiveRouterProfileChanged(object? sender, EventArgs e)
    {
        CancelBackgroundPreload();
        RotateRouterSessionCancellation();
        CancelApplicationAccessStateLoad();
    }

    private void ApplicationProtectionStateChanged(object? sender, ApplicationProtectionStateChangedEventArgs e)
    {
        if (_disposed)
            return;
        _protectionStateChangeQueue.Enqueue(e);
        ScheduleProtectionStateDrain();
    }

    private void ScheduleProtectionStateDrain()
    {
        if (Interlocked.Exchange(ref _protectionStateDrainScheduled, 1) != 0)
            return;
        if (Application.Current?.Dispatcher is { } dispatcher)
        {
            _ = CoalesceProtectionStateDrainAsync(dispatcher);
            return;
        }
        DrainProtectionStateChanges();
    }

    private async Task CoalesceProtectionStateDrainAsync(System.Windows.Threading.Dispatcher dispatcher)
    {
        await Task.Delay(TimeSpan.FromMilliseconds(40)).ConfigureAwait(false);
        if (dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
        {
            Interlocked.Exchange(ref _protectionStateDrainScheduled, 0);
            return;
        }
        _ = dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background,
            (Action)DrainProtectionStateChanges);
    }

    private void DrainProtectionStateChanges()
    {
        var latest = new Dictionary<string, ApplicationProtectionStateChangedEventArgs>(StringComparer.Ordinal);
        while (_protectionStateChangeQueue.TryDequeue(out ApplicationProtectionStateChangedEventArgs? change))
        {
            string identity = string.Concat(change.RouterProfileId, "\u001f", change.RouterContextVersion,
                "\u001f", ApplicationProtectionIdentity.NormalizeName(change.ApplicationName));
            if (!latest.TryGetValue(identity, out ApplicationProtectionStateChangedEventArgs? previous) ||
                change.Revision >= previous.Revision)
                latest[identity] = change;
        }

        _batchingProtectionPresentation = true;
        bool changed = false;
        foreach (ApplicationProtectionStateChangedEventArgs change in latest.Values)
        {
            var context = new DataStatisticsContextStamp(change.RouterProfileId, change.RouterContextVersion);
            if (!_disposed && IsCurrentContext(context))
                changed |= ApplyProtectionStateToRows(change.ApplicationName, change.IsBlocked,
                    change.Availability, change.Revision, refreshPresentation: false);
        }
        _batchingProtectionPresentation = false;
        if (changed)
        {
            RefreshApplicationViewForProtectionChanges();
            NotifyFullTablePresentationChanged();
        }

        Interlocked.Exchange(ref _protectionStateDrainScheduled, 0);
        if (!_protectionStateChangeQueue.IsEmpty)
            ScheduleProtectionStateDrain();
    }

    private bool ApplyProtectionStateToRows(string applicationName, bool? isBlocked,
        ApplicationProtectionStateAvailability availability, long revision, bool refreshPresentation = true)
    {
        bool changed = false;
        foreach (ApplicationTrafficRow row in AllApplications.Where(row =>
                     ApplicationProtectionIdentity.MatchesName(row.ApplicationName, applicationName)))
        {
            if (row.ProtectionStateRevision > revision)
                continue;
            row.IsBlocked = isBlocked;
            row.ProtectionStateAvailability = availability;
            row.ProtectionStateRevision = revision;
            changed = true;
        }
        foreach (ApplicationTrafficStat row in TopApps.Where(row =>
                     ApplicationProtectionIdentity.MatchesName(row.ApplicationName, applicationName)))
        {
            if (row.ProtectionStateRevision > revision)
                continue;
            row.IsBlocked = isBlocked;
            row.ProtectionStateAvailability = availability;
            row.ProtectionStateRevision = revision;
            changed = true;
        }
        if (SelectedDetail is { } detail && ApplicationProtectionIdentity.MatchesName(detail.ApplicationName, applicationName))
        {
            detail.IsBlocked = isBlocked;
            OnPropertyChanged(nameof(DetailBlockState));
            changed = true;
        }
        if (changed && refreshPresentation && !_batchingProtectionPresentation)
        {
            RefreshApplicationViewForProtectionChanges();
            NotifyFullTablePresentationChanged();
        }
        return changed;
    }

    private string ResolveDeviceDisplayName(ApplicationDeviceTraffic device, IReadOnlyDictionary<string, ClientProfile> profiles)
    {
        if (device.CanViewClient && _clientInventory.Snapshot.TryGetValue(device.NormalizedMac, out ClientInfo? live) &&
            !string.IsNullOrWhiteSpace(live.Name) && live.Name != "-")
            return live.Name;
        if (device.CanViewClient && profiles.TryGetValue(device.NormalizedMac, out ClientProfile? profile) &&
            !string.IsNullOrWhiteSpace(profile.Nickname))
            return profile.Nickname;
        if (!string.IsNullOrWhiteSpace(device.Hostname)) return device.Hostname;
        return device.CanViewClient ? device.MacAddress : "Unknown device";
    }

    private static ISeries[] BuildDetailTrafficSeries(ApplicationTrafficDetail detail) =>
        detail.TimeSeries.Where(point => point.StartTimeUtc.HasValue).Any()
            ? [(ISeries)new LineSeries<ApplicationTrafficPoint>
            {
                Name = "Traffic",
                Values = detail.TimeSeries.Where(point => point.StartTimeUtc.HasValue).ToArray(),
                Mapping = (point, _) => new Coordinate(point.StartTimeUtc!.Value.ToUnixTimeSeconds(), point.TotalBytes),
                GeometrySize = 0,
                LineSmoothness = 0.25
            }]
            : [];

    private ISeries[] BuildTrafficSeries(IReadOnlyList<ApplicationTrafficStat> apps)
    {
        ClearApplicationChartSeries();
        _applicationHoverMarkers.Clear();
        List<ISeries> result = new();
        foreach (ApplicationTrafficStat app in apps.Take(ChartApplicationLimit))
        {
            List<ApplicationTrafficChartPoint?> values = BuildShapePreservingChartPoints(app.TimeSeries);
            if (values.Count == 0 || !values.Any(point => point is not null))
                continue;

            string colorHex = ApplicationChartPalette[result.Count % ApplicationChartPalette.Length];
            if (!string.IsNullOrWhiteSpace(app.ApplicationId))
                _applicationChartColorById[app.ApplicationId] = colorHex;

            var series = new LineSeries<ApplicationTrafficChartPoint?>
            {
                Name = DisplayName(app),
                Values = values,
                Mapping = (point, _) => point is null
                    ? new Coordinate(double.NaN, double.NaN)
                    : new Coordinate(point.TimestampSeconds, point.TotalBytes),
                GeometrySize = 0,
                Fill = null,
                Stroke = new SolidColorPaint(SKColor.Parse(colorHex))
                {
                    StrokeThickness = 2f,
                    StrokeCap = SKStrokeCap.Round,
                    StrokeJoin = SKStrokeJoin.Round
                },
                // The source values are rendered through monotone cubic
                // interpolation below, so straight joins between the dense
                // visual samples cannot overshoot the recorded measurements.
                LineSmoothness = 0,
                EnableNullSplitting = true,
                XToolTipLabelFormatter = point => FormatChartPointTime(point.Model),
                YToolTipLabelFormatter = point => FormatChartPointTraffic(point.Model)
            };
            result.Add(series);
            var marker = new ScatterSeries<ApplicationTrafficChartPoint?>
            {
                Name = LiveCharts.IgnoreSeriesName,
                Values = new BulkObservableCollection<ApplicationTrafficChartPoint?>(),
                Mapping = (point, _) => point is null
                    ? new Coordinate(double.NaN, double.NaN)
                    : new Coordinate(point.TimestampSeconds, point.TotalBytes),
                GeometrySize = 9,
                Fill = new SolidColorPaint(SKColor.Parse(colorHex)),
                Stroke = new SolidColorPaint(ThemeService.IsDarkActive ? SKColors.White : SKColors.White)
                {
                    StrokeThickness = 1.5f
                }
            };
            result.Add(marker);
            _applicationHoverMarkers[series] = marker;
            ApplicationChartLegend.Add(new ApplicationChartLegendItem(series, DisplayName(app), colorHex, marker));
        }
        TrafficChartTooltip.SetHoverSeries(_applicationHoverMarkers.Select(pair => (pair.Key, pair.Value)));
        return result.ToArray();
    }

    private static List<ApplicationTrafficChartPoint?> BuildShapePreservingChartPoints(
        IReadOnlyList<ApplicationTrafficPoint> measurements)
    {
        const int subdivisionsPerInterval = 8;
        List<ApplicationTrafficChartPoint?> output = new();
        List<ApplicationTrafficPoint> segment = new();

        void FlushSegment()
        {
            if (segment.Count == 0) return;
            // GL.iNet firmware may return a time-series bucket newest-first.
            // Sort each contiguous run before interpolation so ordinary reverse
            // ordering does not turn every sample into an isolated null-split
            // point. Invalid/missing samples still terminate a run below.
            segment.Sort((left, right) => left.StartTimeUtc!.Value.CompareTo(right.StartTimeUtc!.Value));
            if (segment.Count == 1)
            {
                ApplicationTrafficPoint only = segment[0];
                output.Add(new ApplicationTrafficChartPoint(only.StartTimeUtc!.Value.ToUnixTimeSeconds(), only.TotalBytes, only, only));
                segment.Clear();
                return;
            }

            List<ApplicationTrafficPoint> orderedSegment = new();

            void FlushOrderedSegment()
            {
                if (orderedSegment.Count == 0) return;
                if (orderedSegment.Count == 1)
                {
                    ApplicationTrafficPoint only = orderedSegment[0];
                    output.Add(new ApplicationTrafficChartPoint(only.StartTimeUtc!.Value.ToUnixTimeSeconds(), only.TotalBytes, only, only));
                    orderedSegment.Clear();
                    return;
                }

                double[] x = orderedSegment.Select(point => (double)point.StartTimeUtc!.Value.ToUnixTimeSeconds()).ToArray();
                double[] y = orderedSegment.Select(point => (double)Math.Max(0, point.TotalBytes)).ToArray();
                double[] tangents = CalculateMonotoneTangents(x, y);
                ApplicationTrafficPoint first = orderedSegment[0];
                output.Add(new ApplicationTrafficChartPoint(x[0], y[0], first, first));

                for (int index = 0; index < orderedSegment.Count - 1; index++)
                {
                    double h = x[index + 1] - x[index];
                    double low = Math.Min(y[index], y[index + 1]);
                    double high = Math.Max(y[index], y[index + 1]);
                    for (int step = 1; step < subdivisionsPerInterval; step++)
                    {
                        double t = step / (double)subdivisionsPerInterval;
                        double t2 = t * t;
                        double t3 = t2 * t;
                        double value = (2 * t3 - 3 * t2 + 1) * y[index]
                            + (t3 - 2 * t2 + t) * h * tangents[index]
                            + (-2 * t3 + 3 * t2) * y[index + 1]
                            + (t3 - t2) * h * tangents[index + 1];
                        value = Math.Clamp(value, low, high);
                        output.Add(new ApplicationTrafficChartPoint(
                            x[index] + h * t,
                            Math.Max(0, value),
                            orderedSegment[index],
                            orderedSegment[index + 1]));
                    }
                    ApplicationTrafficPoint actual = orderedSegment[index + 1];
                    output.Add(new ApplicationTrafficChartPoint(x[index + 1], y[index + 1], actual, actual));
                }
                orderedSegment.Clear();
            }

            foreach (ApplicationTrafficPoint point in segment)
            {
                if (orderedSegment.Count > 0 && point.StartTimeUtc!.Value <= orderedSegment[^1].StartTimeUtc!.Value)
                {
                    FlushOrderedSegment();
                    if (output.Count > 0 && output[^1] is not null)
                        output.Add(null);
                }
                orderedSegment.Add(point);
            }
            FlushOrderedSegment();
            segment.Clear();
        }

        foreach (ApplicationTrafficPoint? point in measurements)
        {
            if (point?.StartTimeUtc is not { } time || point.TotalBytes < 0)
            {
                FlushSegment();
                if (output.Count > 0 && output[^1] is not null)
                    output.Add(null);
                continue;
            }

            segment.Add(point);
        }
        FlushSegment();
        while (output.Count > 0 && output[^1] is null)
            output.RemoveAt(output.Count - 1);
        return output;
    }

    private static double[] CalculateMonotoneTangents(IReadOnlyList<double> x, IReadOnlyList<double> y)
    {
        int count = x.Count;
        double[] tangent = new double[count];
        if (count == 2)
        {
            tangent[0] = tangent[1] = (y[1] - y[0]) / (x[1] - x[0]);
            return tangent;
        }

        double[] h = new double[count - 1];
        double[] slope = new double[count - 1];
        for (int index = 0; index < count - 1; index++)
        {
            h[index] = x[index + 1] - x[index];
            slope[index] = (y[index + 1] - y[index]) / h[index];
        }

        tangent[0] = EndpointTangent(h[0], h[1], slope[0], slope[1]);
        tangent[^1] = EndpointTangent(h[^1], h[^2], slope[^1], slope[^2]);
        for (int index = 1; index < count - 1; index++)
        {
            double before = slope[index - 1];
            double after = slope[index];
            if (before == 0 || after == 0 || Math.Sign(before) != Math.Sign(after))
            {
                tangent[index] = 0;
                continue;
            }
            double w1 = 2 * h[index] + h[index - 1];
            double w2 = h[index] + 2 * h[index - 1];
            tangent[index] = (w1 + w2) / (w1 / before + w2 / after);
        }
        return tangent;
    }

    private static double EndpointTangent(double firstWidth, double secondWidth, double firstSlope, double secondSlope)
    {
        double value = ((2 * firstWidth + secondWidth) * firstSlope - firstWidth * secondSlope) / (firstWidth + secondWidth);
        if (value == 0 || firstSlope == 0 || Math.Sign(value) != Math.Sign(firstSlope)) return 0;
        if (Math.Sign(firstSlope) != Math.Sign(secondSlope) && Math.Abs(value) > 3 * Math.Abs(firstSlope))
            return 3 * firstSlope;
        return value;
    }

    private string FormatChartPointTime(ApplicationTrafficChartPoint? point) => point switch
    {
        { IsRecorded: true, RecordedStart.StartTimeUtc: { } time } => $"Recorded: {FormatTooltipTimestamp(time)}",
        { RecordedStart.StartTimeUtc: { } from, RecordedEnd.StartTimeUtc: { } to } =>
            $"Interpolated between {FormatTooltipTimestamp(from)} and {FormatTooltipTimestamp(to)}",
        _ => "Telemetry unavailable"
    };

    private static string FormatTooltipTimestamp(DateTimeOffset timestamp) => timestamp.LocalDateTime.ToString("dd MMM HH:mm");

    private static string FormatChartPointTraffic(ApplicationTrafficChartPoint? point) => point switch
    {
        { IsRecorded: true, RecordedStart: { } recorded } => $"Recorded traffic: {FormatBytes(recorded.TotalBytes)}",
        { RecordedStart: { } start, RecordedEnd: { } end } =>
            $"Recorded endpoints: {FormatBytes(start.TotalBytes)} and {FormatBytes(end.TotalBytes)}",
        _ => "Telemetry unavailable"
    };

    private void ClearApplicationChartSeries()
    {
        ApplicationChartLegend.Clear();
        _applicationChartColorById.Clear();
    }

    private void UpdateApplicationTrafficAxes(IReadOnlyList<ApplicationTrafficStat> apps, long? periodSeconds)
    {
        long peak = apps.SelectMany(app => app.TimeSeries).Select(point => point.TotalBytes).DefaultIfEmpty(0).Max();
        double upperBound = NiceTrafficAxisUpperBound(peak);
        double step = NiceTrafficAxisStep(upperBound / 4d);
        TrafficYAxes[0].MinLimit = 0;
        TrafficYAxes[0].MaxLimit = upperBound;
        TrafficYAxes[0].MinStep = step;
        TrafficYAxes[0].ForceStepToMin = true;
        TrafficXAxes[0].MinStep = periodSeconds switch
        {
            <= 3600 => TimeSpan.FromMinutes(15).TotalSeconds,
            <= 86400 => TimeSpan.FromHours(4).TotalSeconds,
            <= 604800 => TimeSpan.FromDays(1).TotalSeconds,
            _ => TimeSpan.FromDays(7).TotalSeconds
        };
        DateTime[] recordedDates = apps.SelectMany(app => app.TimeSeries)
            .SelectMany(point => new[] { point.StartTimeUtc, point.EndTimeUtc })
            .Where(timestamp => timestamp.HasValue)
            .Select(timestamp => timestamp!.Value.LocalDateTime.Date)
            .Distinct()
            .ToArray();
        _applicationAxisHasDateBoundary = periodSeconds == 86400 && recordedDates.Length > 1;
        OnPropertyChanged(nameof(TrafficXAxes));
        OnPropertyChanged(nameof(TrafficYAxes));
    }

    private static double NiceTrafficAxisUpperBound(long maximum)
    {
        if (maximum <= 0) return 4;
        double step = NiceTrafficAxisStep(maximum / 4d);
        return Math.Ceiling(maximum / step) * step;
    }

    private static double NiceTrafficAxisStep(double value)
    {
        if (value <= 1) return 1;
        double magnitude = Math.Pow(10, Math.Floor(Math.Log10(value)));
        double normalized = value / magnitude;
        double nice = normalized <= 1 ? 1 : normalized <= 2 ? 2 : normalized <= 2.5 ? 2.5 : normalized <= 5 ? 5 : 10;
        return nice * magnitude;
    }

    private void ThemeService_ThemeChanged(object? sender, EventArgs e) => UpdateTrafficChartTheme();

    private void UpdateTrafficChartTheme()
    {
        if (Application.Current?.Dispatcher is { } dispatcher && !dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(UpdateTrafficChartTheme);
            return;
        }

        SKColor text = SKColor.Parse(ThemeService.IsDarkActive ? "#CBD5E1" : "#475569");
        SKColor grid = SKColor.Parse(ThemeService.IsDarkActive ? "#55343A46" : "#66CBD5E1");
        SKColor surface = GetThemeColor("Brush.Surface", ThemeService.IsDarkActive ? "#FF1F2937" : "#FFFFFFFF");
        SKColor border = GetThemeColor("Brush.Border", ThemeService.IsDarkActive ? "#FF465365" : "#FFD7DEE7");
        SKColor muted = GetThemeColor("Brush.TextSecondary", ThemeService.IsDarkActive ? "#FF9AA8B8" : "#FF64748B");
        TrafficLegendTextPaint = new SolidColorPaint(text);
        TrafficTooltipTextPaint = new SolidColorPaint(text);
        TrafficChartTooltip.SetPalette(surface, text, border, muted);
        foreach (Axis axis in TrafficXAxes.Concat(TrafficYAxes).Concat(SessionTrafficXAxes).Concat(SessionTrafficYAxes))
        {
            axis.LabelsPaint = new SolidColorPaint(text);
            axis.NamePaint = new SolidColorPaint(text);
            axis.SeparatorsPaint = new SolidColorPaint(grid) { StrokeThickness = 1 };
        }
        OnPropertyChanged(nameof(TrafficLegendTextPaint));
        OnPropertyChanged(nameof(TrafficTooltipTextPaint));
        OnPropertyChanged(nameof(TrafficChartTooltip));
        OnPropertyChanged(nameof(TrafficXAxes));
        OnPropertyChanged(nameof(TrafficYAxes));
        OnPropertyChanged(nameof(SessionTrafficXAxes));
        OnPropertyChanged(nameof(SessionTrafficYAxes));
    }

    private static SKColor GetThemeColor(string key, string fallback)
    {
        if (Application.Current?.TryFindResource(key) is SolidColorBrush brush)
            return new SKColor(brush.Color.R, brush.Color.G, brush.Color.B, brush.Color.A);
        return SKColor.Parse(fallback);
    }

    // This is deliberately an in-process observation chart. Each point is a
    // real accepted counter delta; no gaps are filled and it is reset whenever
    // the counter source changes or the user resets the session.
    private void BuildApplicationDistribution(IReadOnlyList<ApplicationTrafficRow> applications)
    {
        ApplicationDistribution.Clear();

        // The full application table is the only accepted source that can
        // describe the complete current period. Do not imply that the router's
        // shorter Top Apps result is a whole-network distribution.
        long totalBytes = applications.Aggregate(0L, (total, application) =>
            application.TotalBytes > long.MaxValue - total ? long.MaxValue : total + application.TotalBytes);
        if (totalBytes <= 0)
            return;

        List<ApplicationTrafficRow> ranked = applications
            .Where(application => application.TotalBytes > 0)
            .OrderByDescending(application => application.TotalBytes)
            .ToList();
        if (ranked.Count == 0)
            return;

        foreach (ApplicationTrafficRow application in ranked.Take(DistributionApplicationLimit))
        {
            string color = _applicationChartColorById.GetValueOrDefault(application.ApplicationId, "#718096");
            ApplicationDistribution.Add(new ApplicationTrafficDistributionItem(
                application.ApplicationId,
                application.DisplayName,
                application.TotalBytes,
                totalBytes,
                color));
        }

        long otherBytes = ranked.Skip(DistributionApplicationLimit).Aggregate(0L, (total, application) =>
            application.TotalBytes > long.MaxValue - total ? long.MaxValue : total + application.TotalBytes);
        if (otherBytes > 0)
            ApplicationDistribution.Add(new ApplicationTrafficDistributionItem(
                string.Empty, "Other applications", otherBytes, totalBytes, "#718096"));
    }

    public static string DisplayName(ApplicationTrafficStat app) =>
        !string.IsNullOrWhiteSpace(app.Label) ? app.Label :
        !string.IsNullOrWhiteSpace(app.ApplicationName) ? app.ApplicationName :
        "Unlabelled application";

    public static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = Math.Max(0, bytes);
        int unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return unit == 0 ? $"{value:0} {units[unit]}" : $"{value:0.##} {units[unit]}";
    }

    private static string FormatPeriod(long? seconds) => seconds switch
    {
        3600 => "Past Hour",
        86400 => "Past Day",
        604800 => "Past Week",
        > 0 => $"Current period ({TimeSpan.FromSeconds(seconds.Value):g})",
        _ => "Current period unavailable"
    };

    private static string FormatFullTablePeriod(string period) => period.ToLowerInvariant() switch
    {
        "hour" => "Past Hour",
        "day" => "Past Day",
        "week" => "Past Week",
        _ => "Current period unavailable"
    };

    private static string? GetTopAppsPeriodToken(long? seconds) => seconds switch
    {
        3600 => "hour",
        86400 => "day",
        604800 => "week",
        _ => null
    };

    private static string PeriodToken(long? seconds) => seconds switch
    {
        3600 => "hour",
        86400 => "day",
        604800 => "week",
        _ => string.Empty
    };

    public static bool ArePeriodsStrictlyAligned(long? topAppsPeriodSeconds, string? fullTablePeriod)
    {
        string? topPeriod = GetTopAppsPeriodToken(topAppsPeriodSeconds);
        return topPeriod is not null && !string.IsNullOrWhiteSpace(fullTablePeriod) &&
            string.Equals(topPeriod, fullTablePeriod, StringComparison.OrdinalIgnoreCase);
    }

    private void SynchronizeReportingPeriodSelection(string period)
    {
        if (_periodChangeInProgress)
            return;
        string selection = period switch
        {
            "hour" => "Past Hour",
            "day" => "Past Day",
            "week" => "Past Week",
            _ => SelectedApplicationReportingPeriod
        };
        if (selection == SelectedApplicationReportingPeriod)
            return;
        _suppressPeriodSelectionChange = true;
        try { SelectedApplicationReportingPeriod = selection; }
        finally { _suppressPeriodSelectionChange = false; }
    }

    partial void OnSelectedApplicationReportingPeriodChanged(string value)
    {
        if (_suppressPeriodSelectionChange || !_loaded || _disposed)
            return;
        Interlocked.Increment(ref _reportingPeriodGeneration);
        _ = ApplyApplicationReportingPeriodAsync(value);
    }

    partial void OnApplicationReportingPeriodStatusChanged(string value) => OnPropertyChanged(nameof(HasApplicationReportingPeriodStatus));

    private async Task ApplyApplicationReportingPeriodAsync(string selection)
    {
        string? requestedPeriod = selection switch
        {
            "Past Hour" => "hour",
            "Past Day" => "day",
            "Past Week" => "week",
            _ => null
        };
        if (requestedPeriod is null)
            return;

        try
        {
            await _periodChangeGate.WaitAsync(_disposeCancellation.Token);
            try
            {
                if (_disposed || selection != SelectedApplicationReportingPeriod ||
                    _currentCapabilityFact is not { OperatingState: DataStatisticsOperatingState.EnabledAndDpiActive, Context: { } context } ||
                    !IsCurrentContext(context))
                    return;
                if (string.Equals(_routerReportedPeriodToken, requestedPeriod, StringComparison.OrdinalIgnoreCase))
                    return;

                ApplicationReportingPeriodStatus = $"Changing application statistics to {selection.ToLowerInvariant()}…";
                _periodChangeInProgress = true;
                try
                {
                    await _dataStatisticsService.SetApplicationStatisticsPeriodAsync(
                        requestedPeriod, context, _disposeCancellation.Token);
                    if (_disposed || selection != SelectedApplicationReportingPeriod || !IsCurrentContext(context))
                        return;

                    ApplicationReportingPeriodStatus = $"Loading {selection.ToLowerInvariant()} application statistics…";
                    await RefreshAsync(waitForGate: true);
                    if (!_disposed && selection == SelectedApplicationReportingPeriod)
                        ApplicationReportingPeriodStatus = string.Empty;
                }
                finally
                {
                    _periodChangeInProgress = false;
                    if (!_disposed && selection == SelectedApplicationReportingPeriod &&
                        _routerReportedPeriodToken is { } confirmedPeriod && confirmedPeriod != requestedPeriod)
                        SynchronizeReportingPeriodSelection(confirmedPeriod);
                }
            }
            finally { _periodChangeGate.Release(); }
        }
        catch (OperationCanceledException) when (_disposeCancellation.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            if (!_disposed && selection == SelectedApplicationReportingPeriod)
            {
                ApplicationReportingPeriodStatus = OperationFailurePolicy.UserMessage(exception,
                    "Application reporting period change", "The router could not change the application reporting period. The previous period remains active.");
                if (_routerReportedPeriodToken is { } period)
                    SynchronizeReportingPeriodSelection(period);
            }
        }
    }

    public static bool ArePeriodsAligned(long? topAppsPeriodSeconds, string fullTablePeriod)
    {
        string? topPeriod = GetTopAppsPeriodToken(topAppsPeriodSeconds);
        return topPeriod is null || string.IsNullOrWhiteSpace(fullTablePeriod) ||
            string.Equals(topPeriod, fullTablePeriod, StringComparison.OrdinalIgnoreCase);
    }

    private static string FormatDpiLibrary(DataStatisticsStatus? status)
    {
        if (status is null || string.IsNullOrWhiteSpace(status.DpiLibraryVersion))
            return "Unavailable";

        string? updateTime = FormatDpiUpdateTime(status.DpiLibraryUpdateTime);
        return string.IsNullOrWhiteSpace(updateTime)
            ? status.DpiLibraryVersion
            : $"{status.DpiLibraryVersion} · updated {updateTime}";
    }

    private static string? FormatDpiUpdateTime(string value)
    {
        if (long.TryParse(value, out long unixSeconds))
        {
            try
            {
                return DateTimeOffset.FromUnixTimeSeconds(unixSeconds)
                    .LocalDateTime
                    .ToString("g");
            }
            catch (ArgumentOutOfRangeException)
            {
                return null;
            }
        }

        return DateTimeOffset.TryParse(value, out DateTimeOffset timestamp)
            ? timestamp.LocalDateTime.ToString("g")
            : null;
    }

    private string FormatApplicationTimeLabel(double unixSeconds)
    {
        return FormatApplicationAxisLabel(unixSeconds, _topAppsPeriodSeconds, _applicationAxisHasDateBoundary);
    }

    public static string FormatApplicationAxisLabel(double unixSeconds, long? periodSeconds, bool crossesMidnight)
    {
        if (!TryConvertChartTimestamp(unixSeconds, out DateTime localTime)) return string.Empty;
        return periodSeconds switch
        {
            604800 => localTime.ToString("dd MMM"),
            86400 when crossesMidnight => localTime.ToString("dd MMM HH:mm"),
            _ => localTime.ToString("HH:mm")
        };
    }

    private static string FormatTimeLabel(double unixSeconds) =>
        TryConvertChartTimestamp(unixSeconds, out DateTime localTime) ? localTime.ToString("HH:mm") : string.Empty;

    private static bool TryConvertChartTimestamp(double unixSeconds, out DateTime localTime)
    {
        try
        {
            // Application data uses Unix seconds; the session accumulator uses
            // DateTime ticks to retain the precision of its observed samples.
            localTime = unixSeconds > 10_000_000_000d
                ? new DateTime((long)unixSeconds, DateTimeKind.Utc).ToLocalTime()
                : DateTimeOffset.FromUnixTimeSeconds((long)unixSeconds).LocalDateTime;
            return true;
        }
        catch (ArgumentOutOfRangeException)
        {
            localTime = default;
            return false;
        }
    }

    private void NotifyPresentationChanged()
    {
        OnPropertyChanged(nameof(TrafficSeries));
        OnPropertyChanged(nameof(SessionTrafficSeries));
        OnPropertyChanged(nameof(ApplicationChartLegend));
        OnPropertyChanged(nameof(HasTopApps));
        OnPropertyChanged(nameof(HasApplicationTrafficVisuals));
        OnPropertyChanged(nameof(HasApplicationDistribution));
        OnPropertyChanged(nameof(HasMostActiveApplication));
        OnPropertyChanged(nameof(MostActiveApplicationName));
        OnPropertyChanged(nameof(MostActiveApplicationTraffic));
        OnPropertyChanged(nameof(HasNoTopApps));
        OnPropertyChanged(nameof(HasSessionTrafficHistory));
    }

    private bool FilterApplication(object item) => item is ApplicationTrafficRow application &&
        MatchesApplicationSearch(application, AllApplicationsSearchText) &&
        MatchesApplicationFilter(application, SelectedApplicationFilter);

    public static bool MatchesApplicationSearch(ApplicationTrafficRow application, string? searchText) =>
        string.IsNullOrWhiteSpace(searchText) ||
        application.Label.Contains(searchText, StringComparison.OrdinalIgnoreCase) ||
        application.ApplicationName.Contains(searchText, StringComparison.OrdinalIgnoreCase) ||
        application.DisplayName.Contains(searchText, StringComparison.OrdinalIgnoreCase);

    public static bool MatchesApplicationFilter(ApplicationTrafficRow application, string? filter) => filter switch
    {
        // Keep awaiting rows in a selected state filter long enough for their
        // virtualized row to request authoritative state. They leave the filter
        // as soon as that read establishes a different state or unavailable.
        "Allowed" => application.IsBlocked == false,
        "Blocked" => application.IsBlocked == true,
        "Unknown" => application.IsBlocked is null &&
            application.ProtectionStateAvailability == ApplicationProtectionStateAvailability.Unavailable,
        _ => true
    };

    public static ApplicationTrafficTableSummary SummarizeApplications(IEnumerable<ApplicationTrafficRow> applications)
    {
        ApplicationTrafficRow[] rows = applications.ToArray();
        return new ApplicationTrafficTableSummary(
            rows.Length,
            rows.Count(row => row.IsBlocked == false),
            rows.Count(row => row.IsBlocked == true),
            rows.Count(row => row.IsBlocked is null));
    }

    private void ApplicationRow_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_batchingProtectionPresentation)
            return;
        if (e.PropertyName is nameof(ApplicationTrafficRow.IsBlocked) or nameof(ApplicationTrafficRow.HasKnownProtectionState)
            or nameof(ApplicationTrafficRow.IsAllowed) or nameof(ApplicationTrafficRow.ProtectionStateDisplay))
        {
            RefreshApplicationViewForProtectionChanges();
            NotifyFullTablePresentationChanged();
        }
    }

    public async Task ChangeApplicationProtectionAsync(ApplicationTrafficRow row)
    {
        if (_disposed || row.IsBlocked is not bool currentBlocked || row.IsProtectionPending)
            return;

        DataStatisticsContextStamp? context = _currentCapabilityFact?.Context;
        if (context is null || !IsCurrentContext(context))
            return;
        row.IsProtectionPending = true;
        row.ProtectionMessage = string.Empty;
        try
        {
            ApplicationProtectionMutationResult result = await _dataStatisticsService.SetApplicationContentProtectionAsync(
                row.ApplicationId, row.ApplicationName, !currentBlocked, currentBlocked,
                _disposeCancellation.Token, context);
            if (!IsCurrentContext(context))
            {
                row.ProtectionMessage = "The active router changed; refresh to see current policy.";
                return;
            }

            switch (result.Availability)
            {
                case ApplicationProtectionMutationAvailability.Succeeded when result.VerifiedDetail?.IsBlocked is bool verified:
                    row.IsBlocked = verified;
                    row.ProtectionMessage = verified ? "Blocked state verified." : "Allowed state verified.";
                    break;
                case ApplicationProtectionMutationAvailability.StateChanged:
                    row.ProtectionMessage = "The router's policy changed. Refresh application data before trying again.";
                    break;
                case ApplicationProtectionMutationAvailability.ContextChanged:
                    row.ProtectionMessage = "The active router changed; refresh to see current policy.";
                    break;
                case ApplicationProtectionMutationAvailability.VerificationFailed:
                    row.ProtectionMessage = "The router did not confirm the requested state.";
                    break;
                case ApplicationProtectionMutationAvailability.Unsupported:
                    row.ProtectionMessage = "Application controls are unsupported by this router.";
                    break;
                case ApplicationProtectionMutationAvailability.Busy:
                    row.ProtectionMessage = "Another change for this application is in progress.";
                    break;
                default:
                    row.ProtectionMessage = "Unable to change this application policy.";
                    break;
            }
        }
        catch (OperationCanceledException) when (_disposeCancellation.IsCancellationRequested)
        {
        }
        finally
        {
            row.IsProtectionPending = false;
            NotifyFullTablePresentationChanged();
        }
    }

    private bool IsCurrentContext(DataStatisticsContextStamp context)
    {
        try
        {
            return _activeRouter.Version == context.Version &&
                string.Equals(_activeRouter.CurrentProfileId, context.RouterProfileId, StringComparison.Ordinal);
        }
        catch { return false; }
    }

    private void NotifyFullTablePresentationChanged()
    {
        OnPropertyChanged(nameof(HasAllApplications));
        OnPropertyChanged(nameof(HasNoAllApplications));
        OnPropertyChanged(nameof(HasAggregate));
        OnPropertyChanged(nameof(AggregateTotalTraffic));
        OnPropertyChanged(nameof(AggregateDownload));
        OnPropertyChanged(nameof(AggregateUpload));
        OnPropertyChanged(nameof(ApplicationCountDisplay));
        OnPropertyChanged(nameof(DetectedApplicationsDisplay));
        OnPropertyChanged(nameof(AllowedApplicationsDisplay));
        OnPropertyChanged(nameof(BlockedApplicationsDisplay));
        OnPropertyChanged(nameof(UnknownApplicationsDisplay));
        OnPropertyChanged(nameof(ApplicationAccessSummary));
        OnPropertyChanged(nameof(HasFullTablePeriodWarning));
        OnPropertyChanged(nameof(HasApplicationSearch));
        OnPropertyChanged(nameof(AllApplicationsEmptyText));
        OnPropertyChanged(nameof(ApplicationChartLegend));
        OnPropertyChanged(nameof(HasApplicationTrafficVisuals));
        OnPropertyChanged(nameof(HasApplicationDistribution));
        OnPropertyChanged(nameof(HasMostActiveApplication));
        OnPropertyChanged(nameof(MostActiveApplicationName));
        OnPropertyChanged(nameof(MostActiveApplicationTraffic));
    }

    private void NotifyDetailPresentationChanged()
    {
        OnPropertyChanged(nameof(DetailTrafficSeries));
        OnPropertyChanged(nameof(HasDetail));
        OnPropertyChanged(nameof(HasDetailArea));
        OnPropertyChanged(nameof(HasDetailDevices));
        OnPropertyChanged(nameof(HasNoDetailDevices));
        OnPropertyChanged(nameof(DetailPeriod));
        OnPropertyChanged(nameof(DetailDownload));
        OnPropertyChanged(nameof(DetailUpload));
        OnPropertyChanged(nameof(DetailTotal));
        OnPropertyChanged(nameof(DetailBlockState));
        OnPropertyChanged(nameof(HasDetailPeriodWarning));
    }

    partial void OnIsLoadingChanged(bool value)
    {
        OnPropertyChanged(nameof(HasNoTopApps));
        OnPropertyChanged(nameof(HasNoAllApplications));
        OnPropertyChanged(nameof(CanChangeApplicationReportingPeriod));
    }

    partial void OnAllApplicationsSearchTextChanged(string value)
    {
        AllApplicationsView.Refresh();
        NotifyFullTablePresentationChanged();
    }

    partial void OnSelectedApplicationFilterChanged(string value)
    {
        AllApplicationsView.Refresh();
        OnPropertyChanged(nameof(IsAllApplicationFilterSelected));
        OnPropertyChanged(nameof(IsAllowedApplicationFilterSelected));
        OnPropertyChanged(nameof(IsBlockedApplicationFilterSelected));
        OnPropertyChanged(nameof(IsUnknownApplicationFilterSelected));
        NotifyFullTablePresentationChanged();
    }

    partial void OnAggregateChanged(ApplicationTrafficRow? value)
    {
        NotifyFullTablePresentationChanged();
    }

    partial void OnStatusChanged(RouterPilotStatus value)
    {
        OnPropertyChanged(nameof(HasApplicationTrafficCard));
        OnPropertyChanged(nameof(CanChangeApplicationReportingPeriod));
    }

    partial void OnSelectedDetailChanged(ApplicationTrafficDetail? value) => NotifyDetailPresentationChanged();

    partial void OnIsLoadingApplicationAccessStatesChanged(bool value) => OnPropertyChanged(nameof(ApplicationAccessStateActionText));

    partial void OnIsDetailLoadingChanged(bool value) => NotifyDetailPresentationChanged();

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        if (_routerProfiles is not null)
            _routerProfiles.ActiveProfileChanged -= ActiveRouterProfileChanged;
        if (_passLockService is not null)
            _passLockService.Locked -= PassLockService_Locked;
        ThemeService.ThemeChanged -= ThemeService_ThemeChanged;
        CancelBackgroundPreload();
        CancelApplicationAccessStateLoad();
        _dataStatisticsService.ApplicationProtectionStateChanged -= ApplicationProtectionStateChanged;
        _disposeCancellation.Cancel();
        // In-flight async continuations may still be unwinding after the WPF
        // window closes. Keep this app-lifetime source alive so they can observe
        // cancellation without racing a disposed CancellationTokenSource.
    }
}

public sealed record ApplicationTrafficTableSummary(int Detected, int Allowed, int Blocked, int Unknown);

/// <summary>
/// A deterministic presentation projection of the authoritative full
/// application-traffic table for the current router period.
/// </summary>
public sealed class ApplicationTrafficDistributionItem
{
    public ApplicationTrafficDistributionItem(string applicationId, string name, long totalBytes, long distributionTotalBytes, string colorHex)
    {
        ApplicationId = applicationId;
        Name = string.IsNullOrWhiteSpace(name) ? "Unlabelled application" : name;
        TotalBytes = Math.Max(0, totalBytes);
        ColorHex = colorHex;
        ColorBrush = (Brush)new BrushConverter().ConvertFromString(colorHex)!;
        if (ColorBrush.CanFreeze) ColorBrush.Freeze();
        SharePercent = distributionTotalBytes > 0
            ? Math.Clamp((double)TotalBytes / distributionTotalBytes * 100d, 0d, 100d)
            : 0d;
    }

    public string ApplicationId { get; }
    public string Name { get; }
    public string ColorHex { get; }
    public Brush ColorBrush { get; }
    public long TotalBytes { get; }
    public double SharePercent { get; }
    public string TotalDisplay => DataStatisticsViewModel.FormatBytes(TotalBytes);
    public string ShareDisplay => $"{SharePercent:0.#}%";
}

public sealed class ApplicationChartLegendItem : ObservableObject
{
    private readonly ISeries _series;
    private readonly ISeries? _hoverSeries;

    public ApplicationChartLegendItem(ISeries series, string name, string colorHex, ISeries? hoverSeries = null)
    {
        _series = series;
        _hoverSeries = hoverSeries;
        Name = name;
        ColorHex = colorHex;
        ColorBrush = (Brush)new BrushConverter().ConvertFromString(colorHex)!;
        if (ColorBrush.CanFreeze) ColorBrush.Freeze();
    }

    public string Name { get; }
    public string ColorHex { get; }
    public Brush ColorBrush { get; }
    public bool IsVisible
    {
        get => _series.IsVisible;
        set
        {
            if (_series.IsVisible == value) return;
            _series.IsVisible = value;
            if (_hoverSeries is not null) _hoverSeries.IsVisible = value;
            OnPropertyChanged();
        }
    }
}
