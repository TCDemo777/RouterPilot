using RouterPilot.Models;

namespace RouterPilot.Services;

/// <summary>Coordinates local PassLock lifecycle events without affecting router operations already in flight.</summary>
public sealed class PassLockLifecycleService
{
    private readonly PassLockService _passLock;
    private readonly PassLockDiagnostics? _diagnostics;
    private readonly object _sync = new();
    private readonly Dictionary<Guid, Action> _protectedDialogs = [];

    public PassLockLifecycleService(PassLockService passLock, PassLockDiagnostics? diagnostics = null)
    {
        _passLock = passLock;
        _diagnostics = diagnostics;
        _passLock.Locked += (_, _) =>
        {
            _diagnostics?.Record("dialogs.secure.start");
            SecureProtectedDialogs();
            _diagnostics?.Record("dialogs.secure.complete");
        };
    }

    public void WorkstationLocked() => LockIfEnabled("workstation");
    public void RouterContextChanged() => LockIfEnabled("router-context");
    public void MinimizedToTray() => LockIfEnabled("minimized");
    public void LeftProtectedArea() => LockIfEnabled("left-protected-area");

    private void LockIfEnabled(string reason)
    {
        _diagnostics?.Record("lifecycle.lock.request", reason: reason);
        // Persisted timeout and event preferences are legacy data only. Fixed
        // lifecycle events always lock when enabled; inconsistent state also
        // remains fail-closed.
        try
        {
            if (_passLock.Options.Enabled || _passLock.IsLocked)
                _passLock.Lock();
        }
        catch
        {
            _passLock.Lock();
        }
    }

    public IDisposable RegisterProtectedDialog(Action secure)
    {
        ArgumentNullException.ThrowIfNull(secure);
        Guid id = Guid.NewGuid();
        lock (_sync) _protectedDialogs.Add(id, secure);
        _diagnostics?.Record("dialog.registered");
        return new Registration(this, id);
    }

    private void SecureProtectedDialogs()
    {
        Action[] dialogs;
        lock (_sync) dialogs = _protectedDialogs.Values.ToArray();
        foreach (Action secure in dialogs)
        {
            try { secure(); }
            catch { /* a closing dialog cannot weaken the lock transition */ }
        }
    }

    private void Unregister(Guid id)
    {
        lock (_sync) _protectedDialogs.Remove(id);
        _diagnostics?.Record("dialog.unregistered");
    }
    private sealed class Registration(PassLockLifecycleService owner, Guid id) : IDisposable
    {
        private PassLockLifecycleService? _owner = owner;
        public void Dispose() => Interlocked.Exchange(ref _owner, null)?.Unregister(id);
    }
}
