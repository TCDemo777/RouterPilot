using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Channels;
using System.Windows.Threading;

namespace RouterPilot.Services;

/// <summary>Nonblocking, development-only PassLock and dispatcher diagnostics.</summary>
public sealed class PassLockDiagnostics : IDisposable
{
    private readonly Channel<string> _entries = Channel.CreateBounded<string>(
        new BoundedChannelOptions(1024)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false
        });
    private readonly string _path;
    private readonly Task _writer;
    private CancellationTokenSource? _heartbeatCancellation;
    private int _dispatcherDelayReported;
    private int _successfulProbeCount;

    public PassLockDiagnostics(string profilePath)
    {
        _path = Path.Combine(profilePath, "passlock-diagnostics.log");
        _writer = Task.Run(WriteLoopAsync);
    }

    public void Record(string eventName, string? source = null, string? destination = null,
        string? reason = null, bool? succeeded = null)
    {
        try
        {
            // Only fixed event codes and route labels are accepted. No arbitrary
            // exception, user input, PIN or credential text enters this log.
            string line = string.Join(" ",
                DateTimeOffset.UtcNow.ToString("O"),
                $"thread={Environment.CurrentManagedThreadId}",
                $"event={Token(eventName)}",
                source is null ? null : $"source={Token(source)}",
                destination is null ? null : $"destination={Token(destination)}",
                reason is null ? null : $"reason={Token(reason)}",
                succeeded is null ? null : $"success={succeeded.Value.ToString().ToLowerInvariant()}");
            _entries.Writer.TryWrite(line);
        }
        catch
        {
            // Diagnostics must never interfere with authentication or navigation.
        }
    }

    public void StartDispatcherProbe(Dispatcher dispatcher)
    {
        if (_heartbeatCancellation is not null)
            return;
        _heartbeatCancellation = new CancellationTokenSource();
        Record("dispatcher.probe.started");
        _ = ProbeDispatcherAsync(dispatcher, _heartbeatCancellation.Token);
    }

    private async Task ProbeDispatcherAsync(Dispatcher dispatcher, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try { await Task.Delay(TimeSpan.FromSeconds(3), token).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }

            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            try { _ = dispatcher.BeginInvoke(new Action(() => completion.TrySetResult())); }
            catch (Exception ex) when (ex is InvalidOperationException or TaskCanceledException) { return; }

            Task completed = await Task.WhenAny(completion.Task, Task.Delay(TimeSpan.FromSeconds(2), token))
                .ConfigureAwait(false);
            if (completed != completion.Task &&
                Interlocked.Exchange(ref _dispatcherDelayReported, 1) == 0)
            {
                Record("dispatcher.delayed", reason: "probe-timeout");
            }
            else if (completed == completion.Task)
            {
                if (Interlocked.Exchange(ref _dispatcherDelayReported, 0) != 0)
                    Record("dispatcher.responsive");
                else if (Interlocked.Increment(ref _successfulProbeCount) % 4 == 0)
                    Record("dispatcher.responsive", reason: "periodic-probe");
            }
        }
    }

    private async Task WriteLoopAsync()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            if (File.Exists(_path) && new FileInfo(_path).Length > 512 * 1024)
                File.Move(_path, _path + ".previous", overwrite: true);
            await using var stream = new FileStream(_path, FileMode.Append, FileAccess.Write,
                FileShare.ReadWrite, 4096, FileOptions.Asynchronous | FileOptions.WriteThrough);
            await using var writer = new StreamWriter(stream, new UTF8Encoding(false));
            await foreach (string line in _entries.Reader.ReadAllAsync().ConfigureAwait(false))
            {
                await writer.WriteLineAsync(line).ConfigureAwait(false);
                await writer.FlushAsync().ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException)
        {
            Debug.WriteLine($"PassLock diagnostics writer stopped ({ex.GetType().Name}).");
        }
    }

    private static string Token(string value) =>
        new(value.Where(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.').Take(64).ToArray());

    public void Dispose()
    {
        _heartbeatCancellation?.Cancel();
        _heartbeatCancellation?.Dispose();
        _entries.Writer.TryComplete();
    }
}
