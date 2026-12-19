using System;
using System.ComponentModel;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiveChartsCore;
using LiveChartsCore.Kernel;
using LiveChartsCore.Measure;
using LiveChartsCore.SkiaSharpView;
using RouterPilot.Models;
using RouterPilot.Services;
using RouterPilot.Presentation;

namespace RouterPilot.ViewModels;

public sealed partial class DataStatisticsViewModel : ObservableObject, IDisposable
{
    private const int ChartApplicationLimit = 5;
    private const int DistributionApplicationLimit = 5;
    private const int RecentTrafficSampleLimit = 5;
    private static readonly TimeSpan HistorySampleInterval = TimeSpan.FromSeconds(10);
    private readonly DataStatisticsService _dataStatisticsService;
    private readonly ClientInventoryState _clientInventory;
    private readonly ClientProfileService _clientProfiles;
    private readonly IActiveRouterContext _activeRouter;
    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    private readonly SemaphoreSlim _detailGate = new(1, 1);
    private readonly CancellationTokenSource _disposeCancellation = new();
    private bool _loaded;
    private DataStatisticsCapabilityReadFact? _currentCapabilityFact;
    private bool _fullTableLoaded;
    private long? _topAppsPeriodSeconds;
    private bool _disposed;
    private readonly TrafficSessionAccumulator _trafficSession = new();
    private readonly ObservableCollection<TrafficSessionSample> _sessionTrafficPoints = new();
    private DateTime? _lastHistorySampleUtc;

    [ObservableProperty] private bool isLoading;
    [ObservableProperty] private string statusTitle = "Data Statistics";
    [ObservableProperty] private string statusDetail = "Open this section to read the router's current application traffic statistics.";
    [ObservableProperty] private RouterPilotStatus status = RouterPilotStatus.Pending;
    [ObservableProperty] private string currentPeriod = "Current period unavailable";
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

    public ObservableCollection<ApplicationTrafficStat> TopApps { get; } = new();
    public ObservableCollection<ApplicationTrafficRow> AllApplications { get; } = new();
    public IReadOnlyList<string> ApplicationFilters { get; } = ["All", "Allowed", "Blocked", "Unknown"];
    public bool IsAllApplicationFilterSelected => SelectedApplicationFilter == "All";
    public bool IsAllowedApplicationFilterSelected => SelectedApplicationFilter == "Allowed";
    public bool IsBlockedApplicationFilterSelected => SelectedApplicationFilter == "Blocked";
    public bool IsUnknownApplicationFilterSelected => SelectedApplicationFilter == "Unknown";
    public ObservableCollection<ApplicationTrafficDistributionItem> ApplicationDistribution { get; } = new();
    public ICollectionView AllApplicationsView { get; }
    public ObservableCollection<ApplicationDeviceTraffic> DetailDevices { get; } = new();
    public ICollectionView DetailDevicesView { get; }
    public ISeries[] TrafficSeries { get; private set; } = [];
    public ISeries[] SessionTrafficSeries { get; }
    public ISeries[] ApplicationDistributionSeries { get; private set; } = [];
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
    public bool HasApplicationSearch => _fullTableLoaded;
    public string AggregateTotalTraffic => Aggregate is null ? "Unavailable" : FormatBytes(Aggregate.TotalBytes);
    public string AggregateDownload => Aggregate is null ? "Unavailable" : FormatBytes(Aggregate.DownloadBytes);
    public string AggregateUpload => Aggregate is null ? "Unavailable" : FormatBytes(Aggregate.UploadBytes);
    public string ApplicationCountDisplay => AllApplications.Count.ToString("N0");
    public string DetectedApplicationsDisplay => SummarizeApplications(AllApplications).Detected.ToString("N0");
    public string AllowedApplicationsDisplay => SummarizeApplications(AllApplications).Allowed.ToString("N0");
    public string BlockedApplicationsDisplay => SummarizeApplications(AllApplications).Blocked.ToString("N0");
    public string UnknownApplicationsDisplay => SummarizeApplications(AllApplications).Unknown.ToString("N0");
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
        ClientProfileService clientProfiles, IActiveRouterContext activeRouter)
    {
        _dataStatisticsService = dataStatisticsService;
        _clientInventory = clientInventory;
        _clientProfiles = clientProfiles;
        _activeRouter = activeRouter;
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
                Labeler = FormatTimeLabel,
                MinStep = TimeSpan.FromMinutes(1).TotalSeconds
            }
        ];
        TrafficYAxes =
        [
            new Axis
            {
                Name = "Traffic per bucket",
                MinLimit = 0,
                Labeler = value => FormatBytes((long)Math.Max(0, value))
            }
        ];
        SessionTrafficXAxes =
        [
            new Axis
            {
                Name = "Observed time",
                Labeler = FormatTimeLabel,
                MinStep = TimeSpan.FromMinutes(1).Ticks
            }
        ];
        SessionTrafficYAxes =
        [
            new Axis
            {
                Name = "Rate",
                MinLimit = 0,
                Labeler = value => FormatRate((long)Math.Max(0, value))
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
    }

    public Task EnsureLoadedAsync() => _loaded ? Task.CompletedTask : RefreshAsync();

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
        _trafficSession.Reset();
        _sessionTrafficPoints.Clear();
        _lastHistorySampleUtc = null;
        UpdateTrafficPresentation(null);
        _loaded = false;
        SetCurrentCapabilityFact(null);
        TopApps.Clear();
        TrafficSeries = [];
        _sessionTrafficPoints.Clear();
        ApplicationDistribution.Clear();
        ApplicationDistributionSeries = [];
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

    private async Task RefreshAsync()
    {
        if (_disposed || !await _refreshGate.WaitAsync(0))
            return;

        try
        {
            string routerProfileId = _activeRouter.CurrentProfileId;
            long routerSession = _activeRouter.Version;
            IsLoading = true;
            RefreshCommand.NotifyCanExecuteChanged();
            DataStatisticsReadResult readResult = await _dataStatisticsService
                .ReadAsync(_disposeCancellation.Token);
            DataStatisticsCapabilityReadFact? capabilityFact = readResult.CapabilityFact;
            if (_activeRouter.Version != routerSession ||
                !string.Equals(_activeRouter.CurrentProfileId, routerProfileId, StringComparison.Ordinal) ||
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
                await RefreshFullTableAsync(capabilityFact.Snapshot?.PeriodSeconds);
                if (SelectedDetail is not null)
                    await OpenApplicationDetailAsync(SelectedDetail.ApplicationId, SelectedDetail.ApplicationName);
            }
        }
        catch (OperationCanceledException) when (_disposeCancellation.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            TopApps.Clear();
            TrafficSeries = [];
            _sessionTrafficPoints.Clear();
            ApplicationDistribution.Clear();
            ApplicationDistributionSeries = [];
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
        ApplicationDistribution.Clear();
        ApplicationDistributionSeries = [];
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
                foreach (ApplicationTrafficStat app in snapshot.TopApps)
                {
                    TopApps.Add(app);
                    if (app.IsBlocked is bool appBlocked)
                        _dataStatisticsService.CacheObservedApplicationProtectionState(
                            capabilityFact.Context.RouterProfileId, capabilityFact.Context.Version,
                            app.ApplicationId, app.ApplicationName, appBlocked);
                }
                TrafficSeries = BuildTrafficSeries(snapshot.TopApps);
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

    private async Task RefreshFullTableAsync(long? topAppsPeriodSeconds)
    {
        DataStatisticsContextStamp? context = _currentCapabilityFact?.Context;
        if (context is null || !IsCurrentContext(context))
            return;
        try
        {
            FullApplicationStatisticsReadResult result = await _dataStatisticsService
                .ReadFullApplicationsAsync(_disposeCancellation.Token);
            if (!IsCurrentContext(context))
                return;
            _fullTableLoaded = true;
            ApplyFullTable(result, topAppsPeriodSeconds);
        }
        catch (OperationCanceledException) when (_disposeCancellation.IsCancellationRequested)
        {
        }
        catch
        {
            _fullTableLoaded = true;
            FullTableError = "All application statistics are temporarily unavailable.";
            NotifyFullTablePresentationChanged();
        }
    }

    private void ApplyFullTable(FullApplicationStatisticsReadResult result, long? topAppsPeriodSeconds)
    {
        AllApplications.Clear();
        Aggregate = null;
        FullTableError = string.Empty;
        FullTablePeriodWarning = string.Empty;

        if (result.Availability == FullApplicationStatisticsAvailability.Unsupported)
        {
            FullTableError = "All application statistics are not available on this router.";
            NotifyFullTablePresentationChanged();
            return;
        }

        if (result.Availability != FullApplicationStatisticsAvailability.Available || result.Snapshot is null)
        {
            FullTableError = "All application statistics are temporarily unavailable.";
            NotifyFullTablePresentationChanged();
            return;
        }

        FullApplicationStatisticsSnapshot snapshot = result.Snapshot;
        Aggregate = snapshot.Aggregate;
        FullTablePeriod = FormatFullTablePeriod(snapshot.Period);
        foreach (ApplicationTrafficRow app in snapshot.Applications)
        {
            app.PropertyChanged += ApplicationRow_PropertyChanged;
            AllApplications.Add(app);
            if (app.IsBlocked is bool appBlocked)
            {
                DataStatisticsContextStamp? context = _currentCapabilityFact?.Context;
                if (context is not null)
                _dataStatisticsService.CacheObservedApplicationProtectionState(
                    context.RouterProfileId, context.Version, app.ApplicationId, app.ApplicationName, appBlocked);
            }
        }

        BuildApplicationDistribution(snapshot.Applications);

        if (!ArePeriodsAligned(topAppsPeriodSeconds, snapshot.Period))
        {
            FullTablePeriodWarning = "Application table period differs from Top Apps period.";
        }

        AllApplicationsView.Refresh();
        NotifyFullTablePresentationChanged();
    }

    private void ClearFullTable()
    {
        _fullTableLoaded = false;
        AllApplications.Clear();
        ApplicationDistribution.Clear();
        ApplicationDistributionSeries = [];
        Aggregate = null;
        FullTablePeriod = "Current period unavailable";
        FullTableError = string.Empty;
        FullTablePeriodWarning = string.Empty;
        NotifyFullTablePresentationChanged();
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

    public async Task EnsureApplicationProtectionStateAsync(ApplicationTrafficRow? tableRow,
        ApplicationTrafficStat? activityRow)
    {
        string applicationId = tableRow?.ApplicationId ?? activityRow?.ApplicationId ?? string.Empty;
        string applicationName = tableRow?.ApplicationName ?? activityRow?.ApplicationName ?? string.Empty;
        if (_disposed || string.IsNullOrWhiteSpace(applicationId) || string.IsNullOrWhiteSpace(applicationName))
            return;

        if (tableRow?.ProtectionStateAvailability == ApplicationProtectionStateAvailability.Loading ||
            activityRow?.ProtectionStateAvailability == ApplicationProtectionStateAvailability.Loading)
            return;

        ApplicationTrafficRow[] matchingTableRows = AllApplications.Where(row =>
            row.ApplicationId == applicationId && row.ApplicationName == applicationName).ToArray();
        ApplicationTrafficStat[] matchingActivityRows = TopApps.Where(row =>
            row.ApplicationId == applicationId && row.ApplicationName == applicationName).ToArray();
        foreach (ApplicationTrafficRow row in matchingTableRows)
            if (!row.IsBlocked.HasValue && row.ProtectionStateAvailability == ApplicationProtectionStateAvailability.Awaiting)
                row.ProtectionStateAvailability = ApplicationProtectionStateAvailability.Loading;
        foreach (ApplicationTrafficStat row in matchingActivityRows)
            if (!row.IsBlocked.HasValue && row.ProtectionStateAvailability == ApplicationProtectionStateAvailability.Awaiting)
                row.ProtectionStateAvailability = ApplicationProtectionStateAvailability.Loading;

        DataStatisticsContextStamp? rowContext = _currentCapabilityFact?.Context;
        if (rowContext is null || !IsCurrentContext(rowContext))
        {
            ApplyProtectionStateToRows(applicationId, applicationName, null, ApplicationProtectionStateAvailability.Awaiting);
            return;
        }
        ApplicationProtectionStateReadResult result;
        try
        {
            result = await _dataStatisticsService.ReadApplicationProtectionStateAsync(
                applicationId, applicationName, _disposeCancellation.Token, rowContext);
        }
        catch (OperationCanceledException) when (_disposeCancellation.IsCancellationRequested)
        {
            return;
        }

        if (!IsCurrentContext(rowContext))
            return;
        ApplyProtectionStateToRows(applicationId, applicationName, result.IsBlocked, result.Availability);
    }

    private void ApplicationProtectionStateChanged(object? sender, ApplicationProtectionStateChangedEventArgs e)
    {
        void Apply()
        {
            if (!_disposed && IsCurrentContext(new DataStatisticsContextStamp(e.RouterProfileId, e.RouterContextVersion)))
                ApplyProtectionStateToRows(e.ApplicationId, e.ApplicationName, e.IsBlocked, e.Availability);
        }

        if (Application.Current?.Dispatcher is { } dispatcher && !dispatcher.CheckAccess())
            _ = dispatcher.BeginInvoke((Action)Apply);
        else
            Apply();
    }

    private void ApplyProtectionStateToRows(string applicationId, string applicationName, bool? isBlocked,
        ApplicationProtectionStateAvailability availability)
    {
        foreach (ApplicationTrafficRow row in AllApplications.Where(row =>
                     row.ApplicationId == applicationId && row.ApplicationName == applicationName))
        {
            row.IsBlocked = isBlocked;
            row.ProtectionStateAvailability = availability;
        }
        foreach (ApplicationTrafficStat row in TopApps.Where(row =>
                     row.ApplicationId == applicationId && row.ApplicationName == applicationName))
        {
            row.IsBlocked = isBlocked;
            row.ProtectionStateAvailability = availability;
        }
        if (SelectedDetail is { } detail && detail.ApplicationId == applicationId && detail.ApplicationName == applicationName)
        {
            detail.IsBlocked = isBlocked;
            OnPropertyChanged(nameof(DetailBlockState));
        }
        AllApplicationsView.Refresh();
        NotifyFullTablePresentationChanged();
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

    private static ISeries[] BuildTrafficSeries(IReadOnlyList<ApplicationTrafficStat> apps) => apps
        .Take(ChartApplicationLimit)
        .Where(app => app.TimeSeries.Count > 0)
        .Select(app => (ISeries)new LineSeries<ApplicationTrafficPoint>
        {
            Name = DisplayName(app),
            Values = app.TimeSeries.Where(point => point.StartTimeUtc.HasValue).ToArray(),
            Mapping = (point, _) => new Coordinate(
                point.StartTimeUtc!.Value.ToUnixTimeSeconds(),
                point.TotalBytes),
            GeometrySize = 0,
            LineSmoothness = 0.25,
            XToolTipLabelFormatter = point => point.Model is ApplicationTrafficPoint model && model.StartTimeUtc is { } time
                ? $"Time: {time.LocalDateTime:t}"
                : "Time: -",
            YToolTipLabelFormatter = point => point.Model is ApplicationTrafficPoint model
                ? $"Traffic: {FormatBytes(model.TotalBytes)}"
                : "Traffic: 0 B"
        })
        .ToArray();

    // This is deliberately an in-process observation chart. Each point is a
    // real accepted counter delta; no gaps are filled and it is reset whenever
    // the counter source changes or the user resets the session.
    private void BuildApplicationDistribution(IReadOnlyList<ApplicationTrafficRow> applications)
    {
        ApplicationDistribution.Clear();
        ApplicationDistributionSeries = [];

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
            ApplicationDistribution.Add(new ApplicationTrafficDistributionItem(
                application.DisplayName,
                application.TotalBytes,
                totalBytes));

        long otherBytes = ranked.Skip(DistributionApplicationLimit).Aggregate(0L, (total, application) =>
            application.TotalBytes > long.MaxValue - total ? long.MaxValue : total + application.TotalBytes);
        if (otherBytes > 0)
            ApplicationDistribution.Add(new ApplicationTrafficDistributionItem("Other applications", otherBytes, totalBytes));

        ApplicationDistributionSeries = ApplicationDistribution
            .Select(item => (ISeries)new PieSeries<double>
            {
                Name = item.Name,
                Values = [item.TotalBytes],
                InnerRadius = 62,
                // TotalBytes remains the numeric chart value.  Only the
                // presentation layer is formatted so slice geometry and
                // percentages retain the router's exact byte counters.
                ToolTipLabelFormatter = _ => $"{item.Name}: {item.TotalDisplay} ({item.ShareDisplay})",
                // The adjacent ranked list is the responsive visible label
                // surface; suppressing labels inside the compact donut avoids
                // collisions while the tooltip remains fully formatted.
                DataLabelsSize = 0
            })
            .ToArray();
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
        _ => null
    };

    private static string PeriodToken(long? seconds) => seconds switch
    {
        3600 => "hour",
        86400 => "day",
        _ => string.Empty
    };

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

    private static string FormatTimeLabel(double unixSeconds)
    {
        try
        {
            // Application data uses Unix seconds; the session accumulator uses
            // DateTime ticks to retain the precision of its observed samples.
            DateTime localTime = unixSeconds > 10_000_000_000d
                ? new DateTime((long)unixSeconds, DateTimeKind.Utc).ToLocalTime()
                : DateTimeOffset.FromUnixTimeSeconds((long)unixSeconds).LocalDateTime;
            return localTime.ToString("t");
        }
        catch (ArgumentOutOfRangeException)
        {
            return string.Empty;
        }
    }

    private void NotifyPresentationChanged()
    {
        OnPropertyChanged(nameof(TrafficSeries));
        OnPropertyChanged(nameof(SessionTrafficSeries));
        OnPropertyChanged(nameof(ApplicationDistributionSeries));
        OnPropertyChanged(nameof(HasTopApps));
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
        "Allowed" => application.IsBlocked == false ||
            (application.IsBlocked is null && application.ProtectionStateAvailability is
                ApplicationProtectionStateAvailability.Awaiting or ApplicationProtectionStateAvailability.Loading),
        "Blocked" => application.IsBlocked == true ||
            (application.IsBlocked is null && application.ProtectionStateAvailability is
                ApplicationProtectionStateAvailability.Awaiting or ApplicationProtectionStateAvailability.Loading),
        "Unknown" => application.IsBlocked is null,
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
        if (e.PropertyName is nameof(ApplicationTrafficRow.IsBlocked) or nameof(ApplicationTrafficRow.HasKnownProtectionState)
            or nameof(ApplicationTrafficRow.IsAllowed) or nameof(ApplicationTrafficRow.ProtectionStateDisplay))
        {
            AllApplicationsView.Refresh();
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
        OnPropertyChanged(nameof(HasFullTablePeriodWarning));
        OnPropertyChanged(nameof(HasApplicationSearch));
        OnPropertyChanged(nameof(AllApplicationsEmptyText));
        OnPropertyChanged(nameof(ApplicationDistributionSeries));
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

    partial void OnSelectedDetailChanged(ApplicationTrafficDetail? value) => NotifyDetailPresentationChanged();

    partial void OnIsDetailLoadingChanged(bool value) => NotifyDetailPresentationChanged();

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _dataStatisticsService.ApplicationProtectionStateChanged -= ApplicationProtectionStateChanged;
        _disposeCancellation.Cancel();
        _disposeCancellation.Dispose();
        _refreshGate.Dispose();
        _detailGate.Dispose();
    }
}

public sealed record ApplicationTrafficTableSummary(int Detected, int Allowed, int Blocked, int Unknown);

/// <summary>
/// A deterministic presentation projection of the authoritative full
/// application-traffic table for the current router period.
/// </summary>
public sealed class ApplicationTrafficDistributionItem
{
    public ApplicationTrafficDistributionItem(string name, long totalBytes, long distributionTotalBytes)
    {
        Name = string.IsNullOrWhiteSpace(name) ? "Unlabelled application" : name;
        TotalBytes = Math.Max(0, totalBytes);
        SharePercent = distributionTotalBytes > 0
            ? Math.Clamp((double)TotalBytes / distributionTotalBytes * 100d, 0d, 100d)
            : 0d;
    }

    public string Name { get; }
    public long TotalBytes { get; }
    public double SharePercent { get; }
    public string TotalDisplay => DataStatisticsViewModel.FormatBytes(TotalBytes);
    public string ShareDisplay => $"{SharePercent:0.#}%";
}
