namespace RouterPilot.Models;

using RouterPilot.Services;

/// <summary>
/// Presentation vocabulary for application-level connection and service state.
/// Keep this separate from domain state such as AdGuard availability or a
/// protection pause so those states can retain their existing behaviour.
/// </summary>
public enum RouterPilotStatus
{
    Connected,
    Active,
    Disabled,
    NotAvailable,
    Error,
    Pending
}

public static class RouterPilotStatusPresentation
{
    public const string Connected = "Connected";
    public const string Active = "Active";
    public const string Disabled = "Disabled";
    public const string NotAvailable = "N/A";
    public const string Error = "Error";
    public const string Pending = "Pending";

    public static string Text(RouterPilotStatus status) => status switch
    {
        RouterPilotStatus.Connected => Connected,
        RouterPilotStatus.Active => Active,
        RouterPilotStatus.Disabled => Disabled,
        RouterPilotStatus.NotAvailable => NotAvailable,
        RouterPilotStatus.Error => Error,
        RouterPilotStatus.Pending => Pending,
        _ => NotAvailable
    };

    // Semantic foreground colours must remain readable on both palette families.
    public static string Colour(RouterPilotStatus status) => status switch
    {
        RouterPilotStatus.Connected or RouterPilotStatus.Active => ThemeService.IsDarkActive ? "#37C871" : "#15803D",
        RouterPilotStatus.Disabled or RouterPilotStatus.Pending => ThemeService.IsDarkActive ? "#F2A93B" : "#9A5B00",
        RouterPilotStatus.Error => ThemeService.IsDarkActive ? "#E76868" : "#B91C1C",
        _ => ThemeService.IsDarkActive ? "#94A3B8" : "#5B6574"
    };
}
