using RouterPilot.Models;

namespace RouterPilot.Services;

/// <summary>Commits the destination before firing synchronous PassLock lifecycle callbacks.</summary>
internal sealed class PassLockNavigationState
{
    public PassLockArea? ActiveArea { get; private set; }
    public long Version { get; private set; }
    private bool _transitionInProgress;

    public bool Transition(PassLockArea? destination, Action<PassLockArea> leaving)
    {
        ArgumentNullException.ThrowIfNull(leaving);
        if (_transitionInProgress)
            return false;
        PassLockArea? previous = ActiveArea;
        if (previous == destination)
            return false;

        // Locked handlers may synchronously re-enter navigation while they
        // conceal Settings content. Publish the new state first so that
        // re-entrant callbacks observe the committed destination.
        ActiveArea = destination;
        Version++;
        if (previous is PassLockArea leavingArea)
        {
            _transitionInProgress = true;
            try { leaving(leavingArea); }
            finally { _transitionInProgress = false; }
        }
        return true;
    }
}
