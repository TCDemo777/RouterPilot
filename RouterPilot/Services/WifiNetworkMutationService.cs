using System.Security.Cryptography;
using System.Text;
using RouterPilot.Models;

namespace RouterPilot.Services;

internal enum WifiNetworkMutationOutcome
{
    AppliedAndVerified, ConfigurationConflict, RejectedByRouter, PartialOrVerificationMismatch,
    RouterTemporarilyUnreachable, OutcomeUnknown, NotConfirmed, CapabilityUnavailable, NoChanges
}

internal sealed record WifiNetworkMutationResult(WifiNetworkMutationOutcome Outcome, string Message, bool Dispatched);

internal interface IWifiNetworkMutationTransport
{
    Task<WifiNetworkCurrentState?> ReadAsync(string interfaceName, string profileId, long contextVersion, CancellationToken cancellationToken);
    Task<int> SendAsync(WifiSetConfigPayload payload, CancellationToken cancellationToken);
    void InvalidateConnection();
}

internal sealed class RouterManagerWifiMutationTransport : IWifiNetworkMutationTransport
{
    private readonly IRouterManagerProvider _managerProvider;
    public RouterManagerWifiMutationTransport(IRouterManagerProvider managerProvider) => _managerProvider = managerProvider;
    public async Task<WifiNetworkCurrentState?> ReadAsync(string interfaceName, string profileId, long contextVersion, CancellationToken cancellationToken)
    {
        RouterManager manager = await _managerProvider.GetRouterManagerAsync(cancellationToken).ConfigureAwait(false);
        return await manager.ReadWifiNetworkForMutationAsync(interfaceName, profileId, contextVersion, cancellationToken).ConfigureAwait(false);
    }
    public async Task<int> SendAsync(WifiSetConfigPayload payload, CancellationToken cancellationToken)
    {
        RouterManager manager = await _managerProvider.GetRouterManagerAsync(cancellationToken).ConfigureAwait(false);
        return await manager.SetWifiNetworkAsync(payload, cancellationToken).ConfigureAwait(false);
    }
    public void InvalidateConnection() => _managerProvider.Invalidate();
}

/// <summary>Serializes confirmed single-network writes and verifies readback without retrying writes.</summary>
internal sealed class WifiNetworkMutationService
{
    private readonly IWifiNetworkMutationTransport _transport;
    private readonly IActiveRouterContext _activeContext;
    private readonly IRouterSwitchCoordinator? _routerSwitchCoordinator;
    private readonly WifiConfigurationDiscoveryService? _discovery;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public WifiNetworkMutationService(IWifiNetworkMutationTransport transport, IActiveRouterContext activeContext,
        WifiConfigurationDiscoveryService? discovery = null, IRouterSwitchCoordinator? routerSwitchCoordinator = null)
    { _transport = transport; _activeContext = activeContext; _discovery = discovery; _routerSwitchCoordinator = routerSwitchCoordinator; }

    public async Task<WifiNetworkMutationResult> ApplyAsync(
        WifiConfigurationSnapshot baseline, WifiNetworkEditDraft draft, bool explicitlyConfirmed,
        IProgress<string>? progress = null, CancellationToken cancellationToken = default)
    {
        if (!explicitlyConfirmed) return new(WifiNetworkMutationOutcome.NotConfirmed, "No changes were sent.", false);
        if (!baseline.CanEditNetworks) return new(WifiNetworkMutationOutcome.CapabilityUnavailable, baseline.NetworkEditingUserMessage, false);
        WifiNetworkEditValidation validation = WifiNetworkEditPlanner.Validate(baseline, draft);
        if (!validation.IsValid || !validation.HasChanges) return new(WifiNetworkMutationOutcome.NoChanges,
            validation.Errors.FirstOrDefault() ?? "There are no valid changes to apply.", false);
        if (!CurrentContextMatches(draft)) return new(WifiNetworkMutationOutcome.ConfigurationConflict, "The active router changed; no settings were sent.", false);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using IDisposable? contextLease = _routerSwitchCoordinator is null
                ? null
                : await _routerSwitchCoordinator.AcquireOperationLeaseAsync(cancellationToken).ConfigureAwait(false);
            if (!CurrentContextMatches(draft)) return new(WifiNetworkMutationOutcome.ConfigurationConflict, "The active router changed; no settings were sent.", false);
            progress?.Report("Checking current configuration");
            WifiNetworkCurrentState? current;
            try { current = await _transport.ReadAsync(draft.InterfaceName, draft.RouterProfileId, draft.ContextVersion, cancellationToken).ConfigureAwait(false); }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch { return new(WifiNetworkMutationOutcome.RouterTemporarilyUnreachable, "The router could not be read; no settings were sent.", false); }
            WifiConfiguredInterface? expectedBaseline = baseline.Interfaces.FirstOrDefault(item => item.Name == draft.InterfaceName);
            if (current is null || expectedBaseline is null || !WifiNetworkEditPlanner.MatchesBaseline(expectedBaseline, current.SafeState))
                return new(WifiNetworkMutationOutcome.ConfigurationConflict, "The network changed since review; no settings were sent.", false);

            WifiSetConfigPayload? payload = WifiNetworkEditPlanner.BuildPayload(baseline, draft, current.Key, current.RandomBssid, current.Initialized);
            if (payload is null) return new(WifiNetworkMutationOutcome.NoChanges, "The staged changes could not be safely prepared; no settings were sent.", false);
            if (!CurrentContextMatches(draft)) return new(WifiNetworkMutationOutcome.ConfigurationConflict, "The active router changed; no settings were sent.", false);

            progress?.Report("Applying changes");
            bool responseLost = false;
            try
            {
                int code = await _transport.SendAsync(payload, cancellationToken).ConfigureAwait(false);
                if (code != 0) return new(WifiNetworkMutationOutcome.RejectedByRouter, $"The router rejected the Wi-Fi change (code {code}).", true);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // Once dispatched, cancellation cannot prove the router did not accept the write.
                responseLost = true;
            }
            catch { responseLost = true; }

            _transport.InvalidateConnection();
            _discovery?.Invalidate();
            progress?.Report("Waiting for network recovery");
            DateTimeOffset deadline = DateTimeOffset.UtcNow.AddSeconds(90);
            bool anyReadSucceeded = false;
            WifiNetworkCurrentState? lastActual = null;
            while (DateTimeOffset.UtcNow < deadline)
            {
                if (!CurrentContextMatches(draft))
                    return new(WifiNetworkMutationOutcome.OutcomeUnknown, "Router context changed after dispatch; verify the network before another attempt.", true);
                try
                {
                    progress?.Report("Reconnecting");
                    lastActual = await _transport.ReadAsync(draft.InterfaceName, draft.RouterProfileId, draft.ContextVersion, CancellationToken.None).ConfigureAwait(false);
                    if (lastActual is not null)
                    {
                        anyReadSucceeded = true;
                        progress?.Report("Verifying settings");
                        if (MatchesExpected(lastActual, payload))
                        {
                            if (_discovery is not null)
                                await _discovery.GetSnapshotAsync(forceRefresh: true, CancellationToken.None).ConfigureAwait(false);
                            return new(WifiNetworkMutationOutcome.AppliedAndVerified, "Changes were read back and verified.", true);
                        }
                    }
                }
                catch { }
                await Task.Delay(TimeSpan.FromSeconds(2), CancellationToken.None).ConfigureAwait(false);
            }
            if (anyReadSucceeded)
                return new(WifiNetworkMutationOutcome.PartialOrVerificationMismatch,
                    "The router is reachable, but one or more requested values do not match. No write was repeated.", true);
            return new(responseLost ? WifiNetworkMutationOutcome.OutcomeUnknown : WifiNetworkMutationOutcome.RouterTemporarilyUnreachable,
                responseLost ? "The write response and verification were unavailable. Outcome is unknown; verify from the router UI before retrying." :
                    "The router did not become reachable for verification. Check the network before trying again.", true);
        }
        finally { _gate.Release(); }
    }

    /// <summary>Performs one read-only check after an uncertain result; this method never dispatches a write.</summary>
    public async Task<WifiNetworkMutationResult> VerifyReadOnlyAsync(
        WifiConfigurationSnapshot baseline, WifiNetworkEditDraft draft, IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (!CurrentContextMatches(draft))
            return new(WifiNetworkMutationOutcome.ConfigurationConflict, "The active router changed; verification was not run.", false);
        progress?.Report("Checking current configuration");
        WifiNetworkCurrentState? actual;
        try
        {
            actual = await _transport.ReadAsync(draft.InterfaceName, draft.RouterProfileId, draft.ContextVersion, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch
        {
            return new(WifiNetworkMutationOutcome.RouterTemporarilyUnreachable, "The router could not be read. No write was sent.", false);
        }
        if (actual is null || !CurrentContextMatches(draft))
            return new(WifiNetworkMutationOutcome.OutcomeUnknown, "The current network could not be verified. No write was sent.", false);
        WifiConfiguredInterface? expected = baseline.Interfaces.FirstOrDefault(item => item.Name == draft.InterfaceName);
        if (expected is null)
            return new(WifiNetworkMutationOutcome.ConfigurationConflict, "The baseline network is unavailable. No write was sent.", false);
        bool passwordMatches = !string.IsNullOrEmpty(draft.ProposedPassword)
            ? FixedTimeStringEquals(actual.Key, draft.ProposedPassword)
            : expected.PasswordToken is not null && actual.SafeState.PasswordToken is not null &&
              CryptographicOperations.FixedTimeEquals(expected.PasswordToken, actual.SafeState.PasswordToken);
        bool expectedEnabled = draft.ProposedEnabled ?? expected.Enabled == "Enabled";
        bool enabledMatches = actual.SafeState.Enabled == (expectedEnabled ? "Enabled" : "Disabled");
        bool matches = actual.SafeState.Ssid == (draft.ProposedSsid ?? expected.Ssid) &&
            actual.SafeState.Security == (draft.ProposedSecurity ?? expected.Security) &&
            actual.SafeState.Hidden == ((draft.ProposedHidden ?? (expected.Hidden == "Enabled")) ? "Enabled" : "Disabled") &&
            enabledMatches && passwordMatches;
        if (matches)
        {
            _discovery?.Invalidate();
            if (_discovery is not null)
                await _discovery.GetSnapshotAsync(forceRefresh: true, cancellationToken).ConfigureAwait(false);
            return new(WifiNetworkMutationOutcome.AppliedAndVerified, "The current router configuration matches the reviewed values.", false);
        }
        return new(WifiNetworkMutationOutcome.PartialOrVerificationMismatch,
            "The current router configuration does not fully match the reviewed values. No write was sent.", false);
    }

    private bool CurrentContextMatches(WifiNetworkEditDraft draft) =>
        _activeContext.CurrentProfileId == draft.RouterProfileId && _activeContext.Version == draft.ContextVersion;

    private static bool MatchesExpected(WifiNetworkCurrentState actual, WifiSetConfigPayload payload)
    {
        WifiConfiguredInterface value = actual.SafeState;
        bool enabledMatches = value.Enabled == (payload.Enabled ? "Enabled" : "Disabled");
        byte[] expectedKey = Encoding.UTF8.GetBytes(payload.Key);
        byte[] actualKey = Encoding.UTF8.GetBytes(actual.Key);
        return value.Ssid == payload.Ssid && value.Security == payload.Encryption && value.Hidden == (payload.Hidden ? "Enabled" : "Disabled") &&
            enabledMatches && CryptographicOperations.FixedTimeEquals(expectedKey, actualKey);
    }

    private static bool FixedTimeStringEquals(string left, string right)
    {
        byte[] a = Encoding.UTF8.GetBytes(left);
        byte[] b = Encoding.UTF8.GetBytes(right);
        return a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b);
    }
}
