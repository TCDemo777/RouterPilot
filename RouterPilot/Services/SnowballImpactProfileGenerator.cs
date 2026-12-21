namespace RouterPilot.Services;

public enum SnowballImpactCategory { Small, Medium, Large, Melting, ExtraLarge }

/// <summary>Seedable impact profiles keep decorative snowball variation bounded and testable.</summary>
public sealed record SnowballImpactProfile(
    SnowballImpactCategory Category,
    double Width,
    double Height,
    int FragmentCount,
    double Opacity,
    double Spread,
    double Rotation,
    TimeSpan MeltDelay,
    TimeSpan MeltDuration,
    double MeltDistance);

public sealed class SnowballImpactProfileGenerator
{
    private readonly Random _random;

    public SnowballImpactProfileGenerator(Random? random = null) => _random = random ?? new Random();

    public SnowballImpactProfile Next()
    {
        int roll = _random.Next(100);
        SnowballImpactCategory category = roll switch
        {
            < 30 => SnowballImpactCategory.Small,
            < 65 => SnowballImpactCategory.Medium,
            < 85 => SnowballImpactCategory.Large,
            < 95 => SnowballImpactCategory.Melting,
            _ => SnowballImpactCategory.ExtraLarge
        };
        (double minimum, double maximum, int fragments) = category switch
        {
            SnowballImpactCategory.Small => (15, 30, 3),
            SnowballImpactCategory.Medium => (30, 55, 5),
            SnowballImpactCategory.Large => (55, 90, 8),
            SnowballImpactCategory.Melting => (35, 75, 6),
            _ => (90, 130, 13)
        };
        double width = Next(minimum, maximum);
        double height = width * Next(0.42, 0.76);
        return new SnowballImpactProfile(
            category,
            width,
            height,
            fragments + _random.Next(0, Math.Max(2, fragments / 2)),
            Next(0.62, 0.88),
            Next(0.30, 0.60),
            Next(-20, 21),
            TimeSpan.FromSeconds(Next(1, 4)),
            TimeSpan.FromSeconds(Next(4, 12)),
            Next(15, 70));
    }

    private double Next(double minimum, double maximum) => minimum + _random.NextDouble() * (maximum - minimum);
}
