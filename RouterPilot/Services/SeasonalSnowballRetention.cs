namespace RouterPilot.Services;

/// <summary>Bounds non-persistent decorative splats for one About-page visit.</summary>
public static class SeasonalSnowballRetention
{
    public const int MaximumSplats = 40;

    public static void Enforce<T>(Queue<T> retained, Action<T> remove)
    {
        while (retained.Count > MaximumSplats)
            remove(retained.Dequeue());
    }
}
