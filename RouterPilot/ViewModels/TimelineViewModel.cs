using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using Microsoft.Extensions.DependencyInjection;
using RouterPilot.Models;
using RouterPilot.Services;

namespace RouterPilot.ViewModels;

public partial class TimelineViewModel : ObservableObject
{
    private readonly ActivityLogService _activity;
    private readonly TimelineService _timeline;
    private readonly NotificationService _notifications;
    private readonly ObservableCollection<ActivityLogEntry> _visible = new();
    private readonly ICollectionView _view;

    public TimelineViewModel(ActivityLogService activity, TimelineService timeline, NotificationService notifications)
    {
        _activity = activity;
        _timeline = timeline;
        _notifications = notifications;
        Entries = activity.Entries;
        _view = CollectionViewSource.GetDefaultView(_visible);
        _view.Filter = Matches;
        _activity.Changed += Activity_Changed;
        _notifications.PropertyChanged += Notifications_PropertyChanged;
        RebuildVisible();
    }

    public ObservableCollection<ActivityLogEntry> Entries { get; }
    public ICollectionView EventsView => _view;
    public string[] QuickFilters { get; } = ["All activity", "Notifications", "Dev only", "Everything"];
    public string[] Categories { get; } = ["All categories", "Devices", "Wi-Fi", "Network", "Internet connectivity", "DNS & Protection", "VPN", "Configuration", "Schedules", "Maintenance", "Router & System", "Application", "Security"];
    public string[] Severities { get; } = ["All levels", "Information", "Success", "Warning", "Error", "Debug", "Trace"];
    public string[] DateRanges { get; } = ["All retained history", "Today", "Last 24 hours", "Last 7 days", "Last 30 days"];

    [ObservableProperty] private string selectedQuickFilter = "All activity";
    [ObservableProperty] private string selectedCategory = "All categories";
    [ObservableProperty] private string selectedSeverity = "All levels";
    [ObservableProperty] private string selectedDateRange = "All retained history";
    [ObservableProperty] private string searchText = string.Empty;
    [ObservableProperty] private bool isLive = true;
    [ObservableProperty] private int newEntryCount;

    public string LiveStatus => IsLive ? "Live" : "Paused";
    public string LiveActionText => IsLive ? "Pause feed" : "Resume feed";
    public string PendingEntriesText => NewEntryCount == 1 ? "1 new event" : $"{NewEntryCount:N0} new events";
    public int EventsToday => Entries.Count(item => item.Timestamp.ToLocalTime().Date == DateTime.Today && IsInSummaryScope(item));
    public int WarningCount => Entries.Count(item => item.Severity == "Warning" && IsInSummaryScope(item));
    public int ErrorCount => Entries.Count(item => item.Severity == "Error" && IsInSummaryScope(item));
    public string ResultCountText => $"Showing {EventsView.Cast<ActivityLogEntry>().Count():N0} of {Entries.Count:N0} retained events across the available activity sources.";
    public Visibility EmptyStateVisibility => EventsView.IsEmpty ? Visibility.Visible : Visibility.Collapsed;
    public Visibility NotificationActionsVisibility => SelectedQuickFilter == "Notifications" ? Visibility.Visible : Visibility.Collapsed;
    public Visibility DeveloperActionsVisibility => SelectedQuickFilter == "Dev only" ? Visibility.Visible : Visibility.Collapsed;
    public string EmptyStateText => Entries.Count == 0
        ? "No events have been recorded in the available histories yet."
        : "No events match these filters.";

    public void SetNavigationFilters(string? quickFilter, string? category)
    {
        SelectedQuickFilter = string.IsNullOrWhiteSpace(quickFilter) ? "All activity" : quickFilter;
        SelectedCategory = string.IsNullOrWhiteSpace(category) ? "All categories" : category;
        SelectedSeverity = "All levels";
        SelectedDateRange = "All retained history";
        SearchText = string.Empty;
    }

    partial void OnSelectedQuickFilterChanged(string value)
    {
        OnPropertyChanged(nameof(NotificationActionsVisibility));
        OnPropertyChanged(nameof(DeveloperActionsVisibility));
        RefreshFilter();
    }
    partial void OnSelectedCategoryChanged(string value) => RefreshFilter();
    partial void OnSelectedSeverityChanged(string value) => RefreshFilter();
    partial void OnSelectedDateRangeChanged(string value) => RefreshFilter();
    partial void OnSearchTextChanged(string value) => RefreshFilter();
    partial void OnIsLiveChanged(bool value)
    {
        OnPropertyChanged(nameof(LiveStatus));
        OnPropertyChanged(nameof(LiveActionText));
        if (value) { NewEntryCount = 0; RebuildVisible(); _view.Refresh(); }
    }

    [RelayCommand]
    private void ToggleDetails(ActivityLogEntry? entry)
    {
        if (entry is not null) entry.IsExpanded = !entry.IsExpanded;
    }

    [RelayCommand]
    private Task MarkNotificationReadAsync(ActivityLogEntry? entry) => entry?.NotificationRecord is { } notification
        ? _notifications.MarkReadAsync(notification)
        : Task.CompletedTask;

    [RelayCommand]
    private Task MarkAllNotificationsReadAsync() => _notifications.MarkAllReadAsync();

    [RelayCommand]
    private async Task ClearNotificationsAsync()
    {
        if (MessageBox.Show("Permanently delete retained notification history? This does not clear activity, maintenance history or developer diagnostics.",
                "Delete notification history", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
            await _notifications.ClearAllAsync();
    }

    [RelayCommand]
    private void ClearDeveloperHistory()
    {
        if (MessageBox.Show("Clear the bounded in-memory developer diagnostic entries? Notification, maintenance and activity records will remain.",
                "Clear developer diagnostics", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
        {
            ((App)Application.Current).Services.GetRequiredService<IRouterPilotDevLog>().Clear();
            _activity.Refresh();
        }
    }

    [RelayCommand]
    private void ResetFilters()
    {
        SelectedQuickFilter = "All activity";
        SelectedCategory = "All categories";
        SelectedSeverity = "All levels";
        SelectedDateRange = "All retained history";
        SearchText = string.Empty;
    }

    [RelayCommand]
    private void JumpToLatest()
    {
        if (!IsLive) IsLive = true;
        NewEntryCount = 0;
    }

    [RelayCommand]
    private async Task ClearSessionActivityAsync()
    {
        if (MessageBox.Show("This removes only session activity observations. Notification, maintenance and developer history will remain unchanged. Continue?",
                "Clear session activity", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
            await _timeline.ClearAsync();
    }

    [RelayCommand]
    private async Task ExportAsync()
    {
        var dialog = new SaveFileDialog { Filter = "CSV (*.csv)|*.csv|Text (*.txt)|*.txt", FileName = "RouterPilot_Activity_" + DateTime.Now.ToString("yyyy-MM-dd_HHmm") };
        if (dialog.ShowDialog() != true) return;
        ActivityLogEntry[] rows = EventsView.Cast<ActivityLogEntry>().ToArray();
        if (rows.Length == 0) return;
        static string Safe(string? value) => RouterPilotDevLog.Sanitize(value);
        string output;
        if (Path.GetExtension(dialog.FileName).Equals(".txt", StringComparison.OrdinalIgnoreCase))
            output = string.Join(Environment.NewLine + Environment.NewLine, rows.Select(item => $"{item.TimestampDisplay} · {item.Category} · {item.Severity}\n{Safe(item.Title)}\n{Safe(item.Description)}"));
        else
        {
            static string Esc(string value) => "\"" + value.Replace("\"", "\"\"") + "\"";
            output = string.Join(Environment.NewLine, new[] { "Timestamp,Category,Severity,Title,Description,Source" }.Concat(rows.Select(item => string.Join(',',
                Esc(item.Timestamp.ToString("O")), Esc(item.Category), Esc(item.Severity), Esc(Safe(item.Title)), Esc(Safe(item.Description)), Esc(Safe(item.Source))))));
        }
        await File.WriteAllTextAsync(dialog.FileName, output, new UTF8Encoding(false));
    }

    [RelayCommand]
    private void CopyFilteredEvents()
    {
        string value = string.Join(Environment.NewLine + Environment.NewLine, EventsView.Cast<ActivityLogEntry>()
            .Select(item => $"{item.TimestampDisplay} · {item.Category} · {item.Severity}\n{RouterPilotDevLog.Sanitize(item.Title)}\n{RouterPilotDevLog.Sanitize(item.Description)}"));
        if (value.Length > 0) try { Clipboard.SetText(value); } catch { }
    }

    private void Activity_Changed(object? sender, EventArgs e)
    {
        if (IsLive) { RebuildVisible(); _view.Refresh(); }
        else
        {
            var visibleIds = _visible.Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
            NewEntryCount = Entries.Count(item => !visibleIds.Contains(item.Id));
            OnPropertyChanged(nameof(ResultCountText));
        }
        NotifySummary();
    }

    private void Notifications_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(NotificationService.UnreadCount)) NotifySummary();
    }

    private void RebuildVisible()
    {
        var desiredIds = Entries.Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
        for (int index = _visible.Count - 1; index >= 0; index--)
            if (!desiredIds.Contains(_visible[index].Id)) _visible.RemoveAt(index);

        for (int index = 0; index < Entries.Count; index++)
        {
            ActivityLogEntry entry = Entries[index];
            int existingIndex = _visible.IndexOf(entry);
            if (existingIndex < 0) _visible.Insert(Math.Min(index, _visible.Count), entry);
            else if (existingIndex != index) _visible.Move(existingIndex, index);
        }
        NewEntryCount = 0;
        OnPropertyChanged(nameof(EmptyStateVisibility));
        OnPropertyChanged(nameof(EmptyStateText));
        OnPropertyChanged(nameof(ResultCountText));
    }

    private void RefreshFilter()
    {
        _view.Refresh();
        OnPropertyChanged(nameof(EmptyStateVisibility));
        OnPropertyChanged(nameof(EmptyStateText));
        OnPropertyChanged(nameof(ResultCountText));
    }

    private bool Matches(object item)
    {
        if (item is not ActivityLogEntry entry) return false;
        bool quick = SelectedQuickFilter switch
        {
            "Notifications" => entry.HasNotification,
            "Dev only" => entry.IsDeveloperEntry,
            "Everything" => true,
            _ => !entry.IsDeveloperEntry
        };
        if (!quick) return false;
        if (SelectedCategory != "All categories" && !string.Equals(SelectedCategory, entry.Category, StringComparison.OrdinalIgnoreCase)) return false;
        if (SelectedSeverity != "All levels" && !string.Equals(SelectedSeverity, entry.Severity, StringComparison.OrdinalIgnoreCase)) return false;
        DateTime local = entry.Timestamp.ToLocalTime().DateTime;
        DateTime now = DateTime.Now;
        if (SelectedDateRange == "Today" && local.Date != now.Date) return false;
        if (SelectedDateRange == "Last 24 hours" && entry.Timestamp < DateTimeOffset.Now.AddHours(-24)) return false;
        if (SelectedDateRange == "Last 7 days" && entry.Timestamp < DateTimeOffset.Now.AddDays(-7)) return false;
        if (SelectedDateRange == "Last 30 days" && entry.Timestamp < DateTimeOffset.Now.AddDays(-30)) return false;
        string query = SearchText.Trim();
        return query.Length == 0 || string.Join(" ", entry.Title, entry.Description, entry.Category, entry.Source, entry.RelatedIdentity, entry.OperationId, entry.TechnicalDetails)
            .Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    private bool IsInSummaryScope(ActivityLogEntry item) => SelectedQuickFilter switch
    {
        "Notifications" => item.HasNotification,
        "Dev only" => item.IsDeveloperEntry,
        "Everything" => true,
        _ => !item.IsDeveloperEntry
    };

    private void NotifySummary()
    {
        OnPropertyChanged(nameof(EventsToday)); OnPropertyChanged(nameof(WarningCount));
        OnPropertyChanged(nameof(ErrorCount)); OnPropertyChanged(nameof(ResultCountText));
    }
}
