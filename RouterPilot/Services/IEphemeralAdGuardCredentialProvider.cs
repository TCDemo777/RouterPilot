namespace RouterPilot.Services;

/// <summary>Process-only AdGuard credential retention for the opt-out storage choice.</summary>
public interface IEphemeralAdGuardCredentialProvider
{
    void SetEphemeralAdGuardPassword(string profileId, string username, string password);
    void ClearEphemeralAdGuardPassword();
}
