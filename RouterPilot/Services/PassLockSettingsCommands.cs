using System.IO;
using RouterPilot.Models;

namespace RouterPilot.Services;

public enum PassLockCommandStatus { Applied, Rejected, Cancelled, Invalid, Failed }
public sealed record PassLockCommandResult(PassLockCommandStatus Status, string Message = "")
{
    public bool Applied => Status == PassLockCommandStatus.Applied;
}

/// <summary>Small command boundary shared by the Settings UI and deterministic tests.</summary>
public sealed class PassLockSettingsCommands(PassLockService service)
{
    public PassLockSettings Load() => Copy(service.Options);
    public bool IsLocked => service.IsLocked;
    public bool HasRecoverableDisabledOrphan => service.HasRecoverableDisabledOrphan;
    public void LockNow() => service.Lock();

    public PassLockCommandResult AuthenticateDisabledOrphan(string pin)
    {
        try
        {
            if (!service.TryUnlockOrphanedVerifier(pin))
                return new(PassLockCommandStatus.Rejected, "PIN was not accepted or attempts are temporarily delayed.");
            return new(PassLockCommandStatus.Applied);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        { return new(PassLockCommandStatus.Failed, "PassLock repair could not be completed. Protection remains fail-closed."); }
    }

    public PassLockCommandResult CompleteDisabledOrphanRepair(bool confirmed)
    {
        if (!confirmed) return new(PassLockCommandStatus.Cancelled);
        try { service.CompleteOrphanedVerifierRepair(confirmed: true); return new(PassLockCommandStatus.Applied); }
        catch (UnauthorizedAccessException) { return new(PassLockCommandStatus.Rejected, "Authenticate again before repairing PassLock."); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        { return new(PassLockCommandStatus.Failed, "PassLock repair could not be completed. Protection remains fail-closed."); }
    }

    public PassLockCommandResult Enable(string pin, string confirmation, bool recoveryAcknowledged, PassLockSettings policy)
    {
        if (pin.Length != 4 || !pin.All(char.IsAsciiDigit) || pin != confirmation)
            return new(PassLockCommandStatus.Invalid, "Enter matching four-digit PINs.");
        if (!recoveryAcknowledged) return new(PassLockCommandStatus.Invalid, "Acknowledge the recovery procedure.");
        try { service.Configure(pin, Copy(policy)); return new(PassLockCommandStatus.Applied); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        { return new(PassLockCommandStatus.Failed, "PassLock could not be saved."); }
    }

    public async Task<PassLockCommandResult> EnableAsync(string pin, string confirmation,
        bool recoveryAcknowledged, PassLockSettings policy, CancellationToken cancellationToken = default)
    {
        if (pin.Length != 4 || !pin.All(char.IsAsciiDigit) || pin != confirmation)
            return new(PassLockCommandStatus.Invalid, "Enter matching four-digit PINs.");
        if (!recoveryAcknowledged) return new(PassLockCommandStatus.Invalid, "Acknowledge the recovery procedure.");
        try
        {
            await service.ConfigureAsync(pin, Copy(policy), cancellationToken: cancellationToken);
            return new(PassLockCommandStatus.Applied);
        }
        catch (OperationCanceledException) { return new(PassLockCommandStatus.Cancelled); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        { return new(PassLockCommandStatus.Failed, "PassLock could not be saved."); }
    }

    /// <summary>Commits the staged Privacy &amp; Security editor through the secure PassLock boundary.</summary>
    public PassLockCommandResult SaveStagedSettings(
        bool initialSetup,
        string newPin,
        string confirmation,
        bool recoveryAcknowledged,
        PassLockSettings policy,
        bool authenticatedSession,
        bool disableConfirmed)
    {
        PassLockCommandResult result;
        if (initialSetup)
        {
            result = Enable(newPin, confirmation, recoveryAcknowledged, policy);
        }
        else if (!authenticatedSession)
        {
            return new(PassLockCommandStatus.Rejected, "Authenticate again before saving PassLock settings.");
        }
        else if (!policy.Enabled)
        {
            result = DisableForAuthenticatedSession(disableConfirmed);
        }
        else
        {
            result = SaveAuthenticatedPolicy(policy);
        }

        // Successful PIN setup authenticates the current Privacy & Security
        // session. Its first exit ends that session; ordinary authenticated
        // policy saves keep the existing session alive.
        if (result.Applied && initialSetup)
            service.ArmInitialSetupPrivacySession();
        return result;
    }

    public async Task<PassLockCommandResult> SaveStagedSettingsAsync(
        bool initialSetup,
        string newPin,
        string confirmation,
        bool recoveryAcknowledged,
        PassLockSettings policy,
        bool authenticatedSession,
        bool disableConfirmed,
        CancellationToken cancellationToken = default)
    {
        if (!initialSetup)
            return SaveStagedSettings(initialSetup, newPin, confirmation, recoveryAcknowledged,
                policy, authenticatedSession, disableConfirmed);

        PassLockCommandResult result = await EnableAsync(newPin, confirmation, recoveryAcknowledged,
            policy, cancellationToken);
        if (result.Applied)
            service.ArmInitialSetupPrivacySession();
        return result;
    }

    public PassLockCommandResult UpdatePolicy(string currentPin, PassLockSettings proposed)
    {
        if (string.IsNullOrEmpty(currentPin)) return new(PassLockCommandStatus.Cancelled);
        try { return service.TryUpdatePolicy(currentPin, Copy(proposed)) ? new(PassLockCommandStatus.Applied) : new(PassLockCommandStatus.Rejected, "Current PIN was not accepted."); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        { return new(PassLockCommandStatus.Failed, "PassLock policy could not be saved."); }
    }

    /// <summary>Saves staged settings only while the shared PassLock session is still authenticated.</summary>
    public PassLockCommandResult SaveAuthenticatedPolicy(PassLockSettings proposed)
    {
        try { service.UpdatePolicy(Copy(proposed)); return new(PassLockCommandStatus.Applied); }
        catch (UnauthorizedAccessException) { return new(PassLockCommandStatus.Rejected, "Authenticate again before saving PassLock settings."); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        { return new(PassLockCommandStatus.Failed, "PassLock settings could not be saved."); }
    }

    public PassLockCommandResult ChangePin(string currentPin, string nextPin, string confirmation)
    {
        if (string.IsNullOrEmpty(currentPin)) return new(PassLockCommandStatus.Cancelled);
        if (nextPin.Length != 4 || !nextPin.All(char.IsAsciiDigit) || nextPin != confirmation)
            return new(PassLockCommandStatus.Invalid, "New PINs must match and contain four digits.");
        try { service.ChangePin(currentPin, nextPin); return new(PassLockCommandStatus.Applied); }
        catch (UnauthorizedAccessException) { return new(PassLockCommandStatus.Rejected, "Current PIN was not accepted."); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        { return new(PassLockCommandStatus.Failed, "PassLock PIN could not be changed."); }
    }

    public PassLockCommandResult ChangePinForAuthenticatedSession(string nextPin, string confirmation)
    {
        if (nextPin.Length != 4 || !nextPin.All(char.IsAsciiDigit) || nextPin != confirmation)
            return new(PassLockCommandStatus.Invalid, "New PINs must match and contain four digits.");
        try { service.ChangePinForAuthenticatedSession(nextPin); return new(PassLockCommandStatus.Applied); }
        catch (UnauthorizedAccessException) { return new(PassLockCommandStatus.Rejected, "Authenticate again before changing the PassLock PIN."); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        { return new(PassLockCommandStatus.Failed, "PassLock PIN could not be changed."); }
    }

    public async Task<PassLockCommandResult> ChangePinForAuthenticatedSessionAsync(string nextPin,
        string confirmation, CancellationToken cancellationToken = default)
    {
        if (nextPin.Length != 4 || !nextPin.All(char.IsAsciiDigit) || nextPin != confirmation)
            return new(PassLockCommandStatus.Invalid, "New PINs must match and contain four digits.");
        try
        {
            await service.ChangePinForAuthenticatedSessionAsync(nextPin, cancellationToken);
            return new(PassLockCommandStatus.Applied);
        }
        catch (OperationCanceledException) { return new(PassLockCommandStatus.Cancelled); }
        catch (UnauthorizedAccessException) { return new(PassLockCommandStatus.Rejected, "Authenticate again before changing the PassLock PIN."); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        { return new(PassLockCommandStatus.Failed, "PassLock PIN could not be changed."); }
    }

    public PassLockCommandResult Disable(string currentPin, bool confirmed)
    {
        if (!confirmed) return new(PassLockCommandStatus.Cancelled);
        if (string.IsNullOrEmpty(currentPin)) return new(PassLockCommandStatus.Cancelled);
        try { service.Disable(currentPin); return new(PassLockCommandStatus.Applied); }
        catch (UnauthorizedAccessException) { return new(PassLockCommandStatus.Rejected, "Current PIN was not accepted."); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        { return new(PassLockCommandStatus.Failed, "PassLock could not be disabled."); }
    }

    public PassLockCommandResult DisableForAuthenticatedSession(bool confirmed)
    {
        if (!confirmed) return new(PassLockCommandStatus.Cancelled);
        try { service.DisableForAuthenticatedSession(); return new(PassLockCommandStatus.Applied); }
        catch (UnauthorizedAccessException) { return new(PassLockCommandStatus.Rejected, "Authenticate again before disabling PassLock."); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        { return new(PassLockCommandStatus.Failed, "PassLock could not be disabled."); }
    }

    private static PassLockSettings Copy(PassLockSettings value) => new()
    {
        Enabled = value.Enabled, WirelessNetworks = value.WirelessNetworks, Vpn = value.Vpn,
        PortForwarding = value.PortForwarding,
        AnalyticsApplications = value.AnalyticsApplications,
        DnsBlockedServices = value.DnsBlockedServices,
        DnsSchedules = value.DnsSchedules,
        DnsSettings = value.DnsSettings,
        Sqm = value.Sqm,
        MaintenanceAdGuardHome = value.MaintenanceAdGuardHome,
        MaintenanceTailscale = value.MaintenanceTailscale,
        Devices = value.Devices,
        Settings = value.Settings,
        PrivacyAndSecurity = value.PrivacyAndSecurity,
        TimeoutMinutes = value.TimeoutMinutes, LockWhenLeavingProtectedArea = value.LockWhenLeavingProtectedArea,
        LockWhenMinimized = value.LockWhenMinimized
    };
}
