namespace RouterPilot.Models;

/// <summary>
/// The credential choice used to obtain the GL.iNet Admin-Token for every
/// built-in AdGuard Home control API operation in one router profile. The
/// dedicated password only exists in memory after settings decryption; it
/// authenticates to AdGuard Home's native login endpoint and never changes
/// the service host or router RPC credentials.
/// </summary>
public sealed record AdGuardAuthenticationConfiguration(
    bool UseRouterCredentials,
    string Username,
    string Password,
    bool IsDedicatedCredentialsTransportAcknowledged = true)
{
    public static AdGuardAuthenticationConfiguration RouterCredentials { get; } =
        new(true, string.Empty, string.Empty);
}

public enum AdGuardConnectionTestResult
{
    Connected,
    AuthenticationFailed,
    Unavailable
}
