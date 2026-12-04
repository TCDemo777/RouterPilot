using System.Diagnostics;
using System.IO;
using System.Text;

namespace RouterPilot.Services;

/// <summary>Small, sanitised diagnostics available before the main window is created.</summary>
internal static class StartupDiagnostics
{
    private static readonly object Gate = new();

    public static void Write(string message)
    {
        string safeMessage = RouterPilotDevLog.Sanitize(message);
        if (safeMessage.Length == 0)
            return;

        try
        {
            string directory = new ApplicationDataPathProvider().CurrentPath;
            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, "startup-diagnostics.log");
            string entry = $"{DateTimeOffset.UtcNow:O} {safeMessage}{Environment.NewLine}";

            lock (Gate)
            {
                if (File.Exists(path) && new FileInfo(path).Length > 256 * 1024)
                    File.WriteAllText(path, string.Empty, Encoding.UTF8);
                File.AppendAllText(path, entry, Encoding.UTF8);
            }
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Debug.WriteLine($"Startup diagnostics could not be written ({exception.GetType().Name}). {safeMessage}");
        }
    }
}
