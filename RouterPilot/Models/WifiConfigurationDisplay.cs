namespace RouterPilot.Models;

public sealed record WifiSecurityOption(string Value, string Display)
{
    // Keep any framework fallback presentation user-facing and never expose
    // the record's raw Value/Display diagnostic representation in the UI.
    public override string ToString() => Display;
}

public static class WifiConfigurationDisplay
{
    public static string Band(string? value)
    {
        string normalized = (value ?? string.Empty).Trim().Replace(" ", string.Empty, StringComparison.Ordinal).ToLowerInvariant();
        return normalized switch
        {
            "2g" or "2ghz" or "2.4g" or "2.4ghz" => "2.4 GHz",
            "5g" or "5ghz" => "5 GHz",
            "6g" or "6ghz" => "6 GHz",
            _ => string.IsNullOrWhiteSpace(value) ? "Unknown" : value.Trim()
        };
    }

    public static string Security(string? value)
    {
        string normalized = (value ?? string.Empty).Trim().ToLowerInvariant();
        return normalized switch
        {
            "none" or "open" => "Open (No security)",
            "psk" or "psk+ccmp" => "WPA Personal",
            "psk-mixed" or "psk-mixed+ccmp" => "WPA/WPA2 Personal",
            "psk2" or "psk2+ccmp" => "WPA2 Personal",
            "sae" or "sae+ccmp" => "WPA3 Personal",
            "sae-mixed" or "sae-mixed+ccmp" => "WPA2/WPA3 Personal",
            "owe" => "Enhanced Open (OWE)",
            "wep" => "WEP (legacy)",
            _ => string.IsNullOrWhiteSpace(value) ? "Unknown" : value.Trim()
        };
    }

    public static IReadOnlyList<WifiSecurityOption> SecurityOptions(IEnumerable<string> rawValues) => rawValues
        .Where(value => !string.IsNullOrWhiteSpace(value))
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .Select(value => new WifiSecurityOption(value, Security(value)))
        .ToArray();
}
