using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using RouterPilot.Models;

namespace RouterPilot.Services;

public sealed class DataStatisticsService
{
    private readonly IRouterManagerProvider _routerManagerProvider;
    private readonly IDataStatisticsReader _reader;
    private readonly IActiveRouterContext _activeRouter;
    private readonly IApplicationTrafficControlClientFactory? _applicationControlFactory;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _applicationProtectionGates = new(StringComparer.OrdinalIgnoreCase);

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
        string applicationId, string applicationName, CancellationToken cancellationToken = default)
    {
        DataStatisticsContextStamp context = CaptureContext();
        try
        {
            RouterManager routerManager = await _routerManagerProvider.GetRouterManagerAsync(cancellationToken).ConfigureAwait(false);
            ApplicationTrafficDetail detail = await routerManager
                .GetAppFlowStatisticsAsync(applicationId, applicationName, cancellationToken).ConfigureAwait(false);
            if (!IsContextCurrent(context))
                return new ApplicationTrafficDetailReadResult { Availability = ApplicationTrafficDetailAvailability.TemporarilyUnavailable };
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

    public async Task<ApplicationProtectionMutationResult> SetApplicationContentProtectionAsync(
        string applicationId, string applicationName, bool blocked, bool? expectedCurrentBlocked,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(applicationId) || string.IsNullOrWhiteSpace(applicationName) ||
            expectedCurrentBlocked is null)
            return new ApplicationProtectionMutationResult { Availability = ApplicationProtectionMutationAvailability.InvalidApplication };

        DataStatisticsContextStamp context = CaptureContext();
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
