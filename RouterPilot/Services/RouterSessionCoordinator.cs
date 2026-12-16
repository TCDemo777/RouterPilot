using System.Threading;

namespace RouterPilot.Services;

/// <summary>Shares one router-session acquisition between concurrent consumers.</summary>
internal sealed class RouterSessionCoordinator : IDisposable
{
    private readonly object _sync = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly CancellationToken _lifetimeToken;
    private string? _session;
    private Task<string>? _acquisition;
    private bool _disposed;

    internal RouterSessionCoordinator() => _lifetimeToken = _lifetime.Token;

    internal async Task<string> GetOrAcquireAsync(
        Func<CancellationToken, Task<string>> acquire,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(acquire);
        Task<string> task;
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!string.IsNullOrWhiteSpace(_session)) return _session;
            if (_acquisition is null)
            {
                var completion = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                task = completion.Task;
                _acquisition = task;
                _ = CompleteAcquisitionAsync(acquire, completion);
            }
            else task = _acquisition;
        }
        return await task.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    internal void Invalidate() { lock (_sync) _session = null; }
    internal string GetCurrentOrThrow() { lock (_sync) return _session ?? throw new InvalidOperationException("No authenticated GL.iNet session is available."); }

    private async Task CompleteAcquisitionAsync(Func<CancellationToken, Task<string>> acquire, TaskCompletionSource<string> completion)
    {
        try
        {
            string session = await acquire(_lifetimeToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(session)) throw new InvalidOperationException("Router authentication returned no session.");
            lock (_sync)
            {
                if (_disposed) throw new ObjectDisposedException(nameof(RouterSessionCoordinator));
                _session = session;
            }
            completion.TrySetResult(session);
        }
        catch (OperationCanceledException) when (_lifetimeToken.IsCancellationRequested) { completion.TrySetCanceled(_lifetimeToken); }
        catch (Exception exception) { completion.TrySetException(exception); }
        finally { lock (_sync) if (ReferenceEquals(_acquisition, completion.Task)) _acquisition = null; }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            _session = null;
            _lifetime.Cancel();
        }
        _lifetime.Dispose();
    }
}
