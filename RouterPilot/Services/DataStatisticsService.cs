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
        bool? IsBlocked, ApplicationProtectionStateAvailability Availability, DateTimeOffset ExpiresAtUtc);

    private readonly IRouterManagerProvider _routerManagerProvider;
    private readonly IDataStatisticsReader _reader;
    private readonly IActiveRouterContext _activeRouter;
    private readonly IApplicationTrafficControlClientFactory? _applicationControlFactory;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _applicationProtectionGates = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, ProtectionStateCacheEntry> _protectionStateCache = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Lazy<Task<ApplicationProtectionStateReadResult>>> _protectionStateReads = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _protectionStateReadLimit = new(3, 3);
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
                    context, status, null, traffic);
            }

            if (status.FlowStatisticsEnabled is false)
            {
                return CreateReadResult(DataStatisticsCapabilitySupport.Supported,
                    DataStatisticsOperatingState.Disabled, DataStatisticsReadAvailability.NotReadBecauseDisabled,
                    context, status, null, traffic);
            }

            if (!status.IsDpiActive)
            {
                return CreateReadResult(DataStatisticsCapabilitySupport.Supported,
                    DataStatisticsOperatingState.DpiInactive, DataStatisticsReadAvailability.NotReadBecauseDpiInactive,
                    context, status, null, traffic);
            }

            DataStatisticsSnapshot snapshot = await reader
                .GetTopAppFlowStatisticsAsync(cancellationToken)
                .ConfigureAwait(false);
            return CreateReadResult(DataStatisticsCapabilitySupport.Supported,
                DataStatisticsOperatingState.EnabledAndDpiActive, DataStatisticsReadAvailability.Available,
                context, status, snapshot, traffic);
        }
        catch (DataStatisticsRpcException exception) when (exception.IsMethodOrServiceUnavailable)
        {
            return CreateReadResult(DataStatisticsCapabilitySupport.Unsupported,
                DataStatisticsOperatingState.Unknown, DataStatisticsReadAvailability.Unknown,
                context, null, null, null);
        }
        catch (DataStatisticsRpcException)
        {
            return CreateReadResult(DataStatisticsCapabilitySupport.Unknown,
                DataStatisticsOperatingState.Unknown, DataStatisticsReadAvailability.TemporarilyUnavailable,
                context, null, null, null);
        }
    }

    private static DataStatisticsReadResult CreateReadResult(
        DataStatisticsCapabilitySupport support,
        DataStatisticsOperatingState operatingState,
        DataStatisticsReadAvailability readAvailability,
        DataStatisticsContextStamp context,
        DataStatisticsStatus? status,
        DataStatisticsSnapshot? snapshot,
        NetworkTrafficSnapshot? trafficSnapshot)
    {
        var capabilityFact = new DataStatisticsCapabilityReadFact(
            support, operatingState, readAvailability, context, status, snapshot, trafficSnapshot);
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
        try
        {
            RouterManager routerManager = await _routerManagerProvider
                .GetRouterManagerAsync(cancellationToken)
                .ConfigureAwait(false);
            FullApplicationStatisticsSnapshot snapshot = await routerManager
                .GetFlowStatisticsAsync(cancellationToken)
                .ConfigureAwait(false);
            if (!IsContextCurrent(context))
                return new FullApplicationStatisticsReadResult { Availability = FullApplicationStatisticsAvailability.TemporarilyUnavailable };
            return new FullApplicationStatisticsReadResult
            {
                Availability = FullApplicationStatisticsAvailability.Available,
                Snapshot = snapshot
            };
        }
        catch (DataStatisticsRpcException exception) when (exception.IsMethodOrServiceUnavailable)
        {
            return new FullApplicationStatisticsReadResult
            {
                Availability = FullApplicationStatisticsAvailability.Unsupported
            };
        }
        catch (DataStatisticsRpcException)
        {
            return new FullApplicationStatisticsReadResult
            {
                Availability = FullApplicationStatisticsAvailability.TemporarilyUnavailable
            };
        }
    }

    public async Task<ApplicationTrafficDetailReadResult> ReadApplicationDetailAsync(
        string applicationId, string applicationName, CancellationToken cancellationToken = default,
        DataStatisticsContextStamp? expectedContext = null)
    {
        DataStatisticsContextStamp context = expectedContext ?? CaptureContext();
        if (!IsContextCurrent(context))
            return new ApplicationTrafficDetailReadResult { Availability = ApplicationTrafficDetailAvailability.TemporarilyUnavailable };
        try
        {
            RouterManager routerManager = await _routerManagerProvider.GetRouterManagerAsync(cancellationToken).ConfigureAwait(false);
            ApplicationTrafficDetail detail = await routerManager
                .GetAppFlowStatisticsAsync(applicationId, applicationName, cancellationToken).ConfigureAwait(false);
            if (!IsContextCurrent(context))
                return new ApplicationTrafficDetailReadResult { Availability = ApplicationTrafficDetailAvailability.TemporarilyUnavailable };
            CacheProtectionState(context, applicationId, applicationName, detail.IsBlocked,
                detail.IsBlocked.HasValue ? ApplicationProtectionStateAvailability.Available : ApplicationProtectionStateAvailability.Unavailable);
            return new ApplicationTrafficDetailReadResult
            {
                Availability = ApplicationTrafficDetailAvailability.Available,
                Detail = detail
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
    /// Requests are deduplicated, cached and limited so a virtualized table does not fan out
    /// an unbounded burst when many rows are created together.
    /// </summary>
    public Task<ApplicationProtectionStateReadResult> ReadApplicationProtectionStateAsync(
        string applicationId, string applicationName, CancellationToken cancellationToken = default,
        DataStatisticsContextStamp? expectedContext = null)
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
        string key = ProtectionStateKey(context, applicationId, applicationName);
        if (_protectionStateCache.TryGetValue(key, out ProtectionStateCacheEntry? cached) &&
            cached.ExpiresAtUtc > DateTimeOffset.UtcNow)
        {
            return Task.FromResult(new ApplicationProtectionStateReadResult
            {
                Availability = cached.Availability,
                IsBlocked = cached.IsBlocked
            });
        }

        Lazy<Task<ApplicationProtectionStateReadResult>> read = _protectionStateReads.GetOrAdd(key, _ =>
            new Lazy<Task<ApplicationProtectionStateReadResult>>(
                () => ReadApplicationProtectionStateCoreAsync(context, applicationId, applicationName, key, cancellationToken),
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
            _protectionStateReads.TryRemove(key, out _);
        }
    }

    private async Task<ApplicationProtectionStateReadResult> ReadApplicationProtectionStateCoreAsync(
        DataStatisticsContextStamp context, string applicationId, string applicationName, string key,
        CancellationToken cancellationToken)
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
                CacheProtectionState(context, applicationId, applicationName, null, ApplicationProtectionStateAvailability.Unavailable);
                return new ApplicationProtectionStateReadResult { Availability = ApplicationProtectionStateAvailability.Unavailable };
            }

            if (!IsContextCurrent(context))
                return new ApplicationProtectionStateReadResult { Availability = ApplicationProtectionStateAvailability.Unavailable };

            ApplicationProtectionStateAvailability availability = detail.IsBlocked.HasValue
                ? ApplicationProtectionStateAvailability.Available
                : ApplicationProtectionStateAvailability.Unavailable;
            CacheProtectionState(context, applicationId, applicationName, detail.IsBlocked, availability);
            return new ApplicationProtectionStateReadResult { Availability = availability, IsBlocked = detail.IsBlocked };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            CacheProtectionState(context, applicationId, applicationName, null, ApplicationProtectionStateAvailability.Unavailable);
            return new ApplicationProtectionStateReadResult { Availability = ApplicationProtectionStateAvailability.Unavailable };
        }
        finally
        {
            _protectionStateReadLimit.Release();
        }
    }

    private void CacheProtectionState(DataStatisticsContextStamp context, string applicationId, string applicationName,
        bool? isBlocked, ApplicationProtectionStateAvailability availability)
    {
        string key = ProtectionStateKey(context, applicationId, applicationName);
        TimeSpan lifetime = isBlocked.HasValue ? KnownProtectionStateCacheDuration : UnknownProtectionStateCacheDuration;
        _protectionStateCache[key] = new ProtectionStateCacheEntry(isBlocked, availability, DateTimeOffset.UtcNow + lifetime);
        if (_protectionStateCache.Count > 512)
        {
            foreach (string expiredKey in _protectionStateCache
                .Where(pair => pair.Value.ExpiresAtUtc <= DateTimeOffset.UtcNow)
                .Select(pair => pair.Key).Take(128))
                _protectionStateCache.TryRemove(expiredKey, out _);
        }
        var notification = new ApplicationProtectionStateChangedEventArgs(
            context.RouterProfileId, context.Version, applicationId, applicationName, isBlocked, availability);
        if (ApplicationProtectionStateChanged is { } handlers)
        {
            foreach (EventHandler<ApplicationProtectionStateChangedEventArgs> handler in handlers.GetInvocationList())
            {
                try { handler(this, notification); }
                catch { /* Presentation subscribers must not alter router mutation results. */ }
            }
        }
    }

    public void CacheObservedApplicationProtectionState(string profileId, long contextVersion,
        string applicationId, string applicationName, bool isBlocked)
    {
        var context = new DataStatisticsContextStamp(profileId, contextVersion);
        if (IsContextCurrent(context) && !string.IsNullOrWhiteSpace(applicationId) &&
            !string.IsNullOrWhiteSpace(applicationName))
            CacheProtectionState(context, applicationId, applicationName, isBlocked,
                ApplicationProtectionStateAvailability.Available);
    }

    private static string ProtectionStateKey(DataStatisticsContextStamp context, string applicationId, string applicationName) =>
        string.Concat(context.RouterProfileId, "\u001f", context.Version, "\u001f", applicationId, "\u001f", applicationName);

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
        string gateKey = string.Concat(context.RouterProfileId, "\u001f", applicationName);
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

            ApplicationTrafficDetail currentDetail = await client
                .GetAppFlowStatisticsAsync(applicationId, applicationName, cancellationToken).ConfigureAwait(false);
            if (!IsContextCurrent(context))
                return new ApplicationProtectionMutationResult { Availability = ApplicationProtectionMutationAvailability.ContextChanged };
            CacheProtectionState(context, applicationId, applicationName, currentDetail.IsBlocked,
                currentDetail.IsBlocked.HasValue ? ApplicationProtectionStateAvailability.Available : ApplicationProtectionStateAvailability.Unavailable);
            if (!ApplicationProtectionVerification.MatchesCurrentState(currentDetail.IsBlocked, expectedCurrentBlocked))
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

            ApplicationTrafficDetail detail;
            try
            {
                detail = await client.GetAppFlowStatisticsAsync(applicationId, applicationName, cancellationToken).ConfigureAwait(false);
            }
            catch (DataStatisticsRpcException)
            {
                return new ApplicationProtectionMutationResult { Availability = ApplicationProtectionMutationAvailability.VerificationFailed };
            }
            CacheProtectionState(context, applicationId, applicationName, detail.IsBlocked,
                detail.IsBlocked.HasValue ? ApplicationProtectionStateAvailability.Available : ApplicationProtectionStateAvailability.Unavailable);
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
