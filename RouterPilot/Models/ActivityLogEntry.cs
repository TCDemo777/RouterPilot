using System;
using CommunityToolkit.Mvvm.ComponentModel;

namespace RouterPilot.Models;

[Flags]
public enum ActivityLogKind
{
    Activity = 1,
    Notification = 2,
    Maintenance = 4,
    Diagnostic = 8,
    Developer = 16
}

/// <summary>A presentation projection over existing event stores; the source records remain authoritative.</summary>
public partial class ActivityLogEntry : ObservableObject
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public DateTimeOffset Timestamp { get; init; }
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string Message => Description;
    public string Category { get; set; } = "Application";
    public string Severity { get; set; } = "Information";
    public string Source { get; set; } = string.Empty;
    public ActivityLogKind Kind { get; set; }
    public string? RouterContext { get; set; }
    public string? RelatedIdentity { get; set; }
    public string? OperationId { get; set; }
    public string? CorrelationId { get; set; }
    public string? Result { get; set; }
    public string? TechnicalDetails { get; set; }
    [ObservableProperty] private bool isNotificationRead;
    public AppNotification? NotificationRecord { get; set; }
    public bool HasNotification => (Kind & ActivityLogKind.Notification) != 0;
    public bool IsDeveloperEntry => (Kind & ActivityLogKind.Developer) != 0;
    public bool CanMarkNotificationRead => HasNotification && !IsNotificationRead;
    public string ResultDisplay => HasNotification ? (IsNotificationRead ? "Acknowledged" : "Unread") : Result ?? string.Empty;

    [ObservableProperty] private bool isExpanded;

    partial void OnIsNotificationReadChanged(bool value)
    {
        OnPropertyChanged(nameof(CanMarkNotificationRead));
        OnPropertyChanged(nameof(ResultDisplay));
    }

    public void UpdateFrom(ActivityLogEntry source)
    {
        if (Title != source.Title) { Title = source.Title; OnPropertyChanged(nameof(Title)); }
        if (Description != source.Description) { Description = source.Description; OnPropertyChanged(nameof(Description)); OnPropertyChanged(nameof(Message)); }
        if (Category != source.Category) { Category = source.Category; OnPropertyChanged(nameof(Category)); }
        if (Severity != source.Severity) { Severity = source.Severity; OnPropertyChanged(nameof(Severity)); }
        if (Source != source.Source) { Source = source.Source; OnPropertyChanged(nameof(Source)); }
        if (Kind != source.Kind)
        {
            Kind = source.Kind;
            OnPropertyChanged(nameof(Kind)); OnPropertyChanged(nameof(HasNotification));
            OnPropertyChanged(nameof(IsDeveloperEntry)); OnPropertyChanged(nameof(CanMarkNotificationRead));
            OnPropertyChanged(nameof(ResultDisplay));
        }
        if (RouterContext != source.RouterContext) { RouterContext = source.RouterContext; OnPropertyChanged(nameof(RouterContext)); }
        if (RelatedIdentity != source.RelatedIdentity) { RelatedIdentity = source.RelatedIdentity; OnPropertyChanged(nameof(RelatedIdentity)); OnPropertyChanged(nameof(DetailsText)); }
        if (OperationId != source.OperationId) { OperationId = source.OperationId; OnPropertyChanged(nameof(OperationId)); OnPropertyChanged(nameof(DetailsText)); }
        if (CorrelationId != source.CorrelationId) { CorrelationId = source.CorrelationId; OnPropertyChanged(nameof(CorrelationId)); OnPropertyChanged(nameof(DetailsText)); }
        if (Result != source.Result) { Result = source.Result; OnPropertyChanged(nameof(Result)); OnPropertyChanged(nameof(ResultDisplay)); OnPropertyChanged(nameof(DetailsText)); }
        if (TechnicalDetails != source.TechnicalDetails) { TechnicalDetails = source.TechnicalDetails; OnPropertyChanged(nameof(TechnicalDetails)); OnPropertyChanged(nameof(DetailsText)); }
        if (!ReferenceEquals(NotificationRecord, source.NotificationRecord)) NotificationRecord = source.NotificationRecord;
        IsNotificationRead = source.IsNotificationRead;
    }

    public string TimestampDisplay => Timestamp.ToLocalTime().ToString("dd MMM yyyy HH:mm:ss");
    public string DetailsText => string.Join(Environment.NewLine, new[]
    {
        $"Source: {Source}",
        $"Category: {Category}",
        $"Severity: {Severity}",
        string.IsNullOrWhiteSpace(RouterContext) ? null : $"Router: {RouterContext}",
        string.IsNullOrWhiteSpace(RelatedIdentity) ? null : $"Related device: {RelatedIdentity}",
        string.IsNullOrWhiteSpace(OperationId) ? null : $"Operation: {OperationId}",
        string.IsNullOrWhiteSpace(CorrelationId) ? null : $"Correlation: {CorrelationId}",
        string.IsNullOrWhiteSpace(Result) ? null : $"Result: {Result}",
        string.IsNullOrWhiteSpace(TechnicalDetails) ? null : $"Details: {TechnicalDetails}"
    }.Where(value => value is not null)!);
}
