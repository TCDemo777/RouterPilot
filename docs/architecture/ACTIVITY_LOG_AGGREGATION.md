# Activity & Logs aggregation

Activity & Logs is a unified read-only projection over RouterPilot's existing event stores. It does not replace them with a new database or move/delete history.

| Source | Existing retention | Projection |
| --- | --- | --- |
| `TimelineService` | Up to 1,000 events in the current application session | User-facing state transitions and verified operation results |
| `NotificationService` | Up to 500 records in `notifications.json` | Issued notification history and acknowledgement state |
| `MaintenanceHistoryService` | Up to 50 records in `maintenance-history.json` | Completed, failed, and cancelled maintenance outcomes |
| `DiagnosticsHistoryService` | Up to 50 records in the current session | Diagnostic execution results |
| `IRouterPilotDevLog` | Up to 5,000 entries in memory | Developer-only diagnostic entries |

The activity timeline previously appeared inactive because it read only the session-local `TimelineService`, had no persistent history, and only a limited set of state transitions published to it. The aggregator now projects the existing retained notification and maintenance histories and bounded developer diagnostics alongside timeline events.

Records with an existing shared operation identifier are presented once with their source classifications associated. Unrelated records remain separate. The aggregator keeps source stores authoritative, applies their existing retention policies, and does not import records on startup. Router context is shown as unrecorded when the original source has no router identity; the current router is never applied retrospectively.

Pausing Activity & Logs freezes only the displayed collection. Event producers and notification, maintenance, and developer logging continue. Opening the page does not acknowledge notifications. Clearing a source is explicit and scoped to that source; no source history is deleted during aggregation or migration.
