using System;
using System.Threading;
using System.Threading.Tasks;
using RouterPilot.Configuration;
using RouterPilot.Models;

namespace RouterPilot.Services;

public sealed class RouterManagerProvider : IRouterManagerProvider, IEphemeralAdGuardCredentialProvider
{
    private sealed record ConnectionSignature(
        string ProfileId,
        string Host,
        string Username,
        string EncryptedPassword,
        int SshPort,
        SshAuthenticationMethod SshAuthenticationMethod,
        string PrivateKeyPath,
        string EncryptedPrivateKeyPassphrase,
        bool UseRouterHttps,
        int RouterPort,
        bool UseAdGuardHttps,
        int AdGuardPort,
        bool UseCustomAdGuardAddress,
        string CustomAdGuardHost,
        int CustomAdGuardPort,
        bool UseRouterCredentialsForAdGuard,
        bool DedicatedAdGuardHttpCredentialsAcknowledged,
        string AdGuardUsername,
        string EncryptedAdGuardPassword);

    private readonly SettingsService _settingsService;
    private readonly IActiveRouterContext _activeRouter;
    private readonly ISshHostKeyTrustService _hostKeyTrustService;
    private readonly IRouterCertificateTrustService _certificateTrustService;
    private readonly AdGuardTransportSecurityService _adGuardTransportSecurity;
    private readonly ISshConnectionFactory _sshConnectionFactory;
    private readonly IRouterPilotDevLog? _devLog;
    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);
    private readonly object _disposeLock = new();
    private RouterManager? _manager;
    private ConnectionSignature? _signature;
    private long _invalidationVersion;
    private long _managerInvalidationVersion = -1;
    private Task? _disposeTask;
    private volatile bool _disposed;
    private string? _ephemeralAdGuardProfileId;
    private string? _ephemeralAdGuardUsername;
    private string? _ephemeralAdGuardPassword;

    public RouterManagerProvider(
        SettingsService settingsService,
        IActiveRouterContext activeRouter,
        ISshHostKeyTrustService hostKeyTrustService,
        IRouterCertificateTrustService certificateTrustService,
        AdGuardTransportSecurityService adGuardTransportSecurity,
        ISshConnectionFactory sshConnectionFactory,
        IRouterPilotDevLog? devLog = null)
    {
        _settingsService = settingsService;
        _activeRouter = activeRouter;
        _hostKeyTrustService = hostKeyTrustService;
        _certificateTrustService = certificateTrustService;
        _adGuardTransportSecurity = adGuardTransportSecurity;
        _sshConnectionFactory = sshConnectionFactory;
        _devLog = devLog;
    }

    public async Task<RouterManager> GetRouterManagerAsync(
        CancellationToken cancellationToken = default)
    {
        await _lifecycleGate.WaitAsync(cancellationToken)
            .ConfigureAwait(false);

        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            RouterProfile settings = _activeRouter.CurrentProfile;
            if (_ephemeralAdGuardProfileId is not null &&
                !string.Equals(_ephemeralAdGuardProfileId, settings.Id, StringComparison.Ordinal))
                ClearEphemeralAdGuardPassword();
            var signature = new ConnectionSignature(
                settings.Id,
                settings.RouterHost.Trim(),
                settings.Username.Trim(),
                settings.EncryptedPassword,
                settings.SshPort,
                settings.SshAuthenticationMethod,
                settings.PrivateKeyPath,
                settings.EncryptedPrivateKeyPassphrase,
                settings.UseRouterHttps,
                settings.RouterPort,
                settings.UseAdGuardHttps,
                settings.AdGuardPort,
                settings.UseCustomAdGuardAddress,
                settings.CustomAdGuardHost.Trim(),
                settings.CustomAdGuardPort,
                settings.UseRouterCredentialsForAdGuard,
                settings.DedicatedAdGuardHttpCredentialsAcknowledged,
                settings.AdGuardUsername.Trim(),
                settings.EncryptedAdGuardPassword);
            long invalidationVersion =
                Interlocked.Read(ref _invalidationVersion);

            if (_manager is not null &&
                signature == _signature &&
                invalidationVersion == _managerInvalidationVersion)
            {
                return _manager;
            }

            cancellationToken.ThrowIfCancellationRequested();

            RouterManager? oldManager = _manager;
            _manager = null;
            _signature = null;

            if (oldManager is not null)
            {
                _devLog?.Write(RouterPilotDevLogCategory.Router,
                    "RpcConnection.Replace stale RouterManager",
                    RouterPilotDevLogLevel.Debug);
                await DisposeManagerAsync(oldManager).ConfigureAwait(false);
            }

            cancellationToken.ThrowIfCancellationRequested();
            string password = _settingsService.DecryptPassword(
                settings.EncryptedPassword);
            string keyPassphrase = settings.SshAuthenticationMethod == SshAuthenticationMethod.PrivateKey
                ? _settingsService.DecryptPassword(settings.EncryptedPrivateKeyPassphrase)
                : string.Empty;
            bool dedicatedCredentialsAcknowledged =
                AdGuardCredentialTransportPolicy.IsAcknowledgementValid(
                    settings.DedicatedAdGuardHttpCredentialsAcknowledged,
                    settings.UseRouterCredentialsForAdGuard,
                    settings.UseAdGuardHttps);
            bool hasEphemeralPassword =
                !settings.UseRouterCredentialsForAdGuard &&
                string.Equals(_ephemeralAdGuardProfileId, settings.Id, StringComparison.Ordinal) &&
                string.Equals(_ephemeralAdGuardUsername, settings.AdGuardUsername.Trim(), StringComparison.Ordinal) &&
                !string.IsNullOrEmpty(_ephemeralAdGuardPassword);
            AdGuardAuthenticationConfiguration adGuardAuthentication =
                settings.UseRouterCredentialsForAdGuard
                    ? AdGuardAuthenticationConfiguration.RouterCredentials
                    : dedicatedCredentialsAcknowledged
                        ? new AdGuardAuthenticationConfiguration(
                            false,
                            settings.AdGuardUsername.Trim(),
                            hasEphemeralPassword
                                ? _ephemeralAdGuardPassword!
                                : _settingsService.DecryptPassword(settings.EncryptedAdGuardPassword))
                        : new AdGuardAuthenticationConfiguration(false, string.Empty, string.Empty, false);
            _devLog?.Write(RouterPilotDevLogCategory.AdGuard,
                "AdGuardAuth",
                $"Authentication mode={(settings.UseRouterCredentialsForAdGuard ? "RouterSession" : "DedicatedAdGuardSession")}; dedicatedCredentialSaved={!string.IsNullOrWhiteSpace(settings.EncryptedAdGuardPassword)}; dedicatedCredentialDecrypted={!string.IsNullOrEmpty(adGuardAuthentication.Password)}; transport={((settings.UseAdGuardHttps ? "HTTPS" : "HTTP"))}; port={settings.AdGuardPort}",
                RouterPilotDevLogLevel.Info);
            var sshSettings = new SshConnectionSettings
            {
                Host = RouterConnectionOptions.NormaliseHost(settings.RouterHost),
                Port = settings.SshPort,
                Username = settings.Username.Trim(),
                AuthenticationMethod = settings.SshAuthenticationMethod,
                Password = password,
                PrivateKeyPath = settings.PrivateKeyPath,
                PrivateKeyPassphrase = keyPassphrase
            };

            _manager = new RouterManager(
                settings.RouterHost,
                settings.Username,
                password,
                sshSettings,
                _sshConnectionFactory,
                _hostKeyTrustService,
                _certificateTrustService,
                settings.UseCustomAdGuardAddress ? settings.CustomAdGuardPort : settings.AdGuardPort,
                settings.UseAdGuardHttps,
                _adGuardTransportSecurity,
                adGuardAuthentication,
                _devLog,
                settings.UseCustomAdGuardAddress ? settings.CustomAdGuardHost : null);
            _devLog?.Write(RouterPilotDevLogCategory.Router,
                "RpcConnection.Create RouterManager ready for authenticated acquisition",
                RouterPilotDevLogLevel.Debug);
            _signature = signature;
            _managerInvalidationVersion = invalidationVersion;
            return _manager;
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    public void Invalidate()
    {
        if (_disposed)
            return;

        Interlocked.Increment(ref _invalidationVersion);
    }

    public void SetEphemeralAdGuardPassword(string profileId, string username, string password)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profileId);
        ArgumentException.ThrowIfNullOrWhiteSpace(username);
        ArgumentException.ThrowIfNullOrEmpty(password);
        _ephemeralAdGuardProfileId = profileId;
        _ephemeralAdGuardUsername = username.Trim();
        _ephemeralAdGuardPassword = password;
        Invalidate();
    }

    public void ClearEphemeralAdGuardPassword()
    {
        _ephemeralAdGuardPassword = null;
        _ephemeralAdGuardUsername = null;
        _ephemeralAdGuardProfileId = null;
    }

    public RouterManager CreateTransientAdGuardTestManager(
        RouterProfile profile,
        string routerPassword,
        string dedicatedAdGuardPassword)
    {
        ArgumentNullException.ThrowIfNull(profile);
        bool acknowledged = AdGuardCredentialTransportPolicy.IsAcknowledgementValid(
            profile.DedicatedAdGuardHttpCredentialsAcknowledged,
            profile.UseRouterCredentialsForAdGuard,
            profile.UseAdGuardHttps);
        AdGuardAuthenticationConfiguration auth = profile.UseRouterCredentialsForAdGuard
            ? AdGuardAuthenticationConfiguration.RouterCredentials
            : new AdGuardAuthenticationConfiguration(false, profile.AdGuardUsername.Trim(), dedicatedAdGuardPassword, acknowledged);
        var ssh = new SshConnectionSettings
        {
            Host = RouterConnectionOptions.NormaliseHost(profile.RouterHost), Port = profile.SshPort,
            Username = profile.Username.Trim(), AuthenticationMethod = profile.SshAuthenticationMethod,
            Password = routerPassword, PrivateKeyPath = profile.PrivateKeyPath,
            PrivateKeyPassphrase = profile.SshAuthenticationMethod == SshAuthenticationMethod.PrivateKey
                ? _settingsService.DecryptPassword(profile.EncryptedPrivateKeyPassphrase) : string.Empty
        };
        _devLog?.Write(RouterPilotDevLogCategory.AdGuard, "AdGuardTest",
            $"Creating isolated test context mode={(profile.UseRouterCredentialsForAdGuard ? "RouterSession" : "DedicatedAdGuardSession")} transport={(profile.UseAdGuardHttps ? "HTTPS" : "HTTP")} port={profile.AdGuardPort}", RouterPilotDevLogLevel.Info);
        return new RouterManager(profile.RouterHost, profile.Username, routerPassword, ssh,
            _sshConnectionFactory, _hostKeyTrustService, _certificateTrustService,
            profile.UseCustomAdGuardAddress ? profile.CustomAdGuardPort : profile.AdGuardPort,
            profile.UseAdGuardHttps, _adGuardTransportSecurity, auth, _devLog,
            profile.UseCustomAdGuardAddress ? profile.CustomAdGuardHost : null);
    }

    public async Task ResetAsync(CancellationToken cancellationToken = default)
    {
        await _lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            RouterManager? oldManager = _manager;
            _manager = null;
            _signature = null;
            Interlocked.Increment(ref _invalidationVersion);
            if (oldManager is not null)
                await DisposeManagerAsync(oldManager).ConfigureAwait(false);
        }
        finally { _lifecycleGate.Release(); }
    }

    public ValueTask DisposeAsync()
    {
        lock (_disposeLock)
        {
            _disposeTask ??= DisposeCoreAsync();
            return new ValueTask(_disposeTask);
        }
    }

    private async Task DisposeCoreAsync()
    {
        RouterManager? manager;

        await _lifecycleGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed)
                return;

            _disposed = true;
            ClearEphemeralAdGuardPassword();
            manager = _manager;
            _manager = null;
            _signature = null;
        }
        finally
        {
            _lifecycleGate.Release();
        }

        if (manager is not null)
        {
            await DisposeManagerAsync(manager).ConfigureAwait(false);
        }

        _lifecycleGate.Dispose();
    }

    private static Task DisposeManagerAsync(RouterManager manager)
    {
        return Task.Run(manager.Dispose);
    }
}
