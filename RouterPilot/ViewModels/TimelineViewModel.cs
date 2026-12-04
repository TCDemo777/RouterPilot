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
        foreach (string name in new[] { "All activity", "Notifications", "Dev only" })
            QuickFilterOptions.Add(new TimelineChoiceOption(name, name == "All activity"));
        foreach (string name in new[] { "Devices", "Wi-Fi", "Network", "Internet connectivity", "DNS & Protection", "VPN", "Router & System", "Maintenance", "Schedules", "Application", "Security" })
            CategoryOptions.Add(new TimelineFilterOption(name, true));
        foreach (string name in new[] { "Information", "Success", "Warning", "Error", "Debug", "Trace" })
            SeverityOptions.Add(new TimelineFilterOption(name, true, name is not ("Debug" or "Trace")));
        foreach (string name in new[] { "Today", "Last 24 hours", "Last 7 days", "Last 30 days", "All retained history" })
            DateRangeOptions.Add(new TimelineChoiceOption(name, name == "All retained history"));
        RebuildVisible();
    }

    public ObservableCollection<ActivityLogEntry> Entries { get; }
    public ICollectionView EventsView => _view;
    public ObservableCollection<TimelineChoiceOption> QuickFilterOptions { get; } = new();
    public ObservableCollection<TimelineFilterOption> CategoryOptions { get; } = new();
    public ObservableCollection<TimelineFilterOption> SeverityOptions { get; } = new();
    public ObservableCollection<TimelineChoiceOption> DateRangeOptions { get; } = new();

    [ObservableProperty] private string selectedQuickFilter = "All activity";
    [ObservableProperty] private string selectedDateRange = "All retained history";
    [ObservableProperty] private string searchText = string.Empty;
    [ObservableProperty] private bool isLive = true;
    [ObservableProperty] private int newEntryCount;
    [ObservableProperty] private bool includeDeveloperMessages;
    [ObservableProperty] private bool isFilterPanelExpanded;
    [ObservableProperty] private bool isAtLatest = true;

    public string LiveStatus => IsLive ? "Live" : "Paused";
    public string PendingEntriesText => NewEntryCount == 1 ? "1 new event" : $"{NewEntryCount:N0} new events";
    public Visibility JumpToLatestVisibility => !IsAtLatest || !IsLive || NewEntryCount > 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility PendingEntriesVisibility => NewEntryCount > 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility DeveloperSeverityVisibility => SelectedQuickFilter == "Dev only" || IncludeDeveloperMessages ? Visibility.Visible : Visibility.Collapsed;
    public Visibility IncludeDeveloperFilterVisibility => SelectedQuickFilter == "All activity" ? Visibility.Visible : Visibility.Collapsed;
    public bool IsSearchEmpty => string.IsNullOrEmpty(SearchText);
    public bool AreAllCategoriesSelected => CategoryOptions.All(option => option.IsOn);
    public bool AreAllSeveritiesSelected => SeverityOptions.All(option => option.IsOn);
    public bool HasActiveFilters => SelectedQuickFilter != "All activity" || IncludeDeveloperMessages || CategoryOptions.Any(option => !option.IsOn) || !AreAllSeveritiesSelected || SelectedDateRange != "All retained history" || !string.IsNullOrWhiteSpace(SearchText);
    public string FilterButtonText => HasActiveFilters ? "Filters • Active" : "Filters";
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
        foreach (var option in CategoryOptions) option.IsOn = string.IsNullOrWhiteSpace(category) || option.Name.Equals(category, StringComparison.OrdinalIgnoreCase);
        foreach (var option in SeverityOptions) option.IsOn = true;
        IncludeDeveloperMessages = false;
        SelectedDateRange = "All retained history";
        SearchText = string.Empty;
        SyncQuickChoice(); SyncDateChoice(); NotifyFilterOptions(); RefreshFilter();
    }

    partial void OnSelectedQuickFilterChanged(string value)
    {
        OnPropertyChanged(nameof(NotificationActionsVisibility));
        OnPropertyChanged(nameof(DeveloperActionsVisibility));
        OnPropertyChanged(nameof(DeveloperSeverityVisibility));
        OnPropertyChanged(nameof(IncludeDeveloperFilterVisibility));
        UpdateSeverityAvailability();
        SyncQuickChoice();
        NotifyActiveFilters();
        RefreshFilter();
    }
    partial void OnSelectedDateRangeChanged(string value) { SyncDateChoice(); NotifyActiveFilters(); RefreshFilter(); }
    partial void OnSearchTextChanged(string value) { OnPropertyChanged(nameof(IsSearchEmpty)); NotifyActiveFilters(); RefreshFilter(); }
    partial void OnIncludeDeveloperMessagesChanged(bool value) { OnPropertyChanged(nameof(DeveloperSeverityVisibility)); UpdateSeverityAvailability(); NotifyActiveFilters(); RefreshFilter(); }
    partial void OnIsAtLatestChanged(bool value) => OnPropertyChanged(nameof(JumpToLatestVisibility));
    partial void OnNewEntryCountChanged(int value) { OnPropertyChanged(nameof(PendingEntriesText)); OnPropertyChanged(nameof(JumpToLatestVisibility)); OnPropertyChanged(nameof(PendingEntriesVisibility)); }
    partial void OnIsLiveChanged(bool value)
    {
        OnPropertyChanged(nameof(LiveStatus));
        OnPropertyChanged(nameof(JumpToLatestVisibility));
        if (value) { NewEntryCount = 0; RebuildVisible(); _view.Refresh(); }
    }

    public void ToggleCategory(TimelineFilterOption? option) { if (option is null) return; option.IsOn = !option.IsOn; NotifyFilterOptions(); RefreshFilter(); }
    public void ToggleSeverity(TimelineFilterOption? option) { if (option is null) return; option.IsOn = !option.IsOn; NotifyFilterOptions(); RefreshFilter(); }
    public void SelectAllCategories(bool selected) { foreach (var option in CategoryOptions) option.IsOn = selected; NotifyFilterOptions(); RefreshFilter(); }
    public void SelectAllSeverities(bool selected) { foreach (var option in SeverityOptions) option.IsOn = selected; NotifyFilterOptions(); RefreshFilter(); }
    public void SelectQuickFilter(TimelineChoiceOption? option) { if (option is not null) SelectedQuickFilter = option.Name; }
    public void SelectDateRange(TimelineChoiceOption? option) { if (option is not null) SelectedDateRange = option.Name; }
    public void ToggleFilterPanel() => IsFilterPanelExpanded = !IsFilterPanelExpanded;
    public void SetAtLatest(bool value) => IsAtLatest = value;

    private void SyncQuickChoice() { foreach (var option in QuickFilterOptions) option.IsSelected = option.Name == SelectedQuickFilter; }
    private void SyncDateChoice() { foreach (var option in DateRangeOptions) option.IsSelected = option.Name == SelectedDateRange; }
    private void NotifyActiveFilters() { OnPropertyChanged(nameof(HasActiveFilters)); OnPropertyChanged(nameof(FilterButtonText)); }
    private void NotifyFilterOptions()
    {
        OnPropertyChanged(nameof(AreAllCategoriesSelected)); OnPropertyChanged(nameof(AreAllSeveritiesSelected));
        NotifyActiveFilters();
    }
    private void UpdateSeverityAvailability()
    {
        bool showDeveloperLevels = SelectedQuickFilter == "Dev only" || IncludeDeveloperMessages;
        foreach (var option in SeverityOptions)
            option.IsAvailable = option.Name is not ("Debug" or "Trace") || showDeveloperLevels;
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
        foreach (var option in CategoryOptions) option.IsOn = true;
        foreach (var option in SeverityOptions) option.IsOn = true;
        IncludeDeveloperMessages = false;
        SelectedDateRange = "All retained history";
        SearchText = string.Empty;
        NotifyFilterOptions();
        RefreshFilter();
    }

    [RelayCommand]
    public void JumpToLatest()
    {
        RebuildVisible();
        _view.Refresh();
        NewEntryCount = 0;
        IsAtLatest = true;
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
            NewEntryCount = Entries.Count(item => !visibleIds.Contains(item.Id) && Matches(item));
            OnPropertyChanged(nameof(JumpToLatestVisibility));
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
        if (!IsLive)
        {
            var visibleIds = _visible.Select(entry => entry.Id).ToHashSet(StringComparer.Ordinal);
            NewEntryCount = Entries.Count(entry => !visibleIds.Contains(entry.Id) && Matches(entry));
        }
        OnPropertyChanged(nameof(EmptyStateVisibility));
        OnPropertyChanged(nameof(EmptyStateText));
        OnPropertyChanged(nameof(ResultCountText));
    }

    private bool Matches(object item)
    {
        if (item is not ActivityLogEntry entry) return false;
        return ActivityLogFilter.Matches(entry, SelectedQuickFilter, IncludeDeveloperMessages,
            CategoryOptions.Where(option => option.IsOn).Select(option => option.Name).ToArray(),
            SeverityOptions.Where(option => option.IsAvailable && option.IsOn).Select(option => option.Name).ToArray(),
            SelectedDateRange, SearchText, DateTimeOffset.Now);
    }

    private bool IsInSummaryScope(ActivityLogEntry item)
    {
        bool developerOnly = item.IsDeveloperEntry && (item.Kind & (ActivityLogKind.Activity | ActivityLogKind.Notification | ActivityLogKind.Maintenance)) == 0;
        return SelectedQuickFilter switch
        {
            "Notifications" => item.HasNotification,
            "Dev only" => item.IsDeveloperEntry,
            _ => !developerOnly || IncludeDeveloperMessages
        };
    }

    private void NotifySummary()
    {
        OnPropertyChanged(nameof(EventsToday)); OnPropertyChanged(nameof(WarningCount));
        OnPropertyChanged(nameof(ErrorCount)); OnPropertyChanged(nameof(ResultCountText));
    }
}
