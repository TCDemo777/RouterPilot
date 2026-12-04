using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using RouterPilot.Models;

namespace RouterPilot.Services;

public partial class RouterManager
{
    private readonly SemaphoreSlim _portForwardGate = new(1, 1);
    private const string OpenWrtForwardReadCommand = "if command -v uci >/dev/null 2>&1; then printf '__RP_UCI_BEGIN__\\n'; uci -q export firewall 2>&1; rc=$?; printf '\\n__RP_UCI_RC__%s\\n' \"$rc\"; else printf '__RP_NO_UCI__\\n'; fi";

    internal async Task<PortForwardDiscoveryResult> GetPortForwardDiscoveryAsync(CancellationToken token)
    {
        IReadOnlyList<PortForwardRuleInfo>? glInetRules = null;
        IReadOnlyList<PortForwardRuleInfo>? openWrtRules = null;
        bool glInetAvailable = false;
        bool openWrtAvailable = false;

        try
        {
            glInetRules = await GetPortForwardRulesAsync(token).ConfigureAwait(false);
            glInetAvailable = true;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch { }

        try
        {
            string output = await RunReadOnlySshCommandAsync(OpenWrtForwardReadCommand, TimeSpan.FromSeconds(15), token).ConfigureAwait(false);
            openWrtRules = OpenWrtPortForwardParser.ParseCommandOutput(output);
            openWrtAvailable = true;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch { }

        if (!glInetAvailable && !openWrtAvailable)
            throw new InvalidOperationException("Neither GL.iNet nor OpenWrt port-forward configuration could be read.");

        List<PortForwardRuleInfo> merged = PortForwardRuleReconciler.Merge(glInetRules ?? [], openWrtRules ?? []);

        string coverage = (glInetAvailable, openWrtAvailable) switch
        {
            (true, true) => "GL.iNet and OpenWrt configuration inspected.",
            (true, false) => "GL.iNet rules shown; OpenWrt/LuCI configuration could not be inspected.",
            (false, true) => "OpenWrt rules shown; GL.iNet interface could not be inspected.",
            _ => "Port forwarding configuration unavailable."
        };
        return new PortForwardDiscoveryResult(merged, glInetAvailable, openWrtAvailable, coverage);
    }

    internal async Task<IReadOnlyList<PortForwardRuleInfo>> GetPortForwardRulesAsync(CancellationToken token)
    {
        string sid = await _sessionService.GetAdminTokenAsync(token);
        using JsonDocument document = await _sessionService.CallAsync(sid, "firewall", "get_port_forward_list", token);
        if (!document.RootElement.TryGetProperty("result", out JsonElement result))
            throw new InvalidOperationException("Firewall port-forward response did not contain a result.");
        if (!result.TryGetProperty("res", out JsonElement rules) || rules.ValueKind != JsonValueKind.Array)
            throw new InvalidOperationException("Firewall port-forward response did not contain a rule list.");
        return rules.EnumerateArray().Select(ParsePortForward).Where(rule => !string.IsNullOrWhiteSpace(rule.Id)).ToList();
    }

    internal async Task<PortForwardOperationResult> MutatePortForwardAsync(PortForwardRpcOperation operation, string? id, PortForwardRuleRequest? request, CancellationToken token)
    {
        await _portForwardGate.WaitAsync(token);
        try
        {
            object payload = operation switch
            {
                PortForwardRpcOperation.Add when request is not null => ToPayload(request),
                PortForwardRpcOperation.Update when request is not null && !string.IsNullOrWhiteSpace(id) => ToPayload(request, id),
                PortForwardRpcOperation.Delete when !string.IsNullOrWhiteSpace(id) => new { id },
                _ => throw new ArgumentException()
            };
            string sid = await _sessionService.GetAdminTokenAsync(token);
            using JsonDocument _ = await _sessionService.CallPortForwardAsync(sid, operation, payload, token);
            return new PortForwardOperationResult { Success = true, RuleId = id };
        }
        catch { return new PortForwardOperationResult { FailureCategory = "RemoteApplyFailed", Message = "RouterPilot could not apply the port forward." }; }
        finally { _portForwardGate.Release(); }
    }

    private static object ToPayload(PortForwardRuleRequest request, string? id = null) => id is null
        ? new { name = request.Name, proto = request.Protocol, dest = request.DestinationZone, dest_ip = request.DestinationIp, dest_port = request.InternalPort, enabled = request.Enabled, src = request.SourceZone, src_dport = request.ExternalPort }
        : new { id, name = request.Name, proto = request.Protocol, dest = request.DestinationZone, dest_ip = request.DestinationIp, dest_port = request.InternalPort, enabled = request.Enabled, src = request.SourceZone, src_dport = request.ExternalPort };
    private static PortForwardRuleInfo ParsePortForward(JsonElement rule)
    {
        bool stateKnown = rule.TryGetProperty("enabled", out JsonElement enabled) &&
            enabled.ValueKind is JsonValueKind.True or JsonValueKind.False;
        return new PortForwardRuleInfo
        {
            Id = Read(rule, "id"), Name = Read(rule, "name"), Protocol = Read(rule, "proto"),
            SourceZone = Read(rule, "src"), ExternalPort = Read(rule, "src_dport"),
            DestinationZone = Read(rule, "dest"), DestinationIp = Read(rule, "dest_ip"),
            InternalPort = Read(rule, "dest_port"), Enabled = stateKnown && enabled.ValueKind == JsonValueKind.True,
            EnabledStateKnown = stateKnown, SourceAddress = Read(rule, "src_ip"), AddressFamily = Read(rule, "family")
        };
    }
    private static string Read(JsonElement value, string property) => value.TryGetProperty(property, out JsonElement result) ? result.ToString() : string.Empty;

}

public static class PortForwardRuleReconciler
{
    public static List<PortForwardRuleInfo> Merge(IEnumerable<PortForwardRuleInfo> glInetSource, IEnumerable<PortForwardRuleInfo> openWrtSource)
    {
        List<PortForwardRuleInfo> merged = glInetSource.ToList();
        foreach (PortForwardRuleInfo openWrt in openWrtSource)
        {
            List<PortForwardRuleInfo> candidates = merged.Where(glInet => CanReconcile(glInet, openWrt)).ToList();
            if (candidates.Count == 1)
            {
                PortForwardRuleInfo match = candidates[0];
                match.DiscoverySource = "Both";
                if (!match.EnabledStateKnown && openWrt.EnabledStateKnown)
                {
                    match.Enabled = openWrt.Enabled;
                    match.EnabledStateKnown = true;
                }
                match.AddressFamily = openWrt.AddressFamily;
                match.SourceAddress = openWrt.SourceAddress;
                match.AdditionalOptions = openWrt.AdditionalOptions;
                match.OpenWrtSectionId = openWrt.OpenWrtSectionId;
                continue;
            }
            // Ambiguous identities remain visible as separate records instead of
            // silently dropping a configured redirect.
            merged.Add(openWrt);
        }
        return merged;
    }

    private static bool CanReconcile(PortForwardRuleInfo glInet, PortForwardRuleInfo openWrt)
    {
        if (!string.IsNullOrWhiteSpace(openWrt.SourceAddress) || !string.IsNullOrWhiteSpace(openWrt.AddressFamily) &&
            !openWrt.AddressFamily.Equals("ipv4", StringComparison.OrdinalIgnoreCase)) return false;
        if (openWrt.AdditionalOptions.Keys.Any(key => key is not ("name" or "src" or "dest" or "proto" or "src_dport" or "dest_ip" or "dest_port" or "enabled" or "target" or "family"))) return false;
        return Same(glInet.Name, openWrt.Name) && Same(glInet.SourceZone, openWrt.SourceZone) &&
               Same(glInet.DestinationZone, openWrt.DestinationZone) &&
               Same(NormaliseProtocol(glInet.Protocol), NormaliseProtocol(openWrt.Protocol)) &&
               Same(glInet.ExternalPort, openWrt.ExternalPort) && Same(glInet.DestinationIp, openWrt.DestinationIp) &&
               Same(glInet.InternalPort, openWrt.InternalPort);
    }
    private static bool Same(string left, string right) => string.Equals(left.Trim(), right.Trim(), StringComparison.OrdinalIgnoreCase);
    private static string NormaliseProtocol(string value) => string.Join(" ", value.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).OrderBy(item => item, StringComparer.OrdinalIgnoreCase));
}

/// <summary>Read-only parser for UCI firewall exports. It includes redirect sections only.</summary>
public static class OpenWrtPortForwardParser
{
    public static IReadOnlyList<PortForwardRuleInfo> ParseCommandOutput(string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        if (output.Contains("__RP_NO_UCI__", StringComparison.Ordinal))
            throw new InvalidOperationException("UCI is not available on this OpenWrt router.");
        Match status = Regex.Match(output, "__RP_UCI_RC__(\\d+)");
        if (!output.Contains("__RP_UCI_BEGIN__", StringComparison.Ordinal) || !status.Success || status.Groups[1].Value != "0")
            throw new InvalidOperationException("OpenWrt firewall configuration could not be read.");

        List<PortForwardRuleInfo> rules = [];
        string? sectionName = null;
        int redirectIndex = 0;
        Dictionary<string, string> values = new(StringComparer.OrdinalIgnoreCase);
        void Flush()
        {
            if (sectionName is null || !values.TryGetValue("__type", out string? type) || !type.Equals("redirect", StringComparison.OrdinalIgnoreCase)) return;
            string target = Get("target");
            if (target.Length > 0 && !target.Equals("DNAT", StringComparison.OrdinalIgnoreCase)) return;
            if (!values.ContainsKey("src") || !values.ContainsKey("dest") || !values.ContainsKey("src_dport") ||
                !values.ContainsKey("dest_ip") || !values.ContainsKey("dest_port")) return;
            Dictionary<string, string> options = values.Where(pair => pair.Key != "__type").ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase);
            rules.Add(new PortForwardRuleInfo
            {
                Id = "openwrt:" + sectionName,
                OpenWrtSectionId = sectionName,
                Name = Get("name").Length == 0 ? sectionName : Get("name"),
                Protocol = Get("proto"),
                SourceZone = Get("src"),
                ExternalPort = Get("src_dport"),
                DestinationZone = Get("dest"),
                DestinationIp = Get("dest_ip"),
                InternalPort = Get("dest_port"),
                Enabled = !Get("enabled").Equals("0", StringComparison.OrdinalIgnoreCase) && !Get("enabled").Equals("false", StringComparison.OrdinalIgnoreCase),
                SourceAddress = Get("src_ip"),
                AddressFamily = Get("family"),
                DiscoverySource = "OpenWrt",
                EnabledStateKnown = true,
                CanManage = false,
                AdditionalOptions = options
            });
            string Get(string key) => values.TryGetValue(key, out string? value) ? value : string.Empty;
        }

        foreach (string rawLine in output.Split('\n'))
        {
            string line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith("__RP_", StringComparison.Ordinal) || line.StartsWith('#')) continue;
            if (line.StartsWith("config ", StringComparison.Ordinal))
            {
                Flush();
                List<string> tokens = ParseUciTokens(line[7..]);
                bool isRedirect = tokens.Count > 0 && tokens[0].Equals("redirect", StringComparison.OrdinalIgnoreCase);
                sectionName = tokens.Count > 1 ? tokens[1] : isRedirect ? $"@redirect[{redirectIndex}]" : $"@section[{redirectIndex}]";
                if (isRedirect) redirectIndex++;
                values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (tokens.Count > 0) values["__type"] = tokens[0];
                continue;
            }
            if (line.StartsWith("option ", StringComparison.Ordinal) || line.StartsWith("list ", StringComparison.Ordinal))
            {
                List<string> tokens = ParseUciTokens(line[(line.IndexOf(' ') + 1)..]);
                if (tokens.Count < 2) continue;
                string key = tokens[0];
                string value = tokens[1];
                if (line.StartsWith("list ", StringComparison.Ordinal) && values.TryGetValue(key, out string? existing)) values[key] = existing + " " + value;
                else values[key] = value;
            }
        }
        Flush();
        return rules;
    }

    private static List<string> ParseUciTokens(string text)
    {
        List<string> tokens = [];
        MatchCollection matches = Regex.Matches(text, "'((?:[^']|'\\\\'')*)'|([^\\s]+)");
        foreach (Match match in matches)
            tokens.Add(match.Groups[1].Success ? match.Groups[1].Value.Replace("'\\\\''", "'", StringComparison.Ordinal) : match.Groups[2].Value);
        return tokens;
    }
}
