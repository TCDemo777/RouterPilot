using QRCoder;

namespace RouterPilot.Models;

/// <summary>Builds interoperable Wi-Fi QR payloads without retaining router credentials.</summary>
public static class WifiNetworkSharing
{
    public static bool IsSupportedSecurity(string? security) => NormalizeSecurity(security) is not null;

    public static string? BuildPayload(WifiConfiguredInterface network, string password)
    {
        string? type = NormalizeSecurity(network.Security);
        if (type is null || string.IsNullOrWhiteSpace(network.Ssid)) return null;
        if (type == "nopass" && !string.IsNullOrEmpty(password)) password = string.Empty;
        if (type != "nopass" && string.IsNullOrEmpty(password)) return null;
        return $"WIFI:T:{type};S:{Escape(network.Ssid)};P:{Escape(password)};H:{(network.Hidden == "Enabled" ? "true" : "false")};;";
    }

    public static byte[]? CreatePng(string payload)
    {
        if (string.IsNullOrWhiteSpace(payload)) return null;
        using var generator = new QRCodeGenerator();
        using QRCodeData data = generator.CreateQrCode(payload, QRCodeGenerator.ECCLevel.M);
        var png = new PngByteQRCode(data);
        // Eight pixels per module keeps the code clear at normal desktop and phone-camera distances.
        return png.GetGraphic(8, drawQuietZones: true);
    }

    private static string? NormalizeSecurity(string? security) => security?.Trim().ToLowerInvariant() switch
    {
        "none" or "open" => "nopass",
        "psk" or "psk+ccmp" or "psk-mixed" or "psk-mixed+ccmp" or "psk2" or "psk2+ccmp" or
        "sae" or "sae+ccmp" or "sae-mixed" or "sae-mixed+ccmp" => "WPA",
        _ => null
    };

    private static string Escape(string value) => value.Replace("\\", "\\\\", StringComparison.Ordinal)
        .Replace(";", "\\;", StringComparison.Ordinal)
        .Replace(",", "\\,", StringComparison.Ordinal)
        .Replace(":", "\\:", StringComparison.Ordinal)
        .Replace("\"", "\\\"", StringComparison.Ordinal);
}

internal sealed record WifiNetworkCredentialResult(bool IsAvailable, string? Password, string Message)
{
    public static WifiNetworkCredentialResult Unavailable(string message) => new(false, null, message);
    public static WifiNetworkCredentialResult Available(string password) => new(true, password, "Current password retrieved from the router.");
}
