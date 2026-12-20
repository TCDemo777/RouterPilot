using System.Globalization;

namespace RouterPilot.Models;

/// <summary>Public, aggregate-only progress for the optional Flint 4 hardware fund.</summary>
public sealed record Flint4FundSnapshot(
    decimal? ConfirmedAmount,
    decimal TargetAmount,
    DateTimeOffset? LastUpdated,
    string CampaignStatus,
    string? Message,
    bool IsStale = false)
{
    public const decimal Target = 425m;
    private static readonly CultureInfo UsCulture = CultureInfo.GetCultureInfo("en-US");
    public static Flint4FundSnapshot Unavailable { get; } = new(null, Target, null, "unavailable", null);

    public bool IsAvailable => ConfirmedAmount is not null;
    public bool IsGoalReached => ConfirmedAmount >= TargetAmount;
    public decimal FillPercent => ConfirmedAmount is decimal amount && TargetAmount > 0
        ? Math.Clamp(amount / TargetAmount * 100m, 0m, 100m) : 0m;
    public decimal RemainingAmount => ConfirmedAmount is decimal amount ? Math.Max(0, TargetAmount - amount) : 0m;
    public string AmountDisplay => ConfirmedAmount is decimal amount ? amount.ToString("C2", UsCulture) : "Unavailable";
    public string TargetDisplay => TargetAmount.ToString("C2", UsCulture);
    public string PercentageDisplay => ConfirmedAmount is decimal ? $"{FillPercent:0.#}% funded" : "Progress unavailable";
    public string RemainingDisplay => ConfirmedAmount is decimal ? (IsGoalReached ? "Goal reached!" : $"{RemainingAmount.ToString("C2", UsCulture)} remaining") : "Fundraising progress is temporarily unavailable.";
    public string LastUpdatedDisplay => LastUpdated is DateTimeOffset updated
        ? $"Last confirmed update: {updated.ToLocalTime().ToString("g", CultureInfo.CurrentCulture)}{(IsStale ? " (cached)" : string.Empty)}"
        : "Last confirmed update unavailable";
}
