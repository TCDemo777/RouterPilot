using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace RouterPilot.Models
{
    public class QueryLogEntry : INotifyPropertyChanged
    {
        private DomainPolicyState _currentDomainPolicy;
        private bool _isDomainPolicyCheckPending;
        private string _currentDomainPolicyToolTip = "Current domain policy has not been checked.";

        public event PropertyChangedEventHandler? PropertyChanged;
        private void Notify([CallerMemberName] string? propertyName = null) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

        public string Time { get; set; } = "";
        public DateTimeOffset? Timestamp { get; set; }
        public string Client { get; set; } = "";
        public string ClientAddress { get; set; } = "";
        public string ClientName { get; set; } = "";
        public string Domain { get; set; } = "";
        public bool IsBlocked { get; set; }
        public string Reason { get; set; } = "";
        public string MatchingRule { get; set; } = "";
        public string FilterId { get; set; } = "";
        public string QueryType { get; set; } = "";
        public string Upstream { get; set; } = "";
        public double? ProcessingMilliseconds { get; set; }

        /// <summary>Current effective policy, queried independently of this historical request result.</summary>
        public DomainPolicyState CurrentDomainPolicy
        {
            get => _currentDomainPolicy;
            set { if (_currentDomainPolicy == value) return; _currentDomainPolicy = value; Notify(); Notify(nameof(IsCurrentDomainBlocked)); Notify(nameof(CanChangeCurrentDomainPolicy)); Notify(nameof(CurrentDomainPolicyAccessibilityText)); }
        }
        public bool IsDomainPolicyCheckPending
        {
            get => _isDomainPolicyCheckPending;
            set { if (_isDomainPolicyCheckPending == value) return; _isDomainPolicyCheckPending = value; Notify(); Notify(nameof(CanChangeCurrentDomainPolicy)); Notify(nameof(CurrentDomainPolicyAccessibilityText)); }
        }
        public string CurrentDomainPolicyToolTip
        {
            get => _currentDomainPolicyToolTip;
            set { if (_currentDomainPolicyToolTip == value) return; _currentDomainPolicyToolTip = value; Notify(); }
        }
        public bool IsCurrentDomainBlocked => CurrentDomainPolicy is DomainPolicyState.Blocked or DomainPolicyState.BlockedByUnsupportedPolicy;
        public bool CanChangeCurrentDomainPolicy => !IsDomainPolicyCheckPending &&
            CurrentDomainPolicy is DomainPolicyState.Allowed or DomainPolicyState.Blocked;
        public string CurrentDomainPolicyAccessibilityText => CurrentDomainPolicy switch
        {
            DomainPolicyState.Allowed => "Block domain; current policy allows it",
            DomainPolicyState.Blocked => "Unblock domain; current policy blocks it",
            DomainPolicyState.BlockedByUnsupportedPolicy => "Domain blocked by a policy that cannot be changed here",
            _ => IsDomainPolicyCheckPending ? "Checking current domain policy" : "Current domain policy unavailable"
        };

        public bool IsError => Reason.Contains("Error", StringComparison.OrdinalIgnoreCase);
        public bool IsAllowed => !IsBlocked && !IsError &&
                                 Reason.StartsWith("NotFiltered", StringComparison.OrdinalIgnoreCase);
        public bool CanOfferAllowAction => IsBlocked &&
            (Reason.Contains("FilteredBlackList", StringComparison.OrdinalIgnoreCase) ||
             (Reason.Contains("FilteredRule", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(MatchingRule)));

        public string Status => IsBlocked ? "Blocked" : IsError ? "Error" : IsAllowed ? "Allowed" : "Unknown";
        public string ProcessingTimeDisplay => ProcessingMilliseconds is double milliseconds &&
                                               double.IsFinite(milliseconds) && milliseconds >= 0
            ? $"{milliseconds:0.##} ms"
            : "—";
        public string ReasonDisplay => string.IsNullOrWhiteSpace(Reason) ? "Not reported" : Reason;
        public string MatchingRuleDisplay => string.IsNullOrWhiteSpace(MatchingRule) ? "Not reported" : MatchingRule;
        public string FilterDisplay => string.IsNullOrWhiteSpace(FilterId) ? "Not reported" : FilterId;
        public string QueryTypeDisplay => string.IsNullOrWhiteSpace(QueryType) ? "Not reported" : QueryType;
        public string UpstreamDisplay => string.IsNullOrWhiteSpace(Upstream) ? "Not reported" : Upstream;
    }

    public enum DomainPolicyState
    {
        Unknown,
        Allowed,
        Blocked,
        BlockedByUnsupportedPolicy
    }
}
