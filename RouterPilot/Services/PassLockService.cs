using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.IO;
using RouterPilot.Models;

namespace RouterPilot.Services;

/// <summary>Application-level privacy gate. Its verifier is deliberately separate from ordinary settings and fails closed.</summary>
public sealed class PassLockService
{
    private const int Iterations = 600_000;
    private readonly SettingsService _settings;
    private readonly string _recordPath;
    private readonly Action<string> _deleteVerifier;
    private readonly PassLockDiagnostics? _diagnostics;
    private readonly SemaphoreSlim _authenticationGate = new(1, 1);
    private readonly object _sessionGate = new();
    private long _sessionGeneration;
    private bool _authenticatedSession;
    private int _failedAttempts;
    private DateTimeOffset _nextAttemptUtc;
    private bool _orphanRepairAuthenticated;
    private bool _lockOnPrivacySettingsExit;

    public event EventHandler? Locked;
    public event EventHandler? Unlocked;

    public PassLockService(SettingsService settings, ApplicationDataPathProvider paths, PassLockDiagnostics? diagnostics = null)
        : this(settings, paths, File.Delete, diagnostics)
    {
    }

    internal PassLockService(SettingsService settings, ApplicationDataPathProvider paths, Action<string> deleteVerifier, PassLockDiagnostics? diagnostics = null)
    {
        _settings = settings;
        _recordPath = Path.Combine(paths.CurrentPath, "passlock.dat");
        _deleteVerifier = deleteVerifier ?? throw new ArgumentNullException(nameof(deleteVerifier));
        _diagnostics = diagnostics;
    }

    public PassLockSettings Options => _settings.Load().PassLock ?? new PassLockSettings();
    public bool HasAuthenticatedSession => Volatile.Read(ref _authenticatedSession);
    public bool IsLocked
    {
        get
        {
            try { RequireConsistentState(); }
            catch (InvalidOperationException) { return true; }
            return Options.Enabled && !HasAuthenticatedSession;
        }
    }

    public bool HasRecoverableDisabledOrphan
    {
        get
        {
            if (Options.Enabled || !File.Exists(_recordPath)) return false;
            try { _ = ReadRecord(); return true; }
            catch (InvalidOperationException) { return false; }
        }
    }
    public bool RequiresUnlock(PassLockArea area)
    {
        PassLockSettings options = Options;
        try { RequireConsistentState(); }
        catch (InvalidOperationException) { return true; }
        if (!options.Enabled) return false;
        bool protectedArea = area switch
        {
            PassLockArea.WirelessNetworks => options.WirelessNetworks,
            PassLockArea.Vpn => options.Vpn,
            PassLockArea.PortForwarding => options.PortForwarding,
            PassLockArea.AnalyticsApplications => options.AnalyticsApplications,
            PassLockArea.DnsBlockedServices => options.DnsBlockedServices,
            PassLockArea.DnsSchedules => options.DnsSchedules,
            PassLockArea.DnsSettings => options.DnsSettings,
            PassLockArea.Sqm => options.Sqm,
            PassLockArea.MaintenanceAdGuardHome => options.MaintenanceAdGuardHome,
            PassLockArea.MaintenanceTailscale => options.MaintenanceTailscale,
            PassLockArea.Devices => options.Devices,
            PassLockArea.Settings => options.Settings,
            // Privacy & Security contains the controls that govern PassLock,
            // so it is protected whenever PassLock is enabled. The persisted
            // PrivacyAndSecurity value is retained only for legacy profile
            // compatibility and is never an authorization policy.
            PassLockArea.PrivacyAndSecurity => true,
            _ => true
        };
        return protectedArea && IsLocked;
    }

    public bool IsAreaProtected(PassLockArea area)
    {
        PassLockSettings options = Options;
        try { RequireConsistentState(); }
        catch (InvalidOperationException) { return true; }
        if (!options.Enabled) return false;
        return area switch
        {
            PassLockArea.WirelessNetworks => options.WirelessNetworks,
            PassLockArea.Vpn => options.Vpn,
            PassLockArea.PortForwarding => options.PortForwarding,
            PassLockArea.AnalyticsApplications => options.AnalyticsApplications,
            PassLockArea.DnsBlockedServices => options.DnsBlockedServices,
            PassLockArea.DnsSchedules => options.DnsSchedules,
            PassLockArea.DnsSettings => options.DnsSettings,
            PassLockArea.Sqm => options.Sqm,
            PassLockArea.MaintenanceAdGuardHome => options.MaintenanceAdGuardHome,
            PassLockArea.MaintenanceTailscale => options.MaintenanceTailscale,
            PassLockArea.Devices => options.Devices,
            PassLockArea.Settings => options.Settings,
            PassLockArea.PrivacyAndSecurity => true,
            _ => true
        };
    }

    public bool IsSettingsTabProtected(string? tabTag) =>
        string.Equals(tabTag, "Privacy", StringComparison.Ordinal) &&
        IsAreaProtected(PassLockArea.PrivacyAndSecurity);

    public bool RequiresUnlockForSettingsTab(string? tabTag) =>
        string.Equals(tabTag, "Privacy", StringComparison.Ordinal) &&
        RequiresUnlock(PassLockArea.PrivacyAndSecurity);

    public void Configure(string pin, PassLockSettings options)
    {
        ValidatePin(pin);
        byte[] protectedRecord = CreateProtectedRecord(pin);
        try { PersistConfiguredState(protectedRecord, options); }
        finally { CryptographicOperations.ZeroMemory(protectedRecord); }
    }

    /// <summary>Performs expensive PIN derivation off the caller (normally WPF UI) thread.</summary>
    public async Task ConfigureAsync(string pin, PassLockSettings options,
        bool requireAuthenticatedSession = false, CancellationToken cancellationToken = default)
    {
        ValidatePin(pin);
        long generation = Interlocked.Read(ref _sessionGeneration);
        if (requireAuthenticatedSession)
        {
            RequireConsistentState();
            if (!Options.Enabled || !HasAuthenticatedSession)
                throw new UnauthorizedAccessException("Authenticate before changing the PassLock PIN.");
        }

        byte[] protectedRecord = await Task.Run(() => CreateProtectedRecord(pin), cancellationToken);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (requireAuthenticatedSession)
            {
                // Lock() serializes on this gate. If the shared session expires
                // during derivation, the verifier is not replaced.
                lock (_sessionGate)
                {
                    if (generation != _sessionGeneration || !_authenticatedSession)
                        throw new UnauthorizedAccessException("Authenticate again before changing the PassLock PIN.");
                    PersistConfiguredState(protectedRecord, options);
                }
            }
            else
            {
                PersistConfiguredState(protectedRecord, options);
            }
        }
        finally { CryptographicOperations.ZeroMemory(protectedRecord); }
    }

    private void PersistConfiguredState(byte[] protectedRecord, PassLockSettings options)
    {
        WriteProtectedRecordAtomically(protectedRecord);
        AppSettings settings = _settings.Load();
        options.Enabled = true;
        _settings.SavePassLockPolicy(settings, options);
        Volatile.Write(ref _authenticatedSession, true);
        Unlocked?.Invoke(this, EventArgs.Empty);
    }

    private static void ValidatePin(string pin)
    {
        if (pin.Length != 4 || !pin.All(char.IsAsciiDigit))
            throw new ArgumentException("PassLock requires a four-digit PIN.");
    }

    private static byte[] CreateProtectedRecord(string pin)
    {
        byte[] salt = RandomNumberGenerator.GetBytes(16);
        byte[] pinBytes = Encoding.UTF8.GetBytes(pin);
        byte[] verifier = [];
        byte[] serialized = [];
        try
        {
            verifier = Rfc2898DeriveBytes.Pbkdf2(pinBytes, salt, Iterations, HashAlgorithmName.SHA512, 32);
            serialized = JsonSerializer.SerializeToUtf8Bytes(new Record(Convert.ToBase64String(salt), Convert.ToBase64String(verifier), Iterations));
            return ProtectedData.Protect(serialized, null, DataProtectionScope.CurrentUser);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(pinBytes);
            CryptographicOperations.ZeroMemory(verifier);
            CryptographicOperations.ZeroMemory(serialized);
            CryptographicOperations.ZeroMemory(salt);
        }
    }

    public void UpdatePolicy(PassLockSettings options)
    {
        RequireConsistentState();
        if (!Options.Enabled || !HasAuthenticatedSession)
            throw new UnauthorizedAccessException("Authenticate before changing PassLock policy.");
        AppSettings settings = _settings.Load();
        options.Enabled = true;
        _settings.SavePassLockPolicy(settings, options);
        Volatile.Write(ref _authenticatedSession, true);
    }

    internal void ArmInitialSetupPrivacySession()
    {
        if (!Options.Enabled || IsLocked)
            throw new InvalidOperationException("PassLock setup must establish an authenticated session before arming its exit lock.");
        _lockOnPrivacySettingsExit = true;
    }

    public bool PrivacySettingsExited()
    {
        if (!_lockOnPrivacySettingsExit) return false;
        _lockOnPrivacySettingsExit = false;
        Lock();
        return true;
    }

    public bool TryUpdatePolicy(string currentPin, PassLockSettings options)
    {
        if (!Options.Enabled || !TryUnlock(currentPin)) return false;
        UpdatePolicy(options);
        return true;
    }

    public void ChangePin(string currentPin, string newPin)
    {
        if (!TryUnlock(currentPin)) throw new UnauthorizedAccessException("Current PIN was not accepted.");
        ChangePinForAuthenticatedSession(newPin);
    }

    public void ChangePinForAuthenticatedSession(string newPin)
    {
        if (newPin.Length != 4 || !newPin.All(char.IsAsciiDigit)) throw new ArgumentException("PassLock requires a four-digit PIN.");
        RequireConsistentState();
        if (!Options.Enabled || !HasAuthenticatedSession) throw new UnauthorizedAccessException("Authenticate before changing the PassLock PIN.");
        Configure(newPin, Options);
    }

    public Task ChangePinForAuthenticatedSessionAsync(string newPin, CancellationToken cancellationToken = default)
    {
        ValidatePin(newPin);
        RequireConsistentState();
        if (!Options.Enabled || !HasAuthenticatedSession)
            throw new UnauthorizedAccessException("Authenticate before changing the PassLock PIN.");
        return ConfigureAsync(newPin, Options, requireAuthenticatedSession: true, cancellationToken);
    }

    public void Disable(string currentPin)
    {
        if (!TryUnlock(currentPin)) throw new UnauthorizedAccessException("Current PIN was not accepted.");
        DisableForAuthenticatedSession();
    }

    public void DisableForAuthenticatedSession()
    {
        RequireConsistentState();
        if (!Options.Enabled || !HasAuthenticatedSession) throw new UnauthorizedAccessException("Authenticate before disabling PassLock.");
        AppSettings settings = _settings.Load();
        byte[] protectedVerifier = File.ReadAllBytes(_recordPath);
        try
        {
            // Settings persistence is atomic. Saving the off policy first means
            // a process interruption leaves a valid, PIN-repairable orphan,
            // rather than an enabled policy with a missing verifier.
            PassLockSettings previousPolicy = CopyPassLockSettings(settings.PassLock);
            settings.PassLock = new PassLockSettings();
            _settings.SavePassLockPolicy(settings, settings.PassLock);
            try
            {
                _deleteVerifier(_recordPath);
                if (File.Exists(_recordPath))
                    throw new IOException("PassLock verifier could not be removed.");
            }
            catch (Exception exception)
            {
                // On an ordinary I/O failure, restore the previous policy. If
                // the process is interrupted before this rollback, the
                // authenticated orphan-repair path remains available.
                if (!File.Exists(_recordPath))
                    WriteProtectedRecordAtomically(protectedVerifier);
                settings.PassLock = previousPolicy;
                _settings.SavePassLockPolicy(settings, previousPolicy);
                if (exception is UnauthorizedAccessException)
                    throw new IOException("PassLock verifier could not be removed.", exception);
                throw;
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(protectedVerifier);
        }
        Lock();
    }

    public bool TryUnlock(string pin)
    {
        if (!_authenticationGate.Wait(0)) return false;
        try { return TryUnlockCore(pin, orphanRecovery: false, CancellationToken.None); }
        finally { _authenticationGate.Release(); }
    }

    public Task<bool> TryUnlockAsync(string pin, CancellationToken cancellationToken = default) =>
        TryUnlockAsyncCore(pin, orphanRecovery: false, cancellationToken);

    public bool TryUnlockOrphanedVerifier(string pin)
    {
        if (!_authenticationGate.Wait(0)) return false;
        try { return TryUnlockCore(pin, orphanRecovery: true, CancellationToken.None); }
        finally { _authenticationGate.Release(); }
    }

    public Task<bool> TryUnlockOrphanedVerifierAsync(string pin, CancellationToken cancellationToken = default) =>
        TryUnlockAsyncCore(pin, orphanRecovery: true, cancellationToken);

    private Task<bool> TryUnlockAsyncCore(string pin, bool orphanRecovery, CancellationToken cancellationToken)
    {
        if (!_authenticationGate.Wait(0))
            return Task.FromResult(false);
        return AuthenticateAsync();

        async Task<bool> AuthenticateAsync()
        {
            using CancellationTokenRegistration registration = cancellationToken.Register(() =>
            {
                lock (_sessionGate)
                    Interlocked.Increment(ref _sessionGeneration);
            });
            try
            {
                return await Task.Run(
                    () => TryUnlockCore(pin, orphanRecovery, cancellationToken),
                    cancellationToken).ConfigureAwait(false);
            }
            finally { _authenticationGate.Release(); }
        }
    }

    private bool TryUnlockCore(string pin, bool orphanRecovery, CancellationToken cancellationToken)
    {
        _orphanRepairAuthenticated = false;
        if (orphanRecovery)
        {
            if (Options.Enabled || !File.Exists(_recordPath)) return false;
            _ = ReadRecord();
        }
        else
        {
            RequireConsistentState();
        }

        long generation = Interlocked.Read(ref _sessionGeneration);
        bool authenticated = TryUnlockRecord(pin, generation, cancellationToken);
        if (authenticated && orphanRecovery && generation == Interlocked.Read(ref _sessionGeneration))
            _orphanRepairAuthenticated = true;
        return authenticated;
    }

    public void CompleteOrphanedVerifierRepair(bool confirmed)
    {
        if (!confirmed) throw new OperationCanceledException("PassLock repair was cancelled.");
        if (Options.Enabled || !File.Exists(_recordPath) || !HasAuthenticatedSession || !_orphanRepairAuthenticated)
            throw new UnauthorizedAccessException("Authenticate to repair the disabled PassLock verifier state.");

        byte[] protectedVerifier = File.ReadAllBytes(_recordPath);
        try
        {
            _ = ReadRecord();
            try
            {
                _deleteVerifier(_recordPath);
                if (File.Exists(_recordPath))
                    throw new IOException("PassLock verifier could not be removed.");
            }
            catch
            {
                Lock();
                throw new IOException("PassLock repair could not be completed.");
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(protectedVerifier);
        }
        _orphanRepairAuthenticated = false;
        Lock();
    }

    private bool TryUnlockRecord(string pin, long generation, CancellationToken cancellationToken)
    {
        Record record = ReadRecord();
        // ReadRecord restores the persisted throttle before making an attempt;
        // otherwise restarting the application would bypass it.
        if (DateTimeOffset.UtcNow < _nextAttemptUtc) return false;
        byte[] actual = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(pin), Convert.FromBase64String(record.Salt), record.Iterations, HashAlgorithmName.SHA512, 32);
        bool valid = CryptographicOperations.FixedTimeEquals(actual, Convert.FromBase64String(record.Verifier));
        CryptographicOperations.ZeroMemory(actual);
        if (cancellationToken.IsCancellationRequested || generation != Interlocked.Read(ref _sessionGeneration))
            return false;
        if (!valid) { _failedAttempts++; _nextAttemptUtc = DateTimeOffset.UtcNow.AddSeconds(Math.Min(30, Math.Pow(2, Math.Min(_failedAttempts, 5)))); PersistThrottle(record); return false; }
        _failedAttempts = 0; _nextAttemptUtc = default; PersistThrottle(record);
        lock (_sessionGate)
        {
            if (generation != _sessionGeneration || cancellationToken.IsCancellationRequested)
                return false;
            Volatile.Write(ref _authenticatedSession, true);
        }
        Unlocked?.Invoke(this, EventArgs.Empty);
        return true;
    }

    private static PassLockSettings CopyPassLockSettings(PassLockSettings value) => new()
    {
        Enabled = value.Enabled,
        WirelessNetworks = value.WirelessNetworks,
        Vpn = value.Vpn,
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
        TimeoutMinutes = value.TimeoutMinutes,
        LockWhenLeavingProtectedArea = value.LockWhenLeavingProtectedArea,
        LockWhenMinimized = value.LockWhenMinimized
    };

    public void Lock()
    {
        bool wasAuthenticated;
        lock (_sessionGate)
        {
            Interlocked.Increment(ref _sessionGeneration);
            wasAuthenticated = _authenticatedSession;
            Volatile.Write(ref _authenticatedSession, false);
        }
        _orphanRepairAuthenticated = false;
        _lockOnPrivacySettingsExit = false;
        _diagnostics?.Record("lock.event", reason: wasAuthenticated ? "session-locked" : "already-locked");
        Locked?.Invoke(this, EventArgs.Empty);
    }
    public void RequireConsistentState()
    {
        bool recordExists = File.Exists(_recordPath);
        if (Options.Enabled)
        {
            if (!recordExists) throw new InvalidOperationException("PassLock recovery is required; the protected verifier is unavailable.");
            _ = ReadRecord();
            return;
        }
        if (recordExists)
            throw new InvalidOperationException("PassLock recovery is required; the protected verifier state is inconsistent.");
    }
    private Record ReadRecord()
    {
        try
        {
            Record record = JsonSerializer.Deserialize<Record>(ProtectedData.Unprotect(File.ReadAllBytes(_recordPath), null, DataProtectionScope.CurrentUser)) ?? throw new CryptographicException();
            byte[] salt = Convert.FromBase64String(record.Salt);
            byte[] verifier = Convert.FromBase64String(record.Verifier);
            if (salt.Length != 16 || verifier.Length != 32 || record.Iterations != Iterations || record.FailedAttempts < 0 ||
                (record.NextAttemptUtc != default && record.NextAttemptUtc < DateTimeOffset.UnixEpoch))
                throw new CryptographicException();
            _failedAttempts = record.FailedAttempts; _nextAttemptUtc = record.NextAttemptUtc;
            return record;
        }
        catch { throw new InvalidOperationException("PassLock recovery is required; the protected verifier is unavailable."); }
    }
    private void PersistThrottle(Record record)
    {
        byte[] serialized = JsonSerializer.SerializeToUtf8Bytes(record with { FailedAttempts = _failedAttempts, NextAttemptUtc = _nextAttemptUtc });
        byte[] protectedRecord = ProtectedData.Protect(serialized, null, DataProtectionScope.CurrentUser);
        try { WriteProtectedRecordAtomically(protectedRecord); }
        finally
        {
            CryptographicOperations.ZeroMemory(serialized);
            CryptographicOperations.ZeroMemory(protectedRecord);
        }
    }

    private void WriteProtectedRecordAtomically(byte[] protectedRecord)
    {
        string temporaryPath = _recordPath + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_recordPath)!);
            using (var stream = new FileStream(temporaryPath, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                stream.Write(protectedRecord);
                stream.Flush(flushToDisk: true);
            }

            if (File.Exists(_recordPath))
                File.Replace(temporaryPath, _recordPath, null, ignoreMetadataErrors: true);
            else
                File.Move(temporaryPath, _recordPath);
        }
        catch
        {
            try { if (File.Exists(temporaryPath)) File.Delete(temporaryPath); }
            catch { /* The temporary file is never treated as authoritative. */ }
            throw;
        }
    }
    private sealed record Record(string Salt, string Verifier, int Iterations, int FailedAttempts = 0, DateTimeOffset NextAttemptUtc = default);
}
