using System;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Threading;
using RouterPilot.Models;

namespace RouterPilot.Services;

/// <summary>
/// Unifies existing activity, notification, maintenance and diagnostic stores for presentation.
/// Source stores remain authoritative and retain their existing persistence and retention policies.
/// </summary>
public sealed class ActivityLogService
{
    private const int MaximumPresentationEntries = 7000;
    private readonly Dispatcher _dispatcher;
    private readonly TimelineService _timeline;
    private readonly NotificationService _notifications;
    private readonly MaintenanceHistoryService _maintenance;
    private readonly DiagnosticsHistoryService _diagnostics;
    private readonly IRouterPilotDevLog _developerLog;
    private bool _rebuildQueued;

    public ActivityLogService(Dispatcher dispatcher, TimelineService timeline,
        NotificationService notifications, MaintenanceHistoryService maintenance,
        DiagnosticsHistoryService diagnostics, IRouterPilotDevLog developerLog)
    {
        _dispatcher = dispatcher;
        _timeline = timeline;
        _notifications = notifications;
        _maintenance = maintenance;
        _diagnostics = diagnostics;
        _developerLog = developerLog;
        Entries = new ObservableCollection<ActivityLogEntry>();

        _timeline.Changed += SourceChanged;
        ((INotifyCollectionChanged)_notifications.Notifications).CollectionChanged += SourceCollectionChanged;
        _notifications.PropertyChanged += SourcePropertyChanged;
        _maintenance.Changed += SourceChanged;
        _diagnostics.HistoryChanged += SourceChanged;
        _developerLog.EntryAdded += DeveloperLog_EntryAdded;
    }

    public ObservableCollection<ActivityLogEntry> Entries { get; }
    public event EventHandler? Changed;

    public void Refresh() => Rebuild();

    private void SourceChanged(object? sender, EventArgs e) => QueueRebuild();
    private void SourceCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => QueueRebuild();
    private void SourcePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(NotificationService.UnreadCount) or null)
            QueueRebuild();
    }
    private void DeveloperLog_EntryAdded(object? sender, RouterPilotDevLogEntry e) => QueueRebuild();

    private void QueueRebuild()
    {
        if (!_dispatcher.CheckAccess())
        {
            _dispatcher.BeginInvoke(QueueRebuild, DispatcherPriority.DataBind);
            return;
        }
        if (_rebuildQueued) return;
        _rebuildQueued = true;
        _dispatcher.BeginInvoke(() =>
        {
            _rebuildQueued = false;
            Rebuild();
        }, DispatcherPriority.DataBind);
    }

    private void Rebuild()
    {
        if (!_dispatcher.CheckAccess())
        {
            _dispatcher.BeginInvoke(Rebuild, DispatcherPriority.DataBind);
            return;
        }

        var rows = _timeline.Events.Select(item => new ActivityLogEntry
        {
            Id = "activity:" + item.Id.ToString("N"), Timestamp = item.Timestamp,
            Title = Safe(item.Title), Description = Safe(item.Message), Category = ActivityCategory(item.Category),
            Severity = item.Severity.ToString(), Source = item.Source ?? "RouterPilot activity",
            Kind = ActivityLogKind.Activity, CorrelationId = NormalizeCorrelation(item.CorrelationId),
            RelatedIdentity = Safe(item.RelatedEntityId), OperationId = Safe(item.CorrelationId),
            Result = item.CurrentState is null ? null : Safe(item.CurrentState),
            TechnicalDetails = BuildActivityDetails(item)
        });

        var notifications = _notifications.Notifications.Select(item => new ActivityLogEntry
        {
            Id = "notification:" + item.Id.ToString("N"), Timestamp = item.Timestamp,
            Title = Safe(item.Title), Description = Safe(item.Message), Category = NotificationCategoryName(item.Category),
            Severity = item.Severity.ToString(), Source = "Notification", Kind = ActivityLogKind.Notification,
            CorrelationId = ExtractCorrelation(item.DeduplicationKey), RelatedIdentity = item.CanViewDevice ? "Device event" : null,
            IsNotificationRead = item.IsRead, NotificationRecord = item, Result = item.IsRead ? "Acknowledged" : "Unread"
        });

        var maintenance = _maintenance.Entries.Select(item => new ActivityLogEntry
        {
            Id = "maintenance:" + item.Id.ToString("N"), Timestamp = item.Timestamp,
            Title = item.ActionDisplay, Description = Safe(item.Message), Category = "Maintenance",
            Severity = item.Outcome switch { MaintenanceOutcome.Error => "Error", MaintenanceOutcome.Cancelled => "Warning", _ => "Success" },
            Source = string.IsNullOrWhiteSpace(item.Source) ? "RouterPilot maintenance" : Safe(item.Source),
            Kind = ActivityLogKind.Maintenance, CorrelationId = item.Id.ToString("N"), Result = item.Outcome.ToString(),
            TechnicalDetails = item.OutputSizeBytes is long bytes ? $"Output size: {bytes:N0} bytes" : null
        });

        var diagnostics = _diagnostics.Entries.Select(item => new ActivityLogEntry
        {
            Id = "diagnostic:" + item.Id.ToString("N"),
            Timestamp = item.Timestamp, Title = item.Outcome == DiagnosticExecutionOutcome.Success ? "Diagnostics completed" : item.Outcome == DiagnosticExecutionOutcome.Cancelled ? "Diagnostics cancelled" : "Diagnostics failed",
            Description = Safe(item.Message), Category = "Maintenance", Severity = item.Outcome switch { DiagnosticExecutionOutcome.Error => "Error", DiagnosticExecutionOutcome.Cancelled => "Warning", _ => "Success" },
            Source = $"Diagnostics · {item.Source}", Kind = ActivityLogKind.Maintenance | ActivityLogKind.Diagnostic,
            CorrelationId = item.Id.ToString("N"), Result = item.Outcome.ToString()
        });

        var developer = _developerLog.Entries.Select(item => new ActivityLogEntry
        {
            Id = "developer:" + item.SequenceNumber, Timestamp = item.Timestamp,
            Title = string.IsNullOrWhiteSpace(item.Operation) ? item.Category.ToString() : Safe(item.Operation),
            Description = Safe(item.Message), Category = DeveloperCategory(item.Category),
            Severity = DeveloperSeverity(item.Level), Source = "Developer diagnostics · " + item.Category,
            Kind = ActivityLogKind.Developer, OperationId = item.Operation,
            Result = item.Outcome is null ? null : Safe(item.Outcome),
            TechnicalDetails = item.DurationMs is long ms ? $"Duration: {ms:N0} ms · Sequence: {item.SequenceNumber}" : $"Sequence: {item.SequenceNumber}"
        });

        var raw = rows.Concat(notifications).Concat(maintenance).Concat(diagnostics).Concat(developer).ToArray();
        var grouped = raw.Where(item => !string.IsNullOrWhiteSpace(item.CorrelationId))
            .GroupBy(item => item.CorrelationId!, StringComparer.OrdinalIgnoreCase)
            .Select(MergeCorrelated);
        var uncorrelated = raw.Where(item => string.IsNullOrWhiteSpace(item.CorrelationId));
        var ordered = grouped.Concat(uncorrelated)
            .OrderByDescending(item => item.Timestamp).Take(MaximumPresentationEntries).ToArray();
        Dictionary<string, ActivityLogEntry> existing = Entries.ToDictionary(item => item.Id, StringComparer.Ordinal);
        var desiredIds = ordered.Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
        for (int index = Entries.Count - 1; index >= 0; index--)
            if (!desiredIds.Contains(Entries[index].Id)) Entries.RemoveAt(index);

        for (int index = 0; index < ordered.Length; index++)
        {
            ActivityLogEntry incoming = ordered[index];
            if (existing.TryGetValue(incoming.Id, out ActivityLogEntry? current))
            {
                current.UpdateFrom(incoming);
                if (index < Entries.Count && ReferenceEquals(Entries[index], current)) continue;
                int oldIndex = Entries.IndexOf(current);
                if (oldIndex >= 0) Entries.Move(oldIndex, Math.Min(index, Entries.Count - 1));
                continue;
            }
            Entries.Insert(Math.Min(index, Entries.Count), incoming);
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private static ActivityLogEntry MergeCorrelated(IGrouping<string, ActivityLogEntry> group)
    {
        ActivityLogEntry[] items = group.ToArray();
        ActivityLogEntry primary = items.FirstOrDefault(item => (item.Kind & ActivityLogKind.Activity) != 0)
            ?? items.FirstOrDefault(item => (item.Kind & ActivityLogKind.Maintenance) != 0)
            ?? items[0];
        string[] details = items.Select(item => item.TechnicalDetails).Where(value => !string.IsNullOrWhiteSpace(value)).Distinct().ToArray()!;
        string[] descriptions = items.Select(item => item.Description).Where(value => !string.IsNullOrWhiteSpace(value)).Distinct().ToArray()!;
        string severity = items.Select(item => item.Severity).OrderByDescending(value => value switch { "Error" => 4, "Warning" => 3, "Success" => 2, _ => 1 }).First();
        return new ActivityLogEntry
        {
            Id = "correlated:" + group.Key, Timestamp = items.Min(item => item.Timestamp),
            Title = primary.Title, Description = descriptions.FirstOrDefault() ?? primary.Description,
            Category = primary.Category, Severity = severity,
            Source = string.Join(" · ", items.Select(item => item.Source).Distinct()),
            Kind = items.Aggregate((ActivityLogKind)0, (kind, item) => kind | item.Kind),
            CorrelationId = group.Key, RelatedIdentity = items.Select(item => item.RelatedIdentity).FirstOrDefault(value => !string.IsNullOrWhiteSpace(value)),
            OperationId = items.Select(item => item.OperationId).FirstOrDefault(value => !string.IsNullOrWhiteSpace(value)),
            Result = items.Select(item => item.Result).FirstOrDefault(value => !string.IsNullOrWhiteSpace(value)),
            TechnicalDetails = details.Length == 0 ? null : string.Join(Environment.NewLine, details),
            NotificationRecord = items.Select(item => item.NotificationRecord).FirstOrDefault(value => value is not null),
            IsNotificationRead = items.Where(item => item.HasNotification).All(item => item.IsNotificationRead)
        };
    }

    private static string? NormalizeCorrelation(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        return Guid.TryParse(value, out Guid id) ? id.ToString("N") : value.Trim();
    }

    private static string? ExtractCorrelation(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        MatchCollection matches = Regex.Matches(value, @"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}|[0-9a-fA-F]{32}");
        foreach (Match match in matches)
            if (Guid.TryParse(match.Value, out Guid id)) return id.ToString("N");
        return null;
    }

    private static string? BuildActivityDetails(TimelineEvent item)
    {
        string[] values = { item.EventType.ToString(), item.PreviousState is null ? "" : "Previous: " + item.PreviousState,
            item.CurrentState is null ? "" : "Current: " + item.CurrentState };
        string result = Safe(string.Join(" · ", values.Where(value => !string.IsNullOrWhiteSpace(value))));
        return result.Length == 0 ? null : result;
    }

    private static string ActivityCategory(TimelineCategory category) => category switch
    {
        TimelineCategory.Clients => "Devices", TimelineCategory.WiFi => "Wi-Fi",
        TimelineCategory.AdGuard or TimelineCategory.Protection => "DNS & Protection",
        TimelineCategory.Schedules => "Schedules", TimelineCategory.Maintenance or TimelineCategory.Backup => "Maintenance",
        TimelineCategory.Router or TimelineCategory.Network or TimelineCategory.Wan or TimelineCategory.Firewall => "Network",
        TimelineCategory.Vpn => "VPN", TimelineCategory.Diagnostics => "Maintenance", TimelineCategory.Security => "Security",
        TimelineCategory.Firmware or TimelineCategory.Performance or TimelineCategory.Lifecycle => "Router & System",
        _ => "Application"
    };

    private static string NotificationCategoryName(NotificationCategory category) => category switch
    {
        NotificationCategory.Device => "Devices", NotificationCategory.AdGuard => "DNS & Protection",
        NotificationCategory.Vpn => "VPN", NotificationCategory.Internet => "Internet connectivity",
        NotificationCategory.Network or NotificationCategory.NetworkHealth => "Network",
        NotificationCategory.Firmware or NotificationCategory.System or NotificationCategory.ApplicationUpdates => "Router & System",
        _ => "Application"
    };

    private static string DeveloperCategory(RouterPilotDevLogCategory category) => category switch
    {
        RouterPilotDevLogCategory.WiFi => "Wi-Fi", RouterPilotDevLogCategory.AdGuard => "DNS & Protection",
        RouterPilotDevLogCategory.VPN => "VPN", RouterPilotDevLogCategory.Router or RouterPilotDevLogCategory.RPC or RouterPilotDevLogCategory.Auth => "Network",
        RouterPilotDevLogCategory.System or RouterPilotDevLogCategory.Background => "Router & System",
        _ => "Application"
    };

    private static string DeveloperSeverity(RouterPilotDevLogLevel level) => level switch
    {
        RouterPilotDevLogLevel.Error => "Error", RouterPilotDevLogLevel.Warn => "Warning",
        RouterPilotDevLogLevel.Info => "Information", RouterPilotDevLogLevel.Debug => "Debug", _ => "Trace"
    };

    private static string Safe(string? value) => RouterPilotDevLog.Sanitize(value);
}
