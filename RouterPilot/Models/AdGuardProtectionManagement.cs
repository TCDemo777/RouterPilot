using System.Globalization;
using System;
using System.Collections.Generic;
using CommunityToolkit.Mvvm.ComponentModel;

namespace RouterPilot.Models
{
    public sealed class AdGuardProtectionOptions
    {
        public bool FilteringEnabled { get; set; }
        public int FilteringIntervalHours { get; set; }
        public bool SafeBrowsingEnabled { get; set; }
        public bool ParentalEnabled { get; set; }
        public bool SafeSearchEnabled { get; set; }
        public bool QueryLogEnabled { get; set; }
        public bool QueryLogAnonymizeClientIp { get; set; }
        public double QueryLogInterval { get; set; }
        public string[] QueryLogIgnored { get; set; } = [];
        public AdGuardSafeSearchSettings SafeSearch { get; set; } = new();
    }

    public sealed class AdGuardSafeSearchSettings
    {
        public bool Enabled { get; set; }
        public bool Bing { get; set; } = true;
        public bool DuckDuckGo { get; set; } = true;
        public bool Ecosia { get; set; } = true;
        public bool Google { get; set; } = true;
        public bool Pixabay { get; set; } = true;
        public bool Yandex { get; set; } = true;
        public bool YouTube { get; set; } = true;
    }

    public sealed class AdGuardBlockedServicesConfig
    {
        public string ScheduleJson { get; set; } = "{}";
        public HashSet<string> EnabledIds { get; set; } =
            new(StringComparer.OrdinalIgnoreCase);
    }

    public sealed class BlockedServiceItem : ObservableObject
    {
        private bool _isBlocked;
        private bool _savedIsBlocked;
        public string Id { get; init; } = "";
        public string Name { get; init; } = "";
        public string Category { get; init; } = "Other";
        public string IconSvg { get; init; } = "";
        public string GroupId { get; init; } = "";
        public bool IsBlocked
        {
            get => _isBlocked;
            set
            {
                if (!SetProperty(ref _isBlocked, value)) return;
                OnPropertyChanged(nameof(HasPendingChange));
                OnPropertyChanged(nameof(PendingStateDisplay));
            }
        }
        public bool SavedIsBlocked
        {
            get => _savedIsBlocked;
            set
            {
                if (!SetProperty(ref _savedIsBlocked, value)) return;
                OnPropertyChanged(nameof(HasPendingChange));
                OnPropertyChanged(nameof(SavedStateDisplay));
                OnPropertyChanged(nameof(PendingStateDisplay));
            }
        }
        public bool HasPendingChange => IsBlocked != SavedIsBlocked;
        public string SavedStateDisplay => SavedIsBlocked ? "Blocked" : "Allowed";
        public string PendingStateDisplay => !HasPendingChange ? string.Empty : IsBlocked ? "Pending block" : "Pending allow";
    }

    public sealed class DnsRewriteRule
    {
        public string Domain { get; init; } = "";
        public string Answer { get; init; } = "";
        public string Display => $"{Domain}  →  {Answer}";
    }

    public sealed class CustomFilteringRule
    {
        public string Rule { get; init; } = "";
        public string Type { get; init; } = "Custom";
        public string Display => $"[{Type}] {Rule}";
    }

    /// <summary>AdGuard Home's DNS blocklist subscription (its API calls this a filter).</summary>
    public sealed class AdGuardBlocklist
    {
        public long Id { get; init; }
        public string Name { get; init; } = "";
        public string Url { get; init; } = "";
        public bool Enabled { get; init; }
        public long RuleCount { get; init; }
        public string LastUpdated { get; init; } = "";
        public string Status { get; init; } = "";
        public string EnabledDisplay => Enabled ? "Enabled" : "Disabled";
        public string ToggleActionDisplay => Enabled ? "Disable" : "Enable";
        public string RuleCountDisplay => RuleCount.ToString("N0");
        public string RuleCountLabel => $"Rules: {RuleCountDisplay}";
        public string LastUpdatedDisplay => FormatLastUpdated(LastUpdated);
        public string LastUpdatedLabel => $"Updated: {LastUpdatedDisplay}";

        private static string FormatLastUpdated(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return "Not reported";

            // Preserve a source timestamp without a zone exactly as supplied.  DateTimeOffset
            // would otherwise infer the local zone for it before formatting.
            if (HasExplicitOffset(value) && DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture,
                    DateTimeStyles.AllowWhiteSpaces, out DateTimeOffset offsetTimestamp))
                return offsetTimestamp.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);

            return DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces,
                out DateTime localTimestamp)
                ? localTimestamp.ToString("g", CultureInfo.CurrentCulture)
                : "Update time unavailable";
        }

        private static bool HasExplicitOffset(string value)
        {
            int timeSeparator = value.IndexOf('T');
            if (timeSeparator < 0)
                timeSeparator = value.IndexOf(' ');
            if (timeSeparator < 0) return false;

            return value.EndsWith("Z", StringComparison.OrdinalIgnoreCase) ||
                   value.IndexOf('+', timeSeparator) >= 0 ||
                   value.IndexOf('-', timeSeparator) >= 0;
        }
    }

    public sealed class AdGuardBlocklistDraft
    {
        public string Name { get; init; } = "";
        public string Url { get; init; } = "";
        public bool Enabled { get; init; } = true;
    }
}
