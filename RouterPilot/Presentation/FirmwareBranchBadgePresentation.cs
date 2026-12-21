using RouterPilot.Services;

namespace RouterPilot.Presentation;

/// <summary>Presentation-only mapping for firmware branch identifiers. The
/// original identifier remains available for diagnostics and tooltips.</summary>
public sealed record FirmwareBranchBadgePresentation(string Text, string StyleKind, string ToolTip)
{
    public static FirmwareBranchBadgePresentation Create(string? detectedBranch)
    {
        string original = detectedBranch?.Trim() ?? string.Empty;
        string normalized = FirmwareBranchIdentity.Normalize(original);
        return normalized switch
        {
            "release" => new("Stable Release", "Success", original),
            "op25" => new("OP25", "Information", original),
            "beta" => new("Beta", "Warning", original),
            "snapshot" => new("Snapshot", "Warning", original),
            "" => new("Unknown Branch", "Neutral", "Firmware branch could not be confirmed."),
            _ => new(original, "Neutral", original)
        };
    }
}
