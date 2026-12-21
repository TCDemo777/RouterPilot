namespace RouterPilot.Services;

/// <summary>
/// In-memory seasonal state for the About page. It deliberately has no
/// settings or persistence dependency, so an Easter-egg override ends when
/// RouterPilot exits.
/// </summary>
public sealed class SeasonalExperienceService
{
    private const int RequiredActivationClicks = 7;
    private static readonly TimeSpan ActivationWindow = TimeSpan.FromSeconds(5);
    private int _activationClicks;
    private DateTime _lastActivationClickLocal;

    public bool IsChristmasOverrideEnabled { get; private set; }

    public AboutSeasonalState GetState(DateTime localNow)
    {
        bool december = localNow.Month == 12;
        bool christmasDay = december && localNow.Day == 25;
        bool fullChristmas = IsChristmasOverrideEnabled || christmasDay;
        return new AboutSeasonalState(december || fullChristmas, fullChristmas, IsChristmasOverrideEnabled, christmasDay);
    }

    /// <summary>Records one deliberately-hidden activation attempt. Returns true only on a toggle.</summary>
    public bool RegisterActivationClick(DateTime localNow)
    {
        if (_lastActivationClickLocal == default || localNow - _lastActivationClickLocal > ActivationWindow)
            _activationClicks = 0;

        _lastActivationClickLocal = localNow;
        _activationClicks++;
        if (_activationClicks != RequiredActivationClicks)
            return false;

        _activationClicks = 0;
        _lastActivationClickLocal = default;
        IsChristmasOverrideEnabled = !IsChristmasOverrideEnabled;
        return true;
    }
}

public readonly record struct AboutSeasonalState(
    bool ShowSnowfall,
    bool ShowChristmasTree,
    bool IsSessionOverride,
    bool IsChristmasDay);
