using RouterPilot.Models;

namespace RouterPilot.Services;

/// <summary>Context-isolated, page-driven cache for read-only Wi-Fi configuration discovery.</summary>
public sealed class WifiConfigurationDiscoveryService
{
    private readonly IRouterManagerProvider _managerProvider;
    private readonly IActiveRouterContext _activeContext;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private WifiConfigurationSnapshot? _cached;
    private static readonly TimeSpan CacheLifetime = TimeSpan.FromMinutes(5);

    public WifiConfigurationDiscoveryService(IRouterManagerProvider managerProvider, IActiveRouterContext activeContext)
    { _managerProvider = managerProvider; _activeContext = activeContext; }

    public async Task<WifiConfigurationSnapshot> GetSnapshotAsync(bool forceRefresh = false, CancellationToken cancellationToken = default)
    {
        string profileId = _activeContext.CurrentProfileId;
        long version = _activeContext.Version;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!forceRefresh && _cached is { } cached && cached.RouterProfileId == profileId && cached.ContextVersion == version &&
                DateTimeOffset.UtcNow - cached.ObservedAt < CacheLifetime)
                return cached;

            try
            {
                RouterManager manager = await _managerProvider.GetRouterManagerAsync(cancellationToken).ConfigureAwait(false);
                WifiConfigurationSnapshot result = await manager.ReadWifiConfigurationAsync(profileId, version, cancellationToken).ConfigureAwait(false);
                if (_activeContext.CurrentProfileId != profileId || _activeContext.Version != version)
                    return WifiConfigurationSnapshot.Unavailable(_activeContext.CurrentProfileId, _activeContext.Version, "Router context changed during discovery.");
                _cached = result;
                return result;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch
            {
                if (_cached is { } prior && prior.RouterProfileId == profileId && prior.ContextVersion == version)
                    return prior with { Availability = "Refresh failed; showing last verified configuration." };
                _cached = WifiConfigurationSnapshot.Unavailable(profileId, version, "Configuration discovery temporarily unavailable.");
                return _cached;
            }
        }
        finally { _gate.Release(); }
    }

    public void Invalidate() => _cached = null;
}
