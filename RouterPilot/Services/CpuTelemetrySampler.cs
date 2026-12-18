using System.Globalization;
using System.Linq;

namespace RouterPilot.Services;

internal enum CpuTelemetryState
{
    Pending,
    Available,
    Stale,
    Unavailable
}

internal readonly record struct CpuTelemetryObservation(
    CpuTelemetryState State,
    double? UsagePercent,
    int? LogicalProcessorCount);

/// <summary>Calculates CPU utilisation from successive authoritative /proc/stat counters.</summary>
internal sealed class CpuTelemetrySampler
{
    private readonly object _sync = new();
    private CpuTickSnapshot? _previous;
    private double? _lastUsage;

    public CpuTelemetryObservation Observe(string output)
    {
        if (!TryParse(output, out CpuTickSnapshot current, out int? cores))
            return Failure(cores: null);

        lock (_sync)
        {
            double? usage = null;
            if (_previous is CpuTickSnapshot previous &&
                current.TotalTicks >= previous.TotalTicks &&
                current.IdleTicks >= previous.IdleTicks)
            {
                ulong totalDelta = current.TotalTicks - previous.TotalTicks;
                ulong idleDelta = current.IdleTicks - previous.IdleTicks;
                if (totalDelta > 0 && idleDelta <= totalDelta)
                {
                    usage = Math.Clamp(
                        (1d - idleDelta / (double)totalDelta) * 100d,
                        0d,
                        100d);
                    _lastUsage = usage;
                }
            }

            _previous = current;
            return usage is double measured
                ? new(CpuTelemetryState.Available, measured, cores)
                : _lastUsage is double last
                    ? new(CpuTelemetryState.Stale, last, cores)
                    : new(CpuTelemetryState.Pending, null, cores);
        }
    }

    public CpuTelemetryObservation ResolvePending() => Failure(cores: null);

    private CpuTelemetryObservation Failure(int? cores)
    {
        lock (_sync)
        {
            return _lastUsage is double last
                ? new(CpuTelemetryState.Stale, last, cores)
                : new(CpuTelemetryState.Unavailable, null, cores);
        }
    }

    private static bool TryParse(
        string output,
        out CpuTickSnapshot snapshot,
        out int? logicalProcessorCount)
    {
        snapshot = default;
        logicalProcessorCount = null;
        string[] lines = output.Split(
            new[] { '\r', '\n' },
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        string? cpuLine = lines.FirstOrDefault(
            line => line.StartsWith("cpu ", StringComparison.Ordinal));
        if (cpuLine is null)
            return false;

        string[] fields = cpuLine.Split(
            (char[]?)null,
            StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length < 5)
            return false;

        int tickCount = Math.Min(fields.Length - 1, 8);
        var ticks = new ulong[tickCount];
        for (int index = 0; index < tickCount; index++)
        {
            if (!ulong.TryParse(fields[index + 1], NumberStyles.None,
                    CultureInfo.InvariantCulture, out ticks[index]))
                return false;
        }

        ulong total = 0;
        foreach (ulong tick in ticks)
            total += tick;
        ulong idle = ticks[3] + (ticks.Length > 4 ? ticks[4] : 0);
        if (total == 0 || idle > total)
            return false;

        foreach (string line in lines)
        {
            if (int.TryParse(line, NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out int cores) && cores > 0)
            {
                logicalProcessorCount = cores;
                break;
            }
        }

        snapshot = new(total, idle);
        return true;
    }

    private readonly record struct CpuTickSnapshot(ulong TotalTicks, ulong IdleTicks);
}
