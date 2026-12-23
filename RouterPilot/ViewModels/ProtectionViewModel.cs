using System;
using System.Diagnostics;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.Net;
using System.Windows.Data;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using RouterPilot.Models;
using RouterPilot.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace RouterPilot.ViewModels
{
    public sealed class ProtectionViewModel : ObservableObject, IDisposable, IAsyncDisposable
    {
        private readonly IRouterManagerProvider _routerManagerProvider;
        private readonly IActiveRouterContext _activeRouter;
        private readonly AdGuardProtectionNotificationTracker _protectionNotificationTracker;
        private readonly BlockedServiceMutationService _blockedServiceMutations;
        private readonly AdGuardServiceScheduleService _scheduleService;
        private readonly IAdGuardServiceCatalogueProvider _serviceCatalogue;
        private readonly AdGuardMaintenanceStateService _adGuardMaintenanceStateService;
        private readonly AdGuardAvailabilityService _adGuardAvailabilityService;
        private readonly NotificationService _notificationService;
        private readonly IClientDisplayNameService _displayNames;
        private readonly ClientInventoryState _clientInventory;
        private readonly ProtectionStateLoader _stateLoader;
        private readonly AdGuardRefreshEpoch _refreshEpoch = new();
        private readonly SemaphoreSlim _ruleMutationGate = new(1, 1);
        private readonly SemaphoreSlim _policyCheckGate = new(3, 3);
        private readonly HashSet<string> _policyChecksInFlight = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, (DomainPolicyState State, string Reason, DateTimeOffset Expires)> _policyCache = new(StringComparer.OrdinalIgnoreCase);
        private readonly DispatcherTimer _timer;
        private readonly SemaphoreSlim _protectionStateGate = new(1, 1);
        private readonly CancellationTokenSource _disposalCancellation = new();
        private readonly object _disposeLock = new();
        private Task? _disposeTask;
        private bool _disposed;
        private string _queryLogProfileId = string.Empty;
        private long _queryLogContextVersion = -1;
        private bool _isBusy;
        private bool _isDomainPolicyMutationPending;
        private bool _isAdGuardAvailable = true;
        private bool _isInitialising;
        private bool _batchingBlockedServiceUpdates;
        private RouterPilotStatus _protectionStatus = RouterPilotStatus.Pending;
        private string _statusText = RouterPilotStatusPresentation.Pending;
        private string _statusDetail = "Reading AdGuard Home settings.";
        private string _remaining = "";
        private string _message = "";
        private string _blockedServicesStatus = "Loading available services...";
        private string _blockedServicesSearch = "";
        private bool _showBlockedOnly;
        private string _selectedBlockedServiceCategory = "All categories";
        private string _profileName = "Custom";
        private bool _filteringEnabled;
        private bool _safeBrowsingEnabled;
        private bool _safeSearchEnabled;
        private bool _parentalEnabled;
        private bool _queryLogEnabled;
        private string _newRuleDomain = "";
        private string _newRewriteDomain = "";
        private string _newRewriteAnswer = "";
        private CustomFilteringRule? _selectedRule;
        private DnsRewriteRule? _selectedRewrite;
        private AdGuardProtectionOptions _options = new();
        private AdGuardBlockedServicesConfig _blockedConfig = new();
        private int _statisticsRefreshTick;
        private string _totalQueriesText = "—";
        private string _blockedQueriesText = "—";
        private string _blockPercentageText = "—";
        private string _topBlockedDomain = "No blocked domains yet";
        private bool _hasTopBlockedDomain;
        private string _queryLogSearch = "";
        private string _queryLogDomainFilter = "";
        private string _selectedQueryLogClientIdentity = "";
        private bool _isUpdatingQueryLogClientOptions;
        private long _queryLogRequestVersion;
        private string _queryLogResultFilter = "All results";
        private QueryLogEntry? _queryDetailsEntry;
        private bool _isQueryDetailsOpen;
        private string _queryLogStatus = "Loading recent DNS activity...";
        private string _filterRulesSearch = "";
        private string _filterRulesType = "All";
        private bool _hasFilteringRulesData;
        private bool _blocklistsLoaded;
        private bool _blocklistsLoading;
        private CancellationTokenSource? _activationCancellation;
        private CancellationTokenSource? _refreshActivation;
        private string _blocklistsStatus = "Open Blocklists to load AdGuard Home subscriptions.";
        private string _blocklistSearch = "";

        public ProtectionViewModel(
            IRouterManagerProvider routerManagerProvider,
            IActiveRouterContext activeRouter,
            AdGuardProtectionNotificationTracker protectionNotificationTracker,
            BlockedServiceMutationService blockedServiceMutations,
            AdGuardServiceScheduleService scheduleService,
            IAdGuardServiceCatalogueProvider serviceCatalogue,
            AdGuardServiceScheduleViewModel schedules,
            AdGuardMaintenanceStateService adGuardMaintenanceStateService,
            AdGuardAvailabilityService adGuardAvailabilityService,
            NotificationService notificationService,
            IClientDisplayNameService displayNames,
            ClientInventoryState clientInventory)
        {
            ThemeService.ThemeChanged += ThemeChanged;
            _routerManagerProvider = routerManagerProvider;
            _activeRouter = activeRouter;
            _protectionNotificationTracker = protectionNotificationTracker;
            _blockedServiceMutations = blockedServiceMutations;
            _scheduleService = scheduleService;
            _serviceCatalogue = serviceCatalogue;
            _adGuardMaintenanceStateService = adGuardMaintenanceStateService;
            _adGuardAvailabilityService = adGuardAvailabilityService;
            _adGuardAvailabilityService.PropertyChanged += AdGuardAvailabilityService_PropertyChanged;
            _notificationService = notificationService;
            _displayNames = displayNames;
            _clientInventory = clientInventory;
            _stateLoader = new ProtectionStateLoader(routerManagerProvider, serviceCatalogue);
            _adGuardMaintenanceStateService.PropertyChanged += (_, _) =>
            {
                OnPropertyChanged(nameof(ControlsEnabled));
                OnPropertyChanged(nameof(AdGuardConnectionDisplay));
                NotifyCommands();
            };
            Schedules = schedules;
            _scheduleService.BlockedServicesChanged += ScheduleService_BlockedServicesChanged;
            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            _timer.Tick += async (_, _) => await RefreshTimedDataAsync();
            _displayNames.Changed += DisplayNames_Changed;

            RefreshAllCommand = new AsyncRelayCommand(
                () => RefreshAllAsync(refreshTransport: true),
                () => !IsBusy);
            EnableProtectionCommand = new AsyncRelayCommand(() => RunStatusActionAsync("Enabling protection...", "Protection enabled.", r => r.EnableProtectionAsync(), processNotification: true), () => ControlsEnabled);
            DisableProtectionCommand = new AsyncRelayCommand(DisableProtectionAsync, () => ControlsEnabled);
            ResumeProtectionCommand = new AsyncRelayCommand(() => RunStatusActionAsync("Resuming protection...", "Protection resumed.", r => r.ResumeProtectionAsync()), () => ControlsEnabled && IsProtectionPaused);
            Pause30Command = new AsyncRelayCommand(() => PauseAsync(TimeSpan.FromMinutes(30)), () => !IsBusy);
            Pause1HourCommand = new AsyncRelayCommand(() => PauseAsync(TimeSpan.FromHours(1)), () => !IsBusy);
            Pause4HoursCommand = new AsyncRelayCommand(() => PauseAsync(TimeSpan.FromHours(4)), () => !IsBusy);
            PauseUntilTomorrowCommand = new AsyncRelayCommand(PauseUntilTomorrowAsync, () => !IsBusy);
            PauseSelectedCommand = new AsyncRelayCommand(PauseSelectedAsync, () => ControlsEnabled);
            ApplyStandardProfileCommand = new AsyncRelayCommand(() => ApplyProfileAsync("Standard", true, true, false, false, true), () => ControlsEnabled);
            ApplyFamilyProfileCommand = new AsyncRelayCommand(() => ApplyProfileAsync("Family", true, true, true, true, true), () => ControlsEnabled);
            ApplyPrivacyProfileCommand = new AsyncRelayCommand(() => ApplyProfileAsync("Privacy", true, true, false, true, false), () => ControlsEnabled);
            SaveBlockedServicesCommand = new AsyncRelayCommand(SaveBlockedServicesAsync, () => ControlsEnabled && HasPendingBlockedServiceChanges);
            SelectAllServicesCommand = new RelayCommand(() => SetAllBlockedServices(true), () => ControlsEnabled);
            ClearAllServicesCommand = new RelayCommand(() => SetAllBlockedServices(false), () => ControlsEnabled);
            BlockedServiceCategories.Add("All categories");
            BlockedServicesView = CollectionViewSource.GetDefaultView(BlockedServices);
            BlockedServicesView.Filter = FilterBlockedService;
            BlockedServicesView.SortDescriptions.Add(
                new SortDescription(
                    nameof(BlockedServiceItem.Name),
                    ListSortDirection.Ascending));
            FilteringRulesView = CollectionViewSource.GetDefaultView(FilteringRules);
            FilteringRulesView.Filter = FilterFilteringRule;
            FilteringRules.CollectionChanged += FilteringRules_CollectionChanged;
            BlocklistsView = CollectionViewSource.GetDefaultView(Blocklists);
            BlocklistsView.Filter = FilterBlocklist;
            BlocklistsView.SortDescriptions.Add(new SortDescription(nameof(AdGuardBlocklist.Enabled), ListSortDirection.Descending));
            BlocklistsView.SortDescriptions.Add(new SortDescription(nameof(AdGuardBlocklist.Name), ListSortDirection.Ascending));
            QueryLogView = CollectionViewSource.GetDefaultView(QueryLogEntries);
            QueryLogView.Filter = FilterQueryLogEntry;
            RefreshQueryLogCommand = new AsyncRelayCommand(() => RefreshQueryLogAsync(true), () => !IsBusy);
            AddDenyRuleCommand = new AsyncRelayCommand(() => AddRuleAsync(false), () => !IsBusy);
            AddAllowRuleCommand = new AsyncRelayCommand(() => AddRuleAsync(true), () => !IsBusy);
            DeleteRuleCommand = new AsyncRelayCommand(DeleteRuleAsync, () => !IsBusy && SelectedRule is not null);
            AddRewriteCommand = new AsyncRelayCommand(AddRewriteAsync, () => !IsBusy);
            DeleteRewriteCommand = new AsyncRelayCommand(DeleteRewriteAsync, () => !IsBusy && SelectedRewrite is not null);
            ToggleBlocklistCommand = new AsyncRelayCommand<AdGuardBlocklist>(ToggleBlocklistAsync, blocklist => ControlsEnabled && blocklist is not null);
            UpdateAllBlocklistsCommand = new AsyncRelayCommand(UpdateAllBlocklistsAsync, () => ControlsEnabled && BlocklistsLoaded);
        }

        private void ThemeChanged(object? sender, EventArgs e) => OnPropertyChanged(nameof(StatusColour));

        public ObservableCollection<BlockedServiceItem> BlockedServices { get; } = new();
        public AdGuardServiceScheduleViewModel Schedules { get; }
        public ObservableCollection<string> BlockedServiceCategories { get; } = new();
        public ICollectionView BlockedServicesView { get; }
        public ObservableCollection<CustomFilteringRule> FilteringRules { get; } = new();
        public ICollectionView FilteringRulesView { get; }
        public ObservableCollection<DnsRewriteRule> DnsRewrites { get; } = new();
        public ObservableCollection<QueryLogEntry> QueryLogEntries { get; } = new();
        public ObservableCollection<QueryLogClientFilterOption> QueryLogClientOptions { get; } =
            new() { new QueryLogClientFilterOption(string.Empty, "All clients") };
        public ICollectionView QueryLogView { get; }
        public ObservableCollection<AdGuardBlocklist> Blocklists { get; } = new();
        public ICollectionView BlocklistsView { get; }

        public bool IsBusy { get => _isBusy; private set { if (SetProperty(ref _isBusy, value)) { OnPropertyChanged(nameof(ControlsEnabled)); NotifyCommands(); } } }
        public bool IsDomainPolicyMutationPending
        {
            get => _isDomainPolicyMutationPending;
            set
            {
                if (!SetProperty(ref _isDomainPolicyMutationPending, value)) return;
                foreach (QueryLogEntry entry in QueryLogEntries)
                    entry.IsDomainPolicyCheckPending = value;
            }
        }
        public bool ControlsEnabled => !IsBusy && IsAdGuardAvailable &&
            _adGuardMaintenanceStateService.State != AdGuardMaintenanceState.Restarting;
        public bool IsAdGuardAvailable
        {
            get => _isAdGuardAvailable;
            private set
            {
                if (!SetProperty(ref _isAdGuardAvailable, value)) return;
                OnPropertyChanged(nameof(ControlsEnabled));
                OnPropertyChanged(nameof(AdGuardAvailabilityMessage));
                OnPropertyChanged(nameof(DnsObservabilityText));
                OnPropertyChanged(nameof(FilteringStateDisplay));
                OnPropertyChanged(nameof(QueryLogStateDisplay));
                OnPropertyChanged(nameof(SafeBrowsingStateDisplay));
                OnPropertyChanged(nameof(ParentalStateDisplay));
                OnPropertyChanged(nameof(SafeSearchStateDisplay));
                if (!value)
                {
                    SetProtectionStatus(RouterPilotStatus.NotAvailable);
                    StatusDetail = "AdGuard Home is unavailable. Router monitoring remains active.";
                    Remaining = string.Empty;
                    TotalQueriesText = "—";
                    BlockedQueriesText = "—";
                    BlockPercentageText = "—";
                    TopBlockedDomain = "—";
                    HasTopBlockedDomain = false;
                    QueryLogEntries.Clear();
                    QueryLogStatus = "DNS query information requires AdGuard Home.";
                }
                NotifyCommands();
            }
        }
        public string AdGuardAvailabilityMessage => _adGuardAvailabilityService.State switch
        {
            AdGuardAvailabilityState.Available => string.Empty,
            AdGuardAvailabilityState.Connecting => "Connecting to AdGuard Home using the active router profile.",
            AdGuardAvailabilityState.AuthenticationFailed => "AdGuard Home authentication failed. Router monitoring remains active.",
            _ => "AdGuard Home is unavailable. Router monitoring remains active."
        };
        public string AdGuardConnectionDisplay => _adGuardAvailabilityService.State switch
        {
            AdGuardAvailabilityState.Available => "Connected",
            AdGuardAvailabilityState.Connecting => "Connecting",
            AdGuardAvailabilityState.AuthenticationFailed => "Authentication failed",
            _ => "Unavailable"
        };
        public string DnsObservabilityText => !IsAdGuardAvailable
            ? "Unavailable — AdGuard Home telemetry is unavailable. Router DNS may still be operating normally."
            : QueryLogEnabled
                ? "Available — activity visible to AdGuard Home; VPN or direct encrypted DNS paths may not be observable."
                : "Limited — AdGuard query logging is disabled, so client DNS activity may not be visible.";
        public string StatusText { get => _statusText; private set => SetProperty(ref _statusText, value); }
        public string StatusColour => RouterPilotStatusPresentation.Colour(_protectionStatus);
        public string StatusDetail
        {
            get => _statusDetail;
            private set
            {
                if (SetProperty(ref _statusDetail, value))
                    OnPropertyChanged(nameof(ProtectionHeroDetail));
            }
        }
        public string ProtectionHeroStatus => _adGuardAvailabilityService.State switch
        {
            AdGuardAvailabilityState.Connecting => "Connecting",
            AdGuardAvailabilityState.NotConfigured => "Not configured",
            AdGuardAvailabilityState.AuthenticationFailed => "Authentication failed",
            AdGuardAvailabilityState.Unavailable when _protectionStatus == RouterPilotStatus.Pending => "Checking",
            AdGuardAvailabilityState.Unavailable => "Unavailable",
            _ => StatusText
        };
        public string ProtectionHeroDetail => _adGuardAvailabilityService.State switch
        {
            AdGuardAvailabilityState.Connecting => "Connecting to AdGuard Home using the active router profile.",
            AdGuardAvailabilityState.NotConfigured => "RouterPilot does not have usable AdGuard Home configuration for this router.",
            AdGuardAvailabilityState.AuthenticationFailed => "RouterPilot reached AdGuard Home but could not authenticate.",
            AdGuardAvailabilityState.Unavailable when _protectionStatus == RouterPilotStatus.Pending => "Checking the current AdGuard Home protection state.",
            AdGuardAvailabilityState.Unavailable => "AdGuard Home is configured but currently unavailable.",
            _ => StatusDetail
        };
        public string Remaining
        {
            get => _remaining;
            private set
            {
                if (!SetProperty(ref _remaining, value)) return;
                OnPropertyChanged(nameof(IsProtectionPaused));
                ResumeProtectionCommand.NotifyCanExecuteChanged();
            }
        }
        public bool IsProtectionPaused => _protectionStatus == RouterPilotStatus.Disabled && !string.IsNullOrWhiteSpace(Remaining);
        public ObservableCollection<string> PauseDurationOptions { get; } = new() { "30 minutes", "1 hour", "4 hours", "Until tomorrow" };
        public string SelectedPauseDuration { get; set; } = "30 minutes";
        public string Message { get => _message; private set => SetProperty(ref _message, value); }
        public void SetMessage(string message) => Message = message;
        public string BlockedServicesStatus { get => _blockedServicesStatus; private set => SetProperty(ref _blockedServicesStatus, value); }
        public string BlockedServicesSearch { get => _blockedServicesSearch; set { if (SetProperty(ref _blockedServicesSearch, value)) BlockedServicesView.Refresh(); } }
        public bool ShowBlockedOnly { get => _showBlockedOnly; set { if (SetProperty(ref _showBlockedOnly, value)) BlockedServicesView.Refresh(); } }
        public string SelectedBlockedServiceCategory
        {
            get => _selectedBlockedServiceCategory;
            set
            {
                if (SetProperty(ref _selectedBlockedServiceCategory, value))
                    BlockedServicesView.Refresh();
            }
        }
        public string BlockedServicesSelectionSummary => BlockedServices.Count == 0
            ? "Service state unavailable"
            : $"{BlockedServices.Count(s => s.SavedIsBlocked)} blocked · {BlockedServices.Count(s => s.HasPendingChange)} pending";
        public bool HasPendingBlockedServiceChanges => BlockedServices.Any(service =>
            service.IsBlocked != _blockedConfig.EnabledIds.Contains(service.Id));
        public string ProfileName { get => _profileName; private set => SetProperty(ref _profileName, value); }
        public string TotalQueriesText { get => _totalQueriesText; private set => SetProperty(ref _totalQueriesText, value); }
        public string BlockedQueriesText { get => _blockedQueriesText; private set => SetProperty(ref _blockedQueriesText, value); }
        public string BlockPercentageText { get => _blockPercentageText; private set => SetProperty(ref _blockPercentageText, value); }
        public string TopBlockedDomain { get => _topBlockedDomain; private set => SetProperty(ref _topBlockedDomain, value); }
        public bool HasTopBlockedDomain { get => _hasTopBlockedDomain; private set => SetProperty(ref _hasTopBlockedDomain, value); }
        public string QueryLogSearch { get => _queryLogSearch; set { if (SetProperty(ref _queryLogSearch, value)) QueryLogView.Refresh(); } }
        public string QueryLogDomainFilter { get => _queryLogDomainFilter; set { if (SetProperty(ref _queryLogDomainFilter, value)) QueryLogView.Refresh(); } }
        public string SelectedQueryLogClientIdentity
        {
            get => _selectedQueryLogClientIdentity;
            set
            {
                value = ClientIdentity.NormalizeEndpoint(value);
                // WPF may transiently write an empty SelectedValue while an
                // ItemsSource notification is being processed. That is not a
                // user request to clear the filter; a deliberate clear occurs
                // outside the guarded collection reconciliation below.
                if (_isUpdatingQueryLogClientOptions && value.Length == 0 &&
                    _selectedQueryLogClientIdentity.Length > 0)
                    return;
                if (!SetProperty(ref _selectedQueryLogClientIdentity, value)) return;
                QueryLogView.Refresh();
            }
        }
        public string QueryLogResultFilter { get => _queryLogResultFilter; set { value ??= "All results"; if (SetProperty(ref _queryLogResultFilter, value)) QueryLogView.Refresh(); } }
        public QueryLogEntry? QueryDetailsEntry { get => _queryDetailsEntry; private set => SetProperty(ref _queryDetailsEntry, value); }
        public bool IsQueryDetailsOpen { get => _isQueryDetailsOpen; private set => SetProperty(ref _isQueryDetailsOpen, value); }
        public void ShowQueryDetails(QueryLogEntry? entry)
        {
            QueryDetailsEntry = entry;
            IsQueryDetailsOpen = entry is not null;
        }
        public void CloseQueryDetails() => IsQueryDetailsOpen = false;

        public void ApplyQueryLogNavigation(string? domain = null, string? clientAddress = null)
        {
            QueryLogSearch = string.Empty;
            QueryLogDomainFilter = domain?.Trim() ?? string.Empty;
            SelectedQueryLogClientIdentity = clientAddress ?? string.Empty;
            QueryLogResultFilter = "All results";
            ShowQueryDetails(null);
        }

        public async Task EnsureCurrentDomainPolicyAsync(QueryLogEntry entry)
        {
            if (string.IsNullOrWhiteSpace(entry.Domain) || _disposed) return;
            string domain = entry.Domain.Trim().TrimEnd('.').ToLowerInvariant();
            string client = ClientIdentity.NormalizeEndpoint(entry.ClientAddress);
            string profileId = _activeRouter.CurrentProfileId;
            long contextVersion = _activeRouter.Version;
            string key = profileId + "\u001f" + contextVersion.ToString(CultureInfo.InvariantCulture) + "\u001f" + domain + "\u001f" + client;
            if (_policyCache.TryGetValue(key, out var cached) && cached.Expires > DateTimeOffset.UtcNow)
            {
                ApplyCurrentPolicy(domain, client, cached.State, cached.Reason);
                return;
            }
            if (!_policyChecksInFlight.Add(key)) return;

            CancellationToken token = _activationCancellation?.Token ?? _disposalCancellation.Token;
            ApplyCurrentPolicy(domain, client, DomainPolicyState.Unknown, "Checking current AdGuard policy…", pending: true);
            try
            {
                await _policyCheckGate.WaitAsync(token);
                try
                {
                    RouterManager router = await _routerManagerProvider.GetRouterManagerAsync(token);
                    (bool? IsBlocked, string Reason) result = await router.CheckHostFilteringAsync(domain, client, token);
                    token.ThrowIfCancellationRequested();
                    if (_disposed || profileId != _activeRouter.CurrentProfileId || contextVersion != _activeRouter.Version)
                        return;

                    DomainPolicyState state = result.IsBlocked switch
                    {
                        false => DomainPolicyState.Allowed,
                        true when result.Reason.Equals("FilteredBlackList", StringComparison.OrdinalIgnoreCase) ||
                                  result.Reason.Equals("FilteredRule", StringComparison.OrdinalIgnoreCase) => DomainPolicyState.Blocked,
                        true => DomainPolicyState.BlockedByUnsupportedPolicy,
                        _ => DomainPolicyState.Unknown
                    };
                    _policyCache[key] = (state, result.Reason, DateTimeOffset.UtcNow.AddSeconds(30));
                    ApplyCurrentPolicy(domain, client, state, result.Reason);
                }
                finally { _policyCheckGate.Release(); }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch
            {
                if (!_disposed && profileId == _activeRouter.CurrentProfileId && contextVersion == _activeRouter.Version)
                    ApplyCurrentPolicy(domain, client, DomainPolicyState.Unknown, "Current AdGuard policy is unavailable.");
            }
            finally { _policyChecksInFlight.Remove(key); }
        }

        public async Task<bool> RefreshCurrentDomainPolicyAsync(QueryLogEntry entry)
        {
            if (string.IsNullOrWhiteSpace(entry.Domain) || _disposed) return false;
            string profileId = _activeRouter.CurrentProfileId;
            long contextVersion = _activeRouter.Version;
            CancellationToken token = _activationCancellation?.Token ?? _disposalCancellation.Token;
            try
            {
                RouterManager router = await _routerManagerProvider.GetRouterManagerAsync(token);
                (bool? IsBlocked, string Reason) result = await router.CheckHostFilteringAsync(
                    entry.Domain.Trim().TrimEnd('.'), ClientIdentity.NormalizeEndpoint(entry.ClientAddress), token);
                token.ThrowIfCancellationRequested();
                if (_disposed || profileId != _activeRouter.CurrentProfileId || contextVersion != _activeRouter.Version)
                    return false;

                DomainPolicyState state = result.IsBlocked switch
                {
                    false => DomainPolicyState.Allowed,
                    true when result.Reason.Equals("FilteredBlackList", StringComparison.OrdinalIgnoreCase) ||
                              result.Reason.Equals("FilteredRule", StringComparison.OrdinalIgnoreCase) => DomainPolicyState.Blocked,
                    true => DomainPolicyState.BlockedByUnsupportedPolicy,
                    _ => DomainPolicyState.Unknown
                };
                ApplyCurrentPolicy(entry.Domain.Trim().TrimEnd('.').ToLowerInvariant(),
                    ClientIdentity.NormalizeEndpoint(entry.ClientAddress), state, result.Reason);
                return state is DomainPolicyState.Allowed or DomainPolicyState.Blocked;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return false; }
            catch
            {
                if (profileId == _activeRouter.CurrentProfileId && contextVersion == _activeRouter.Version)
                    ApplyCurrentPolicy(entry.Domain.Trim().TrimEnd('.').ToLowerInvariant(),
                        ClientIdentity.NormalizeEndpoint(entry.ClientAddress), DomainPolicyState.Unknown,
                        "Current AdGuard policy is unavailable.");
                return false;
            }
        }

        private void ApplyCurrentPolicy(string domain, string client, DomainPolicyState state, string reason, bool pending = false)
        {
            foreach (QueryLogEntry item in QueryLogEntries.Where(item =>
                         string.Equals(item.Domain.Trim().TrimEnd('.'), domain, StringComparison.OrdinalIgnoreCase) &&
                         string.Equals(ClientIdentity.NormalizeEndpoint(item.ClientAddress), client, StringComparison.OrdinalIgnoreCase)))
            {
                item.CurrentDomainPolicy = state;
                item.IsDomainPolicyCheckPending = pending || IsDomainPolicyMutationPending;
                item.CurrentDomainPolicyToolTip = state switch
                {
                    DomainPolicyState.Allowed => "Current AdGuard policy allows this domain. Click to review adding a network-wide block rule.",
                    DomainPolicyState.Blocked => "Current AdGuard policy blocks this domain through a rule that can be overridden. Click to review an exception.",
                    DomainPolicyState.BlockedByUnsupportedPolicy => $"Currently blocked by {reason}; this policy cannot be safely changed with a domain rule.",
                    _ => reason
                };
            }
        }

        public void InvalidateCurrentDomainPolicy(string domain)
        {
            string normalized = domain.Trim().TrimEnd('.');
            string suffix = "\u001f" + normalized + "\u001f";
            foreach (string key in _policyCache.Keys.Where(key => key.Contains(suffix, StringComparison.OrdinalIgnoreCase)).ToArray())
                _policyCache.Remove(key);
            foreach (QueryLogEntry item in QueryLogEntries.Where(item => string.Equals(item.Domain.Trim().TrimEnd('.'), normalized, StringComparison.OrdinalIgnoreCase)))
            {
                item.CurrentDomainPolicy = DomainPolicyState.Unknown;
                item.CurrentDomainPolicyToolTip = "Refreshing current AdGuard policy…";
                _ = EnsureCurrentDomainPolicyAsync(item);
            }
        }
        public string QueryLogStatus { get => _queryLogStatus; private set => SetProperty(ref _queryLogStatus, value); }
        public string FilterRulesSearch { get => _filterRulesSearch; set { if (SetProperty(ref _filterRulesSearch, value)) FilteringRulesView.Refresh(); } }
        public string FilterRulesType { get => _filterRulesType; set { if (SetProperty(ref _filterRulesType, value)) FilteringRulesView.Refresh(); } }
        public bool HasFilteringRulesData
        {
            get => _hasFilteringRulesData;
            private set
            {
                if (!SetProperty(ref _hasFilteringRulesData, value)) return;
                OnPropertyChanged(nameof(FilteringRulesCountDisplay));
            }
        }
        public bool BlocklistsLoaded
        {
            get => _blocklistsLoaded;
            private set
            {
                if (!SetProperty(ref _blocklistsLoaded, value)) return;
                OnPropertyChanged(nameof(EnabledBlocklistsDisplay));
                OnPropertyChanged(nameof(TotalBlocklistsDisplay));
            }
        }
        public bool BlocklistsLoading { get => _blocklistsLoading; private set => SetProperty(ref _blocklistsLoading, value); }
        public string BlocklistsStatus { get => _blocklistsStatus; private set => SetProperty(ref _blocklistsStatus, value); }
        public string BlocklistSearch { get => _blocklistSearch; set { if (SetProperty(ref _blocklistSearch, value)) BlocklistsView.Refresh(); } }
        public int TotalFilteringRuleCount => FilteringRules.Count;
        public string FilteringRulesCountDisplay => HasFilteringRulesData ? TotalFilteringRuleCount.ToString("N0") : "Unavailable";
        public string EnabledBlocklistsDisplay => BlocklistsLoaded
            ? Blocklists.Count(blocklist => blocklist.Enabled).ToString("N0")
            : "Unavailable";
        public string TotalBlocklistsDisplay => BlocklistsLoaded
            ? Blocklists.Count.ToString("N0")
            : "Unavailable";
        public int BlockFilteringRuleCount => FilteringRules.Count(rule => rule.Type == "Block");
        public int AllowFilteringRuleCount => FilteringRules.Count(rule => rule.Type == "Allow");
        public int CustomFilteringRuleCount => FilteringRules.Count(rule => rule.Type == "Custom");
        public string FilteringUpdateIntervalDisplay => FormatHours(_options.FilteringIntervalHours);
        // AdGuard Home reports query-log interval in milliseconds, unlike the
        // filtering interval which is already supplied in hours.
        public string QueryLogRetentionDisplay => FormatMilliseconds(_options.QueryLogInterval);
        public int IgnoredQueryLogEntryCount => _options.QueryLogIgnored.Length;
        public bool QueryLogAnonymizeClientIp => _options.QueryLogAnonymizeClientIp;
        public bool SafeSearchBing => _options.SafeSearch.Bing;
        public bool SafeSearchDuckDuckGo => _options.SafeSearch.DuckDuckGo;
        public bool SafeSearchEcosia => _options.SafeSearch.Ecosia;
        public bool SafeSearchGoogle => _options.SafeSearch.Google;
        public bool SafeSearchPixabay => _options.SafeSearch.Pixabay;
        public bool SafeSearchYandex => _options.SafeSearch.Yandex;
        public bool SafeSearchYouTube => _options.SafeSearch.YouTube;
        public string SafeSearchBingDisplay => FormatOnOff(SafeSearchBing);
        public string SafeSearchDuckDuckGoDisplay => FormatOnOff(SafeSearchDuckDuckGo);
        public string SafeSearchEcosiaDisplay => FormatOnOff(SafeSearchEcosia);
        public string SafeSearchGoogleDisplay => FormatOnOff(SafeSearchGoogle);
        public string SafeSearchPixabayDisplay => FormatOnOff(SafeSearchPixabay);
        public string SafeSearchYandexDisplay => FormatOnOff(SafeSearchYandex);
        public string SafeSearchYouTubeDisplay => FormatOnOff(SafeSearchYouTube);
        private string FormatAdGuardOption(bool enabled) => IsAdGuardAvailable ? FormatOnOff(enabled) : "—";
        public string FilteringStateDisplay => FormatAdGuardOption(FilteringEnabled);
        public string QueryLogStateDisplay => FormatAdGuardOption(QueryLogEnabled);
        public string SafeBrowsingStateDisplay => FormatAdGuardOption(SafeBrowsingEnabled);
        public string ParentalStateDisplay => FormatAdGuardOption(ParentalEnabled);
        public string SafeSearchStateDisplay => FormatAdGuardOption(SafeSearchEnabled);

        public bool FilteringEnabled { get => _filteringEnabled; set { if (SetProperty(ref _filteringEnabled, value)) { OnPropertyChanged(nameof(FilteringStateDisplay)); if (!_isInitialising) _ = UpdateOptionAsync("DNS filtering", r => r.SetFilteringEnabledAsync(value)); } } }
        public bool SafeBrowsingEnabled { get => _safeBrowsingEnabled; set { if (SetProperty(ref _safeBrowsingEnabled, value)) { OnPropertyChanged(nameof(SafeBrowsingStateDisplay)); if (!_isInitialising) _ = UpdateOptionAsync("Safe Browsing", r => r.SetSafeBrowsingEnabledAsync(value)); } } }
        public bool SafeSearchEnabled { get => _safeSearchEnabled; set { if (SetProperty(ref _safeSearchEnabled, value)) { OnPropertyChanged(nameof(SafeSearchStateDisplay)); if (!_isInitialising) _ = UpdateOptionAsync("Safe Search", r => r.SetSafeSearchEnabledAsync(value, _options.SafeSearch)); } } }
        public bool ParentalEnabled { get => _parentalEnabled; set { if (SetProperty(ref _parentalEnabled, value)) { OnPropertyChanged(nameof(ParentalStateDisplay)); if (!_isInitialising) _ = UpdateOptionAsync("Parental Control", r => r.SetParentalEnabledAsync(value)); } } }
        public bool QueryLogEnabled { get => _queryLogEnabled; set { if (SetProperty(ref _queryLogEnabled, value)) { OnPropertyChanged(nameof(QueryLogStateDisplay)); OnPropertyChanged(nameof(DnsObservabilityText)); if (!_isInitialising) _ = UpdateOptionAsync("Query logging", r => r.SetQueryLogEnabledAsync(value, _options)); } } }

        public string NewRuleDomain { get => _newRuleDomain; set => SetProperty(ref _newRuleDomain, value); }
        public bool TryGetCustomRuleProposal(bool allow, out string domain, out string rule)
        {
            domain = string.Empty;
            rule = string.Empty;
            if (!TryNormalizeRuleDomain(NewRuleDomain, out domain))
            {
                Message = "Enter a valid domain name without a protocol or path.";
                return false;
            }

            string proposedRule = allow ? $"@@||{domain}^" : $"||{domain}^";
            if (FilteringRules.Any(existing => string.Equals(existing.Rule, proposedRule, StringComparison.Ordinal)))
            {
                Message = "That exact custom rule is already present.";
                return false;
            }
            rule = proposedRule;
            return true;
        }
        public string NewRewriteDomain { get => _newRewriteDomain; set => SetProperty(ref _newRewriteDomain, value); }
        public string NewRewriteAnswer { get => _newRewriteAnswer; set => SetProperty(ref _newRewriteAnswer, value); }
        public CustomFilteringRule? SelectedRule { get => _selectedRule; set { if (SetProperty(ref _selectedRule, value)) NotifyCommands(); } }
        public DnsRewriteRule? SelectedRewrite { get => _selectedRewrite; set { if (SetProperty(ref _selectedRewrite, value)) NotifyCommands(); } }

        public IAsyncRelayCommand RefreshAllCommand { get; }
        public IAsyncRelayCommand EnableProtectionCommand { get; }
        public IAsyncRelayCommand DisableProtectionCommand { get; }
        public IAsyncRelayCommand ResumeProtectionCommand { get; }
        public IAsyncRelayCommand Pause30Command { get; }
        public IAsyncRelayCommand Pause1HourCommand { get; }
        public IAsyncRelayCommand Pause4HoursCommand { get; }
        public IAsyncRelayCommand PauseUntilTomorrowCommand { get; }
        public IAsyncRelayCommand PauseSelectedCommand { get; }
        public IAsyncRelayCommand ApplyStandardProfileCommand { get; }
        public IAsyncRelayCommand ApplyFamilyProfileCommand { get; }
        public IAsyncRelayCommand ApplyPrivacyProfileCommand { get; }
        public IAsyncRelayCommand SaveBlockedServicesCommand { get; }
        public IRelayCommand SelectAllServicesCommand { get; }
        public IRelayCommand ClearAllServicesCommand { get; }
        public IAsyncRelayCommand RefreshQueryLogCommand { get; }
        public IAsyncRelayCommand AddDenyRuleCommand { get; }
        public IAsyncRelayCommand AddAllowRuleCommand { get; }
        public IAsyncRelayCommand DeleteRuleCommand { get; }
        public IAsyncRelayCommand AddRewriteCommand { get; }
        public IAsyncRelayCommand DeleteRewriteCommand { get; }
        public IAsyncRelayCommand<AdGuardBlocklist> ToggleBlocklistCommand { get; }
        public IAsyncRelayCommand UpdateAllBlocklistsCommand { get; }

        public async Task StartAsync()
        {
            _activationCancellation?.Cancel();
            _activationCancellation?.Dispose();
            _activationCancellation = CancellationTokenSource.CreateLinkedTokenSource(_disposalCancellation.Token);
            if (_queryLogProfileId != _activeRouter.CurrentProfileId || _queryLogContextVersion != _activeRouter.Version)
            {
                _queryLogProfileId = _activeRouter.CurrentProfileId;
                _queryLogContextVersion = _activeRouter.Version;
                _policyCache.Clear();
                _policyChecksInFlight.Clear();
                QueryLogEntries.Clear();
                _queryLogRequestVersion++;
                QueryLogClientOptions.Clear();
                QueryLogClientOptions.Add(new QueryLogClientFilterOption(string.Empty, "All clients"));
                SelectedQueryLogClientIdentity = string.Empty;
                ShowQueryDetails(null);
            }
            _timer.Start();
            await RefreshAllAsync(refreshTransport: false);
        }

        /// <summary>
        /// Called by the existing dashboard suspend/resume lifecycle. This
        /// keeps a request begun before the connectivity boundary from
        /// applying stale availability state after a later recovery.
        /// </summary>
        internal void InvalidateTransientConnectionState()
        {
            _refreshEpoch.Advance();

            // Only the full read-only refresh can safely be superseded here.
            // A protection mutation keeps its busy state and gate until its
            // own completion path releases them.
            if (_refreshActivation is not null)
            {
                _refreshActivation = null;
                IsBusy = false;
            }
        }

        /// <summary>
        /// Runs the same full, transport-invalidating read-only refresh as the
        /// user-facing Refresh All command. The dashboard resume coordinator
        /// calls this only after it has re-established router connectivity, so
        /// an already-open Protection view cannot remain stale after wake.
        /// </summary>
        internal async Task<bool> RecoverAfterResumeAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_disposed || IsBusy)
                return false;

            await RefreshAllAsync(refreshTransport: true, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return IsAdGuardAvailable;
        }

        public void Stop()
        {
            _timer.Stop();
            _activationCancellation?.Cancel();
        }
        public void Dispose()
        {
            lock (_disposeLock)
            {
                BeginDisposal();
            }
        }

        public ValueTask DisposeAsync()
        {
            lock (_disposeLock)
            {
                _disposeTask ??= DisposeCoreAsync();
                return new ValueTask(_disposeTask);
            }
        }

        private async Task DisposeCoreAsync()
        {
            BeginDisposal();
            await _protectionStateGate.WaitAsync();
            _protectionStateGate.Release();
            _protectionStateGate.Dispose();
            _disposalCancellation.Dispose();
        }

        private void BeginDisposal()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            ThemeService.ThemeChanged -= ThemeChanged;
            _timer.Stop();
            _activationCancellation?.Cancel();
            _scheduleService.BlockedServicesChanged -= ScheduleService_BlockedServicesChanged;
            _displayNames.Changed -= DisplayNames_Changed;
            _adGuardAvailabilityService.PropertyChanged -= AdGuardAvailabilityService_PropertyChanged;
            _disposalCancellation.Cancel();
        }

        private void AdGuardAvailabilityService_PropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(AdGuardAvailabilityService.State) or null)
            {
                OnPropertyChanged(nameof(AdGuardAvailabilityMessage));
                OnPropertyChanged(nameof(AdGuardConnectionDisplay));
                OnPropertyChanged(nameof(ProtectionHeroStatus));
                OnPropertyChanged(nameof(ProtectionHeroDetail));
            }
        }

        private async Task RefreshAllAsync(bool refreshTransport, CancellationToken cancellationToken = default)
        {
            if (IsBusy) return;
            IsBusy = true;
            Message = "Refreshing all protection settings...";
            long refreshEpoch = _refreshEpoch.Advance();

            // This is the user-requested full Protection refresh. It is also
            // the recovery boundary after a suspended network has left the
            // manager's AdGuard HTTP handler, cookies, or admin session stale.
            // Normal timed refreshes continue to reuse the current manager.
            if (refreshTransport)
            {
                _routerManagerProvider.Invalidate();
            }

            CancellationTokenSource activation = _activationCancellation ?? _disposalCancellation;
            string profileId = _activeRouter.CurrentProfileId;
            long contextVersion = _activeRouter.Version;
            using CancellationTokenSource? linkedCancellation = cancellationToken.CanBeCanceled
                ? CancellationTokenSource.CreateLinkedTokenSource(
                    _activationCancellation?.Token ?? _disposalCancellation.Token,
                    cancellationToken)
                : null;
            CancellationToken token = linkedCancellation?.Token ?? _activationCancellation?.Token ?? _disposalCancellation.Token;
            bool IsCurrent() => !_disposed && !token.IsCancellationRequested && profileId == _activeRouter.CurrentProfileId && contextVersion == _activeRouter.Version && _refreshEpoch.IsCurrent(refreshEpoch);
            _refreshActivation = activation;
            try
            {
                ProtectionStateSnapshot snapshot = await _stateLoader.LoadAsync(token);
                token.ThrowIfCancellationRequested();
                if (!IsCurrent()) return;
                AdGuardProtectionStatus status = snapshot.Status;
                AdGuardStatistics statistics = snapshot.Statistics;
                _options = snapshot.Options;
                NotifyConfigurationDetails();
                bool catalogueRefreshed = snapshot.CatalogueRefreshed;
                _blockedConfig = snapshot.BlockedConfig;
                IReadOnlyList<CustomFilteringRule> rules = snapshot.Rules;
                IReadOnlyList<DnsRewriteRule> rewrites = snapshot.Rewrites;
                IReadOnlyList<QueryLogEntry> queryLog = snapshot.QueryLog;

                ApplyStatus(status);
                ApplyStatistics(statistics);
                _isInitialising = true;
                FilteringEnabled = _options.FilteringEnabled;
                SafeBrowsingEnabled = _options.SafeBrowsingEnabled;
                SafeSearchEnabled = _options.SafeSearchEnabled;
                ParentalEnabled = _options.ParentalEnabled;
                QueryLogEnabled = _options.QueryLogEnabled;
                _isInitialising = false;
                DetermineProfile();

                ApplyBlockedServices(_serviceCatalogue.Services, _blockedConfig);
                Debug.Assert(BlockedServices.Count == _serviceCatalogue.Services.Count);
                Debug.Assert(Schedules.AvailableServices.Count == _serviceCatalogue.Services.Count);
                Debug.WriteLine($"[AdGuardCatalogue] provider={_serviceCatalogue.Services.Count} manual={BlockedServices.Count} scheduleEditors={Schedules.AvailableServices.Count}");

                string[] categories = new[] { "All categories" }.Concat(BlockedServices
                    .Select(service => service.Category)
                    .Where(category => !string.IsNullOrWhiteSpace(category))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(category => category))
                    .ToArray();
                if (!BlockedServiceCategories.SequenceEqual(categories, StringComparer.OrdinalIgnoreCase))
                {
                    BlockedServiceCategories.Clear();
                    foreach (string category in categories) BlockedServiceCategories.Add(category);
                }

                if (!BlockedServiceCategories.Contains(SelectedBlockedServiceCategory))
                    SelectedBlockedServiceCategory = "All categories";

                BlockedServicesStatus = !catalogueRefreshed
                    ? BlockedServices.Count == 0
                        ? _serviceCatalogue.LastError ?? "No blocked-service catalogue was returned by this AdGuard Home build."
                        : (_serviceCatalogue.LastError ?? "The service catalogue could not be refreshed.") + " Showing the last successful list."
                    : $"{BlockedServices.Count} services available. Select services and save your changes.";
                FilteringRules.Clear();
                foreach (var rule in rules) FilteringRules.Add(rule);
                HasFilteringRulesData = true;
                DnsRewrites.Clear();
                foreach (var rewrite in rewrites) DnsRewrites.Add(rewrite);
                ApplyQueryLog(queryLog);
                IsAdGuardAvailable = true;
                _adGuardAvailabilityService.SetState(AdGuardAvailabilityState.Available);
                Message = "Protection settings refreshed.";
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
            }
            catch (Exception)
            {
                if (!IsCurrent()) return;
                HasFilteringRulesData = false;
                IsAdGuardAvailable = false;
                _adGuardAvailabilityService.SetState(AdGuardAvailabilityState.Unavailable);
                if (BlockedServices.Count == 0)
                    BlockedServicesStatus = "Blocked services could not be loaded. Use Refresh all to try again.";
                Message = "AdGuard Home is unavailable. Router monitoring remains active.";
            }
            finally
            {
                if (_refreshEpoch.IsCurrent(refreshEpoch))
                {
                    _isInitialising = false;
                    _refreshActivation = null;
                    IsBusy = false;
                }
            }
        }


        private async Task RefreshTimedDataAsync()
        {
            if (IsBusy) return;
            long refreshEpoch = _refreshEpoch.Capture();
            CancellationToken token = _activationCancellation?.Token ?? _disposalCancellation.Token;
            string profileId = _activeRouter.CurrentProfileId;
            long contextVersion = _activeRouter.Version;
            bool IsCurrent() => !_disposed && !token.IsCancellationRequested && profileId == _activeRouter.CurrentProfileId && contextVersion == _activeRouter.Version && _refreshEpoch.IsCurrent(refreshEpoch);

            await RefreshProtectionStatusAsync(false, token);
            _statisticsRefreshTick++;

            // The timer runs every three seconds. Refresh statistics every
            // fifteen seconds to keep the dashboard current without making
            // unnecessary requests to AdGuard Home.
            if (_statisticsRefreshTick < 5) return;
            _statisticsRefreshTick = 0;

            try
            {
                RouterManager router =
                    await _routerManagerProvider.GetRouterManagerAsync(token);
                AdGuardStatistics statistics = await router.GetAdGuardStatisticsAsync();
                if (!IsCurrent()) return;
                ApplyStatistics(statistics);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch
            {
                if (!IsCurrent()) return;
                IsAdGuardAvailable = false;
                // Keep the last successful statistics visible when a
                // transient router or AdGuard request fails.
            }
        }

        private void ApplyStatistics(AdGuardStatistics statistics)
        {
            bool totalAvailable = statistics.TotalQueries >= 0;
            bool blockedAvailable = statistics.BlockedQueries >= 0;
            TotalQueriesText = totalAvailable ? statistics.TotalQueries.ToString("N0") : "—";
            BlockedQueriesText = blockedAvailable ? statistics.BlockedQueries.ToString("N0") : "—";
            BlockPercentageText = totalAvailable && blockedAvailable && statistics.TotalQueries > 0 && statistics.BlockedQueries <= statistics.TotalQueries
                ? statistics.BlockPercentage.ToString("0.0") + "%"
                : totalAvailable && blockedAvailable && statistics.TotalQueries == 0 ? "0.0%" : "—";
            TopBlockedDomain = !blockedAvailable ? "—" : statistics.TopBlockedDomains.FirstOrDefault()?.Name ?? "No blocked domains yet";
            HasTopBlockedDomain = blockedAvailable && statistics.TopBlockedDomains.Count > 0;
        }


        private async Task RefreshQueryLogAsync(bool showMessage, CancellationToken? refreshToken = null)
        {
            if (!QueryLogEnabled)
            {
                QueryLogStatus = "Query logging is disabled; no new query history can be loaded.";
                return;
            }

            CancellationToken token = refreshToken ?? _activationCancellation?.Token ?? _disposalCancellation.Token;
            string profileId = _activeRouter.CurrentProfileId;
            long contextVersion = _activeRouter.Version;
            long requestVersion = ++_queryLogRequestVersion;
            try
            {
                RouterManager router =
                    await _routerManagerProvider.GetRouterManagerAsync(token);
                IReadOnlyList<QueryLogEntry> entries = await router.GetQueryLogAsync();
                token.ThrowIfCancellationRequested();
                if (_disposed || requestVersion != _queryLogRequestVersion ||
                    profileId != _activeRouter.CurrentProfileId || contextVersion != _activeRouter.Version)
                    return;
                ApplyQueryLog(entries);
                if (showMessage) Message = "Recent DNS activity refreshed.";
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex)
            {
                QueryLogStatus = "Recent DNS activity is unavailable.";
                if (showMessage)
                    Message = OperationFailurePolicy.UserMessage(
                        ex,
                        "DNS activity refresh",
                        "Unable to refresh DNS activity. Check the router connection and try again.");
            }
        }

        private void ApplyQueryLog(System.Collections.Generic.IEnumerable<QueryLogEntry> entries)
        {
            // AdGuard returns a bounded recent window. Merge by stable query
            // attributes so live refreshes do not replace the table or lose
            // the user's current selection.
            var known = new HashSet<string>(QueryLogEntries.Select(QueryLogKey), StringComparer.Ordinal);
            var incoming = entries.Take(200).ToList();
            foreach (QueryLogEntry entry in incoming)
            {
                ApplyClientDisplayName(entry);
                if (!known.Add(QueryLogKey(entry))) continue;
                QueryLogEntries.Insert(0, entry);
            }

            while (QueryLogEntries.Count > 200)
                QueryLogEntries.RemoveAt(QueryLogEntries.Count - 1);

            RebuildQueryLogClientOptions();

            QueryLogView.Refresh();
            QueryLogStatus = QueryLogEntries.Count == 0
                ? (QueryLogEnabled ? "No recent DNS requests were returned." : "Query logging is currently disabled.")
                : $"Showing the latest {QueryLogEntries.Count:N0} DNS requests.";
        }

        private static string QueryLogKey(QueryLogEntry entry) => string.Join("\u001f",
            entry.Timestamp?.ToUniversalTime().ToString("O") ?? entry.Time,
            entry.ClientAddress, entry.Domain, entry.QueryType, entry.Reason,
            entry.MatchingRule, entry.FilterId);

        private bool FilterQueryLogEntry(object item)
        {
            if (item is not QueryLogEntry entry) return false;
            if (QueryLogResultFilter == "Blocked" && !entry.IsBlocked) return false;
            if (QueryLogResultFilter == "Allowed" && !entry.IsAllowed) return false;
            if (QueryLogResultFilter == "Error" && !entry.IsError) return false;
            if (QueryLogResultFilter == "Unknown" && entry.Status != "Unknown") return false;
            if (!MatchesQueryLogClientIdentity(entry, SelectedQueryLogClientIdentity)) return false;

            string domainFilter = QueryLogDomainFilter.Trim();
            if (domainFilter.Length > 0 && !entry.Domain.Contains(domainFilter, StringComparison.OrdinalIgnoreCase)) return false;

            string search = QueryLogSearch.Trim();
            return search.Length == 0 ||
                   entry.Domain.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                   entry.Client.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                   entry.ClientName.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                   entry.ClientAddress.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                   entry.QueryType.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                   entry.Reason.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                   entry.Status.Contains(search, StringComparison.OrdinalIgnoreCase);
        }

        private static string GetQueryLogClientLabel(QueryLogEntry entry) =>
            !string.IsNullOrWhiteSpace(entry.ClientName) ? entry.ClientName :
            !string.IsNullOrWhiteSpace(entry.Client) ? entry.Client :
            !string.IsNullOrWhiteSpace(entry.ClientAddress) ? entry.ClientAddress : "Unidentified client";

        public static bool MatchesQueryLogClientIdentity(QueryLogEntry entry, string? identity) =>
            string.IsNullOrWhiteSpace(identity) || ClientIdentity.EndpointEquals(entry.ClientAddress, identity);

        private void RebuildQueryLogClientOptions()
        {
            Dictionary<string, QueryLogClientFilterOption> existing = QueryLogClientOptions
                .ToDictionary(option => option.Identity, StringComparer.OrdinalIgnoreCase);
            var desired = new List<QueryLogClientFilterOption>
            {
                existing.TryGetValue(string.Empty, out QueryLogClientFilterOption? all)
                    ? all : new QueryLogClientFilterOption(string.Empty, "All clients")
            };
            foreach (IGrouping<string, QueryLogEntry> group in QueryLogEntries
                         .Where(entry => !string.IsNullOrWhiteSpace(ClientIdentity.NormalizeEndpoint(entry.ClientAddress)))
                         .GroupBy(entry => ClientIdentity.NormalizeEndpoint(entry.ClientAddress), StringComparer.OrdinalIgnoreCase)
                         .OrderBy(group => GetQueryLogClientLabel(group.First()), StringComparer.OrdinalIgnoreCase))
            {
                string identity = group.Key;
                string label = GetQueryLogClientLabel(group.First());
                if (QueryLogEntries.Count(entry => string.Equals(GetQueryLogClientLabel(entry), label, StringComparison.OrdinalIgnoreCase)) > group.Count())
                    label = $"{label} ({identity})";
                desired.Add(existing.TryGetValue(identity, out QueryLogClientFilterOption? option)
                    ? option : new QueryLogClientFilterOption(identity, label));
            }
            if (!string.IsNullOrWhiteSpace(SelectedQueryLogClientIdentity) &&
                desired.All(option => !ClientIdentity.EndpointEquals(option.Identity, SelectedQueryLogClientIdentity)))
                desired.Add(new QueryLogClientFilterOption(SelectedQueryLogClientIdentity, "Selected device"));

            // Do not Clear() this collection: clearing an ItemsSource can make
            // WPF push an empty SelectedValue back through the binding before
            // the selected endpoint is re-added.
            _isUpdatingQueryLogClientOptions = true;
            try
            {
                HashSet<string> desiredIdentities = desired
                    .Select(option => option.Identity)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                for (int index = QueryLogClientOptions.Count - 1; index >= 0; index--)
                {
                    if (!desiredIdentities.Contains(QueryLogClientOptions[index].Identity))
                        QueryLogClientOptions.RemoveAt(index);
                }
                for (int index = 0; index < desired.Count; index++)
                {
                    QueryLogClientFilterOption option = desired[index];
                    int currentIndex = QueryLogClientOptions
                        .Select((candidate, candidateIndex) => new { candidate, candidateIndex })
                        .FirstOrDefault(item => string.Equals(item.candidate.Identity, option.Identity, StringComparison.OrdinalIgnoreCase))
                        ?.candidateIndex ?? -1;
                    if (currentIndex < 0)
                        QueryLogClientOptions.Insert(index, option);
                    else if (currentIndex != index)
                        QueryLogClientOptions.Move(currentIndex, index);
                }
            }
            finally { _isUpdatingQueryLogClientOptions = false; }
        }

        private void DisplayNames_Changed(object? sender, EventArgs e)
        {
            foreach (QueryLogEntry entry in QueryLogEntries) ApplyClientDisplayName(entry);
            QueryLogView.Refresh();
        }

        private void ApplyClientDisplayName(QueryLogEntry entry)
        {
            string address = ClientIdentity.NormalizeEndpoint(entry.ClientAddress);
            List<ClientInfo> matches = _clientInventory.Snapshot.Values
                .Where(client => string.Equals(ClientIdentity.NormalizeEndpoint(client.IpAddress), address, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (matches.Count != 1) return;

            string name = _displayNames.Resolve(matches[0]);
            entry.Client = string.IsNullOrWhiteSpace(entry.ClientAddress) ? name : $"{name} ({entry.ClientAddress})";
        }

        private async Task RefreshProtectionStatusAsync(bool showMessage, CancellationToken? refreshToken = null)
        {
            if (IsBusy) return;
            long refreshEpoch = _refreshEpoch.Capture();
            CancellationToken token = refreshToken ?? _activationCancellation?.Token ?? _disposalCancellation.Token;
            string profileId = _activeRouter.CurrentProfileId;
            long contextVersion = _activeRouter.Version;
            try
            {
                RouterManager router = await _routerManagerProvider.GetRouterManagerAsync(token);
                AdGuardProtectionStatus status = await router.GetAdGuardProtectionStatusAsync();
                token.ThrowIfCancellationRequested();
                if (_disposed || profileId != _activeRouter.CurrentProfileId || contextVersion != _activeRouter.Version || !_refreshEpoch.IsCurrent(refreshEpoch))
                    return;
                ApplyStatus(status);
                IsAdGuardAvailable = true;
                if (showMessage) Message = "Protection status refreshed.";
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception)
            {
                if (_disposed || profileId != _activeRouter.CurrentProfileId || contextVersion != _activeRouter.Version || !_refreshEpoch.IsCurrent(refreshEpoch))
                    return;
                IsAdGuardAvailable = false;
                StatusDetail = "AdGuard Home is unavailable. Router monitoring remains active.";
                if (showMessage) Message = StatusDetail;
            }
        }

        private async Task DisableProtectionAsync()
        {
            if (MessageBox.Show("Disable protection until it is manually enabled again?", "Disable Protection", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
            await RunStatusActionAsync("Disabling protection...", "Protection disabled.", r => r.DisableProtectionAsync(), processNotification: true);
        }

        private Task PauseAsync(TimeSpan duration) => RunStatusActionAsync($"Pausing protection for {FormatDuration(duration)}...", $"Protection paused for {FormatDuration(duration)}.", r => r.PauseProtectionAsync(duration));
        private Task PauseSelectedAsync() => SelectedPauseDuration switch
        {
            "30 minutes" => PauseAsync(TimeSpan.FromMinutes(30)),
            "1 hour" => PauseAsync(TimeSpan.FromHours(1)),
            "4 hours" => PauseAsync(TimeSpan.FromHours(4)),
            "Until tomorrow" => PauseUntilTomorrowAsync(),
            _ => Task.CompletedTask
        };
        private Task PauseUntilTomorrowAsync()
        {
            TimeSpan duration = DateTime.Today.AddDays(1) - DateTime.Now;
            if (duration <= TimeSpan.Zero) duration = TimeSpan.FromHours(24);
            return RunStatusActionAsync("Pausing protection until tomorrow...", "Protection paused until tomorrow.", r => r.PauseProtectionAsync(duration));
        }

        private async Task RunStatusActionAsync(
            string busy,
            string success,
            Func<RouterManager, Task<AdGuardProtectionStatus>> action,
            bool processNotification = false)
        {
            if (_disposed ||
                !await _protectionStateGate.WaitAsync(0))
            {
                return;
            }

            bool ownsBusyState = false;

            try
            {
                if (_disposed || IsBusy)
                {
                    return;
                }

                IsBusy = true;
                ownsBusyState = true;
                Message = busy;

                CancellationToken cancellationToken =
                    _disposalCancellation.Token;
                cancellationToken.ThrowIfCancellationRequested();

                RouterManager router =
                    await _routerManagerProvider.GetRouterManagerAsync(
                        cancellationToken);
                AdGuardProtectionStatus status =
                    await action(router);

                cancellationToken.ThrowIfCancellationRequested();

                if (processNotification)
                {
                    await _protectionNotificationTracker
                        .ProcessProtectionStateAsync(
                            status.IsEnabled,
                            ProtectionStateSource.ManualAction);
                }

                cancellationToken.ThrowIfCancellationRequested();
                ApplyStatus(status);
                IsAdGuardAvailable = true;

                // Notify the already-open Overview immediately rather than
                // waiting for its scheduled refresh.
                ProtectionStateNotifier.Publish(status);

                Message = success;
            }
            catch (OperationCanceledException)
                when (_disposalCancellation.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                IsAdGuardAvailable = false;
                Message = OperationFailurePolicy.UserMessage(
                    ex,
                    "Protection command",
                    "Protection command could not be completed. Check the router connection and try again.");
            }
            finally
            {
                if (ownsBusyState)
                {
                    IsBusy = false;
                }

                _protectionStateGate.Release();
            }
        }

        private async Task UpdateOptionAsync(string label, Func<RouterManager, Task> action)
        {
            if (IsBusy) return;
            IsBusy = true; Message = $"Updating {label}...";
            try { RouterManager router = await _routerManagerProvider.GetRouterManagerAsync(); await action(router); Message = $"{label} updated."; _options = await router.GetProtectionOptionsAsync(); NotifyConfigurationDetails(); DetermineProfile(); }
            catch (Exception ex) { Message = OperationFailurePolicy.UserMessage(ex, $"Protection option update ({label})", $"Unable to update {label}. Check the router connection and try again."); await RefreshOptionsOnlyAsync(); }
            finally { IsBusy = false; }
        }

        private async Task RefreshOptionsOnlyAsync()
        {
            try
            {
                RouterManager router =
                    await _routerManagerProvider.GetRouterManagerAsync();
                _options = await router.GetProtectionOptionsAsync();
                NotifyConfigurationDetails();
                _isInitialising = true;
                FilteringEnabled = _options.FilteringEnabled; SafeBrowsingEnabled = _options.SafeBrowsingEnabled; SafeSearchEnabled = _options.SafeSearchEnabled; ParentalEnabled = _options.ParentalEnabled; QueryLogEnabled = _options.QueryLogEnabled;
                DetermineProfile();
            }
            finally { _isInitialising = false; }
        }

        private async Task ApplyProfileAsync(string name, bool filtering, bool safeBrowsing, bool parental, bool safeSearch, bool queryLog)
        {
            if (IsBusy) return;
            IsBusy = true; Message = $"Applying {name} profile...";
            try
            {
                RouterManager r =
                    await _routerManagerProvider.GetRouterManagerAsync();
                await r.SetFilteringEnabledAsync(filtering);
                await r.SetSafeBrowsingEnabledAsync(safeBrowsing);
                await r.SetParentalEnabledAsync(parental);
                await r.SetSafeSearchEnabledAsync(safeSearch, _options.SafeSearch);
                await r.SetQueryLogEnabledAsync(queryLog, _options);
                await RefreshOptionsOnlyAsync();
                ProfileName = name; Message = $"{name} profile applied.";
            }
            catch (Exception ex) { Message = OperationFailurePolicy.UserMessage(ex, "Protection profile update", "Unable to apply profile. Check the router connection and try again."); }
            finally { IsBusy = false; }
        }

        private bool FilterBlockedService(object item)
        {
            if (item is not BlockedServiceItem service) return false;
            if (ShowBlockedOnly && !service.IsBlocked) return false;

            if (!string.Equals(
                    SelectedBlockedServiceCategory,
                    "All categories",
                    StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(
                    service.Category,
                    SelectedBlockedServiceCategory,
                    StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            return string.IsNullOrWhiteSpace(BlockedServicesSearch) ||
                   service.Name.Contains(BlockedServicesSearch.Trim(), StringComparison.OrdinalIgnoreCase) ||
                   service.Id.Contains(BlockedServicesSearch.Trim(), StringComparison.OrdinalIgnoreCase) ||
                   service.Category.Contains(BlockedServicesSearch.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        private void BlockedService_PropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (_batchingBlockedServiceUpdates || e.PropertyName is not (nameof(BlockedServiceItem.IsBlocked) or nameof(BlockedServiceItem.SavedIsBlocked))) return;
            OnPropertyChanged(nameof(BlockedServicesSelectionSummary));
            OnPropertyChanged(nameof(HasPendingBlockedServiceChanges));
            SaveBlockedServicesCommand.NotifyCanExecuteChanged();
            if (ShowBlockedOnly) BlockedServicesView.Refresh();
        }

        private void SetAllBlockedServices(bool blocked)
        {
            foreach (BlockedServiceItem service in BlockedServicesView.Cast<BlockedServiceItem>())
                service.IsBlocked = blocked;
            OnPropertyChanged(nameof(BlockedServicesSelectionSummary));
            OnPropertyChanged(nameof(HasPendingBlockedServiceChanges));
            SaveBlockedServicesCommand.NotifyCanExecuteChanged();
            Message = blocked ? "All visible services selected." : "All visible services cleared.";
        }

        private async Task SaveBlockedServicesAsync()
        {
            if (IsBusy) return;
            IsBusy = true; Message = "Saving blocked services...";
            try
            {
                BlockedServiceMutationResult? result = await _blockedServiceMutations.TryApplyManualChangesAsync(
                    _blockedConfig.EnabledIds,
                    BlockedServices.Where(s => s.IsBlocked).Select(s => s.Id));
                if (result is null) { Message = "Another blocked-service change is already running. Try again shortly."; return; }
                ApplyBlockedServices(result.Services, result.Config);
                Message = "Blocked services updated.";
            }
            catch (Exception ex) { Message = OperationFailurePolicy.UserMessage(ex, "Blocked-service update", "Unable to update blocked services. Check the router connection and try again."); }
            finally { IsBusy = false; }
        }

        private void ScheduleService_BlockedServicesChanged(object? sender, BlockedServiceMutationResult result)
        {
            Application.Current.Dispatcher.InvokeAsync(() => ApplyBlockedServices(result.Services, result.Config));
        }

        private void ApplyBlockedServices(IEnumerable<BlockedServiceItem> services, AdGuardBlockedServicesConfig config)
        {
            _blockedConfig = config;
            BlockedServiceItem[] catalogue = services.ToArray();
            bool collectionChanged = false;
            bool stateChanged = false;
            _batchingBlockedServiceUpdates = true;
            try
            {
                if (catalogue.Length > 0)
                {
                    IReadOnlyList<BlockedServiceItem> reconciled = BlockedServiceCatalogueReconciler.Reconcile(
                        BlockedServices, catalogue, config.EnabledIds, out collectionChanged, out stateChanged);
                    if (collectionChanged)
                    {
                        foreach (BlockedServiceItem oldService in BlockedServices)
                            oldService.PropertyChanged -= BlockedService_PropertyChanged;
                        BlockedServices.Clear();
                        foreach (BlockedServiceItem service in reconciled)
                        {
                            service.PropertyChanged -= BlockedService_PropertyChanged;
                            service.PropertyChanged += BlockedService_PropertyChanged;
                            BlockedServices.Add(service);
                        }
                    }
                }
                else
                {
                    // Catalogue and blocked-ID set are independent. Retain the
                    // last complete item instances if service metadata was empty.
                    foreach (BlockedServiceItem service in BlockedServices)
                    {
                        bool savedState = config.EnabledIds.Contains(service.Id);
                        stateChanged |= service.IsBlocked != savedState || service.SavedIsBlocked != savedState;
                        service.IsBlocked = savedState;
                        service.SavedIsBlocked = savedState;
                    }
                    if (BlockedServices.Count > 0)
                        BlockedServicesStatus = "The service catalogue could not be refreshed. Showing the last successful list.";
                }
            }
            finally { _batchingBlockedServiceUpdates = false; }
            if (collectionChanged || stateChanged)
            {
                BlockedServicesView.Refresh();
                OnPropertyChanged(nameof(BlockedServicesSelectionSummary));
                OnPropertyChanged(nameof(HasPendingBlockedServiceChanges));
                SaveBlockedServicesCommand.NotifyCanExecuteChanged();
            }
        }

        private async Task AddRuleAsync(bool allow)
        {
            if (!TryGetCustomRuleProposal(allow, out _, out string rule)) return;
            var all = FilteringRules.Select(r => r.Rule).Append(rule).ToArray();
            if (await SaveRulesAsync(all, allow ? "Allow rule added and verified." : "Block rule added and verified."))
                NewRuleDomain = "";
        }

        private async Task DeleteRuleAsync()
        {
            if (SelectedRule is null) return;
            await SaveRulesAsync(FilteringRules.Where(r => !ReferenceEquals(r, SelectedRule)).Select(r => r.Rule).ToArray(), "Rule removal verified.");
        }

        private async Task<bool> SaveRulesAsync(string[] rules, string success)
        {
            if (IsBusy || !await _ruleMutationGate.WaitAsync(0)) return false;
            IsBusy = true;
            Message = "Checking current custom rules...";
            bool dispatched = false;
            string profileId = _activeRouter.CurrentProfileId;
            long contextVersion = _activeRouter.Version;
            bool IsCurrent() => !_disposed && profileId == _activeRouter.CurrentProfileId && contextVersion == _activeRouter.Version;
            try
            {
                RouterManager router =
                    await _routerManagerProvider.GetRouterManagerAsync();
                IReadOnlyList<CustomFilteringRule> before = await router.GetCustomFilteringRulesAsync();
                if (!IsCurrent())
                {
                    Message = "The active router changed before the rule update. No change was sent.";
                    return false;
                }

                string[] displayed = FilteringRules.Select(rule => rule.Rule).OrderBy(rule => rule, StringComparer.Ordinal).ToArray();
                string[] observed = before.Select(rule => rule.Rule).OrderBy(rule => rule, StringComparer.Ordinal).ToArray();
                if (!displayed.SequenceEqual(observed, StringComparer.Ordinal))
                {
                    ApplyFilteringRules(before);
                    Message = "Custom rules changed in AdGuard Home. The latest rules were loaded; review them before trying again.";
                    return false;
                }

                Message = "Saving custom filtering rules...";
                dispatched = true;
                await router.SetCustomFilteringRulesAsync(rules);
                IReadOnlyList<CustomFilteringRule> after = await router.GetCustomFilteringRulesAsync();
                if (!IsCurrent())
                {
                    Message = "The rule update was sent, but the active router changed before verification. Its outcome is unknown; inspect AdGuard Home before retrying.";
                    return false;
                }

                ApplyFilteringRules(after);
                string[] verified = after.Select(rule => rule.Rule).OrderBy(rule => rule, StringComparer.Ordinal).ToArray();
                string[] expected = rules.Distinct(StringComparer.Ordinal).OrderBy(rule => rule, StringComparer.Ordinal).ToArray();
                if (!expected.SequenceEqual(verified, StringComparer.Ordinal))
                {
                    Message = "AdGuard Home returned a different custom-rule set after saving. Review the current rules before retrying.";
                    return false;
                }
                Message = success;
                return true;
            }
            catch (Exception ex)
            {
                Message = dispatched
                    ? "The custom-rule update may have been sent, but its result could not be verified. Refresh the rules before retrying."
                    : OperationFailurePolicy.UserMessage(ex, "Filtering-rule save", "Unable to save filtering rules. Check the router connection and try again.");
                return false;
            }
            finally { IsBusy = false; _ruleMutationGate.Release(); }
        }

        private void ApplyFilteringRules(IEnumerable<CustomFilteringRule> rules)
        {
            FilteringRules.Clear();
            foreach (CustomFilteringRule rule in rules) FilteringRules.Add(rule);
            HasFilteringRulesData = true;
            FilteringRulesView.Refresh();
            OnPropertyChanged(nameof(TotalFilteringRuleCount));
            OnPropertyChanged(nameof(FilteringRulesCountDisplay));
            OnPropertyChanged(nameof(BlockFilteringRuleCount));
            OnPropertyChanged(nameof(AllowFilteringRuleCount));
            OnPropertyChanged(nameof(CustomFilteringRuleCount));
        }

        public async Task LoadBlocklistsAsync(bool force = false)
        {
            if (BlocklistsLoading || (!force && BlocklistsLoaded))
                return;

            BlocklistsLoading = true;
            BlocklistsStatus = "Loading AdGuard Home blocklists...";
            try
            {
                RouterManager router = await _routerManagerProvider.GetRouterManagerAsync();
                ApplyBlocklists(await router.GetBlocklistsAsync());
                BlocklistsLoaded = true;
                BlocklistsStatus = Blocklists.Count == 0
                    ? "No DNS blocklists are configured in AdGuard Home."
                    : $"{Blocklists.Count} blocklist{(Blocklists.Count == 1 ? string.Empty : "s")} loaded from AdGuard Home.";
                _adGuardAvailabilityService.SetState(AdGuardAvailabilityState.Available);
            }
            catch (Exception ex)
            {
                BlocklistsLoaded = false;
                BlocklistsStatus = OperationFailurePolicy.UserMessage(ex, "Blocklist load", "AdGuard Home blocklists are unavailable. Check AdGuard Home and try again.");
                _adGuardAvailabilityService.SetState(AdGuardAvailabilityState.Unavailable);
            }
            finally
            {
                BlocklistsLoading = false;
                NotifyCommands();
            }
        }

        public async Task<string?> AddBlocklistAsync(AdGuardBlocklistDraft draft)
        {
            if (!TryValidateBlocklist(draft, out string? validationError))
                return validationError;
            if (Blocklists.Any(item => SameUrl(item.Url, draft.Url)))
                return "This blocklist URL is already configured in AdGuard Home.";

            IsBusy = true;
            try
            {
                RouterManager router = await _routerManagerProvider.GetRouterManagerAsync();
                await router.AddBlocklistAsync(draft);
                if (!draft.Enabled)
                    await router.SetBlocklistAsync(draft.Url, draft);
                await LoadBlocklistsAfterMutationAsync();
                if (!Blocklists.Any(item => SameUrl(item.Url, draft.Url)))
                    return "AdGuard Home did not confirm that the blocklist was added.";

                Message = "Blocklist added.";
                await NotifyBlocklistAsync("Blocklist added", $"{DisplayBlocklistName(draft)} was added to AdGuard Home.", NotificationSeverity.Success);
                return null;
            }
            catch (Exception ex)
            {
                string message = OperationFailurePolicy.UserMessage(ex, "Blocklist add", "Unable to add the blocklist to AdGuard Home.");
                Message = message;
                await NotifyBlocklistAsync("Blocklist add failed", message, NotificationSeverity.Warning);
                return message;
            }
            finally { IsBusy = false; }
        }

        public async Task<string?> EditBlocklistAsync(AdGuardBlocklist existing, AdGuardBlocklistDraft draft)
        {
            if (!TryValidateBlocklist(draft, out string? validationError))
                return validationError;
            if (Blocklists.Any(item => !SameUrl(item.Url, existing.Url) && SameUrl(item.Url, draft.Url)))
                return "This blocklist URL is already configured in AdGuard Home.";

            IsBusy = true;
            try
            {
                RouterManager router = await _routerManagerProvider.GetRouterManagerAsync();
                await router.SetBlocklistAsync(existing.Url, draft);
                await LoadBlocklistsAfterMutationAsync();
                if (!Blocklists.Any(item => SameUrl(item.Url, draft.Url) && item.Enabled == draft.Enabled && string.Equals(item.Name, draft.Name, StringComparison.Ordinal)))
                    return "AdGuard Home did not confirm the blocklist changes.";

                Message = "Blocklist updated.";
                await NotifyBlocklistAsync("Blocklist updated", $"{DisplayBlocklistName(draft)} was updated in AdGuard Home.", NotificationSeverity.Success);
                return null;
            }
            catch (Exception ex)
            {
                string message = OperationFailurePolicy.UserMessage(ex, "Blocklist edit", "Unable to update the blocklist in AdGuard Home.");
                Message = message;
                await NotifyBlocklistAsync("Blocklist update failed", message, NotificationSeverity.Warning);
                return message;
            }
            finally { IsBusy = false; }
        }

        public async Task<string?> RemoveBlocklistAsync(AdGuardBlocklist blocklist)
        {
            IsBusy = true;
            try
            {
                RouterManager router = await _routerManagerProvider.GetRouterManagerAsync();
                await router.RemoveBlocklistAsync(blocklist.Url);
                await LoadBlocklistsAfterMutationAsync();
                if (Blocklists.Any(item => SameUrl(item.Url, blocklist.Url)))
                    return "AdGuard Home did not confirm that the blocklist was removed.";

                Message = "Blocklist removed.";
                await NotifyBlocklistAsync("Blocklist removed", $"{DisplayBlocklistName(blocklist)} was removed from AdGuard Home.", NotificationSeverity.Success);
                return null;
            }
            catch (Exception ex)
            {
                string message = OperationFailurePolicy.UserMessage(ex, "Blocklist removal", "Unable to remove the blocklist from AdGuard Home.");
                Message = message;
                await NotifyBlocklistAsync("Blocklist removal failed", message, NotificationSeverity.Warning);
                return message;
            }
            finally { IsBusy = false; }
        }

        private async Task ToggleBlocklistAsync(AdGuardBlocklist? blocklist)
        {
            if (blocklist is null) return;
            var draft = new AdGuardBlocklistDraft { Name = blocklist.Name, Url = blocklist.Url, Enabled = !blocklist.Enabled };
            string? failure = await EditBlocklistAsync(blocklist, draft);
            if (failure is null)
                Message = draft.Enabled ? "Blocklist enabled." : "Blocklist disabled.";
        }

        private async Task UpdateAllBlocklistsAsync()
        {
            if (IsBusy) return;
            IsBusy = true;
            Message = "Updating AdGuard Home blocklists...";
            try
            {
                RouterManager router = await _routerManagerProvider.GetRouterManagerAsync();
                _ = await router.RefreshBlocklistsAsync();
                await LoadBlocklistsAfterMutationAsync();
                Message = "AdGuard Home blocklists were updated successfully.";
                await NotifyBlocklistAsync("Blocklists updated", Message, NotificationSeverity.Success);
            }
            catch (Exception ex)
            {
                Message = OperationFailurePolicy.UserMessage(ex, "Blocklist update", "Unable to update AdGuard Home blocklists.");
                await NotifyBlocklistAsync("Blocklist update failed", Message, NotificationSeverity.Warning);
            }
            finally { IsBusy = false; }
        }

        private async Task LoadBlocklistsAfterMutationAsync()
        {
            BlocklistsLoaded = false;
            await LoadBlocklistsAsync(force: true);
            if (!BlocklistsLoaded)
                throw new InvalidOperationException(BlocklistsStatus);
        }

        private void ApplyBlocklists(IEnumerable<AdGuardBlocklist> blocklists)
        {
            Blocklists.Clear();
            foreach (AdGuardBlocklist blocklist in blocklists)
                Blocklists.Add(blocklist);
            BlocklistsView.Refresh();
            OnPropertyChanged(nameof(EnabledBlocklistsDisplay));
            OnPropertyChanged(nameof(TotalBlocklistsDisplay));
        }

        private async Task NotifyBlocklistAsync(string title, string message, NotificationSeverity severity) =>
            await _notificationService.AddManualFeedbackAsync(new AppNotification
            {
                Title = title,
                Message = message,
                Severity = severity,
                Category = NotificationCategory.AdGuard
            });

        private async Task AddRewriteAsync()
        {
            string domain = NormaliseDomain(NewRewriteDomain); string answer = NewRewriteAnswer.Trim();
            if (domain.Length == 0 || answer.Length == 0) { Message = "Enter both a domain and an answer."; return; }
            if (IsBusy) return;
            IsBusy = true; Message = "Adding DNS rewrite...";
            try { RouterManager router = await _routerManagerProvider.GetRouterManagerAsync(); await router.AddDnsRewriteAsync(domain, answer); await ReloadRewritesAsync(router); NewRewriteDomain = ""; NewRewriteAnswer = ""; Message = "DNS rewrite added."; }
            catch (Exception ex) { Message = OperationFailurePolicy.UserMessage(ex, "DNS rewrite add", "Unable to add DNS rewrite. Check the router connection and try again."); }
            finally { IsBusy = false; }
        }

        private async Task DeleteRewriteAsync()
        {
            if (SelectedRewrite is null || IsBusy) return;
            IsBusy = true; Message = "Deleting DNS rewrite...";
            try { RouterManager router = await _routerManagerProvider.GetRouterManagerAsync(); await router.DeleteDnsRewriteAsync(SelectedRewrite.Domain, SelectedRewrite.Answer); await ReloadRewritesAsync(router); Message = "DNS rewrite deleted."; }
            catch (Exception ex) { Message = OperationFailurePolicy.UserMessage(ex, "DNS rewrite delete", "Unable to delete DNS rewrite. Check the router connection and try again."); }
            finally { IsBusy = false; }
        }
        private async Task ReloadRewritesAsync(RouterManager? router = null) { router ??= await _routerManagerProvider.GetRouterManagerAsync(); DnsRewrites.Clear(); foreach (var x in await router.GetDnsRewritesAsync()) DnsRewrites.Add(x); }

        private void ApplyStatus(AdGuardProtectionStatus status)
        {
            if (status.IsEnabled) { SetProtectionStatus(RouterPilotStatus.Active); StatusDetail = "DNS filtering and protection are active."; Remaining = ""; }
            else if (status.IsPaused) { SetProtectionStatus(RouterPilotStatus.Disabled); StatusDetail = "Protection is temporarily paused and will resume automatically."; Remaining = "Resumes in " + FormatRemaining(status.RemainingPause); }
            else { SetProtectionStatus(RouterPilotStatus.Disabled); StatusDetail = "Protection is disabled until manually enabled."; Remaining = ""; }
        }

        private void SetProtectionStatus(RouterPilotStatus status)
        {
            bool wasPaused = IsProtectionPaused;
            if (_protectionStatus == status)
            {
                if (wasPaused != IsProtectionPaused) OnPropertyChanged(nameof(IsProtectionPaused));
                ResumeProtectionCommand.NotifyCanExecuteChanged();
                return;
            }

            _protectionStatus = status;
            StatusText = RouterPilotStatusPresentation.Text(status);
            OnPropertyChanged(nameof(StatusColour));
            OnPropertyChanged(nameof(ProtectionHeroStatus));
            OnPropertyChanged(nameof(ProtectionHeroDetail));
            OnPropertyChanged(nameof(IsProtectionPaused));
            ResumeProtectionCommand.NotifyCanExecuteChanged();
        }

        private void DetermineProfile()
        {
            ProfileName = FilteringEnabled && SafeBrowsingEnabled && ParentalEnabled && SafeSearchEnabled && QueryLogEnabled ? "Family" :
                          FilteringEnabled && SafeBrowsingEnabled && !ParentalEnabled && SafeSearchEnabled && !QueryLogEnabled ? "Privacy" :
                          FilteringEnabled && SafeBrowsingEnabled && !ParentalEnabled && !SafeSearchEnabled && QueryLogEnabled ? "Standard" : "Custom";
        }

        private bool FilterFilteringRule(object item)
        {
            if (item is not CustomFilteringRule rule) return false;
            if (!string.Equals(FilterRulesType, "All", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(rule.Type, FilterRulesType, StringComparison.OrdinalIgnoreCase)) return false;
            return string.IsNullOrWhiteSpace(FilterRulesSearch) ||
                   rule.Rule.Contains(FilterRulesSearch.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        private bool FilterBlocklist(object item) => item is AdGuardBlocklist blocklist &&
            (string.IsNullOrWhiteSpace(BlocklistSearch) ||
             blocklist.Name.Contains(BlocklistSearch.Trim(), StringComparison.OrdinalIgnoreCase) ||
             blocklist.Url.Contains(BlocklistSearch.Trim(), StringComparison.OrdinalIgnoreCase));

        private static bool TryValidateBlocklist(AdGuardBlocklistDraft draft, out string? error)
        {
            if (string.IsNullOrWhiteSpace(draft.Url))
            {
                error = "Enter a blocklist URL.";
                return false;
            }

            if (!Uri.TryCreate(draft.Url.Trim(), UriKind.Absolute, out Uri? uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                error = "Enter a valid HTTP or HTTPS blocklist URL.";
                return false;
            }

            error = null;
            return true;
        }

        private static bool SameUrl(string left, string right) => string.Equals(left.Trim(), right.Trim(), StringComparison.OrdinalIgnoreCase);
        private static string DisplayBlocklistName(AdGuardBlocklistDraft draft) => string.IsNullOrWhiteSpace(draft.Name) ? draft.Url : draft.Name;
        private static string DisplayBlocklistName(AdGuardBlocklist blocklist) => string.IsNullOrWhiteSpace(blocklist.Name) ? blocklist.Url : blocklist.Name;

        private void FilteringRules_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            FilteringRulesView.Refresh();
            OnPropertyChanged(nameof(TotalFilteringRuleCount));
            OnPropertyChanged(nameof(BlockFilteringRuleCount));
            OnPropertyChanged(nameof(AllowFilteringRuleCount));
            OnPropertyChanged(nameof(CustomFilteringRuleCount));
        }

        private void NotifyConfigurationDetails()
        {
            foreach (string property in new[]
                     {
                         nameof(FilteringUpdateIntervalDisplay), nameof(QueryLogRetentionDisplay),
                         nameof(IgnoredQueryLogEntryCount), nameof(QueryLogAnonymizeClientIp),
                         nameof(SafeSearchBing), nameof(SafeSearchDuckDuckGo), nameof(SafeSearchEcosia),
                         nameof(SafeSearchGoogle), nameof(SafeSearchPixabay), nameof(SafeSearchYandex),
                         nameof(SafeSearchYouTube), nameof(FilteringStateDisplay), nameof(QueryLogStateDisplay),
                         nameof(SafeBrowsingStateDisplay), nameof(ParentalStateDisplay), nameof(SafeSearchStateDisplay),
                         nameof(SafeSearchBingDisplay), nameof(SafeSearchDuckDuckGoDisplay), nameof(SafeSearchEcosiaDisplay),
                         nameof(SafeSearchGoogleDisplay), nameof(SafeSearchPixabayDisplay), nameof(SafeSearchYandexDisplay),
                         nameof(SafeSearchYouTubeDisplay)
                     })
                OnPropertyChanged(property);
        }

        private void NotifyCommands()
        {
            foreach (var command in new[] { RefreshAllCommand, EnableProtectionCommand, DisableProtectionCommand, ResumeProtectionCommand, Pause30Command, Pause1HourCommand, Pause4HoursCommand, PauseUntilTomorrowCommand, PauseSelectedCommand, ApplyStandardProfileCommand, ApplyFamilyProfileCommand, ApplyPrivacyProfileCommand, SaveBlockedServicesCommand, RefreshQueryLogCommand, AddDenyRuleCommand, AddAllowRuleCommand, DeleteRuleCommand, AddRewriteCommand, DeleteRewriteCommand, UpdateAllBlocklistsCommand }) command.NotifyCanExecuteChanged();
            ToggleBlocklistCommand.NotifyCanExecuteChanged();
            SelectAllServicesCommand.NotifyCanExecuteChanged();
            ClearAllServicesCommand.NotifyCanExecuteChanged();
        }
        private static string NormaliseDomain(string value) => value.Trim().TrimEnd('.').ToLowerInvariant();

        private static bool TryNormalizeRuleDomain(string value, out string domain)
        {
            domain = string.Empty;
            string input = value.Trim().TrimEnd('.');
            if (input.Length is 0 or > 253 || input.Contains('/') || input.Contains(':') || input.Any(char.IsWhiteSpace))
                return false;

            try { domain = new IdnMapping().GetAscii(input).ToLowerInvariant(); }
            catch (ArgumentException) { return false; }
            if (IPAddress.TryParse(domain, out _) || domain.Length > 253) return false;

            foreach (string label in domain.Split('.'))
            {
                if (label.Length is 0 or > 63 || label[0] == '-' || label[^1] == '-') return false;
                if (label.Any(character => !(character is >= 'a' and <= 'z' or >= '0' and <= '9' or '-'))) return false;
            }
            return true;
        }
        private static string FormatRemaining(TimeSpan d) => d.TotalDays >= 1 ? $"{(int)d.TotalDays}d {d.Hours}h {d.Minutes}m" : d.TotalHours >= 1 ? $"{(int)d.TotalHours}h {d.Minutes}m" : $"{Math.Max(1, d.Minutes)}m";
        private static string FormatDuration(TimeSpan d) => d.TotalHours >= 1 ? (d.TotalHours == 1 ? "1 hour" : $"{d.TotalHours:0.#} hours") : $"{d.TotalMinutes:0} minutes";
        private static string FormatHours(double hours) => hours <= 0 ? "Not reported" :
            hours % 24 == 0 ? (hours / 24 == 1 ? "1 day" : $"{hours / 24:0.#} days") :
            (hours == 1 ? "1 hour" : $"{hours:0.#} hours");
        private static string FormatMilliseconds(double milliseconds) => milliseconds <= 0 ? "Not reported" :
            FormatDuration(TimeSpan.FromMilliseconds(milliseconds));
        private static string FormatOnOff(bool enabled) => enabled ? "On" : "Off";
    }
}
