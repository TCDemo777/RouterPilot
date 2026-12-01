namespace RouterPilot.Models
{
    public class WifiClientInfo
    {
        public string Name { get; set; } = "Unknown device";
        public string IpAddress { get; set; } = "-";
        public string MacAddress { get; set; } = "-";
        public string Signal { get; set; } = "-";
        public string Band { get; set; } = "-";
        public string Interface { get; set; } = "-";
        public string Ssid { get; set; } = "-";
        public string Radio { get; set; } = "-";
        public string Channel { get; set; } = "-";
        public string ChannelWidth { get; set; } = "N/A";
        public string RxLinkRate { get; set; } = "N/A";
        public string TxLinkRate { get; set; } = "N/A";
        public string WirelessGeneration { get; set; } = "Unknown";
        public int? SpatialStreams { get; set; }

        public string SignalQuality
        {
            get
            {
                string numeric = Signal.Replace("dBm", string.Empty, StringComparison.OrdinalIgnoreCase).Trim();
                if (!int.TryParse(numeric, out int dbm)) return "—";
                return dbm >= -50 ? "Excellent" : dbm >= -60 ? "Good" : dbm >= -70 ? "Fair" : "Poor";
            }
        }

        public string DisplayIpAddress => Useful(IpAddress) ? IpAddress : "—";
        public string DisplayMacAddress => Useful(MacAddress) ? MacAddress : "—";
        public string DisplaySignal => Useful(Signal) ? Signal : "—";

        // Presentation-only placement for the Wi-Fi signal map. It is derived
        // solely from an observed RSSI and remains null when none was supplied.
        public double? SignalStrengthPercent
        {
            get
            {
                string numeric = Signal.Replace("dBm", string.Empty, StringComparison.OrdinalIgnoreCase).Trim();
                if (!int.TryParse(numeric, out int dbm)) return null;
                return Math.Clamp((dbm + 90d) / 60d * 100d, 0d, 100d);
            }
        }

        public static bool Useful(string? value) => !string.IsNullOrWhiteSpace(value) &&
            !value.Equals("-", StringComparison.OrdinalIgnoreCase) &&
            !value.Equals("N/A", StringComparison.OrdinalIgnoreCase) &&
            !value.Equals("Not reported", StringComparison.OrdinalIgnoreCase);
    }
}
