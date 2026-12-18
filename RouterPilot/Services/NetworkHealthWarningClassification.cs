using RouterPilot.Models;

namespace RouterPilot.Services;

/// <summary>Classifies weak wireless signal observations as informational, not health warnings.</summary>
public static class NetworkHealthWarningClassification
{
    public static bool IsWeakWifiSignalOnly(NetworkHealthIssue issue) =>
        IsWeakWifiSignalOnly(issue.Id, issue.Subsystem, issue.Title, issue.Description);

    public static bool IsWeakWifiSignalOnly(string id, string subsystem, string title, string detail)
    {
        string text = $"{id} {subsystem} {title} {detail}";
        bool wireless = Contains(text, "wi-fi") || Contains(text, "wifi") ||
            Contains(text, "wireless") || Contains(text, "wlan") || Contains(text, "rssi");
        bool weakQuality = Contains(text, "weak") || Contains(text, "poor") || Contains(text, "low");
        bool signalQuality = Contains(text, "signal") || Contains(text, "rssi") ||
            Contains(text, "link quality") || Contains(text, "wireless link");
        bool weakSignal = weakQuality && signalQuality;
        return wireless && weakSignal;
    }

    public static bool IsWeakWifiSignalWarning(AppNotification notification) =>
        notification.Category == NotificationCategory.NetworkHealth &&
        (notification.Severity is NotificationSeverity.Warning or NotificationSeverity.Error) &&
        IsWeakWifiSignalOnly(notification.Title, notification.Category.ToString(), notification.Title, notification.Message);

    private static bool Contains(string value, string term) => value.Contains(term, StringComparison.OrdinalIgnoreCase);
}
