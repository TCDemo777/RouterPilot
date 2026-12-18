using RouterPilot.Models;

namespace RouterPilot.Services;

public static class PassLockSearchPolicy
{
    public static bool CanExpose(PassLockService passLock, PassLockArea area)
    {
        try { return !passLock.RequiresUnlock(area); }
        catch (InvalidOperationException) { return false; }
    }
}
