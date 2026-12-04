using RouterPilot.Models;

namespace RouterPilot.ViewModels;

public static class ActivityLogFilter
{
    public static bool Matches(
        ActivityLogEntry entry,
        string view,
        bool includeDeveloperMessages,
        IReadOnlyCollection<string> categories,
        IReadOnlyCollection<string> severities,
        string dateRange,
        string? search,
        DateTimeOffset now)
    {
        bool isDeveloperOnly = entry.IsDeveloperEntry && (entry.Kind & (ActivityLogKind.Activity | ActivityLogKind.Notification | ActivityLogKind.Maintenance)) == 0;
        bool viewMatch = view switch
        {
            "Notifications" => entry.HasNotification,
            "Dev only" => entry.IsDeveloperEntry,
            _ => !isDeveloperOnly || includeDeveloperMessages
        };
        if (!viewMatch || !categories.Contains(entry.Category, StringComparer.OrdinalIgnoreCase) ||
            !severities.Contains(entry.Severity, StringComparer.OrdinalIgnoreCase))
            return false;

        DateTime local = entry.Timestamp.ToLocalTime().DateTime;
        DateTimeOffset instantNow = now;
        if (dateRange == "Today" && local.Date != instantNow.LocalDateTime.Date) return false;
        if (dateRange == "Last 24 hours" && entry.Timestamp < instantNow.AddHours(-24)) return false;
        if (dateRange == "Last 7 days" && entry.Timestamp < instantNow.AddDays(-7)) return false;
        if (dateRange == "Last 30 days" && entry.Timestamp < instantNow.AddDays(-30)) return false;

        string query = search?.Trim() ?? string.Empty;
        return query.Length == 0 || string.Join(" ", entry.Title, entry.Description, entry.Category, entry.Source,
                entry.RelatedIdentity, entry.OperationId, entry.TechnicalDetails)
            .Contains(query, StringComparison.OrdinalIgnoreCase);
    }
}
