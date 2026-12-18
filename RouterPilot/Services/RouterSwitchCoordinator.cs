using RouterPilot.Models;
using RouterPilot.ViewModels;

namespace RouterPilot.Services;

public interface IRouterSwitchCoordinator
{
    bool IsSwitching { get; }
    event EventHandler<RouterProfile>? Switched;
    Task<bool> SwitchAsync(string profileId, CancellationToken cancellationToken = default);
    Task ReconnectActiveAsync(CancellationToken cancellationToken = default);
    Task<IDisposable> AcquireOperationLeaseAsync(CancellationToken cancellationToken = default);
}

/// <summary>Serializes the single active-router lifecycle; inactive profiles never connect.</summary>
public sealed class RouterSwitchCoordinator : IRouterSwitchCoordinator
{
    private readonly IRouterProfileService _profiles;
    private readonly IRouterManagerProvider _router;
    private readonly IActiveRouterContext _activeRouter;
    private readonly ClientInventoryState _inventory;
    private readonly ClientInventoryCoordinator _inventoryCoordinator;
    private readonly INetworkHealthService _health;
    private readonly IVpnLiveStatusService _vpn;
    private readonly AdGuardAvailabilityService _adGuard;
    private readonly DataStatisticsViewModel _statistics;
    private readonly VpnViewModel _vpnViewModel;
    private readonly SemaphoreSlim _gate = new(1, 1);
    public bool IsSwitching { get; private set; }
    public event EventHandler<RouterProfile>? Switched;

    public RouterSwitchCoordinator(IRouterProfileService profiles, IRouterManagerProvider router, IActiveRouterContext activeRouter,
        ClientInventoryState inventory, ClientInventoryCoordinator inventoryCoordinator,
        INetworkHealthService health, IVpnLiveStatusService vpn, AdGuardAvailabilityService adGuard,
        DataStatisticsViewModel statistics, VpnViewModel vpnViewModel)
    { _profiles = profiles; _router = router; _activeRouter = activeRouter; _inventory = inventory; _inventoryCoordinator = inventoryCoordinator; _health = health; _vpn = vpn; _adGuard = adGuard; _statistics = statistics; _vpnViewModel = vpnViewModel; }

    public Task ReconnectActiveAsync(CancellationToken cancellationToken = default) => SwitchCoreAsync(null, cancellationToken);
    public Task<bool> SwitchAsync(string profileId, CancellationToken cancellationToken = default) => SwitchCoreAsync(profileId, cancellationToken);

    /// <summary>Prevents active-router switching while a context-bound router mutation is executing.</summary>
    public async Task<IDisposable> AcquireOperationLeaseAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        return new OperationLease(_gate);
    }

    private sealed class OperationLease(SemaphoreSlim gate) : IDisposable
    {
        private SemaphoreSlim? _gate = gate;
        public void Dispose() => Interlocked.Exchange(ref _gate, null)?.Release();
    }

    private async Task<bool> SwitchCoreAsync(string? profileId, CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (profileId is not null && !_profiles.GetProfiles().Any(p => p.Id == profileId)) return false;
            IsSwitching = true;
            _activeRouter.InvalidateSession();
            _inventory.Clear(); _inventoryCoordinator.ResetForRouterSession();
            _statistics.ResetForRouterSession(); _vpn.Clear(); _adGuard.SetState(AdGuardAvailabilityState.Unavailable); _vpnViewModel.ResetTailscale();
            if (_health is NetworkHealthService concreteHealth) concreteHealth.ResetForRouterSession();
            await _router.ResetAsync(token).ConfigureAwait(false);
            if (profileId is not null && !_profiles.SetActiveProfile(profileId)) return false;
            RouterProfile active = _profiles.GetActiveProfile()!;
            Switched?.Invoke(this, active);
            return true;
        }
        finally { IsSwitching = false; _gate.Release(); }
    }
}
