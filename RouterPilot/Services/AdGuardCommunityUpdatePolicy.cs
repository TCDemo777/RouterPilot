using RouterPilot.Models;

namespace RouterPilot.Services;

/// <summary>Pure, fail-closed eligibility policy for a community updater command.
/// It performs no network or router work and deliberately has no fallback path.</summary>
public static class AdGuardCommunityUpdatePolicy
{
    public static AdGuardCommunityUpdateAvailability Evaluate(
        string? installedVersion,
        AdGuardHomeBuildKind installedKind,
        AdGuardCommunityUpdateChannel channel,
        string? candidateVersion,
        AdGuardCommunityUpdaterPreflight preflight,
        string? binaryAsset,
        string? checksum,
        string? scriptSha256,
        bool metadataCurrent)
    {
        if (!metadataCurrent)
            return Result(channel, candidateVersion, preflight.Architecture, checksum, scriptSha256, "Community metadata is stale or unavailable.");
        if (channel == AdGuardCommunityUpdateChannel.Testing && installedKind != AdGuardHomeBuildKind.Beta)
            return Result(channel, candidateVersion, preflight.Architecture, checksum, scriptSha256, "Testing channel is limited to recognised existing beta installations.");
        if (channel == AdGuardCommunityUpdateChannel.Stable && installedKind != AdGuardHomeBuildKind.UpstreamStable)
            return Result(channel, candidateVersion, preflight.Architecture, checksum, scriptSha256, "Stable community channel does not match the installed release channel.");
        if (!AdGuardHomeMaintenanceService.Compare(installedVersion, candidateVersion, out int comparison) || comparison >= 0)
            return Result(channel, candidateVersion, preflight.Architecture, checksum, scriptSha256, "Community release is not newer than the installed build.");
        if (binaryAsset is null)
            return Result(channel, candidateVersion, preflight.Architecture, checksum, scriptSha256, "No community binary matches this router architecture.");
        if (!preflight.HasSupportedFirmware)
            return Result(channel, candidateVersion, preflight.Architecture, checksum, scriptSha256, "Community updater requires supported GL.iNet firmware 4 or later.");
        if (!preflight.HasRequiredSpace)
            return Result(channel, candidateVersion, preflight.Architecture, checksum, scriptSha256, "At least 15 MB of free router storage is required.");
        if (!preflight.HasSupportedLayout)
            return Result(channel, candidateVersion, preflight.Architecture, checksum, scriptSha256, "Firmware AdGuard Home installation layout could not be confirmed.");
        if (!preflight.Sha256Available || string.IsNullOrWhiteSpace(checksum))
            return Result(channel, candidateVersion, preflight.Architecture, checksum, scriptSha256, "Community checksum for the matching architecture is unavailable.");
        if (channel == AdGuardCommunityUpdateChannel.Testing && !IsSha256(scriptSha256))
            return Result(channel, candidateVersion, preflight.Architecture, checksum, scriptSha256, "Community testing script integrity could not be verified.");
        return new(channel, candidateVersion, preflight.Architecture, checksum, scriptSha256,
            channel == AdGuardCommunityUpdateChannel.Testing ? "Compatible community testing update verified." : "Compatible community update verified.", true);
    }

    private static AdGuardCommunityUpdateAvailability Result(AdGuardCommunityUpdateChannel channel, string? version, string? architecture,
        string? checksum, string? scriptSha256, string message) => new(channel, version, architecture, checksum, scriptSha256, message, false);

    private static bool IsSha256(string? value) => value is { Length: 64 } && value.All(Uri.IsHexDigit);
}
