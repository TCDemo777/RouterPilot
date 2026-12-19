using RouterPilot.Models;

namespace RouterPilot.Services;

/// <summary>Applies one PassLock transition policy to protected tabs before their content is shown.</summary>
internal sealed class PassLockProtectedTabSelection
{
    public const int WirelessNetworksTabIndex = 1;
    public const int PortForwardingTabIndex = 3;
    private bool _restoringSelection;

    public bool TrySelect(
        int selectedIndex,
        int previousIndex,
        Func<int, PassLockArea?> resolveArea,
        Func<PassLockArea, bool> authorizeArea,
        Func<PassLockArea, bool> isAreaProtected,
        Action<PassLockArea?> setActiveArea,
        Action<int> restoreSelection)
    {
        ArgumentNullException.ThrowIfNull(resolveArea);
        ArgumentNullException.ThrowIfNull(authorizeArea);
        ArgumentNullException.ThrowIfNull(isAreaProtected);
        ArgumentNullException.ThrowIfNull(setActiveArea);
        ArgumentNullException.ThrowIfNull(restoreSelection);

        if (_restoringSelection)
            return true;

        PassLockArea? destination = resolveArea(selectedIndex);
        if (destination is PassLockArea protectedArea &&
            isAreaProtected(protectedArea) &&
            !authorizeArea(protectedArea))
        {
            _restoringSelection = true;
            try { restoreSelection(previousIndex); }
            finally { _restoringSelection = false; }
            return false;
        }

        setActiveArea(destination is PassLockArea area && isAreaProtected(area)
            ? area
            : null);
        return true;
    }
}
