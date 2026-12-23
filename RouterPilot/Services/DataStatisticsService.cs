using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using RouterPilot.Models;

namespace RouterPilot.Services;

public sealed class DataStatisticsService
{
    private sealed record ProtectionStateCacheEntry(
        bool? IsBlocked, ApplicationProtectionStateAvailability Availability, DateTimeOffset ExpiresAtUtc, long Revision);

    private readonly IRouterManagerProvider _routerManagerProvider;
    private readonly IDataStatisticsReader _reader;
    private readonly IActiveRouterContext _activeRouter;
    private readonly IApplicationTrafficControlClientFactory? _applicationControlFactory;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _applicationProtectionGates = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, ProtectionStateCacheEntry> _protectionStateCache = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Lazy<Task<ApplicationProtectionStateReadResult>>> _protectionStateReads = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _protectionStateReadLimit = new(3, 3);
    private readonly object _protectionStateSync = new();
    private long _nextProtectionStateRevision;
    private static readonly TimeSpan KnownProtectionStateCacheDuration = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan UnknownProtectionStateCacheDuration = TimeSpan.FromMinutes(2);

    public event EventHandler<ApplicationProtectionStateChangedEventArgs>? ApplicationProtectionStateChanged;

    public DataStatisticsService(IRouterManagerProvider routerManagerProvider, IDataStatisticsReader reader,
        IActiveRouterContext activeRouter, IApplicationTrafficControlClientFactory? applicationControlFactory = null)
    {
        _routerManagerProvider = routerManagerProvider;
        _reader = reader;
        _activeRouter = activeRouter;
        _applicationControlFactory = applicationControlFactory;
    }

    public async Task<DataStatisticsReadResult> ReadAsync(
        CancellationToken cancellationToken = default)
    {
        DataStatisticsContextStamp context = new(_activeRouter.CurrentProfileId, _activeRouter.Version);
        long protectionRevision = BeginProtectionStateObservation();
        try
        {
            IDataStatisticsReadSession reader = await _reader
                .OpenReadSessionAsync(cancellationToken)
                .ConfigureAwait(false);
            NetworkTrafficSnapshot? traffic = null;
            try
            {
                traffic = await reader.GetNetworkTrafficSnapshotAsync(cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // DPI statistics remain useful when the optional traffic counter is unavailable.
            }
            DataStatisticsStatus status = await reader
                .GetDataStatisticsStatusAsync(cancellationToken)
                .ConfigureAwait(false);

            if (!status.HasFlowStatisticsState)
            {
                return CreateReadResult(DataStatisticsCapabilitySupport.Unsupported,
                    DataStatisticsOperatingState.Unknown, DataStatisticsReadAvailability.Unknown,
                    context, status, null, traffic, protectionRevision);
            }

            if (status.FlowStatisticsEnabled is false)
            {
                return CreateReadResult(DataStatisticsCapabilitySupport.Supported,
                    DataStatisticsOperatingState.Disabled, DataStatisticsReadAvailability.NotReadBecauseDisabled,
                    context, status, null, traffic, protectionRevision);
            }

            if (!status.IsDpiActive)
            {
                return CreateReadResult(DataStatisticsCapabilitySupport.Supported,
                    DataStatisticsOperatingState.DpiInactive, DataStatisticsReadAvailability.NotReadBecauseDpiInactive,
                    context, status, null, traffic, protectionRevision);
            }

            DataStatisticsSnapshot snapshot = await reader
                .GetTopAppFlowStatisticsAsync(cancellationToken)
                .ConfigureAwait(false);
            return CreateReadResult(DataStatisticsCapabilitySupport.Supported,
                DataStatisticsOperatingState.EnabledAndDpiActive, DataStatisticsReadAvailability.Available,
                context, status, snapshot, traffic, protectionRevision);
        }
        catch (DataStatisticsRpcException exception) when (exception.IsMethodOrServiceUnavailable)
        {
            return CreateReadResult(DataStatisticsCapabilitySupport.Unsupported,
                DataStatisticsOperatingState.Unknown, DataStatisticsReadAvailability.Unknown,
                context, null, null, null, protectionRevision);
        }
        catch (DataStatisticsRpcException)
        {
            return CreateReadResult(DataStatisticsCapabilitySupport.Unknown,
                DataStatisticsOperatingState.Unknown, DataStatisticsReadAvailability.TemporarilyUnavailable,
                context, null, null, null, protectionRevision);
        }
    }

    private static DataStatisticsReadResult CreateReadResult(
        DataStatisticsCapabilitySupport support,
        DataStatisticsOperatingState operatingState,
        DataStatisticsReadAvailability readAvailability,
        DataStatisticsContextStamp context,
        DataStatisticsStatus? status,
        DataStatisticsSnapshot? snapshot,
        NetworkTrafficSnapshot? trafficSnapshot,
        long protectionRevision)
    {
        var capabilityFact = new DataStatisticsCapabilityReadFact(
            support, operatingState, readAvailability, context, status, snapshot, trafficSnapshot, protectionRevision);
        return new DataStatisticsReadResult
        {
            Availability = capabilityFact.ToLegacyAvailability(),
            Status = status,
            Snapshot = snapshot,
            TrafficSnapshot = trafficSnapshot,
            CapabilityFact = capabilityFact
        };
    }

    public async Task<FullApplicationStatisticsReadResult> ReadFullApplicationsAsync(
        CancellationToken cancellationToken = default)
    {
        DataStatisticsContextStamp context = CaptureContext();
        long protectionRevision = BeginProtectionStateObservation();
        try
        {
            RouterManager routerManager = await _routerManagerProvider
                .GetRouterManagerAsync(cancellationToken)
                .ConfigureAwait(false);
            FullApplicationStatisticsSnapshot snapshot = await routerManager
                .GetFlowStatisticsAsync(cancellationToken)
                .ConfigureAwait(false);
            if (!IsContextCurrent(context))
                return new FullApplicationStatisticsReadResult { Availability = FullApplicationStatisticsAvailability.TemporarilyUnavailable, ProtectionRevision = protectionRevision };
            return new FullApplicationStatisticsReadResult
            {
                Availability = FullApplicationStatisticsAvailability.Available,
                Snapshot = snapshot,
                ProtectionRevision = protectionRevision
            };
        }
        catch (DataStatisticsRpcException exception) when (exception.IsMethodOrServiceUnavailable)
        {
            return new FullApplicationStatisticsReadResult
            {
                Availability = FullApplicationStatisticsAvailability.Unsupported,
                ProtectionRevision = protectionRevision
            };
        }
        catch (DataStatisticsRpcException)
        {
            return new FullApplicationStatisticsReadResult
            {
                Availability = FullApplicationStatisticsAvailability.TemporarilyUnavailable,
                ProtectionRevision = protectionRevision
            };
        }
    }

    public async Task SetApplicationStatisticsPeriodAsync(
        string period, DataStatisticsContextStamp expectedContext, CancellationToken cancellationToken = default)
    {
        if (period is not ("hour" or "day" or "week"))
            throw new ArgumentOutOfRangeException(nameof(period), "The application statistics period is not supported.");
        if (!IsContextCurrent(expectedContext))
            throw new OperationCanceledException("The active router changed before the period could be updated.", cancellationToken);

        RouterManager routerManager = await _routerManagerProvider.GetRouterManagerAsync(cancellationToken).ConfigureAwait(false);
        if (!IsContextCurrent(expectedContext))
            throw new OperationCanceledException("The active router changed before the period could be updated.", cancellationToken);

        DataStatisticsStatus status = await routerManager.GetDataStatisticsStatusAsync(cancellationToken).ConfigureAwait(false);
        if (!IsContextCurrent(expectedContext))
            throw new OperationCanceledException("The active router changed before the period could be updated.", cancellationToken);
        if (status.FlowStatisticsEnabled != true || !status.IsDpiActive)
            throw new InvalidOperationException("Application statistics must already be enabled and DPI must be active before changing the reporting period.");

        await routerManager.SetApplicationStatisticsPeriodAsync(period, cancellationToken).ConfigureAwait(false);
        if (!IsContextCurrent(expectedContext))
            throw new OperationCanceledException("The active router changed while the period was being updated.", cancellationToken);
    }

    public async Task<ApplicationTrafficDetailReadResult> ReadApplicationDetailAsync(
        string applicationId, string applicationName, CancellationToken cancellationToken = default,
        DataStatisticsContextStamp? expectedContext = null)
    {
        DataStatisticsContextStamp context = expectedContext ?? CaptureContext();
        long protectionRevision = BeginProtectionStateObservation();
        if (!IsContextCurrent(context))
            return new ApplicationTrafficDetailReadResult { Availability = ApplicationTrafficDetailAvailability.TemporarilyUnavailable };
        try
        {
            ApplicationTrafficDetail detail;
            if (_applicationControlFactory is not null)
            {
                IApplicationTrafficControlClient client = await _applicationControlFactory.OpenAsync(cancellationToken).ConfigureAwait(false);
                detail = await client.GetAppFlowStatisticsAsync(applicationId, applicationName, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                RouterManager routerManager = await _routerManagerProvider.GetRouterManagerAsync(cancellationToken).ConfigureAwait(false);
                detail = await routerManager.GetAppFlowStatisticsAsync(applicationId, applicationName, cancellationToken).ConfigureAwait(false);
            }
            if (!IsContextCurrent(context))
                return new ApplicationTrafficDetailReadResult { Availability = ApplicationTrafficDetailAvailability.TemporarilyUnavailable };
            string stateName = string.IsNullOrWhiteSpace(detail.ApplicationName) ? applicationName : detail.ApplicationName;
            string stateId = string.IsNullOrWhiteSpace(detail.ApplicationId) ? applicationId : detail.ApplicationId;
            ProtectionStateCacheEntry cached = CacheProtectionState(context, stateId, stateName, detail.IsBlocked,
                detail.IsBlocked.HasValue ? ApplicationProtectionStateAvailability.Available : ApplicationProtectionStateAvailability.Unavailable,
                protectionRevision);
            detail.IsBlocked = cached.IsBlocked;
            return new ApplicationTrafficDetailReadResult
            {
                Availability = ApplicationTrafficDetailAvailability.Available,
                Detail = detail,
                ProtectionStateRevision = cached.Revision
            };
        }
        catch (DataStatisticsRpcException exception) when (exception.IsMethodOrServiceUnavailable)
        {
            return new ApplicationTrafficDetailReadResult { Availability = ApplicationTrafficDetailAvailability.Unsupported };
        }
        catch (DataStatisticsRpcException)
        {
            return new ApplicationTrafficDetailReadResult { Availability = ApplicationTrafficDetailAvailability.TemporarilyUnavailable };
        }
    }

    /// <summary>
    /// Reads only the authoritative application policy field through the existing detail RPC.
    /// Requests are deduplicated and limited. Explicit access-state synchronisation can bypass
    /// the short-lived presentation cache so the router remains authoritative.
    /// </summary>
    public Task<ApplicationProtectionStateReadResult> ReadApplicationProtectionStateAsync(
        string applicationId, string applicationName, CancellationToken cancellationToken = default,
        DataStatisticsContextStamp? expectedContext = null, bool publishStateChange = true,
        bool forceAuthoritativeRead = false)
    {
        if (string.IsNullOrWhiteSpace(applicationId) || string.IsNullOrWhiteSpace(applicationName))
            return Task.FromResult(new ApplicationProtectionStateReadResult
            {
                Availability = ApplicationProtectionStateAvailability.Unavailable
            });

        DataStatisticsContextStamp context = expectedContext ?? CaptureContext();
        if (!IsContextCurrent(context))
            return Task.FromResult(new ApplicationProtectionStateReadResult
            {
                Availability = ApplicationProtectionStateAvailability.Unavailable
            });
        string key = ProtectionStateKey(context, applicationName);
        if (!forceAuthoritativeRead &&
            _protectionStateCache.TryGetValue(key, out ProtectionStateCacheEntry? cached) &&
            cached.ExpiresAtUtc > DateTimeOffset.UtcNow)
        {
            return Task.FromResult(new ApplicationProtectionStateReadResult
            {
                Availability = cached.Availability,
                IsBlocked = cached.IsBlocked,
                Revision = cached.Revision
            });
        }

        long revision = BeginProtectionStateObservation();
        key = ProtectionStateKey(context, applicationName);
        Lazy<Task<ApplicationProtectionStateReadResult>> read = _protectionStateReads.GetOrAdd(key, _ =>
            new Lazy<Task<ApplicationProtectionStateReadResult>>(
                () => ReadApplicationProtectionStateCoreAsync(context, applicationId, applicationName, key, revision, cancellationToken, publishStateChange),
                LazyThreadSafetyMode.ExecutionAndPublication));
        return AwaitSharedProtectionStateReadAsync(key, read);
    }

    private async Task<ApplicationProtectionStateReadResult> AwaitSharedProtectionStateReadAsync(
        string key, Lazy<Task<ApplicationProtectionStateReadResult>> read)
    {
        try
        {
            return await read.Value.ConfigureAwait(false);
        }
        finally
        {
            if (read.IsValueCreated && read.Value.IsCompleted)
            {
                ((ICollection<KeyValuePair<string, Lazy<Task<ApplicationProtectionStateReadResult>>>>)_protectionStateReads)
                    .Remove(new KeyValuePair<string, Lazy<Task<ApplicationProtectionStateReadResult>>>(key, read));
            }
        }
    }

    private async Task<ApplicationProtectionStateReadResult> ReadApplicationProtectionStateCoreAsync(
        DataStatisticsContextStamp context, string applicationId, string applicationName, string key, long revision,
        CancellationToken cancellationToken, bool publishStateChange = true)
    {
        await _protectionStateReadLimit.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            IApplicationTrafficControlClient client = _applicationControlFactory is not null
                ? await _applicationControlFactory.OpenAsync(cancellationToken).ConfigureAwait(false)
                : new RouterManagerApplicationTrafficControlClient(
                    await _routerManagerProvider.GetRouterManagerAsync(cancellationToken).ConfigureAwait(false));
            if (!IsContextCurrent(context))
                return new ApplicationProtectionStateReadResult { Availability = ApplicationProtectionStateAvailability.Unavailable };

            ApplicationTrafficDetail detail;
            try
            {
                detail = await client.GetAppFlowStatisticsAsync(applicationId, applicationName, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (DataStatisticsRpcException)
            {
                ProtectionStateCacheEntry unavailable = CacheProtectionState(context, applicationId, applicationName, null,
                    ApplicationProtectionStateAvailability.Unavailable, revision, publishStateChange);
                return ToProtectionStateResult(unavailable);
            }

            if (!IsContextCurrent(context))
                return new ApplicationProtectionStateReadResult { Availability = ApplicationProtectionStateAvailability.Unavailable };

            ApplicationProtectionStateAvailability availability = detail.IsBlocked.HasValue
                ? ApplicationProtectionStateAvailability.Available
                : ApplicationProtectionStateAvailability.Unavailable;
            string stateName = string.IsNullOrWhiteSpace(detail.ApplicationName) ? applicationName : detail.ApplicationName;
            string stateId = string.IsNullOrWhiteSpace(detail.ApplicationId) ? applicationId : detail.ApplicationId;
            ProtectionStateCacheEntry cached = CacheProtectionState(context, stateId, stateName, detail.IsBlocked,
                availability, revision, publishStateChange);
            return ToProtectionStateResult(cached);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            ProtectionStateCacheEntry unavailable = CacheProtectionState(context, applicationId, applicationName, null,
                ApplicationProtectionStateAvailability.Unavailable, revision, publishStateChange);
            return ToProtectionStateResult(unavailable);
        }
        finally
        {
            _protectionStateReadLimit.Release();
        }
    }

    private ProtectionStateCacheEntry CacheProtectionState(DataStatisticsContextStamp context, string applicationId, string applicationName,
        bool? isBlocked, ApplicationProtectionStateAvailability availability, long revision, bool publishStateChange = true)
    {
        string key = ProtectionStateKey(context, applicationName);
        TimeSpan lifetime = isBlocked.HasValue ? KnownProtectionStateCacheDuration : UnknownProtectionStateCacheDuration;
        ProtectionStateCacheEntry candidate = new(isBlocked, availability, DateTimeOffset.UtcNow + lifetime, revision);
        ProtectionStateCacheEntry effective;
        bool accepted;
        lock (_protectionStateSync)
        {
            if (_protectionStateCache.TryGetValue(key, out ProtectionStateCacheEntry? current) && current.Revision > revision)
            {
                effective = current;
                accepted = false;
            }
            else
            {
                _protectionStateCache[key] = candidate;
                effective = candidate;
                accepted = true;
            }
        }
        if (_protectionStateCache.Count > 512)
        {
            foreach (string expiredKey in _protectionStateCache
                .Where(pair => pair.Value.ExpiresAtUtc <= DateTimeOffset.UtcNow)
                .Select(pair => pair.Key).Take(128))
                _protectionStateCache.TryRemove(expiredKey, out _);
        }
        var notification = new ApplicationProtectionStateChangedEventArgs(
            context.RouterProfileId, context.Version, applicationId, applicationName,
            effective.IsBlocked, effective.Availability, effective.Revision);
        if (accepted && publishStateChange && ApplicationProtectionStateChanged is { } handlers)
        {
            foreach (EventHandler<ApplicationProtectionStateChangedEventArgs> handler in handlers.GetInvocationList())
            {
                try { handler(this, notification); }
                catch { /* Presentation subscribers must not alter router mutation results. */ }
            }
        }
        return effective;
    }

    public ApplicationProtectionStateReadResult CacheObservedApplicationProtectionState(string profileId, long contextVersion,
        string applicationId, string applicationName, bool isBlocked, long? revision = null)
    {
        var context = new DataStatisticsContextStamp(profileId, contextVersion);
        if (IsContextCurrent(context) && !string.IsNullOrWhiteSpace(applicationId) &&
            !string.IsNullOrWhiteSpace(applicationName))
            return ToProtectionStateResult(CacheProtectionState(context, applicationId, applicationName, isBlocked,
                ApplicationProtectionStateAvailability.Available, revision ?? BeginProtectionStateObservation()));
        return new ApplicationProtectionStateReadResult { Availability = ApplicationProtectionStateAvailability.Unavailable };
    }

    public ApplicationProtectionStateReadResult? GetCachedApplicationProtectionState(
        DataStatisticsContextStamp context, string applicationName)
    {
        if (!IsContextCurrent(context) || string.IsNullOrWhiteSpace(applicationName))
            return null;
        string key = ProtectionStateKey(context, applicationName);
        return _protectionStateCache.TryGetValue(key, out ProtectionStateCacheEntry? cached) &&
            cached.ExpiresAtUtc > DateTimeOffset.UtcNow
            ? ToProtectionStateResult(cached)
            : null;
    }

    public ApplicationProtectionStateReadResult RecordApplicationProtectionStateUnavailable(
        DataStatisticsContextStamp context, string applicationId, string applicationName)
    {
        if (!IsContextCurrent(context))
            return new ApplicationProtectionStateReadResult { Availability = ApplicationProtectionStateAvailability.Unavailable };
        if (GetCachedApplicationProtectionState(context, applicationName) is { IsBlocked: not null } verified)
            return verified;
        return ToProtectionStateResult(CacheProtectionState(context, applicationId, applicationName, null,
            ApplicationProtectionStateAvailability.Unavailable, BeginProtectionStateObservation()));
    }

    private static string ProtectionStateKey(DataStatisticsContextStamp context, string applicationName) =>
        string.Concat(context.RouterProfileId, "\u001f", context.Version, "\u001f",
            ApplicationProtectionIdentity.NormalizeName(applicationName));

    private static ApplicationProtectionStateReadResult ToProtectionStateResult(ProtectionStateCacheEntry entry) => new()
    {
        Availability = entry.Availability,
        IsBlocked = entry.IsBlocked,
        Revision = entry.Revision
    };

    private long BeginProtectionStateObservation() => Interlocked.Increment(ref _nextProtectionStateRevision);

    public async Task<ApplicationProtectionMutationResult> SetApplicationContentProtectionAsync(
        string applicationId, string applicationName, bool blocked, bool? expectedCurrentBlocked,
        CancellationToken cancellationToken = default, DataStatisticsContextStamp? expectedContext = null)
    {
        if (string.IsNullOrWhiteSpace(applicationId) || string.IsNullOrWhiteSpace(applicationName) ||
            expectedCurrentBlocked is null)
            return new ApplicationProtectionMutationResult { Availability = ApplicationProtectionMutationAvailability.InvalidApplication };

        DataStatisticsContextStamp context = expectedContext ?? CaptureContext();
        if (!IsContextCurrent(context))
            return new ApplicationProtectionMutationResult { Availability = ApplicationProtectionMutationAvailability.ContextChanged };
        // The GL.iNet mutation targets the application name, so serialize by
        // that actual rule identity (and router profile), not the traffic ID.
        string gateKey = string.Concat(context.RouterProfileId, "\u001f", ApplicationProtectionIdentity.NormalizeName(applicationName));
        SemaphoreSlim gate = _applicationProtectionGates.GetOrAdd(gateKey, static _ => new SemaphoreSlim(1, 1));
        if (!await gate.WaitAsync(0, cancellationToken).ConfigureAwait(false))
            return new ApplicationProtectionMutationResult { Availability = ApplicationProtectionMutationAvailability.Busy };

        bool writeAccepted = false;
        try
        {
            IApplicationTrafficControlClient client = _applicationControlFactory is not null
                ? await _applicationControlFactory.OpenAsync(cancellationToken).ConfigureAwait(false)
                : new RouterManagerApplicationTrafficControlClient(
                    await _routerManagerProvider.GetRouterManagerAsync(cancellationToken).ConfigureAwait(false));
            // Authentication/confirmation in the view is only advisory. This
            // check is at the final command boundary immediately before RPC.
            if (!IsContextCurrent(context))
                return new ApplicationProtectionMutationResult { Availability = ApplicationProtectionMutationAvailability.ContextChanged };

            long currentObservationRevision = BeginProtectionStateObservation();
            ApplicationTrafficDetail currentDetail = await client
                .GetAppFlowStatisticsAsync(applicationId, applicationName, cancellationToken).ConfigureAwait(false);
            if (!IsContextCurrent(context))
                return new ApplicationProtectionMutationResult { Availability = ApplicationProtectionMutationAvailability.ContextChanged };
            ProtectionStateCacheEntry currentState = CacheProtectionState(context, applicationId, applicationName, currentDetail.IsBlocked,
                currentDetail.IsBlocked.HasValue ? ApplicationProtectionStateAvailability.Available : ApplicationProtectionStateAvailability.Unavailable,
                currentObservationRevision);
            if (!ApplicationProtectionVerification.MatchesCurrentState(currentState.IsBlocked, expectedCurrentBlocked))
                return new ApplicationProtectionMutationResult { Availability = ApplicationProtectionMutationAvailability.StateChanged };

            try
            {
                await client.SetApplicationContentProtectionAsync(applicationName, blocked, cancellationToken).ConfigureAwait(false);
                writeAccepted = true;
            }
            catch (DataStatisticsRpcException exception) when (exception.IsMethodOrServiceUnavailable)
            {
                return new ApplicationProtectionMutationResult { Availability = ApplicationProtectionMutationAvailability.Unsupported };
            }
            catch (DataStatisticsRpcException)
            {
                return new ApplicationProtectionMutationResult { Availability = ApplicationProtectionMutationAvailability.WriteFailed };
            }

            long verificationRevision = BeginProtectionStateObservation();
            ApplicationTrafficDetail detail;
            try
            {
                detail = await client.GetAppFlowStatisticsAsync(applicationId, applicationName, cancellationToken).ConfigureAwait(false);
            }
            catch (DataStatisticsRpcException)
            {
                return new ApplicationProtectionMutationResult { Availability = ApplicationProtectionMutationAvailability.VerificationFailed };
            }
            ProtectionStateCacheEntry verifiedState = CacheProtectionState(context, applicationId, applicationName, detail.IsBlocked,
                detail.IsBlocked.HasValue ? ApplicationProtectionStateAvailability.Available : ApplicationProtectionStateAvailability.Unavailable,
                verificationRevision);
            detail.IsBlocked = verifiedState.IsBlocked;
            if (!ApplicationProtectionVerification.Matches(detail, blocked))
                return new ApplicationProtectionMutationResult { Availability = ApplicationProtectionMutationAvailability.VerificationFailed };

            // Read back through the same manager which dispatched the write so
            // an already-dispatched operation can finish verification safely.
            // Never present that old-router result as current after a switch.
            return IsContextCurrent(context)
                ? new ApplicationProtectionMutationResult { Availability = ApplicationProtectionMutationAvailability.Succeeded, VerifiedDetail = detail }
                : new ApplicationProtectionMutationResult { Availability = ApplicationProtectionMutationAvailability.ContextChanged };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return new ApplicationProtectionMutationResult
            {
                Availability = writeAccepted
                    ? ApplicationProtectionMutationAvailability.VerificationFailed
                    : ApplicationProtectionMutationAvailability.WriteFailed
            };
        }
        finally
        {
            gate.Release();
        }
    }

    private DataStatisticsContextStamp CaptureContext()
    {
        try
        {
            return _activeRouter.TryGetCurrentProfileId(out string profileId)
                ? new DataStatisticsContextStamp(profileId, _activeRouter.Version)
                : new DataStatisticsContextStamp(string.Empty, _activeRouter.Version);
        }
        catch
        {
            return new DataStatisticsContextStamp(string.Empty, _activeRouter.Version);
        }
    }

    private bool IsContextCurrent(DataStatisticsContextStamp captured)
    {
        try
        {
            return ApplicationProtectionVerification.IsSameRouterContext(
                captured, _activeRouter.CurrentProfileId, _activeRouter.Version);
        }
        catch
        {
            return false;
        }
    }

    public bool IsCurrentRouterContext(string profileId, long version) =>
        IsContextCurrent(new DataStatisticsContextStamp(profileId, version));
}

public interface IApplicationTrafficControlClientFactory
{
    Task<IApplicationTrafficControlClient> OpenAsync(CancellationToken cancellationToken = default);
}

public interface IApplicationTrafficControlClient
{
    Task<ApplicationTrafficDetail> GetAppFlowStatisticsAsync(
        string applicationId, string applicationName, CancellationToken cancellationToken = default);

    Task SetApplicationContentProtectionAsync(
        string applicationName, bool blocked, CancellationToken cancellationToken = default);
}

/// <summary>Delegates application rule operations to the existing authenticated router RPC implementation.</summary>
public sealed class RouterManagerApplicationTrafficControlClient(RouterManager manager) : IApplicationTrafficControlClient
{
    public Task<ApplicationTrafficDetail> GetAppFlowStatisticsAsync(
        string applicationId, string applicationName, CancellationToken cancellationToken = default) =>
        manager.GetAppFlowStatisticsAsync(applicationId, applicationName, cancellationToken);

    public Task SetApplicationContentProtectionAsync(
        string applicationName, bool blocked, CancellationToken cancellationToken = default) =>
        manager.SetApplicationContentProtectionAsync(applicationName, blocked, cancellationToken);
}

public sealed class RouterManagerApplicationTrafficControlClientFactory(
    IRouterManagerProvider routerManagerProvider) : IApplicationTrafficControlClientFactory
{
    public async Task<IApplicationTrafficControlClient> OpenAsync(CancellationToken cancellationToken = default) =>
        new RouterManagerApplicationTrafficControlClient(
            await routerManagerProvider.GetRouterManagerAsync(cancellationToken).ConfigureAwait(false));
}
