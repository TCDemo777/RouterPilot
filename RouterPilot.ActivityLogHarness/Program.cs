using System.IO;
using System.Windows.Threading;
using RouterPilot.Models;
using RouterPilot.Services;
using RouterPilot.ViewModels;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
        dispatcher.BeginInvoke(async () =>
        {
            try { await RunAsync(dispatcher); Console.WriteLine("Activity log fixtures passed."); }
            catch (Exception ex) { Console.Error.WriteLine(ex); Environment.ExitCode = 1; }
            finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
        });
        Dispatcher.Run();
    }

    private static async Task RunAsync(Dispatcher dispatcher)
    {
        string folder = Path.Combine(Path.GetTempPath(), "RouterPilotActivityHarness", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var paths = new ApplicationDataPathProvider();
            var timeline = new TimelineService(dispatcher, paths);
            var notifications = new NotificationService(dispatcher, applicationDataPaths: null, dataFolder: folder);
            var maintenance = new MaintenanceHistoryService(dispatcher, paths, Path.Combine(folder, "maintenance-history.json"));
            var diagnostics = new DiagnosticsHistoryService(dispatcher);
            var devLog = new RouterPilotDevLog(100);
            var activity = new ActivityLogService(dispatcher, timeline, notifications, maintenance, diagnostics, devLog);
            var viewModel = new TimelineViewModel(activity, timeline, notifications);

            Guid operation = Guid.Parse("c295bcc7-0671-4c79-8e28-6cd21265a51b");
            DateTimeOffset timestamp = new(2026, 12, 3, 17, 30, 0, TimeSpan.Zero);
            await maintenance.InitializeAsync();
            await maintenance.AddAsync(new MaintenanceHistoryEntry
            {
                Id = operation, Timestamp = timestamp, Action = MaintenanceAction.CreateBackup,
                Outcome = MaintenanceOutcome.Success, Message = "Configuration backup verified."
            });
            await diagnostics.AddAsync(DiagnosticExecutionOutcome.Success, "Configuration backup verified.",
                DiagnosticExecutionSource.Maintenance, outputPath: null, id: operation);
            await timeline.AddAsync(new TimelineEvent
            {
                Timestamp = timestamp, Category = TimelineCategory.Maintenance,
                EventType = TimelineEventType.MaintenanceCompleted, Title = "Router backup completed",
                Message = "Configuration backup verified.", Severity = TimelineSeverity.Success,
                CorrelationId = operation.ToString("N")
            });
            await notifications.AddAsync(new AppNotification
            {
                Timestamp = timestamp.AddSeconds(1), Title = "Router backup completed",
                Message = "Configuration backup verified.", Severity = NotificationSeverity.Success,
                Category = NotificationCategory.System, DeduplicationKey = "Maintenance-CreateBackup-" + operation
            });
            devLog.Write(RouterPilotDevLogCategory.Router, "Harness", "token=fixture AA:BB:CC:DD:EE:FF", RouterPilotDevLogLevel.Error);
            activity.Refresh();

            Require(activity.Entries.Count == 2, "Correlated activity, maintenance and notification sources should be one row plus one developer row.");
            ActivityLogEntry correlated = activity.Entries.Single(entry => entry.HasNotification);
            Require(correlated.CorrelationId == operation.ToString("N"), "The operation correlation was not preserved.");
            Require((correlated.Kind & ActivityLogKind.Diagnostic) != 0, "Correlated diagnostics were not associated with the operation.");
            Require(correlated.Timestamp == timestamp, "The original activity timestamp was not retained.");
            Require(correlated.NotificationRecord is not null && !correlated.IsNotificationRead, "Notification association/read state was lost.");
            Require(!activity.Entries.Single(entry => entry.IsDeveloperEntry).Description.Contains("fixture", StringComparison.OrdinalIgnoreCase) &&
                    !activity.Entries.Single(entry => entry.IsDeveloperEntry).Description.Contains("AA:BB", StringComparison.OrdinalIgnoreCase),
                "Developer event secrets or hardware identifiers were not sanitised.");

            viewModel.SelectedQuickFilter = "All activity";
            Require(viewModel.EventsView.Cast<ActivityLogEntry>().Count() == 1, "All activity should exclude developer diagnostics and deduplicate operation history.");
            viewModel.SelectedQuickFilter = "Notifications";
            Require(viewModel.EventsView.Cast<ActivityLogEntry>().Single().HasNotification, "Notifications filter omitted the correlated notification.");
            viewModel.SelectedCategory = "Maintenance";
            Require(viewModel.EventsView.Cast<ActivityLogEntry>().Count() == 1, "Category and quick filters did not combine.");
            viewModel.SelectedQuickFilter = "Dev only";
            viewModel.SelectedCategory = "Network";
            viewModel.SelectedSeverity = "Error";
            Require(viewModel.EventsView.Cast<ActivityLogEntry>().Single().IsDeveloperEntry, "Dev-only severity/category filtering failed.");
            viewModel.SelectedQuickFilter = "Everything";
            viewModel.SelectedCategory = "All categories";
            viewModel.SelectedSeverity = "All levels";
            Require(viewModel.EventsView.Cast<ActivityLogEntry>().Count() == 2, "Everything filter omitted a source class.");

            viewModel.IsLive = false;
            int visibleBeforePause = viewModel.EventsView.Cast<ActivityLogEntry>().Count();
            await timeline.AddAsync(new TimelineEvent
            {
                Category = TimelineCategory.Network, EventType = TimelineEventType.NetworkIssueDetected,
                Title = "Network warning fixture", Message = "Fixture warning.", Severity = TimelineSeverity.Warning
            });
            activity.Refresh();
            Require(viewModel.EventsView.Cast<ActivityLogEntry>().Count() == visibleBeforePause, "Pausing the display should freeze visible rows.");
            Require(viewModel.NewEntryCount > 0, "Paused display did not report incoming entries.");
            viewModel.IsLive = true;
            Require(viewModel.EventsView.Cast<ActivityLogEntry>().Count() == visibleBeforePause + 1, "Resuming did not publish queued entries.");

            await notifications.FlushAsync();
            await notifications.DisposeAsync();
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
