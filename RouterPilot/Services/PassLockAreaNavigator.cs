using RouterPilot.Models;

namespace RouterPilot.Services;

/// <summary>Coordinates area identity, session invalidation and destination authorization.</summary>
internal sealed class PassLockAreaNavigator(
    PassLockService passLock,
    PassLockLifecycleService lifecycle,
    PassLockNavigationState state,
    Func<PassLockArea, bool>? beforeLeaving = null)
{
    private int _navigationInProgress;

    public PassLockArea? ActiveArea => state.ActiveArea;
    public long TransitionVersion => state.Version;

    /// <summary>
    /// Leaves and locks the previous area before asking for authentication, then
    /// commits the destination only after authorization succeeds.
    /// </summary>
    public bool TryNavigate(
        PassLockArea? requestedArea,
        Func<PassLockArea, bool> authorize,
        out bool leftProtectedArea)
    {
        ArgumentNullException.ThrowIfNull(authorize);
        if (Interlocked.CompareExchange(ref _navigationInProgress, 1, 0) != 0)
        {
            leftProtectedArea = false;
            return false;
        }

        try
        {
            PassLockArea? destination = requestedArea is PassLockArea requested &&
                passLock.IsAreaProtected(requested)
                    ? requested
                    : null;
            bool changedProtectedArea = state.ActiveArea is PassLockArea current && current != destination;
            leftProtectedArea = changedProtectedArea;
            passLock.RequireConsistentState();
            if (destination is PassLockArea protectedArea &&
                passLock.RequiresUnlock(protectedArea) &&
                !authorize(protectedArea))
                return false;

            Transition(destination, relockWhenLeaving: changedProtectedArea && destination is null);
            return true;
        }
        finally
        {
            Volatile.Write(ref _navigationInProgress, 0);
        }
    }

    public bool SetActiveArea(PassLockArea? requestedArea)
    {
        PassLockArea? destination = requestedArea is PassLockArea requested &&
            passLock.IsAreaProtected(requested)
                ? requested
                : null;
        return Transition(destination, relockWhenLeaving: destination is null);
    }

    private bool Transition(PassLockArea? destination, bool relockWhenLeaving = false) =>
        state.Transition(destination, previous =>
        {
            bool transitionAlreadyLocked = beforeLeaving?.Invoke(previous) == true;
            if (relockWhenLeaving && !transitionAlreadyLocked)
                lifecycle.LeftProtectedArea();
        });
}
