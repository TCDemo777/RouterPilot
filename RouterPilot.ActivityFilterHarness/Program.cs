using RouterPilot.Models;
using RouterPilot.ViewModels;

var now = new DateTimeOffset(2026, 12, 4, 12, 0, 0, TimeSpan.Zero);
var ordinaryWifi = Entry("Wi-Fi", "Warning", now.AddHours(-2));
var ordinaryMaintenance = Entry("Maintenance", "Error", now.AddDays(-2));
var notificationDns = Entry("DNS & Protection", "Warning", now.AddHours(-1), ActivityLogKind.Notification);
var developerNetwork = Entry("Network", "Error", now.AddHours(-3), ActivityLogKind.Developer);
var correlatedMaintenanceDiagnostic = Entry("Maintenance", "Warning", now.AddHours(-1), ActivityLogKind.Maintenance | ActivityLogKind.Developer);

Check("All activity excludes developer diagnostics", Match(ordinaryWifi, "All activity", false, ["Wi-Fi"], ["Warning"], "All retained history") && !Match(developerNetwork, "All activity", false, ["Network"], ["Error"], "All retained history"));
Check("Include developer messages adds diagnostics without duplication", Match(developerNetwork, "All activity", true, ["Network"], ["Error"], "All retained history"));
Check("Correlated user-facing events remain in All activity", Match(correlatedMaintenanceDiagnostic, "All activity", false, ["Maintenance"], ["Warning"], "All retained history"));
Check("Notifications returns notification-associated events", Match(notificationDns, "Notifications", false, ["DNS & Protection"], ["Warning"], "All retained history") && !Match(ordinaryWifi, "Notifications", false, ["Wi-Fi"], ["Warning"], "All retained history"));
Check("Dev only returns developer diagnostics", Match(developerNetwork, "Dev only", false, ["Network"], ["Error"], "All retained history") && !Match(ordinaryMaintenance, "Dev only", false, ["Maintenance"], ["Error"], "All retained history"));
Check("Categories combine with OR", Match(ordinaryWifi, "All activity", false, ["Wi-Fi", "Maintenance"], ["Warning", "Error"], "All retained history") && Match(ordinaryMaintenance, "All activity", false, ["Wi-Fi", "Maintenance"], ["Warning", "Error"], "All retained history"));
Check("Severities combine with OR and category/severity groups combine with AND", Match(ordinaryMaintenance, "All activity", false, ["Maintenance", "Wi-Fi"], ["Warning", "Error"], "All retained history") && !Match(ordinaryMaintenance, "All activity", false, ["Maintenance"], ["Warning"], "All retained history"));
Check("Empty category or severity selections match nothing", !Match(ordinaryWifi, "All activity", false, [], ["Warning"], "All retained history") && !Match(ordinaryWifi, "All activity", false, ["Wi-Fi"], [], "All retained history"));
Check("Date and search filters combine", Match(ordinaryWifi, "All activity", false, ["Wi-Fi"], ["Warning"], "Last 24 hours", "signal", now) && !Match(ordinaryMaintenance, "All activity", false, ["Maintenance"], ["Error"], "Last 24 hours", "maintenance", now));

Console.WriteLine("PASS: 9 activity filter regression checks.");
return 0;

static ActivityLogEntry Entry(string category, string severity, DateTimeOffset timestamp, ActivityLogKind kind = ActivityLogKind.Activity) => new()
{
    Category = category,
    Severity = severity,
    Timestamp = timestamp,
    Title = category,
    Description = "Signal maintenance example",
    Kind = kind
};

static bool Match(ActivityLogEntry entry, string view, bool includeDeveloper, string[] categories, string[] severities, string period, string? search = null, DateTimeOffset? now = null) =>
    ActivityLogFilter.Matches(entry, view, includeDeveloper, categories, severities, period, search, now ?? DateTimeOffset.UtcNow);

static void Check(string name, bool passed)
{
    if (!passed) throw new InvalidOperationException($"Failed: {name}");
    Console.WriteLine($"PASS: {name}");
}
