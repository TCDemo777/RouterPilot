namespace RouterPilot.Models;

public sealed class WifiSignalQualitySummary
{
    public string Quality { get; init; } = string.Empty;
    public int Count { get; init; }
}

public sealed class WifiWeakClientInfo
{
    public string Name { get; init; } = "Unknown device";
    public string Band { get; init; } = "-";
    public string Ssid { get; init; } = "-";
    public string Signal { get; init; } = "-";
    public string SignalQuality { get; init; } = "-";
    public int SignalDbm { get; init; }
}

public sealed record WifiSignalMapPoint(
    string Name,
    string Band,
    string Ssid,
    string IpAddress,
    string Signal,
    string SignalQuality,
    double BandPosition,
    double SignalDbm,
    string Generation = "Unknown",
    string RxRate = "N/A",
    string TxRate = "N/A",
    string MacAddress = "",
    string Channel = "-",
    string ChannelWidth = "N/A");
