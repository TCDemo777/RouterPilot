using RouterPilot.Models;

namespace RouterPilot.Services;

/// <summary>Explicit, uncached credential reads for a single verified interface. Never logs or persists a password.</summary>
internal sealed class WifiNetworkCredentialService
{
    private readonly IRouterManagerProvider _managerProvider;
    private readonly IActiveRouterContext _activeContext;
    private readonly IRouterSwitchCoordinator _switchCoordinator;

    public WifiNetworkCredentialService(IRouterManagerProvider managerProvider, IActiveRouterContext activeContext,
        IRouterSwitchCoordinator switchCoordinator)
    { _managerProvider = managerProvider; _activeContext = activeContext; _switchCoordinator = switchCoordinator; }

    public async Task<WifiNetworkCredentialResult> ReadAsync(WifiConfigurationSnapshot snapshot,
        WifiConfiguredInterface network, CancellationToken cancellationToken = default)
    {
        if (!snapshot.IsForContext(_activeContext.CurrentProfileId, _activeContext.Version))
            return WifiNetworkCredentialResult.Unavailable("The active router changed; retrieve the network again.");
        if (!WifiNetworkSharing.IsSupportedSecurity(network.Security))
            return WifiNetworkCredentialResult.Unavailable("Password sharing is unavailable for this security mode.");

        using IDisposable lease = await _switchCoordinator.AcquireOperationLeaseAsync(cancellationToken).ConfigureAwait(false);
        if (!snapshot.IsForContext(_activeContext.CurrentProfileId, _activeContext.Version))
            return WifiNetworkCredentialResult.Unavailable("The active router changed; retrieve the network again.");
        try
        {
            RouterManager manager = await _managerProvider.GetRouterManagerAsync(cancellationToken).ConfigureAwait(false);
            string? password = await manager.ReadWifiNetworkPasswordAsync(network.Name, snapshot.RouterProfileId,
                snapshot.ContextVersion, cancellationToken).ConfigureAwait(false);
            if (!snapshot.IsForContext(_activeContext.CurrentProfileId, _activeContext.Version))
                return WifiNetworkCredentialResult.Unavailable("The active router changed; the password was not retained.");
            return password is null
                ? WifiNetworkCredentialResult.Unavailable("The router did not provide a current password for this network.")
                : WifiNetworkCredentialResult.Available(password);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch { return WifiNetworkCredentialResult.Unavailable("The current password could not be retrieved from the router."); }
    }
}
