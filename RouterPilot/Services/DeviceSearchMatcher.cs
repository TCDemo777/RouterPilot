using System;
using System.Collections.Generic;
using System.Linq;
using RouterPilot.Models;

namespace RouterPilot.Services;

/// <summary>Pure search rules over the existing device snapshot; never changes identity values.</summary>
internal static class DeviceSearchMatcher
{
    internal static bool Matches(ClientInfo device, string? query)
    {
        string search = query?.Trim() ?? string.Empty;
        if (search.Length == 0) return true;

        IEnumerable<string?> names = [
            device.Name, device.RouterName, device.AutomaticName,
            device.RouterConfiguredName, device.AdGuardConfiguredName, device.AdGuardName,
            device.MdnsName, device.Notes, device.CustomCategory, device.Manufacturer,
            device.DeviceType, device.HealthText
        ];
        if (names.Any(value => Contains(value, search))) return true;
        if (Contains(device.IpAddress, search)) return true;

        string normalizedQuery = ClientIdentity.NormalizeHexMac(search);
        string normalizedMac = ClientIdentity.NormalizeHexMac(device.MacAddress);
        return normalizedQuery.Length >= 2 && normalizedMac.Contains(normalizedQuery, StringComparison.OrdinalIgnoreCase);
    }

    internal static bool MatchesFields(string? query, params string?[] fields)
    {
        string search = query?.Trim() ?? string.Empty;
        if (search.Length == 0) return true;
        string normalizedQuery = ClientIdentity.NormalizeHexMac(search);
        foreach (string? field in fields)
        {
            if (Contains(field, search)) return true;
            string normalizedField = ClientIdentity.NormalizeHexMac(field);
            if (normalizedQuery.Length >= 2 && normalizedField.Contains(normalizedQuery, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    private static bool Contains(string? value, string search) =>
        !string.IsNullOrWhiteSpace(value) && value.Contains(search, StringComparison.OrdinalIgnoreCase);
}
