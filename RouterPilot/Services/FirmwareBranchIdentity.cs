using System.Text.RegularExpressions;

namespace RouterPilot.Services;

/// <summary>Normalises explicit firmware branch metadata without treating a
/// numeric version as a branch identifier.</summary>
internal static class FirmwareBranchIdentity
{
    internal static string FromMetadata(string? branch, string? version)
    {
        string explicitValue = Normalize(branch);
        string versionQualifier = QualifierFromVersion(version);
        if (explicitValue.Length == 0) return versionQualifier;
        if (versionQualifier.Length == 0) return explicitValue;
        return string.Equals(explicitValue, versionQualifier, StringComparison.OrdinalIgnoreCase)
            ? explicitValue
            : string.Empty;
    }

    internal static bool IsConfirmed(string? branch) => Normalize(branch).Length > 0;

    internal static bool Matches(string? current, string? candidate) =>
        IsConfirmed(current) && IsConfirmed(candidate) &&
        string.Equals(Normalize(current), Normalize(candidate), StringComparison.OrdinalIgnoreCase);

    internal static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        string normalized = value.Trim().ToLowerInvariant();
        return normalized switch
        {
            "release" or "stable" or "official" => "release",
            "beta" => "beta",
            "snapshot" or "nightly" => "snapshot",
            _ when Regex.IsMatch(normalized, "^[a-z0-9][a-z0-9._-]{0,63}$") => normalized,
            _ => string.Empty
        };
    }

    private static string QualifierFromVersion(string? version)
    {
        if (string.IsNullOrWhiteSpace(version)) return string.Empty;
        Match match = Regex.Match(version, @"\d+(?:\.\d+)+(?:[-_]?)(?<branch>[a-z][a-z0-9._-]+)", RegexOptions.IgnoreCase);
        return match.Success ? Normalize(match.Groups["branch"].Value) : string.Empty;
    }
}
