using RouterPilot.Models;

namespace RouterPilot.Services;

public interface IActiveRouterContext
{
    RouterProfile CurrentProfile { get; }
    string CurrentProfileId { get; }
    bool TryGetCurrentProfileId(out string profileId);
    long Version { get; }
    void InvalidateSession();
}

/// <summary>
/// The single authoritative router configuration boundary. v2.1 exposes one
/// active profile only; it deliberately performs no connection or switching.
/// </summary>
public sealed class ActiveRouterContext : IActiveRouterContext
{
    private readonly IRouterProfileService _profiles;

    public ActiveRouterContext(IRouterProfileService profiles)
    {
        _profiles = profiles;
        _profiles.ActiveProfileChanged += (_, _) => Interlocked.Increment(ref _version);
    }

    private long _version;
    public RouterProfile CurrentProfile => _profiles.GetActiveProfile()
        ?? throw new InvalidOperationException("No active router profile is configured.");
    public string CurrentProfileId => CurrentProfile.Id;
    public bool TryGetCurrentProfileId(out string profileId)
    {
        RouterProfile? profile = _profiles.GetActiveProfile();
        if (profile is null)
        {
            profileId = string.Empty;
            return false;
        }

        profileId = profile.Id;
        return true;
    }
    public long Version => Interlocked.Read(ref _version);
    public void InvalidateSession() => Interlocked.Increment(ref _version);
}
