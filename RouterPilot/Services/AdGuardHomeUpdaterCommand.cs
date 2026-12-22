using System.Text.RegularExpressions;

namespace RouterPilot.Services;

public static class AdGuardHomeUpdaterCommand
{
    public const string BaseCommand = "wget -O update-adguardhome.sh https://get.admon.me/adguard && sh update-adguardhome.sh";
    public const string TestingScriptUrl = "https://app.gl-i.net/adguard";

    public static string BuildStable(bool selectRelease)
    {
        return selectRelease ? BaseCommand + " --select-release" : BaseCommand;
    }

    /// <summary>Testing is deliberately pinned to the script reviewed during the
    /// availability check.  A changed script or absent flag fails before it runs.</summary>
    public static string BuildTesting(string scriptSha256)
    {
        if (!IsSha256(scriptSha256)) throw new ArgumentException("A verified script hash is required.", nameof(scriptSha256));
        return $"wget -q -O update-adguardhome.sh {TestingScriptUrl} && test \"$(sha256sum update-adguardhome.sh | awk '{{print $1}}')\" = \"{scriptSha256.ToLowerInvariant()}\" && sh update-adguardhome.sh --help | grep -F -- '--testing' >/dev/null && sh update-adguardhome.sh --testing";
    }

    public static bool IsApproved(string command) => command == BuildStable(false) || command == BuildStable(true) ||
        Regex.IsMatch(command, "^wget -q -O update-adguardhome\\.sh https://app\\.gl-i\\.net/adguard && test \\\"\\$\\(sha256sum update-adguardhome\\.sh \\| awk '\\{print \\$1\\}'\\)\\\" = \\\"[a-f0-9]{64}\\\" && sh update-adguardhome\\.sh --help \\| grep -F -- '--testing' >/dev/null && sh update-adguardhome\\.sh --testing$", RegexOptions.CultureInvariant);

    private static bool IsSha256(string value) => Regex.IsMatch(value, "^[a-fA-F0-9]{64}$", RegexOptions.CultureInvariant);
}
