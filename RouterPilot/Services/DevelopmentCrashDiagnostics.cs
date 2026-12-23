using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

namespace RouterPilot.Services;

/// <summary>
/// Temporary, Debug-only crash and Applications lifecycle trace. Each record is
/// flushed to a local file so a process exit does not discard buffered output.
/// This helper must never throw into the operation it is observing.
/// </summary>
internal static class DevelopmentCrashDiagnostics
{
#if DEBUG
    private static readonly object Gate = new();
    private static long _sequence;
#endif

    public static string LogPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "RouterPilot", "analytics-crash-diagnostics.log");

    public static void Write(string category, string message)
    {
#if DEBUG
        try
        {
            string logPath = LogPath;
            string? directory = Path.GetDirectoryName(logPath);
            if (string.IsNullOrWhiteSpace(directory))
                return;

            string executable = Environment.ProcessPath ?? "<unavailable>";
            string version = Assembly.GetEntryAssembly()?.GetName().Version?.ToString() ?? "<unavailable>";
            string redacted = Redact(message ?? string.Empty);
            string entry = $"[{DateTimeOffset.UtcNow:O}] #{Interlocked.Increment(ref _sequence):D6} " +
                           $"pid={Environment.ProcessId} config=Debug version={version} exe={executable} event={category}{Environment.NewLine}" +
                           redacted + Environment.NewLine;

            lock (Gate)
            {
                Directory.CreateDirectory(directory);
                using var stream = new FileStream(logPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite,
                    bufferSize: 4096, FileOptions.WriteThrough);
                using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                writer.Write(entry);
                writer.Flush();
                stream.Flush(flushToDisk: true);
            }
        }
        catch (Exception diagnosticFailure)
        {
            try { Debug.WriteLine($"Crash diagnostics write failed: {diagnosticFailure.GetType().Name}"); }
            catch { }
        }
#endif
    }

    public static void WriteException(string category, Exception exception)
    {
#if DEBUG
        try
        {
            Write(category, exception.ToString());
        }
        catch
        {
            // Even formatting a hostile exception must not affect the app.
        }
#endif
    }

    private static string Redact(string value)
    {
        try
        {
            string safe = DiagnosticRedactor.RedactForExport(value);
            safe = Regex.Replace(safe, "(?i)\\b(https?)://[^\\s\\\"'<>]+", "$1://[redacted-endpoint]");
            safe = Regex.Replace(safe, "(?i)(?<![0-9a-f:])(?:[0-9a-f]{1,4}:){2,7}[0-9a-f]{0,4}(?![0-9a-f:])", "[redacted-ipv6]");
            return safe;
        }
        catch
        {
            return "[diagnostic message omitted because redaction failed]";
        }
    }
}
