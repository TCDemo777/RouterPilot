namespace RouterPilot.Services;

/// <summary>Explains a deliberate Debug single-instance exit without weakening the mutex safeguard.</summary>
public static class StartupInstanceConflictPresentation
{
    public const string DifferentExecutableMessage =
        "RouterPilot is already running from another executable. To protect your shared settings, credentials and background work, only one RouterPilot instance can run at a time.\n\n" +
        "Close the existing RouterPilot window or use its tray menu to exit it, then start debugging again.";
}
