using System.Net;
using RouterPilot.Models;

namespace RouterPilot.Services;

/// <summary>Projects current presence only from identities in a successful live inventory.</summary>
internal static class ClientPresenceProjection
{
    public static HashSet<string> GetLiveIdentityKeys(IEnumerable<ClientInfo> clients) =>
        clients.Select(GetIdentityKey)
            .Where(key => key.Length > 0)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    public static List<ClientInfo> SelectOnline(
        IEnumerable<ClientInfo> clients,
        IReadOnlySet<string> liveIdentityKeys)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return clients.Where(client =>
        {
            string key = GetIdentityKey(client);
            return key.Length > 0 && liveIdentityKeys.Contains(key) && seen.Add(key);
        }).ToList();
    }

    public static string GetIdentityKey(ClientInfo client)
    {
        string mac = ClientIdentity.NormalizeHexMac(client.MacAddress);
        if (mac.Length == 12) return "mac:" + mac;
        if (IPAddress.TryParse(client.IpAddress, out IPAddress? address))
            return "ip:" + ClientIdentity.NormalizeEndpoint(address.ToString());
        return string.Empty;
    }
}
