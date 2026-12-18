using RouterPilot.Models;

namespace RouterPilot.Services;

/// <summary>Gates the Port Forwarding tab before its content can be presented.</summary>
internal sealed class PassLockNetworkTabSelection
{
    public const int PortForwardingTabIndex = 3;
    private bool _restoringSelection;

    public bool TrySelect(int selectedIndex, int previousIndex,
        Func<bool> authorizePortForwarding,
        Func<PassLockArea, bool> isAreaProtected,
        Action<PassLockArea?> setActiveArea,
        Action<int> restoreSelection)
    {
        ArgumentNullException.ThrowIfNull(authorizePortForwarding);
        ArgumentNullException.ThrowIfNull(isAreaProtected);
        ArgumentNullException.ThrowIfNull(setActiveArea);
        ArgumentNullException.ThrowIfNull(restoreSelection);

        if (_restoringSelection)
            return true;

        bool enteringPortForwarding = selectedIndex == PortForwardingTabIndex;
        if (enteringPortForwarding && !authorizePortForwarding())
        {
            _restoringSelection = true;
            try { restoreSelection(previousIndex); }
            finally { _restoringSelection = false; }
            return false;
        }

        PassLockArea? activeArea = enteringPortForwarding && isAreaProtected(PassLockArea.PortForwarding)
            ? PassLockArea.PortForwarding
            : null;
        setActiveArea(activeArea);
        return true;
    }
}
