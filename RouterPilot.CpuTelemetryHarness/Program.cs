using RouterPilot.Services;
using RouterPilot.ViewModels;
using RouterPilot.Configuration;
using RouterPilot.Models;

namespace RouterPilot.CpuTelemetryHarness;

internal static class Program
{
    private static int _checks;

    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
        _checks++;
    }

    private static async Task<int> Main(string[] args)
    {
        if (args.Contains("--read-only-router", StringComparer.Ordinal))
            return await VerifyConnectedRouterCpuAsync();

        var sampler = new CpuTelemetrySampler();
        CpuTelemetryObservation baseline = sampler.Observe("cpu 100 0 50 500 10 0 0 0\n4\n");
        Check(baseline.State == CpuTelemetryState.Pending && baseline.UsagePercent is null,
            "The first valid counter sample should only establish the baseline.");

        CpuTelemetryObservation measured = sampler.Observe("cpu 120 0 60 520 12 0 0 0\n4\n");
        Check(measured.State == CpuTelemetryState.Available && measured.LogicalProcessorCount == 4,
            "A second valid sample should report measured utilisation and core count.");
        Check(Math.Abs(measured.UsagePercent!.Value - (30d / 52d * 100d)) < 0.0001,
            "Utilisation must be calculated from actual busy and idle counter deltas.");

        CpuTelemetryObservation failedAfterMeasurement = sampler.Observe("SSH_CONNECTION_FAILED\n");
        Check(failedAfterMeasurement.State == CpuTelemetryState.Stale &&
              failedAfterMeasurement.UsagePercent == measured.UsagePercent,
            "A failed sample should preserve the last real reading and mark it stale.");

        var unsupported = new CpuTelemetrySampler();
        Check(unsupported.Observe("not a proc stat sample\n").State == CpuTelemetryState.Unavailable,
            "Unsupported or malformed telemetry must be unavailable, not pending.");

        var noDelta = new CpuTelemetrySampler();
        noDelta.Observe("cpu 100 0 50 500 10 0 0 0\n4\n");
        Check(noDelta.Observe("cpu 100 0 50 500 10 0 0 0\n4\n").State == CpuTelemetryState.Pending,
            "A valid unchanged baseline may remain pending while awaiting a follow-up sample.");
        Check(noDelta.ResolvePending().State == CpuTelemetryState.Unavailable,
            "A bounded sample attempt must resolve pending to unavailable when no delta exists.");

        var viewModel = new DashboardViewModel();
        viewModel.CpuUtilisationPending = true;
        viewModel.ResolvePendingCpuTelemetryAfterRefreshFailure();
        Check(!viewModel.CpuUtilisationPending && viewModel.CpuUsageDisplay == "N/A",
            "A failed dashboard refresh must clear initial Pending when no CPU reading exists.");
        viewModel.CpuUsage = "12.5%";
        viewModel.ResolvePendingCpuTelemetryAfterRefreshFailure();
        Check(viewModel.CpuUtilisationStale && viewModel.CpuUsageDisplay.Contains("12.5%") &&
              viewModel.CpuUsageDisplay.Contains("stale", StringComparison.OrdinalIgnoreCase),
            "A failed dashboard refresh must retain the real prior measurement and mark it stale.");

        Console.WriteLine($"CPU telemetry harness passed {_checks} checks.");
        return 0;
    }

    private static async Task<int> VerifyConnectedRouterCpuAsync()
    {
        try
        {
            var settingsService = new SettingsService(new ApplicationDataPathProvider());
            AppSettings appSettings = settingsService.Load();
            RouterProfile? profile = appSettings.RouterProfiles.FirstOrDefault(
                item => item.Id == appSettings.ActiveRouterProfileId);
            if (profile is null || string.IsNullOrWhiteSpace(profile.RouterHost) ||
                !appSettings.TrustedSshHostFingerprints.TryGetValue(
                    RouterConnectionOptions.NormaliseHost(profile.RouterHost), out string? pinnedFingerprint))
            {
                Console.WriteLine("Read-only router verification skipped: no active profile with an existing trusted SSH host key.");
                return 2;
            }

            string password = profile.SshAuthenticationMethod == SshAuthenticationMethod.Password
                ? settingsService.DecryptPassword(profile.EncryptedPassword)
                : string.Empty;
            string keyPassphrase = profile.SshAuthenticationMethod == SshAuthenticationMethod.PrivateKey
                ? settingsService.DecryptPassword(profile.EncryptedPrivateKeyPassphrase)
                : string.Empty;
            if (profile.SshAuthenticationMethod == SshAuthenticationMethod.Password &&
                string.IsNullOrEmpty(password))
            {
                Console.WriteLine("Read-only router verification unavailable: saved router authentication could not be opened in this process context.");
                return 2;
            }

            var sshSettings = new SshConnectionSettings
            {
                Host = RouterConnectionOptions.NormaliseHost(profile.RouterHost),
                Port = profile.SshPort,
                Username = profile.Username,
                AuthenticationMethod = profile.SshAuthenticationMethod,
                Password = password,
                PrivateKeyPath = profile.PrivateKeyPath,
                PrivateKeyPassphrase = keyPassphrase
            };
            using var ssh = new GLInetSshService(
                sshSettings,
                new SshConnectionFactory(),
                new PinnedHostKeyTrust(sshSettings.Host, pinnedFingerprint));

            const string command =
                "awk '/^cpu / { print; exit }' /proc/stat; " +
                "(getconf _NPROCESSORS_ONLN 2>/dev/null || " +
                "grep -c '^processor' /proc/cpuinfo) | head -n1";
            var sampler = new CpuTelemetrySampler();
            string first = await ssh.RunCommandAsync(command);
            if (first.StartsWith("SSH_", StringComparison.OrdinalIgnoreCase))
            {
                Console.WriteLine("Read-only router verification unavailable: the existing SSH session could not be established.");
                return 2;
            }

            CpuTelemetryObservation observation = sampler.Observe(first);
            if (observation.State == CpuTelemetryState.Pending)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(500));
                string second = await ssh.RunCommandAsync(command);
                observation = second.StartsWith("SSH_", StringComparison.OrdinalIgnoreCase)
                    ? sampler.ResolvePending()
                    : sampler.Observe(second);
            }

            if (observation.State == CpuTelemetryState.Available && observation.UsagePercent is double percent)
            {
                Console.WriteLine($"Read-only router CPU verification succeeded: {percent.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)}%, logical processors={observation.LogicalProcessorCount?.ToString() ?? "unknown"}.");
                return 0;
            }

            Console.WriteLine($"Read-only router CPU verification returned {observation.State}.");
            return 2;
        }
        catch (Exception exception)
        {
            Console.WriteLine($"Read-only router verification unavailable ({exception.GetType().Name}).");
            return 2;
        }
    }

    private sealed class PinnedHostKeyTrust(string expectedHost, string expectedFingerprint) : ISshHostKeyTrustService
    {
        public SshHostKeyTrustDecision Evaluate(string host, string fingerprintSha256)
        {
            string normalizedHost = RouterConnectionOptions.NormaliseHost(host);
            return string.Equals(normalizedHost, expectedHost, StringComparison.OrdinalIgnoreCase) &&
                   string.Equals(NormalizeFingerprint(fingerprintSha256), NormalizeFingerprint(expectedFingerprint), StringComparison.Ordinal)
                ? SshHostKeyTrustDecision.Trusted
                : SshHostKeyTrustDecision.Rejected;
        }

        private static string NormalizeFingerprint(string value) => value.StartsWith("SHA256:", StringComparison.OrdinalIgnoreCase)
            ? "SHA256:" + value[7..]
            : "SHA256:" + value;
    }
}
