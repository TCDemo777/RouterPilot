using RouterPilot.Models;

namespace RouterPilot.Services;

internal static class AdGuardConnectionRecoveryPolicy
{
    internal enum AttemptResult { Recovered, Retry, Stop }
    // Bounded retry budget for transient initialisation failures. The normal
    // dashboard refresh remains the long-term recovery mechanism.
    internal static IReadOnlyList<TimeSpan> Delays { get; } =
    [
        TimeSpan.FromSeconds(2),
        TimeSpan.FromSeconds(5),
        TimeSpan.FromSeconds(10),
        TimeSpan.FromSeconds(20),
        TimeSpan.FromSeconds(30),
        TimeSpan.FromSeconds(30)
    ];

    internal static bool ShouldRetry(AdGuardAvailabilityState state) =>
        state == AdGuardAvailabilityState.Unavailable;

    internal static async Task<bool> RunAsync(
        Func<int, CancellationToken, Task<AttemptResult>> attempt,
        CancellationToken cancellationToken,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        ArgumentNullException.ThrowIfNull(attempt);
        delay ??= Task.Delay;
        for (int index = 0; index < Delays.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await delay(Delays[index], cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            AttemptResult result = await attempt(index + 1, cancellationToken).ConfigureAwait(false);
            if (result == AttemptResult.Recovered) return true;
            if (result == AttemptResult.Stop) return false;
        }
        return false;
    }
}
