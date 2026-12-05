using System.Diagnostics;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.Json.Nodes;
using RouterPilot.Configuration;
using RouterPilot.Models;
using RouterPilot.Services;
using RouterPilot.ViewModels;

namespace RouterPilot.VpnMutationHarness;

internal interface ITailscaleConfigTransport
{
    Task<JsonObject> ReadSettingsAsync(CancellationToken cancellationToken);
    Task WriteSettingsAsync(JsonObject settings, CancellationToken cancellationToken);
}

internal sealed class FakeVpnDeviceAssignmentGateway : IVpnDeviceAssignmentGateway
{
    private readonly Queue<RouterManager.VpnWireGuardAssignmentState?> _reads;
    public List<string> Calls { get; } = [];
    public int SetCalls { get; private set; }
    public IReadOnlyList<string> LastMacs { get; private set; } = [];
    public FakeVpnDeviceAssignmentGateway(params RouterManager.VpnWireGuardAssignmentState?[] reads) => _reads = new(reads);
    public Task<RouterManager.VpnWireGuardAssignmentState?> GetTunnelAsync(int tunnelId, CancellationToken token)
    {
        Calls.Add("GetTunnel");
        return Task.FromResult(_reads.Count > 0 ? _reads.Dequeue() : null);
    }
    public Task<bool> SetTunnelAsync(RouterManager.VpnWireGuardAssignmentState state, IReadOnlyList<string> macs, CancellationToken token)
    {
        Calls.Add("SetTunnel"); SetCalls++; LastMacs = macs.ToList(); return Task.FromResult(true);
    }
}

internal sealed class FakeExistingConfigAssignmentGateway : IVpnExistingConfigAssignmentGateway
{
    private RouterManager.VpnWireGuardAssignmentState _authoritative;
    private readonly IReadOnlyList<VpnProviderGeneratedConfigInfo> _configs;
    private readonly int _acceptedConfigId;
    private readonly bool _transitionOnCorrectPayload;
    public List<string> Calls { get; } = [];
    public int SetCalls { get; private set; }
    public RouterManager.WireGuardProviderAssignmentRequest? LastRequest { get; private set; }

    public FakeExistingConfigAssignmentGateway(RouterManager.VpnWireGuardAssignmentState initial,
        IReadOnlyList<VpnProviderGeneratedConfigInfo> configs, int acceptedConfigId, bool transitionOnCorrectPayload = true)
    {
        _authoritative = initial; _configs = configs; _acceptedConfigId = acceptedConfigId; _transitionOnCorrectPayload = transitionOnCorrectPayload;
    }
    public Task<RouterManager.VpnWireGuardAssignmentState?> GetTunnelAsync(int tunnelId, CancellationToken token)
    {
        Calls.Add("GetTunnel");
        return Task.FromResult<RouterManager.VpnWireGuardAssignmentState?>(_authoritative.TunnelId == tunnelId ? _authoritative : null);
    }
    public Task<IReadOnlyList<VpnProviderGeneratedConfigInfo>> GetConfigsAsync(int groupId, CancellationToken token)
    {
        Calls.Add("GetConfigs");
        return Task.FromResult(_configs);
    }
    public Task<bool> AssignAsync(RouterManager.VpnWireGuardAssignmentState state, int groupId, int configId, CancellationToken token)
    {
        Calls.Add("SetTunnel"); SetCalls++;
        LastRequest = RouterManager.BuildWireGuardProviderAssignmentRequest(state, groupId, configId);
        bool exact = state.TunnelId == _authoritative.TunnelId && !state.Enabled && state.IsSupportedRouting &&
            groupId > 0 && configId == _acceptedConfigId && _configs.Count(config => config.PeerId == configId) == 1;
        if (exact && _transitionOnCorrectPayload)
            _authoritative = new RouterManager.VpnWireGuardAssignmentState(state.TunnelId, false,
                [new RouterManager.VpnWireGuardConnectAssociation(groupId, configId)], state.MacList, state.FromType, state.ToType, true);
        return Task.FromResult(exact);
    }
}

internal sealed class FakeProviderGenerationGateway : IVpnProviderConfigGenerationGateway
{
    private readonly int _tunnelId;
    private readonly int _groupId;
    private readonly int _generatedConfigId;
    private readonly bool _verifyAssignment;
    private RouterManager.VpnWireGuardAssignmentState _authoritative;
    private readonly List<VpnProviderGeneratedConfigInfo> _configs;
    public List<string> Calls { get; } = [];
    public int GenerateCalls { get; private set; }
    public int AssignCalls { get; private set; }
    public bool ClearedViaObserved { get; private set; }

    public FakeProviderGenerationGateway(int tunnelId, int groupId, int initialConfigId, int generatedConfigId, bool verifyAssignment = true)
    {
        _tunnelId = tunnelId; _groupId = groupId; _generatedConfigId = generatedConfigId; _verifyAssignment = verifyAssignment;
        _authoritative = State(initialConfigId);
        _configs = [new VpnProviderGeneratedConfigInfo { PeerId = initialConfigId, Name = "a", Location = "Synthetic A" }];
    }

    private RouterManager.VpnWireGuardAssignmentState State(params int[] references) => new(_tunnelId, false,
        references.Select(configId => new RouterManager.VpnWireGuardConnectAssociation(_groupId, configId)).ToList(), ["020000000088"], "mac", "default", true);

    public Task<VpnProviderGroupInfo?> GetPiaProviderGroupAsync(CancellationToken token)
    {
        Calls.Add("GetGroup"); return Task.FromResult<VpnProviderGroupInfo?>(new VpnProviderGroupInfo { GroupId = _groupId, ProviderName = "PIA" });
    }
    public Task<VpnProviderServerCatalogueResult> GetPiaProviderServerCatalogueAsync(int groupId, CancellationToken token)
    {
        Calls.Add("GetCatalogue");
        return Task.FromResult(new VpnProviderServerCatalogueResult { Success = groupId == _groupId, GroupId = groupId,
            Servers = [new VpnProviderServerInfo { GroupId = groupId, CountryName = "Synthetic", CityName = "B", Hostname = "b" }] });
    }
    public Task<RouterManager.VpnWireGuardAssignmentState?> GetTunnelAsync(int tunnelId, CancellationToken token)
    {
        Calls.Add("GetTunnel");
        if (_authoritative.References.Count == 0) ClearedViaObserved = true;
        return Task.FromResult<RouterManager.VpnWireGuardAssignmentState?>(tunnelId == _tunnelId ? _authoritative : null);
    }
    public Task<bool> GenerateAsync(int groupId, VpnProviderServerInfo server, CancellationToken token, PiaApplyIdentityTrace? trace = null)
    {
        Calls.Add("Generate"); GenerateCalls++;
        bool accepted = groupId == _groupId && server.CountryName == "Synthetic" && server.CityName == "B" && server.Hostname == "b";
        if (accepted)
        {
            _configs.Add(new VpnProviderGeneratedConfigInfo { PeerId = _generatedConfigId, Name = "b", Location = "Synthetic B" });
            _authoritative = State(); // The real provider generation transition clears the Primary via.
        }
        return Task.FromResult(accepted);
    }
    public Task<IReadOnlyList<VpnProviderGeneratedConfigInfo>> GetConfigsAsync(int groupId, CancellationToken token)
    {
        Calls.Add("GetConfigs"); return Task.FromResult<IReadOnlyList<VpnProviderGeneratedConfigInfo>>(groupId == _groupId ? _configs.ToList() : []);
    }
    public Task<bool> AssignAsync(RouterManager.VpnWireGuardAssignmentState state, int groupId, int configId, CancellationToken token, PiaApplyIdentityTrace? trace = null)
    {
        Calls.Add("Assign"); AssignCalls++;
        bool accepted = _verifyAssignment && state.TunnelId == _tunnelId && !state.Enabled && state.IsSupportedRouting &&
            groupId == _groupId && configId == _generatedConfigId && state.FromType == "mac" && state.ToType == "default" && state.MacList.SequenceEqual(["020000000088"]);
        if (accepted) _authoritative = State(configId);
        return Task.FromResult(accepted);
    }
    public Task<IReadOnlyList<VpnTunnelInfo>> GetTunnelsAsync(CancellationToken token)
    {
        Calls.Add("GetTunnels");
        bool cleared = _authoritative.References.Count == 0;
        return Task.FromResult<IReadOnlyList<VpnTunnelInfo>>([new VpnTunnelInfo
        {
            TunnelId = _tunnelId, Enabled = false, Protocol = cleared ? "Unknown" : "WireGuard",
            ProfileGroupIds = cleared ? [] : [_groupId], FromType = "mac", ToType = "default", RoutingDeviceIdentities = ["020000000088"]
        }]);
    }
}

internal sealed record ValidationResult(
    bool WriteSucceeded,
    bool ReadBackSucceeded,
    bool RestorationRequired,
    bool RestoreSucceeded,
    bool FinalReadBackSucceeded,
    bool RestorationFailed,
    string? Error,
    string? RpcErrorCode = null,
    string? RpcErrorMessage = null,
    string? RpcErrorDataShape = null);

internal static class TailscaleConfigParser
{
    internal sealed class RpcFailure : Exception
    {
        public string Code { get; }
        public string SafeMessage { get; }
        public string DataShape { get; }

        public RpcFailure(JsonElement error)
            : base("GL.iNet RPC request failed.")
        {
            Code = error.TryGetProperty("code", out JsonElement code)
                ? SafeScalar(code)
                : "<missing>";
            SafeMessage = error.TryGetProperty("message", out JsonElement message) && message.ValueKind == JsonValueKind.String
                ? SafeMessageText(message.GetString())
                : "<redacted>";
            DataShape = error.TryGetProperty("data", out JsonElement data)
                ? DescribeShape(data, "data", 0)
                : "<absent>";
        }

        private static string SafeMessageText(string? message)
        {
            string value = (message ?? string.Empty).Replace('\r', ' ').Replace('\n', ' ').Trim();
            string lower = value.ToLowerInvariant();
            return value.Length is 0 or > 200 || new[] { "password", "token", "cookie", "secret", "private", "auth", "session", "url" }.Any(lower.Contains)
                ? "<redacted>"
                : value;
        }

        private static string SafeScalar(JsonElement value) => value.ValueKind switch
        {
            JsonValueKind.Number => value.GetRawText(),
            JsonValueKind.String => "<string>",
            JsonValueKind.True or JsonValueKind.False => value.GetRawText(),
            _ => "<redacted>"
        };

        private static string DescribeShape(JsonElement value, string path, int depth)
        {
            if (depth > 3) return path + ": " + value.ValueKind;
            if (value.ValueKind == JsonValueKind.Object)
                return string.Join(", ", value.EnumerateObject().Select(property =>
                    DescribeShape(property.Value, path + "." + property.Name, depth + 1)));
            if (value.ValueKind == JsonValueKind.Array)
                return path + ": array";
            return path + ": " + value.ValueKind + " <redacted>";
        }
    }

    public static void EnsureSuccess(JsonElement root)
    {
        if (root.TryGetProperty("error", out JsonElement error))
            throw new RpcFailure(error);
    }

    public static JsonObject ExtractSettings(JsonElement root)
    {
        EnsureSuccess(root);
        if (!root.TryGetProperty("result", out JsonElement result) || result.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException("WRITE CONTRACT NOT PROVEN: get_config did not return result.");
        return JsonNode.Parse(result.GetRawText())!.AsObject();
    }
}

internal static class TailscaleConfigRequestBuilder
{
    private static readonly string[] BooleanFields = ["enabled", "lan_enabled", "wan_enabled"];

    public static JsonObject Build(JsonObject current)
    {
        var request = new JsonObject();
        foreach (string field in BooleanFields)
        {
            if (!MutationCoordinator.TryReadBoolean(current, field, out bool value, out _))
                throw new InvalidOperationException($"SET_CONFIG CONTRACT NOT PROVEN: required field {field} is absent or invalid.");
            request[field] = value;
        }

        // The GL.iNet UI includes this optional string when the router reports
        // it. Never invent or clear an exit-node value.
        if (current["exit_node_ip"] is JsonNode exitNode)
        {
            if (exitNode is not JsonValue jsonValue || !jsonValue.TryGetValue<string>(out string? value))
                throw new InvalidOperationException("SET_CONFIG CONTRACT NOT PROVEN: exit_node_ip has an unexpected type.");
            request["exit_node_ip"] = value;
        }
        return request;
    }
}

internal sealed class MutationCoordinator
{
    private readonly ITailscaleConfigTransport _transport;
    private readonly Func<long> _generation;
    private readonly Action<string> _log;

    public MutationCoordinator(ITailscaleConfigTransport transport, Func<long> generation, Action<string> log)
    {
        _transport = transport;
        _generation = generation;
        _log = log;
    }

    public Task<ValidationResult> ValidateLanEnabledAsync(CancellationToken cancellationToken) =>
        ValidateFieldAsync("lan_enabled", cancellationToken);

    public Task<ValidationResult> ValidateWanEnabledAsync(CancellationToken cancellationToken) =>
        ValidateFieldAsync("wan_enabled", cancellationToken);

    public async Task<ValidationResult> ValidateFieldAsync(string field, CancellationToken cancellationToken)
    {
        if (field is not ("enabled" or "lan_enabled" or "wan_enabled"))
            throw new ArgumentOutOfRangeException(nameof(field), "Only enabled, lan_enabled and wan_enabled are supported.");
        long capturedGeneration = _generation();
        JsonObject original = await _transport.ReadSettingsAsync(cancellationToken);
        if (!TryReadBoolean(original, field, out bool originalValue, out JsonValueKind valueKind))
            throw new InvalidOperationException($"WRITE CONTRACT NOT PROVEN: {field} was not a boolean/0/1 setting.");

        JsonObject temporary = (JsonObject)original.DeepClone();
        temporary[field] = valueKind == JsonValueKind.String
            ? (JsonNode)(originalValue ? "0" : "1")
            : originalValue ? 0 : 1;
        bool writeSucceeded = false;
        bool readBackSucceeded = false;
        bool restorationRequired = false;
        bool restoreSucceeded = false;
        bool finalReadBackSucceeded = false;
        bool restorationFailed = false;
        string? error = null;
        string? rpcErrorCode = null;
        string? rpcErrorMessage = null;
        string? rpcErrorDataShape = null;

        try
        {
            EnsureGeneration(capturedGeneration);
            await _transport.WriteSettingsAsync(temporary, cancellationToken);
            writeSucceeded = true;
            restorationRequired = true;

            JsonObject changed = await _transport.ReadSettingsAsync(cancellationToken);
            readBackSucceeded = TryReadBoolean(changed, field, out bool changedValue, out _) && changedValue != originalValue;
            if (!readBackSucceeded)
                throw new InvalidOperationException($"Temporary {field} read-back did not match the requested value.");
        }
        catch (TailscaleConfigParser.RpcFailure exception)
        {
            error = exception.Message;
            rpcErrorCode = exception.Code;
            rpcErrorMessage = exception.SafeMessage;
            rpcErrorDataShape = exception.DataShape;
        }
        catch (Exception exception)
        {
            error = exception.Message;
        }
        finally
        {
            if (restorationRequired)
            {
                try
                {
                    EnsureGeneration(capturedGeneration);
                    await _transport.WriteSettingsAsync(original, CancellationToken.None);
                    restoreSucceeded = true;
                    JsonObject restored = await _transport.ReadSettingsAsync(CancellationToken.None);
                    finalReadBackSucceeded = TryReadBoolean(restored, field, out bool finalValue, out _) && finalValue == originalValue;
                    if (!finalReadBackSucceeded)
                        throw new InvalidOperationException($"Final {field} read-back did not match the original value.");
                }
                catch (Exception exception)
                {
                    restorationFailed = true;
                    error = string.IsNullOrWhiteSpace(error) ? exception.Message : error + " Restore: " + exception.Message;
                    _log("RESTORATION FAILED");
                }
            }
        }

        return new ValidationResult(writeSucceeded, readBackSucceeded, restorationRequired, restoreSucceeded, finalReadBackSucceeded, restorationFailed, error, rpcErrorCode, rpcErrorMessage, rpcErrorDataShape);
    }

    private void EnsureGeneration(long capturedGeneration)
    {
        if (_generation() != capturedGeneration)
            throw new InvalidOperationException("Active router/profile generation changed; mutation aborted.");
    }

    internal static bool TryReadBoolean(JsonObject settings, string property, out bool value, out JsonValueKind kind)
    {
        value = false;
        kind = JsonValueKind.Undefined;
        if (settings[property] is not JsonNode node)
            return false;
        if (node is JsonValue jsonValue)
        {
            if (jsonValue.TryGetValue<bool>(out value)) { kind = JsonValueKind.True; return true; }
            if (jsonValue.TryGetValue<int>(out int number) && number is 0 or 1) { value = number == 1; kind = JsonValueKind.Number; return true; }
            if (jsonValue.TryGetValue<string>(out string? text) && (text == "0" || text == "1")) { value = text == "1"; kind = JsonValueKind.String; return true; }
        }
        return false;
    }
}

internal sealed class FakeTransport : ITailscaleConfigTransport
{
    private JsonObject _settings;
    private readonly bool _mismatchReadBack;
    private readonly bool _failWrite;
    private readonly Action? _afterFirstWrite;
    private readonly bool _failRestore;
    public int WriteCount { get; private set; }
    public List<JsonObject> Writes { get; } = [];

    public FakeTransport(JsonObject settings, bool mismatchReadBack = false, bool failWrite = false, Action? afterFirstWrite = null, bool failRestore = false)
    { _settings = (JsonObject)settings.DeepClone(); _mismatchReadBack = mismatchReadBack; _failWrite = failWrite; _afterFirstWrite = afterFirstWrite; _failRestore = failRestore; }

    public Task<JsonObject> ReadSettingsAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        JsonObject result = (JsonObject)_settings.DeepClone();
        if (_mismatchReadBack && WriteCount == 1) result["lan_enabled"] = 0;
        return Task.FromResult(result);
    }

    public Task WriteSettingsAsync(JsonObject settings, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        WriteCount++;
        Writes.Add((JsonObject)settings.DeepClone());
        if (_failWrite) throw new InvalidOperationException("simulated write failure");
        if (_failRestore && WriteCount > 1) throw new InvalidOperationException("simulated restore failure");
        _settings = (JsonObject)settings.DeepClone();
        if (WriteCount == 1) _afterFirstWrite?.Invoke();
        return Task.CompletedTask;
    }
}

internal sealed class RouterTransport : ITailscaleConfigTransport
{
    private readonly RouterManager _manager;
    public RouterTransport(RouterManager manager) => _manager = manager;

    public Task<JsonDocument> ReadRawAsync(CancellationToken cancellationToken) =>
        _manager.GetTailscaleConfigAsync(cancellationToken);

    public async Task<JsonObject> ReadSettingsAsync(CancellationToken cancellationToken)
    {
        using JsonDocument document = await _manager.GetTailscaleConfigAsync(cancellationToken);
        return TailscaleConfigParser.ExtractSettings(document.RootElement);
    }

    public async Task WriteSettingsAsync(JsonObject settings, CancellationToken cancellationToken)
    {
        JsonObject request = TailscaleConfigRequestBuilder.Build(settings);
        using JsonDocument document = await _manager.SetTailscaleConfigAsync(
            JsonSerializer.SerializeToElement(request), cancellationToken);
        TailscaleConfigParser.EnsureSuccess(document.RootElement);
    }
}

internal static class Program
{
    private static async Task Main(string[] args)
    {
        // Keep this incident diagnostic's output limited to its documented
        // safe projection; it does not need to run the mutation self-tests.
        if (args.Any(argument => string.Equals(argument, "--vpn-config-resolution", StringComparison.OrdinalIgnoreCase)))
        {
            await RunVpnConfigResolutionAsync();
            return;
        }
        if (args.Any(argument => string.Equals(argument, "--vpn-config-candidate-shape", StringComparison.OrdinalIgnoreCase)))
        {
            await RunVpnConfigCandidateShapeAsync();
            return;
        }
        Console.WriteLine("RouterPilot VPN mutation harness");
        RunUnitTests();
        await RunTailscaleUpdateLifecycleTestsAsync();
        Console.WriteLine("Local coordinator tests: PASS");
        if (args.Any(argument => string.Equals(argument, "--self-test", StringComparison.OrdinalIgnoreCase)))
            return;
        if (args.Any(argument => string.Equals(argument, "--tunnel", StringComparison.OrdinalIgnoreCase)))
        {
            await RunTunnelValidationAsync(args);
            return;
        }
        if (args.Any(argument => string.Equals(argument, "--inventory", StringComparison.OrdinalIgnoreCase)))
        {
            await RunInventoryReadAsync();
            return;
        }
        if (args.Any(argument => string.Equals(argument, "--vpn-stale-capture", StringComparison.OrdinalIgnoreCase)))
        {
            await RunVpnStaleStateCaptureAsync();
            return;
        }
        if (args.Any(argument => string.Equals(argument, "--vpn-tunnel-shape", StringComparison.OrdinalIgnoreCase)))
        {
            await RunVpnTunnelShapeAsync();
            return;
        }
        if (args.Any(argument => string.Equals(argument, "--plugins", StringComparison.OrdinalIgnoreCase)))
        {
            await RunPluginDiscoveryAsync();
            return;
        }
        string? pluginMutation = args.FirstOrDefault(argument => argument.StartsWith("--test-plugin-install-remove=", StringComparison.OrdinalIgnoreCase));
        if (pluginMutation is not null)
        {
            await RunPluginInstallRemoveValidationAsync(pluginMutation[("--test-plugin-install-remove=").Length..]);
            return;
        }
        if (args.Any(argument => string.Equals(argument, "--test-plugin-index-refresh", StringComparison.OrdinalIgnoreCase)))
        {
            await RunPluginIndexRefreshValidationAsync();
            return;
        }
        string? pluginUpdate = args.FirstOrDefault(argument => argument.StartsWith("--test-plugin-update=", StringComparison.OrdinalIgnoreCase));
        if (pluginUpdate is not null)
        {
            await RunPluginUpdateValidationAsync(pluginUpdate[("--test-plugin-update=").Length..]);
            return;
        }
        Console.WriteLine("Runtime validation is opt-in and requires the configured RouterPilot profile.");
        string targetField = args.FirstOrDefault(argument => argument.StartsWith("--field=", StringComparison.OrdinalIgnoreCase))?[8..]
            ?? "lan_enabled";
        await RunRuntimeValidationAsync(targetField);
    }

    private static async Task RunInventoryReadAsync()
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(30));
        try
        {
            var settings = new SettingsService();
            var profiles = new RouterProfileService(settings);
            var active = new ActiveRouterContext(profiles);
            await using var provider = new RouterManagerProvider(
                settings, active, new SshHostKeyTrustService(settings),
                new RouterCertificateTrustService(settings),
                new AdGuardTransportSecurityService(), new SshConnectionFactory());
            RouterManager manager = await provider.GetRouterManagerAsync(timeout.Token);
            RouterInfo identity = await manager.GetRouterInfoAsync();
            IReadOnlyList<VpnTunnelInfo> tunnels = await manager.GetVpnTunnelsAsync(timeout.Token);
            Console.WriteLine($"Router: {Sanitize(identity.Model)}");
            Console.WriteLine($"GET_TUNNEL_RAW_RPC: PASS; RAW_TUNNEL_COUNT={tunnels.Count}");
            (IReadOnlyList<VpnClientProfileInfo> profilesRead, VpnProfileInventoryState inventoryState) = await manager.GetVpnProfilesAsync(tunnels, timeout.Token);
            Console.WriteLine($"GET_ALL_CONFIG_LIST_RAW_RPC: PASS; INVENTORY_STATE={inventoryState}; RAW_PROFILE_COUNT={profilesRead.Count}");
            Console.WriteLine($"PARSED_TUNNEL_COUNT={tunnels.Count}; PARSED_PROFILE_COUNT={profilesRead.Count}");
        }
        catch (Exception exception)
        {
            Console.WriteLine($"READ_ONLY_INVENTORY_FAILURE: {Sanitize(exception.Message)}");
        }
    }

    // Temporary, manually invoked incident capture. It is intentionally
    // limited to RouterPilot's established read contracts plus its existing
    // read-only VPN live-status subscription. Do not add provider/config
    // generation, tunnel mutation, UCI writes, or service actions here.
    private static async Task RunVpnStaleStateCaptureAsync()
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(30));
        try
        {
            var settings = new SettingsService();
            var profiles = new RouterProfileService(settings);
            var active = new ActiveRouterContext(profiles);
            await using var provider = new RouterManagerProvider(
                settings, active, new SshHostKeyTrustService(settings),
                new RouterCertificateTrustService(settings),
                new AdGuardTransportSecurityService(), new SshConnectionFactory());
            RouterManager manager = await provider.GetRouterManagerAsync(timeout.Token);

            RouterInfo identity = await manager.GetRouterInfoAsync();
            IReadOnlyList<VpnTunnelInfo> tunnels = await manager.GetVpnTunnelsAsync(timeout.Token);
            (IReadOnlyList<VpnClientProfileInfo> profileInventory, VpnProfileInventoryState inventoryState) = await manager.GetVpnProfilesAsync(tunnels, timeout.Token);
            IReadOnlyList<VpnConfigMetadata> configMetadata = await manager.GetVpnConfigMetadataAsync(timeout.Token);
            VpnRoutingPolicySnapshot routingPolicy = await manager.GetVpnRoutingPolicyAsync(timeout.Token);
            IReadOnlyList<VpnLiveStatusInfo> liveStatuses = await CaptureVpnLiveStatusesAsync(manager, timeout.Token);

            Console.WriteLine("VPN_STALE_STATE_CAPTURE_READ_ONLY");
            Console.WriteLine($"Router={Sanitize(identity.Model)};TunnelCount={tunnels.Count};ProfileInventory={inventoryState};ConfigObjectCount={configMetadata.Count};RoutePolicy={routingPolicy.State};LiveStatusCount={liveStatuses.Count}");

            foreach (VpnTunnelInfo tunnel in tunnels.OrderBy(item => item.TunnelId))
            {
                VpnTunnelRoutingPolicy? route = routingPolicy.Tunnels.SingleOrDefault(item => item.TunnelId == tunnel.TunnelId);
                IReadOnlyList<int> groupIds = tunnel.ProfileGroupIds;
                string groups = groupIds.Count == 0 ? "NONE" : string.Join(',', groupIds);
                Console.WriteLine($"TunnelId={tunnel.TunnelId};Enabled={tunnel.Enabled};Protocol={Sanitize(tunnel.Protocol)};Interface={Sanitize(tunnel.InterfaceName)};GroupIds={groups};Runtime={DescribeCapturedRuntime(liveStatuses.SingleOrDefault(item => item.TunnelId == tunnel.TunnelId))};RouteScope={route?.Scope.ToString() ?? "UNAVAILABLE"};RouteGroup={route?.GroupId?.ToString() ?? "UNAVAILABLE"};RoutePeer={route?.PeerId?.ToString() ?? "UNAVAILABLE"};ErrorStatus=NOT_EXPOSED_BY_PROVEN_READS");

                foreach (int groupId in groupIds)
                {
                    VpnClientProfileInfo? profile = profileInventory.SingleOrDefault(item => item.GroupId == groupId);
                    List<VpnConfigMetadata> configs = configMetadata.Where(item => item.GroupId == groupId).ToList();
                    int? selectedPeerId = profile?.CurrentPeerId;
                    VpnConfigMetadata? selectedConfig = selectedPeerId is int peerId
                        ? configs.SingleOrDefault(item => item.PeerId == peerId)
                        : configs.Count == 1 ? configs[0] : null;
                    string peerIds = configs.Count == 0 ? "NONE" : string.Join(',', configs.Select(item => item.PeerId).Distinct().OrderBy(item => item));
                    Console.WriteLine($"  GroupId={groupId};ProfileResolved={(profile is null ? "NO" : "YES")};Profile={Sanitize(profile?.Name ?? "UNAVAILABLE")};Provider={(selectedConfig?.IsProvider ?? configs.Any(item => item.IsProvider) ? "YES" : "NO")};ConfiguredPeerIds={peerIds};SelectedPeerId={selectedPeerId?.ToString() ?? "UNAVAILABLE"};SelectedServerResolved={(selectedConfig is null ? "NO_OR_AMBIGUOUS" : "YES")};Server={Sanitize(selectedConfig?.Name ?? "UNAVAILABLE")};Location={Sanitize(selectedConfig?.Location ?? "UNAVAILABLE")};GeneratedConfigReference=NOT_EXPOSED_BY_PROVEN_READS;ProviderRevision=NOT_EXPOSED_BY_PROVEN_READS");
                }
            }

            Console.WriteLine("READ_METHODS=vpn-client.get_tunnel,vpn-client.get_all_config_list,route_policy UCI read,existing VPN live-status subscription");
            Console.WriteLine("MUTATIONS=NONE");
        }
        catch (OperationCanceledException)
        {
            Console.WriteLine("VPN_STALE_STATE_CAPTURE=TIMED_OUT;MUTATIONS=NONE");
        }
        catch (Exception exception)
        {
            Console.WriteLine($"VPN_STALE_STATE_CAPTURE_FAILURE={Sanitize(exception.Message)};MUTATIONS=NONE");
        }
    }

    // Temporary, read-only incident diagnostic. The RouterManager projection
    // emits only structural JSON metadata, safe numeric config IDs, and
    // allowlisted tunnel types; it never exposes raw response content.
    private static async Task RunVpnTunnelShapeAsync()
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(30));
        try
        {
            var settings = new SettingsService();
            var profiles = new RouterProfileService(settings);
            var active = new ActiveRouterContext(profiles);
            await using var provider = new RouterManagerProvider(
                settings, active, new SshHostKeyTrustService(settings),
                new RouterCertificateTrustService(settings),
                new AdGuardTransportSecurityService(), new SshConnectionFactory());
            RouterManager manager = await provider.GetRouterManagerAsync(timeout.Token);
            Console.WriteLine("VPN_TUNNEL_SHAPE_READ_ONLY");
            foreach (string line in await manager.GetVpnTunnelShapeLinesAsync(38, timeout.Token)) Console.WriteLine(line);
            Console.WriteLine("READ_METHODS=vpn-client.get_tunnel");
            Console.WriteLine("MUTATIONS=NONE");
        }
        catch (OperationCanceledException) { Console.WriteLine("VPN_TUNNEL_SHAPE=TIMED_OUT;MUTATIONS=NONE"); }
        catch (Exception exception) { Console.WriteLine($"VPN_TUNNEL_SHAPE_FAILURE={Sanitize(exception.Message)};MUTATIONS=NONE"); }
    }

    // Temporary read-only incident diagnostic. It deliberately prints only
    // the current numeric association and safe config presentation metadata.
    private static async Task RunVpnConfigResolutionAsync()
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(30));
        try
        {
            var settings = new SettingsService();
            var profiles = new RouterProfileService(settings);
            var active = new ActiveRouterContext(profiles);
            await using var provider = new RouterManagerProvider(
                settings, active, new SshHostKeyTrustService(settings),
                new RouterCertificateTrustService(settings),
                new AdGuardTransportSecurityService(), new SshConnectionFactory());
            RouterManager manager = await provider.GetRouterManagerAsync(timeout.Token);
            Console.WriteLine("CONFIG_RESOLUTION_READ_ONLY");
            foreach (string line in await manager.GetVpnTunnelConfigResolutionLinesAsync(38, timeout.Token)) Console.WriteLine(line);
            Console.WriteLine("MUTATIONS=NONE");
        }
        catch (OperationCanceledException) { Console.WriteLine("CONFIG_RESOLUTION_READ_ONLY\nMATCH_COUNT=0\nMUTATIONS=NONE"); }
        catch (Exception) { Console.WriteLine("CONFIG_RESOLUTION_READ_ONLY\nMATCH_COUNT=0\nMUTATIONS=NONE"); }
    }

    private static async Task RunVpnConfigCandidateShapeAsync()
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(30));
        try
        {
            var settings = new SettingsService();
            var profiles = new RouterProfileService(settings);
            var active = new ActiveRouterContext(profiles);
            await using var provider = new RouterManagerProvider(settings, active, new SshHostKeyTrustService(settings),
                new RouterCertificateTrustService(settings), new AdGuardTransportSecurityService(), new SshConnectionFactory());
            RouterManager manager = await provider.GetRouterManagerAsync(timeout.Token);
            Console.WriteLine("VPN_CONFIG_CANDIDATE_SHAPE_READ_ONLY");
            foreach (string line in await manager.GetVpnConfigCandidateShapeLinesAsync(timeout.Token)) Console.WriteLine(line);
            Console.WriteLine("READ_METHODS=wg-client.get_group_list,vpn-client.get_tunnel,wg-client.get_config_list");
            Console.WriteLine("MUTATIONS=NONE");
        }
        catch (OperationCanceledException) { Console.WriteLine("VPN_CONFIG_CANDIDATE_SHAPE=TIMED_OUT;MUTATIONS=NONE"); }
        catch { Console.WriteLine("VPN_CONFIG_CANDIDATE_SHAPE=UNAVAILABLE;MUTATIONS=NONE"); }
    }

    private static async Task<IReadOnlyList<VpnLiveStatusInfo>> CaptureVpnLiveStatusesAsync(RouterManager manager, CancellationToken cancellationToken)
    {
        var received = new TaskCompletionSource<IReadOnlyList<VpnLiveStatusInfo>>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnStatus(IReadOnlyList<VpnLiveStatusInfo> statuses) => received.TrySetResult(statuses);

        manager.VpnStatusReceived += OnStatus;
        try
        {
            await manager.EnsureVpnStatusSubscriptionAsync(cancellationToken);
            Task timeout = Task.Delay(TimeSpan.FromSeconds(5), cancellationToken);
            Task completed = await Task.WhenAny(received.Task, timeout);
            return completed == received.Task ? await received.Task : [];
        }
        finally
        {
            manager.VpnStatusReceived -= OnStatus;
        }
    }

    private static string DescribeCapturedRuntime(VpnLiveStatusInfo? status)
    {
        if (status is null) return "UNAVAILABLE";
        string state = status.IsConnected ? "Connected" : status.Enabled ? "Transitioning" : "Disconnected";
        return $"{state};StatusCode={status.Status};GroupId={status.GroupId?.ToString() ?? "UNAVAILABLE"};PeerId={status.PeerId?.ToString() ?? "UNAVAILABLE"}";
    }

    private static async Task RunPluginDiscoveryAsync()
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(60));
        try
        {
            var settings = new SettingsService();
            var profiles = new RouterProfileService(settings);
            var active = new ActiveRouterContext(profiles);
            await using var provider = new RouterManagerProvider(
                settings, active, new SshHostKeyTrustService(settings),
                new RouterCertificateTrustService(settings),
                new AdGuardTransportSecurityService(), new SshConnectionFactory());
            RouterManager manager = await provider.GetRouterManagerAsync(timeout.Token);
            RouterInfo identity = await manager.GetRouterInfoAsync();
            Console.WriteLine("ROUTERPILOT PLUGIN DISCOVERY (READ-ONLY)");
            Console.WriteLine($"Router: {Sanitize(identity.Model)}");

            Stopwatch timer = Stopwatch.StartNew();
            string executable = await manager.RunReadOnlySshCommandAsync("command -v opkg 2>/dev/null", timeout.Token);
            Console.WriteLine($"OPKG_AVAILABLE={(IsCommandSuccess(executable) ? "YES" : "NO")}");
            if (!IsCommandSuccess(executable)) return;

            Console.WriteLine($"OPKG_VERSION={SafeFirstLine(await manager.RunReadOnlySshCommandAsync("opkg --version 2>/dev/null", timeout.Token))}");
            Console.WriteLine($"ARCHITECTURES={CountMeaningfulLines(await manager.RunReadOnlySshCommandAsync("opkg print-architecture 2>/dev/null", timeout.Token))}");

            string statusPath = await manager.RunReadOnlySshCommandAsync(
                "for p in /opt/lib/opkg/status /usr/lib/opkg/status /var/lib/opkg/status; do [ -f \"$p\" ] && { printf '%s\\n' \"$p\"; break; }; done", timeout.Token);
            Console.WriteLine($"STATUS_DATABASE={SafeFirstLine(statusPath) ?? "UNAVAILABLE"}");

            string installed = await manager.RunReadOnlySshCommandAsync("opkg list-installed 2>/dev/null", timeout.Token);
            string available = await manager.RunReadOnlySshCommandAsync("opkg list 2>/dev/null", timeout.Token);
            string upgradable = await manager.RunReadOnlySshCommandAsync("opkg list-upgradable 2>/dev/null", timeout.Token);
            Console.WriteLine($"INSTALLED_COUNT={CountPackageLines(installed)}");
            Console.WriteLine($"AVAILABLE_COUNT={CountPackageLines(available)}");
            Console.WriteLine($"UPGRADABLE_COUNT={(HasSafeCommandResult(upgradable) ? CountPackageLines(upgradable).ToString() : "UNAVAILABLE")}");
            Console.WriteLine($"UPGRADABLE_PACKAGES={string.Join(",", SafeLines(upgradable).Where(line => line.Contains(" - ", StringComparison.Ordinal)).Select(line => Sanitize(line.Split(" - ", 2)[0])).Take(10))}");
            string upgradeMetadata = await manager.RunReadOnlySshCommandAsync(
                "for p in iperf3 dnsmasq-full; do printf 'UPGRADE_CANDIDATE %s\\n' \"$p\"; opkg status \"$p\" 2>/dev/null | sed -n 's/^\\(Package\\|Version\\|Architecture\\|Depends\\|Description\\):/\\1:/p'; opkg info \"$p\" 2>/dev/null | sed -n 's/^\\(Package\\|Version\\|Architecture\\|Depends\\|Description\\):/available-\\1:/p' | head -n 6; done", timeout.Token);
            Console.WriteLine($"UPGRADABLE_METADATA={string.Join(" || ", SafeLines(upgradeMetadata).Take(30).Select(Sanitize))}");

            string feeds = await manager.RunReadOnlySshCommandAsync(
                "for f in /etc/opkg.conf /etc/opkg/*.conf /etc/opkg/customfeeds.conf; do [ -f \"$f\" ] && cat \"$f\"; done 2>/dev/null", timeout.Token);
            (int official, int custom) = CountFeeds(feeds);
            Console.WriteLine($"OFFICIAL_FEEDS={official}");
            Console.WriteLine($"CUSTOM_FEEDS={custom}");

            string lists = await manager.RunReadOnlySshCommandAsync(
                "for d in /var/opkg-lists /usr/lib/opkg/lists /opt/lib/opkg/lists; do [ -d \"$d\" ] && find \"$d\" -maxdepth 1 -type f 2>/dev/null; done", timeout.Token);
            Console.WriteLine($"PACKAGE_INDEX_FILES={CountMeaningfulLines(lists)}");
            string detailFields = await manager.RunReadOnlySshCommandAsync(
                "pkg=$(opkg list-installed 2>/dev/null | awk 'NR==1 {print $1}'); [ -n \"$pkg\" ] && opkg status \"$pkg\" 2>/dev/null | sed -n 's/:.*/:/p' | sort -u", timeout.Token);
            Console.WriteLine($"PACKAGE_DETAIL_FIELDS={string.Join(",", SafeLines(detailFields).Take(20))}");
            string guiEvidence = await manager.RunReadOnlySshCommandAsync(
                "find /www /www-static /usr/lib/lua -type f 2>/dev/null | while read f; do grep -qiE 'opkg|plugin[s]?|package manager' \"$f\" 2>/dev/null && printf '%s\\n' \"$f\"; done | head -n 30", timeout.Token);
            Console.WriteLine($"GUI_EVIDENCE_FILES={CountMeaningfulLines(guiEvidence)}");
            string guiEvidenceNames = await manager.RunReadOnlySshCommandAsync(
                "find /www /www-static /usr/lib/lua -type f 2>/dev/null | while read f; do grep -qiE 'opkg|plugin[s]?|package manager' \"$f\" 2>/dev/null && basename \"$f\"; done | sort -u | head -n 20", timeout.Token);
            Console.WriteLine($"GUI_EVIDENCE_NAMES={string.Join(",", SafeLines(guiEvidenceNames).Take(20))}");
            string guiOpkgTokens = await manager.RunReadOnlySshCommandAsync(
                "grep -RhoE 'opkg([A-Za-z0-9_.:/-]*)' /www /www-static /usr/lib/lua 2>/dev/null | sort -u | head -n 20", timeout.Token);
            Console.WriteLine($"GUI_OPKG_TOKENS={string.Join(",", SafeLines(guiOpkgTokens).Take(20))}");
            string guiCallFiles = await manager.RunReadOnlySshCommandAsync(
                "grep -RIlE 'opkg-call|opkg_package' /www /www-static /usr/lib/lua 2>/dev/null | while read f; do basename \"$f\"; done | sort -u | head -n 20", timeout.Token);
            Console.WriteLine($"GUI_PACKAGE_CALL_FILES={string.Join(",", SafeLines(guiCallFiles).Take(20))}");
            string opkgJsPaths = await manager.RunReadOnlySshCommandAsync(
                "find /www /www-static /usr/lib/lua -name opkg.js -type f 2>/dev/null | head -n 10", timeout.Token);
            Console.WriteLine($"GUI_OPKG_JS_PATHS={string.Join(",", SafeLines(opkgJsPaths).Take(10).Select(System.IO.Path.GetFileName))}");
            string opkgMethods = await manager.RunReadOnlySshCommandAsync(
                "grep -RhoE 'opkg_[A-Za-z0-9_]+|opkg-call|opkg\\.[A-Za-z0-9_]+' /www /www-static /usr/lib/lua 2>/dev/null | sort -u | head -n 40", timeout.Token);
            Console.WriteLine($"GUI_PACKAGE_METHOD_TOKENS={string.Join(",", SafeLines(opkgMethods).Take(40))}");
            string opkgCallEvidence = await manager.RunReadOnlySshCommandAsync(
                "grep -RInE 'opkg-call|opkg_package' /www /www-static /usr/lib/lua 2>/dev/null | head -n 12 | cut -c1-240", timeout.Token);
            Console.WriteLine($"GUI_PACKAGE_CALL_EVIDENCE={string.Join(" || ", SafeLines(opkgCallEvidence).Take(12))}");
            string opkgCallActions = await manager.RunReadOnlySshCommandAsync(
                "grep -oE \"opkg-call[^'\\\"]*|exec_direct\\([^)]*\" /www/luci-static/resources/view/opkg.js 2>/dev/null | head -n 30", timeout.Token);
            Console.WriteLine($"GUI_PACKAGE_ACTIONS={string.Join(" || ", SafeLines(opkgCallActions).Take(30))}");
            string helperEvidence = await manager.RunReadOnlySshCommandAsync(
                "grep -nEi 'case|update|install|remove|upgrade|list-' /usr/libexec/opkg-call 2>/dev/null | head -n 80 | cut -c1-240", timeout.Token);
            Console.WriteLine($"OPKG_HELPER_EVIDENCE={string.Join(" || ", SafeLines(helperEvidence).Take(80))}");
            string helperContract = await manager.RunReadOnlySshCommandAsync(
                "sed -n '1,75p' /usr/libexec/opkg-call 2>/dev/null | sed -E 's/(password|token|secret|key)[[:space:]]*=[^ ]+ /\\1=<redacted> /Ig' | cut -c1-240", timeout.Token);
            Console.WriteLine($"OPKG_HELPER_CONTRACT={string.Join(" || ", SafeLines(helperContract).Take(75))}");
            string candidates = await manager.RunReadOnlySshCommandAsync(
                "for p in jq tree htop nano file less bc; do line=$(opkg list 2>/dev/null | awk -v p=\"$p\" '$1==p {print; exit}'); installed=$(opkg status \"$p\" 2>/dev/null | sed -n 's/^Status: //p'); [ -n \"$line\" ] && printf '%s | available=%s | installed=%s\\n' \"$p\" \"$line\" \"${installed:-not-installed}\"; done", timeout.Token);
            Console.WriteLine($"SAFE_CANDIDATE_SHORTLIST={string.Join(" || ", SafeLines(candidates).Take(12).Select(Sanitize))}");
            string candidateMetadata = await manager.RunReadOnlySshCommandAsync(
                "for p in tree file less bc htop nano; do printf 'CANDIDATE %s\\n' \"$p\"; opkg info \"$p\" 2>/dev/null | sed -n 's/^\\(Package\\|Version\\|Architecture\\|Installed-Size\\|Depends\\|Provides\\|Description\\):/\\1:/p' | head -n 8; opkg whatdepends \"$p\" 2>/dev/null | head -n 4; done", timeout.Token);
            Console.WriteLine($"SAFE_CANDIDATE_METADATA={string.Join(" || ", SafeLines(candidateMetadata).Take(60).Select(Sanitize))}");
            string guiInstalled = await manager.RunReadOnlySshCommandAsync("/usr/libexec/opkg-call list-installed 2>/dev/null", timeout.Token);
            string guiAvailable = await manager.RunReadOnlySshCommandAsync("/usr/libexec/opkg-call list-available 2>/dev/null", timeout.Token);
            Console.WriteLine($"GUI_INSTALLED_COUNT={CountPackageRecords(guiInstalled)}");
            Console.WriteLine($"GUI_AVAILABLE_COUNT={CountPackageRecords(guiAvailable)}");
            Console.WriteLine($"GUI_INSTALLED_SHAPE={OutputShape(guiInstalled)}");
            Console.WriteLine($"GUI_AVAILABLE_SHAPE={OutputShape(guiAvailable)}");
            string storage = await manager.RunReadOnlySshCommandAsync("df -k /overlay /opt 2>/dev/null", timeout.Token);
            Console.WriteLine($"PACKAGE_STORAGE_LINES={CountMeaningfulLines(storage)}");
            string glServices = await manager.RunReadOnlySshCommandAsync(
                "ubus list 2>/dev/null | grep -Ei 'gl|package|plugin|app' | head -n 40", timeout.Token);
            Console.WriteLine($"GL_PACKAGE_RPC_CANDIDATES={string.Join(",", SafeLines(glServices).Take(40))}");
            string packageServices = await manager.RunReadOnlySshCommandAsync(
                "ubus list 2>/dev/null | grep -Ei 'opkg|package|plugin' | head -n 30", timeout.Token);
            Console.WriteLine($"PACKAGE_RPC_SERVICES={string.Join(",", SafeLines(packageServices).Take(20))}");
            Console.WriteLine("OPKG_UPDATE_EXECUTED=NO");
            Console.WriteLine("OPKG_INSTALL_EXECUTED=NO");
            Console.WriteLine("OPKG_REMOVE_EXECUTED=NO");
            Console.WriteLine("OPKG_UPGRADE_EXECUTED=NO");
            timer.Stop();
            Console.WriteLine($"RETRIEVAL_MS={timer.ElapsedMilliseconds}");
        }
        catch (Exception exception)
        {
            Console.WriteLine($"PLUGIN_DISCOVERY_FAILURE={Sanitize(exception.Message)}");
        }
    }

    private static async Task RunPluginInstallRemoveValidationAsync(string package)
    {
        if (!IsSafePackageName(package)) { Console.WriteLine("PLUGIN_MUTATION_REFUSED=invalid-package-name"); return; }
        using CancellationTokenSource timeout = new(TimeSpan.FromMinutes(3));
        try
        {
            var settings = new SettingsService();
            var profiles = new RouterProfileService(settings);
            var active = new ActiveRouterContext(profiles);
            await using var provider = new RouterManagerProvider(settings, active, new SshHostKeyTrustService(settings), new RouterCertificateTrustService(settings), new AdGuardTransportSecurityService(), new SshConnectionFactory());
            RouterManager manager = await provider.GetRouterManagerAsync(timeout.Token);
            string beforeStatus = await manager.RunReadOnlySshCommandAsync($"opkg status {package} 2>/dev/null", timeout.Token);
            bool initiallyInstalled = IsInstalledStatus(beforeStatus);
            string beforeCountText = await manager.RunReadOnlySshCommandAsync("opkg list-installed 2>/dev/null | wc -l", timeout.Token);
            Console.WriteLine($"PLUGIN={package};ORIGINAL_INSTALLED={(initiallyInstalled ? "YES" : "NO")};BASELINE_COUNT={SafeFirstLine(beforeCountText) ?? "UNKNOWN"}");
            if (initiallyInstalled) { Console.WriteLine("PLUGIN_MUTATION_REFUSED=package-already-installed"); return; }

            string install = await manager.RunReadOnlySshCommandAsync($"/usr/libexec/opkg-call install {package} 2>/dev/null", timeout.Token);
            bool installCommand = IsHelperSuccess(install);
            bool installedAfter = IsInstalledStatus(await manager.RunReadOnlySshCommandAsync($"opkg status {package} 2>/dev/null", timeout.Token));
            Console.WriteLine($"INSTALL_COMMAND={(installCommand ? "PASS" : "FAIL")};INSTALL_READBACK={(installedAfter ? "PASS" : "FAIL")}");

            bool removeCommand = false, removedAfter = false;
            try
            {
                if (installedAfter)
                {
                    string remove = await manager.RunReadOnlySshCommandAsync($"/usr/libexec/opkg-call remove {package} 2>/dev/null", timeout.Token);
                    removeCommand = IsHelperSuccess(remove);
                    removedAfter = !IsInstalledStatus(await manager.RunReadOnlySshCommandAsync($"opkg status {package} 2>/dev/null", timeout.Token));
                }
            }
            finally
            {
                bool finalRemoved = !IsInstalledStatus(await manager.RunReadOnlySshCommandAsync($"opkg status {package} 2>/dev/null", timeout.Token));
                string finalCount = await manager.RunReadOnlySshCommandAsync("opkg list-installed 2>/dev/null | wc -l", timeout.Token);
                Console.WriteLine($"REMOVE_COMMAND={(removeCommand ? "PASS" : "FAIL")};REMOVE_READBACK={(removedAfter ? "PASS" : "FAIL")};FINAL_COUNT={SafeFirstLine(finalCount) ?? "UNKNOWN"};ROUTER_RESTORED={(finalRemoved ? "YES" : "NO")}");
            }
        }
        catch (Exception exception) { Console.WriteLine($"PLUGIN_MUTATION_FAILURE={Sanitize(exception.Message)}"); }
    }

    private static async Task RunPluginIndexRefreshValidationAsync()
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromMinutes(3));
        try
        {
            var settings = new SettingsService(); var profiles = new RouterProfileService(settings); var active = new ActiveRouterContext(profiles);
            await using var provider = new RouterManagerProvider(settings, active, new SshHostKeyTrustService(settings), new RouterCertificateTrustService(settings), new AdGuardTransportSecurityService(), new SshConnectionFactory());
            RouterManager manager = await provider.GetRouterManagerAsync(timeout.Token);
            string beforeAvailable = await manager.RunReadOnlySshCommandAsync("opkg list 2>/dev/null | wc -l", timeout.Token);
            string beforeUpdates = await manager.RunReadOnlySshCommandAsync("opkg list-upgradable 2>/dev/null | wc -l", timeout.Token);
            string beforeIndexes = await manager.RunReadOnlySshCommandAsync("for f in /usr/lib/opkg/lists/* /var/opkg-lists/*; do [ -f \"$f\" ] && stat -c '%n %Y' \"$f\" 2>/dev/null; done", timeout.Token);
            string refresh = await manager.RunReadOnlySshCommandAsync("/usr/libexec/opkg-call update 2>/dev/null", timeout.Token);
            string afterAvailable = await manager.RunReadOnlySshCommandAsync("opkg list 2>/dev/null | wc -l", timeout.Token);
            string afterUpdates = await manager.RunReadOnlySshCommandAsync("opkg list-upgradable 2>/dev/null | wc -l", timeout.Token);
            string afterIndexes = await manager.RunReadOnlySshCommandAsync("for f in /usr/lib/opkg/lists/* /var/opkg-lists/*; do [ -f \"$f\" ] && stat -c '%n %Y' \"$f\" 2>/dev/null; done", timeout.Token);
            Console.WriteLine($"INDEX_REFRESH_COMMAND={(IsHelperSuccess(refresh) ? "PASS" : "FAIL")};AVAILABLE_BEFORE={SafeFirstLine(beforeAvailable) ?? "UNKNOWN"};AVAILABLE_AFTER={SafeFirstLine(afterAvailable) ?? "UNKNOWN"};UPDATES_BEFORE={SafeFirstLine(beforeUpdates) ?? "UNKNOWN"};UPDATES_AFTER={SafeFirstLine(afterUpdates) ?? "UNKNOWN"}");
            Console.WriteLine($"INDEX_TIMESTAMPS_CHANGED={(Sanitize(beforeIndexes) == Sanitize(afterIndexes) ? "NO" : "YES")};INDEX_REFRESH_READBACK={(IsHelperSuccess(refresh) ? "PASS" : "FAIL")}");
        }
        catch (Exception exception) { Console.WriteLine($"PLUGIN_INDEX_REFRESH_FAILURE={Sanitize(exception.Message)}"); }
    }

    private static async Task RunPluginUpdateValidationAsync(string package)
    {
        if (!IsSafePackageName(package)) { Console.WriteLine("PLUGIN_UPDATE_REFUSED=invalid-package-name"); return; }
        using CancellationTokenSource timeout = new(TimeSpan.FromMinutes(3));
        try
        {
            var settings = new SettingsService(); var profiles = new RouterProfileService(settings); var active = new ActiveRouterContext(profiles);
            await using var provider = new RouterManagerProvider(settings, active, new SshHostKeyTrustService(settings), new RouterCertificateTrustService(settings), new AdGuardTransportSecurityService(), new SshConnectionFactory());
            RouterManager manager = await provider.GetRouterManagerAsync(timeout.Token);
            string before = await manager.RunReadOnlySshCommandAsync($"opkg status {package} 2>/dev/null | sed -n 's/^Version: //p'", timeout.Token);
            string pendingBefore = await manager.RunReadOnlySshCommandAsync("opkg list-upgradable 2>/dev/null", timeout.Token);
            string result = await manager.RunReadOnlySshCommandAsync($"/usr/libexec/opkg-call install {package} 2>/dev/null", timeout.Token);
            string after = await manager.RunReadOnlySshCommandAsync($"opkg status {package} 2>/dev/null | sed -n 's/^Version: //p'", timeout.Token);
            string pendingAfter = await manager.RunReadOnlySshCommandAsync("opkg list-upgradable 2>/dev/null", timeout.Token);
            bool noLongerPending = !SafeLines(pendingAfter).Any(line => line.StartsWith(package + " ", StringComparison.OrdinalIgnoreCase));
            Console.WriteLine($"PLUGIN={package};BEFORE={SafeFirstLine(before) ?? "UNKNOWN"};AFTER={SafeFirstLine(after) ?? "UNKNOWN"};INSTALL_CONTRACT_RESULT={(IsHelperSuccess(result) ? "PASS" : "FAIL")};VERSION_CHANGED={(SafeFirstLine(before) != SafeFirstLine(after) ? "YES" : "NO")};NO_LONGER_UPGRADABLE={(noLongerPending ? "YES" : "NO")};PENDING_BEFORE={(SafeLines(pendingBefore).Count(line => line.Contains(" - ", StringComparison.Ordinal)))};PENDING_AFTER={(SafeLines(pendingAfter).Count(line => line.Contains(" - ", StringComparison.Ordinal)))}");
        }
        catch (Exception exception) { Console.WriteLine($"PLUGIN_UPDATE_FAILURE={Sanitize(exception.Message)}"); }
    }

    private static bool IsSafePackageName(string value) => value.Length is > 0 and <= 80 && value.All(character => char.IsLetterOrDigit(character) || character is '-' or '_' or '.' or '+');
    private static bool IsInstalledStatus(string output) => output.Contains("Status: install", StringComparison.OrdinalIgnoreCase) && output.Contains("installed", StringComparison.OrdinalIgnoreCase) && !output.Contains("SSH_", StringComparison.OrdinalIgnoreCase);
    private static bool IsHelperSuccess(string output) => output.Contains("\"code\":0", StringComparison.OrdinalIgnoreCase) || output.Contains("\"code\": 0", StringComparison.OrdinalIgnoreCase);

    private static bool IsCommandSuccess(string output) => HasSafeCommandResult(output) && !string.IsNullOrWhiteSpace(SafeFirstLine(output));

    private static bool HasSafeCommandResult(string output) =>
        !string.IsNullOrWhiteSpace(output) && !output.Contains("SSH_", StringComparison.OrdinalIgnoreCase);

    private static string? SafeFirstLine(string output) => output
        .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
        .Select(line => line.Trim())
        .FirstOrDefault(line => !line.StartsWith("SSH_", StringComparison.OrdinalIgnoreCase));

    private static int CountMeaningfulLines(string output) => output
        .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
        .Count(line => !line.Trim().StartsWith("SSH_", StringComparison.OrdinalIgnoreCase));

    private static IEnumerable<string> SafeLines(string output) => output
        .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
        .Select(line => line.Trim())
        .Where(line => !line.StartsWith("SSH_", StringComparison.OrdinalIgnoreCase));

    private static int CountPackageLines(string output) => output
        .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
        .Count(line => line.Contains(" - ", StringComparison.Ordinal) && !line.StartsWith("Collected errors", StringComparison.OrdinalIgnoreCase));

    private static int CountPackageRecords(string output) => output
        .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
        .Count(line => line.TrimStart().StartsWith("Package:", StringComparison.OrdinalIgnoreCase));

    private static string OutputShape(string output)
    {
        string value = output.Trim();
        return value.Length == 0 ? "empty" : $"first={value[0]};last={value[^1]};chars={value.Length};lines={CountMeaningfulLines(value)}";
    }

    private static (int Official, int Custom) CountFeeds(string output)
    {
        int official = 0;
        int custom = 0;
        foreach (string line in output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            string value = line.Trim();
            if (!value.StartsWith("src", StringComparison.OrdinalIgnoreCase)) continue;
            if (value.Contains("gl-inet", StringComparison.OrdinalIgnoreCase) || value.Contains("openwrt", StringComparison.OrdinalIgnoreCase)) official++;
            else custom++;
        }
        return (official, custom);
    }

    private static async Task RunTunnelValidationAsync(string[] args)
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(45));
        try
        {
            var settings = new SettingsService();
            var profiles = new RouterProfileService(settings);
            var active = new ActiveRouterContext(profiles);
            RouterProfile profile = active.CurrentProfile;
            long generation = active.Version;
            await using var provider = new RouterManagerProvider(
                settings, active, new SshHostKeyTrustService(settings),
                new RouterCertificateTrustService(settings),
                new AdGuardTransportSecurityService(), new SshConnectionFactory());
            RouterManager manager = await provider.GetRouterManagerAsync(timeout.Token);
            RouterInfo identity = await manager.GetRouterInfoAsync();
            if (!identity.Model.Contains("GL-MT6000", StringComparison.OrdinalIgnoreCase) &&
                !identity.Model.Contains("Flint 2", StringComparison.OrdinalIgnoreCase))
            {
                Console.WriteLine($"ABORT: router identity rejected ({Sanitize(identity.Model)}).");
                return;
            }

            IReadOnlyList<VpnTunnelInfo> tunnels = await manager.GetVpnTunnelsAsync(timeout.Token);
            int requestedId = ParseTunnelId(args);
            VpnTunnelInfo? selected = requestedId > 0
                ? tunnels.SingleOrDefault(tunnel => tunnel.TunnelId == requestedId)
                : tunnels.FirstOrDefault();
            if (selected is null)
            {
                Console.WriteLine("ABORT: no unique configured VPN tunnel was found.");
                return;
            }

            Console.WriteLine("ROUTERPILOT VPN CLIENT TUNNEL VALIDATION");
            Console.WriteLine($"Router: {Sanitize(identity.Model)}");
            Console.WriteLine($"Profile: {Sanitize(profile.DisplayName)}");
            Console.WriteLine($"Tunnel id: {selected.TunnelId}");
            Console.WriteLine($"Protocol: {Sanitize(selected.Protocol)}");
            Console.WriteLine($"Before enabled: {selected.Enabled}");
            Console.WriteLine($"Before kill switch: {selected.KillSwitch}");
            Console.WriteLine($"Before local access: {selected.LocalAccess?.ToString() ?? "unknown"}");
            Console.WriteLine($"Before masquerade: {selected.Masquerade?.ToString() ?? "unknown"}");
            Console.WriteLine("Contract: vpn-client.set_tunnel { tunnel_id, enabled }");
            Console.WriteLine("This will invert one existing tunnel and restore it immediately.");
            Console.Write("Type VALIDATE to continue: ");
            if (!string.Equals(Console.ReadLine(), "VALIDATE", StringComparison.Ordinal))
            {
                Console.WriteLine("ABORT");
                return;
            }
            if (active.Version != generation || active.CurrentProfileId != profile.Id)
            {
                Console.WriteLine("ABORT: active router/profile generation changed.");
                return;
            }

            bool original = selected.Enabled;
            VpnLiveStatusService live = new(provider);
            await live.EnsureSubscribedAsync(timeout.Token);
            VpnLiveStatusInfo? baselineRuntime = await WaitForTunnelRuntimeAsync(live, selected.TunnelId, original, timeout.Token, allowCurrent: true);
            Console.WriteLine($"Before runtime: {DescribeRuntime(baselineRuntime)}");
            if (baselineRuntime is null)
            {
                Console.WriteLine("ABORT: authoritative live runtime state was not observed.");
                return;
            }

            bool restore = false;
            bool final = false;
            bool allRuntimeChecks = true;
            bool[] sequence = original ? [false, true] : [true, false];
            try
            {
                foreach (bool target in sequence)
                {
                    bool write = await manager.SetVpnTunnelEnabledAsync(selected.TunnelId, target, timeout.Token);
                    Console.WriteLine($"{(target ? "Enable" : "Disable")} write: {(write ? "PASS" : "FAIL")}");
                    if (!write) { allRuntimeChecks = false; break; }
                    IReadOnlyList<VpnTunnelInfo> changed = await manager.GetVpnTunnelsAsync(timeout.Token);
                    bool readBack = changed.SingleOrDefault(tunnel => tunnel.TunnelId == selected.TunnelId)?.Enabled == target;
                    VpnLiveStatusInfo? runtime = await WaitForTunnelRuntimeAsync(live, selected.TunnelId, target, timeout.Token);
                    bool runtimePass = runtime is not null;
                    allRuntimeChecks &= readBack && runtimePass;
                    Console.WriteLine($"{(target ? "Enable" : "Disable")} inventory read-back: {(readBack ? "PASS" : "FAIL")}");
                    Console.WriteLine($"{(target ? "Enable" : "Disable")} runtime: {(runtimePass ? "PASS" : "FAIL")} ({DescribeRuntime(runtime)})");
                    if (!readBack || !runtimePass) break;
                }
            }
            finally
            {
                IReadOnlyList<VpnTunnelInfo> current = await manager.GetVpnTunnelsAsync(CancellationToken.None);
                bool currentValue = current.SingleOrDefault(tunnel => tunnel.TunnelId == selected.TunnelId)?.Enabled ?? original;
                if (currentValue != original)
                {
                    restore = await manager.SetVpnTunnelEnabledAsync(selected.TunnelId, original, CancellationToken.None);
                    IReadOnlyList<VpnTunnelInfo> restored = await manager.GetVpnTunnelsAsync(CancellationToken.None);
                    final = restored.SingleOrDefault(tunnel => tunnel.TunnelId == selected.TunnelId)?.Enabled == original;
                    final &= await WaitForTunnelRuntimeAsync(live, selected.TunnelId, original, CancellationToken.None) is not null;
                }
                else
                {
                    restore = true;
                    final = await WaitForTunnelRuntimeAsync(live, selected.TunnelId, original, CancellationToken.None) is not null;
                }
            }
            Console.WriteLine($"Runtime connected proven: {(allRuntimeChecks && sequence.Contains(true) ? "YES" : "NO")}");
            Console.WriteLine($"Runtime disconnected proven: {(allRuntimeChecks && sequence.Contains(false) ? "YES" : "NO")}");
            Console.WriteLine($"Restore: {(restore ? "PASS" : "FAIL")}");
            Console.WriteLine($"Final read-back and runtime: {(final ? "PASS" : "FAIL")}");
            Console.WriteLine($"ROUTER RESTORED: {(restore && final ? "YES" : "NO")}");
            if (!(restore && final)) Console.WriteLine("STOP: restoration was not proven.");
        }
        catch (OperationCanceledException)
        {
            Console.WriteLine("ABORT: cancelled or timed out.");
        }
        catch (Exception exception)
        {
            Console.WriteLine($"Runtime validation unavailable: {Sanitize(exception.Message)}");
        }
    }

    private static async Task<VpnLiveStatusInfo?> WaitForTunnelRuntimeAsync(
        VpnLiveStatusService live,
        int tunnelId,
        bool enabled,
        CancellationToken cancellationToken,
        bool allowCurrent = false)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(12);
        do
        {
            VpnLiveStatusInfo? status = live.Current.SingleOrDefault(item => item.TunnelId == tunnelId);
            if (status is not null && status.Enabled == enabled && (allowCurrent || (enabled ? status.IsConnected : !status.IsConnected)))
                return status;
            await Task.Delay(250, cancellationToken);
        }
        while (DateTime.UtcNow < deadline);
        return null;
    }

    private static string DescribeRuntime(VpnLiveStatusInfo? status) => status is null
        ? "unobserved"
        : $"enabled={status.Enabled}; status={status.Status}; state={status.ConnectionState}";

    private static int ParseTunnelId(string[] args)
    {
        string? value = args.FirstOrDefault(argument => argument.StartsWith("--tunnel-id=", StringComparison.OrdinalIgnoreCase));
        return value is not null && int.TryParse(value[12..], out int tunnelId) ? tunnelId : 0;
    }

    private static void RunUnitTests()
    {
        RunVpnControlPresentationTests();
        RunVpnDisconnectReconciliationTests();
        RunWireGuardHandshakeDetectionTests();
        RunVpnProfileInventoryTests();
        RunPiaProviderServerManagementTests();
        RunVpnServerSelectionRequiredTests();
        RunMakePrimaryCommandEndToEndTests();
        RunPiaApplyClearedPrimaryLifecycleTests();
        RunPiaManualSnapshotPresentationTests();
        RunVpnRoutingPolicyTests();
        RunVpnDeviceAssignmentContractTests();
        RunVpnDiagnosticExportTests();
        RunDevLogTests();
        RunRouterCertificateTrustPolicyTests();
        static JsonObject Settings(int value) => new() { ["lan_enabled"] = value, ["wan_enabled"] = value, ["enabled"] = 0, ["masq"] = 0 };

        using (JsonDocument valid = JsonDocument.Parse("{\"jsonrpc\":\"2.0\",\"id\":3,\"result\":{\"enabled\":false,\"lan_enabled\":false,\"wan_enabled\":false,\"run_exit_node\":false,\"masq\":false,\"extra\":\"ignored\"}}"))
        {
            JsonObject parsed = TailscaleConfigParser.ExtractSettings(valid.RootElement);
            Require(parsed["lan_enabled"]!.GetValue<bool>() == false && parsed["extra"]!.GetValue<string>() == "ignored", "live result envelope parses and preserves extras");
        }
        using (JsonDocument error = JsonDocument.Parse("{\"error\":{\"code\":-1,\"message\":\"failure\"}}"))
        {
            try { _ = TailscaleConfigParser.ExtractSettings(error.RootElement); }
            catch (TailscaleConfigParser.RpcFailure failure)
            {
                Require(failure.Code == "-1" && failure.SafeMessage == "failure" && failure.DataShape == "<absent>", "safe RPC error details are extracted");
            }
        }
        using (JsonDocument secretError = JsonDocument.Parse("{\"error\":{\"code\":-2,\"message\":\"token rejected\",\"data\":{\"auth_key\":\"secret-value\",\"reason\":\"bad\"}}}"))
        {
            try { _ = TailscaleConfigParser.ExtractSettings(secretError.RootElement); }
            catch (TailscaleConfigParser.RpcFailure failure)
            {
                Require(failure.SafeMessage == "<redacted>" && !failure.DataShape.Contains("secret-value", StringComparison.Ordinal) && failure.DataShape.Contains("data.auth_key", StringComparison.Ordinal), "secret-bearing RPC errors are redacted");
            }
        }
        using (JsonDocument missing = JsonDocument.Parse("{\"result\":{\"enabled\":false}}"))
            RequireThrows(() => new MutationCoordinator(new FakeTransport(TailscaleConfigParser.ExtractSettings(missing.RootElement)), () => 1, _ => { }).ValidateLanEnabledAsync(CancellationToken.None).GetAwaiter().GetResult(), "missing target field is rejected");
        using (JsonDocument wrongType = JsonDocument.Parse("{\"result\":{\"lan_enabled\":\"maybe\"}}"))
            RequireThrows(() => new MutationCoordinator(new FakeTransport(TailscaleConfigParser.ExtractSettings(wrongType.RootElement)), () => 1, _ => { }).ValidateLanEnabledAsync(CancellationToken.None).GetAwaiter().GetResult(), "unexpected target type is rejected");

        var fake = new FakeTransport(Settings(0));
        var coordinator = new MutationCoordinator(fake, () => 1, _ => { });
        ValidationResult result = coordinator.ValidateLanEnabledAsync(CancellationToken.None).GetAwaiter().GetResult();
        Require(result.WriteSucceeded && result.ReadBackSucceeded && result.RestorationRequired && result.RestoreSucceeded && result.FinalReadBackSucceeded, "happy path");
        Require(fake.Writes[0]["enabled"]!.GetValue<int>() == 0 && fake.Writes[1]["enabled"]!.GetValue<int>() == 0, "unrelated fields preserved");

        var wanFake = new FakeTransport(Settings(0));
        result = new MutationCoordinator(wanFake, () => 1, _ => { }).ValidateWanEnabledAsync(CancellationToken.None).GetAwaiter().GetResult();
        Require(result.WriteSucceeded && result.ReadBackSucceeded && result.RestorationRequired && result.RestoreSucceeded && result.FinalReadBackSucceeded &&
            wanFake.Writes[0]["lan_enabled"]!.GetValue<int>() == 0 && wanFake.Writes[0]["wan_enabled"]!.GetValue<int>() == 1,
            "WAN-only validation preserves LAN state");

        var failed = new FakeTransport(Settings(0), failWrite: true);
        result = new MutationCoordinator(failed, () => 1, _ => { }).ValidateLanEnabledAsync(CancellationToken.None).GetAwaiter().GetResult();
        Require(!result.WriteSucceeded && !result.RestorationRequired && failed.WriteCount == 1, "write failure is not reported as success");

        var mismatch = new FakeTransport(Settings(0), mismatchReadBack: true);
        result = new MutationCoordinator(mismatch, () => 1, _ => { }).ValidateLanEnabledAsync(CancellationToken.None).GetAwaiter().GetResult();
        Require(!result.ReadBackSucceeded && result.RestorationRequired && result.RestoreSucceeded && result.FinalReadBackSucceeded, "read-back mismatch restores");

        long generation = 1;
        var generationChanged = new FakeTransport(Settings(0));
        result = new MutationCoordinator(generationChanged, () => ++generation, _ => { }).ValidateLanEnabledAsync(CancellationToken.None).GetAwaiter().GetResult();
        Require(!result.WriteSucceeded && generationChanged.WriteCount == 0, "generation change prevents mutation");

        var cancellation = new CancellationTokenSource();
        var cancelledBeforeWrite = new FakeTransport(Settings(0));
        cancellation.Cancel();
        bool cancelledThrown = false;
        try { _ = new MutationCoordinator(cancelledBeforeWrite, () => 1, _ => { }).ValidateLanEnabledAsync(cancellation.Token).GetAwaiter().GetResult(); }
        catch (OperationCanceledException) { cancelledThrown = true; }
        Require(cancelledThrown && cancelledBeforeWrite.WriteCount == 0, "pre-write cancellation prevents mutation");

        using var cancelAfterWrite = new CancellationTokenSource();
        var cancelledAfterWrite = new FakeTransport(Settings(0), afterFirstWrite: cancelAfterWrite.Cancel);
        result = new MutationCoordinator(cancelledAfterWrite, () => 1, _ => { }).ValidateLanEnabledAsync(cancelAfterWrite.Token).GetAwaiter().GetResult();
        Require(cancelledAfterWrite.WriteCount == 2 && result.RestoreSucceeded && result.FinalReadBackSucceeded, "post-write cancellation restores");

        var restoreFailure = new FakeTransport(Settings(0), failRestore: true);
        result = new MutationCoordinator(restoreFailure, () => 1, _ => { }).ValidateLanEnabledAsync(CancellationToken.None).GetAwaiter().GetResult();
        Require(result.RestorationFailed, "restore failure is surfaced");

        string logged = string.Empty;
        var secrets = new FakeTransport(new JsonObject { ["lan_enabled"] = 0, ["auth_key"] = "never-log" });
        _ = new MutationCoordinator(secrets, () => 1, message => logged += message).ValidateLanEnabledAsync(CancellationToken.None).GetAwaiter().GetResult();
        Require(!logged.Contains("never-log", StringComparison.Ordinal), "secret values never enter diagnostics");

        JsonObject request = TailscaleConfigRequestBuilder.Build(new JsonObject
        {
            ["enabled"] = false, ["lan_enabled"] = true, ["wan_enabled"] = false,
            ["masq"] = false, ["run_exit_node"] = false, ["lan_ip"] = "192.0.2.1",
            ["auth_key"] = "never-send"
        });
        Require(request.Count == 3 && request["lan_enabled"]!.GetValue<bool>() && request["lan_ip"] is null && request["auth_key"] is null, "set_config envelope excludes derived and secret fields");
    }

    private static void RunDevLogTests()
    {
        string aboutMarkup = File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "RouterPilot", "Views", "AboutView.xaml"));
        string activitySource = File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "RouterPilot", "Services", "ActivityLogService.cs"));
        Require(!aboutMarkup.Contains("DevLog", StringComparison.OrdinalIgnoreCase) && !aboutMarkup.Contains("Developer Log", StringComparison.OrdinalIgnoreCase),
            "standalone developer log presentation is consolidated out of About");
        Require(activitySource.Contains("_developerLog.Entries.Select", StringComparison.Ordinal) && activitySource.Contains("ActivityLogKind.Developer", StringComparison.Ordinal),
            "central Activity & Logs projection retains developer diagnostics");
        RouterPilotDevLog log = new(100);
        List<RouterPilotDevLogEntry> notified = [];
        log.EntryAdded += (_, entry) => notified.Add(entry);
        for (int index = 0; index < 125; index++) log.Write(RouterPilotDevLogCategory.App, $"entry {index}");
        Require(log.Entries.Count == 100, "devlog retains bounded history without unbounded growth");
        Require(log.Entries[0].Message == "entry 25" && log.Entries[^1].Message == "entry 124" && notified.Count == 125, "devlog preserves chronological ordering and notifies subscribers");
        Task.Run(() => log.Write(RouterPilotDevLogCategory.VPN, "worker entry")).GetAwaiter().GetResult();
        Require(log.Entries[^1].Message == "worker entry", "devlog accepts worker-thread logging");
        log.Write(RouterPilotDevLogCategory.App, "password=fake username=fake sid=fake token=fake Authorization=fake private_key=fake preshared_key=fake wifi_psk=fake 02:00:00:00:00:01");
        string retained = string.Join("\n", log.Entries.Select(entry => entry.Message));
        Require(!retained.Contains("fake", StringComparison.OrdinalIgnoreCase) && !retained.Contains("02:00:00:00:00:01", StringComparison.Ordinal), "devlog backstop excludes fake credentials, tokens, keys, and MAC addresses");
        log.Clear();
        Require(log.Entries.Count == 0, "devlog clear affects only in-memory history");
    }

    private static void RunPiaProviderServerManagementTests()
    {
        string routerVpnSource = File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "RouterPilot", "Services", "RouterManager.Vpn.cs"));
        string vpnServiceSource = File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "RouterPilot", "Services", "VpnService.cs"));
        string vpnRpcSource = File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "RouterPilot", "Services", "GLInetSessionService.Vpn.cs"));
        string vpnViewSource = File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "RouterPilot", "Views", "VpnView.xaml.cs"));
        string vpnViewXaml = File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "RouterPilot", "Views", "VpnView.xaml"));
        string vpnViewModelSource = File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "RouterPilot", "ViewModels", "VpnViewModel.cs"));
        Require(vpnViewModelSource.Contains("PiaProviderServerCatalogueReady", StringComparison.Ordinal) &&
                vpnViewModelSource.Contains("BeginPiaProviderServerCatalogueRefresh", StringComparison.Ordinal) &&
                vpnViewModelSource.Contains("FailPiaProviderServerCatalogueRefresh", StringComparison.Ordinal),
            "PIA interactive catalogue readiness has explicit state transitions");
        Require(vpnViewXaml.Contains("IsEnabled=\"{Binding CanSelectPiaProviderServer}\"", StringComparison.Ordinal) &&
                vpnViewXaml.Contains("IsEnabled=\"{Binding CanApplyPiaProviderServer}\"", StringComparison.Ordinal),
            "PIA selection and mutations require refreshed catalogue readiness");
        Require(vpnViewSource.IndexOf("BeginPiaProviderServerCatalogueRefresh", StringComparison.Ordinal) <
                vpnViewSource.IndexOf("RefreshPiaProviderServersAsync", StringComparison.Ordinal) &&
                vpnViewSource.Contains("result.Success && result.Servers.Count > 0", StringComparison.Ordinal),
            "refresh invalidates stale selection before RPC and only enables usable results");
        Require(vpnViewXaml.Contains("Content=\"Apply &amp; Connect\"", StringComparison.Ordinal) &&
                vpnViewSource.Contains("ApplyAndConnectPiaProviderConfig_Click", StringComparison.Ordinal),
            "PIA Apply & Connect is exposed as an explicit user action");
        Require(vpnViewSource.Contains("RunPiaProviderConfigAsync(false, applyAndConnect: true)", StringComparison.Ordinal) &&
                vpnViewSource.Contains("RunTunnelOperationAsync(freshTunnel, target: true, button: null)", StringComparison.Ordinal),
            "Apply & Connect composes the existing Apply and Connect paths");
        Require(vpnViewSource.IndexOf("GeneratePiaProviderConfigAsync", StringComparison.Ordinal) <
                vpnViewSource.IndexOf("RunTunnelOperationAsync(freshTunnel, target: true, button: null)", StringComparison.Ordinal) &&
                vpnViewSource.Contains("ApplyAndConnect.ApplyCompleted", StringComparison.Ordinal),
            "Apply & Connect orders verified Apply before Connect");
        Require(!vpnViewSource.Contains("GeneratePiaProviderConfigAsync(_viewModel.PiaProviderTunnelId, _viewModel.PiaProviderGroupId, selection, IsCurrent, operationCts.Token);\r\n            await _service.SetTunnelEnabledAsync", StringComparison.Ordinal),
            "Apply & Connect does not introduce a combined mutation shortcut");
        Require(!routerVpnSource.Contains("SetVpnTunnelGeneratedWireGuardConfigAsync", StringComparison.Ordinal) &&
                !routerVpnSource.Contains("BuildTunnelGeneratedConfigRequest", StringComparison.Ordinal) &&
                vpnServiceSource.Contains("gateway.AssignAsync(beforeAssignment!, groupId, currentConfigId", StringComparison.Ordinal) &&
                vpnServiceSource.IndexOf("gateway.GenerateAsync(groupId, targetSelection, token, trace", StringComparison.Ordinal) <
                vpnServiceSource.IndexOf("gateway.AssignAsync(beforeAssignment!, groupId, currentConfigId", StringComparison.Ordinal),
            "provider Apply generates the selected configuration before issuing the explicit Primary Tunnel assignment");
        Require(vpnRpcSource.Contains("payload = new { tunnel_id = tunnelId.Value, enabled = enabled.Value };", StringComparison.Ordinal),
            "normal DISCONNECT remains the minimal tunnel_id/enabled payload with no via configuration");
        using JsonDocument groups = JsonDocument.Parse("{\"result\":{\"groups\":[{\"group_id\":5456,\"group_name\":\"PIA\",\"group_type\":1,\"username\":\"synthetic-user\",\"password\":\"synthetic-password\",\"public_key\":\"synthetic-key\"}]}}");
        VpnProviderGroupInfo? pia = RouterManager.ParsePiaProviderGroup(groups.RootElement);
        Require(pia is { GroupId: 5456 } && !JsonSerializer.Serialize(pia).Contains("synthetic", StringComparison.Ordinal),
            "PIA discovery accepts the proven provider group and exposes no credential or key material");
        using JsonDocument alternatePiaId = JsonDocument.Parse("{\"result\":{\"groups\":[{\"group_id\":9876,\"group_name\":\"PIA\",\"group_type\":1}]}}");
        Require(RouterManager.ParsePiaProviderGroup(alternatePiaId.RootElement) is { GroupId: 9876 },
            "PIA discovery uses the authoritative current group ID rather than 5456");
        using JsonDocument nonPia5456 = JsonDocument.Parse("{\"result\":{\"groups\":[{\"group_id\":5456,\"group_name\":\"Other Provider\",\"group_type\":1}]}}");
        Require(RouterManager.ParsePiaProviderGroup(nonPia5456.RootElement) is null,
            "group ID 5456 without the authoritative PIA identity is not detected as PIA");
        using JsonDocument ambiguousPia = JsonDocument.Parse("{\"result\":{\"groups\":[{\"group_id\":1,\"group_name\":\"PIA\",\"group_type\":1},{\"group_id\":2,\"group_name\":\"PIA\",\"group_type\":1}]}}");
        Require(RouterManager.ParsePiaProviderGroup(ambiguousPia.RootElement) is null,
            "ambiguous PIA provider groups fail closed");
        Require(vpnViewXaml.Contains("SupportsPiaServerManagement", StringComparison.Ordinal) &&
                vpnViewXaml.Contains("ShowPiaServerManagementNote", StringComparison.Ordinal) &&
                vpnViewModelSource.Contains("Advanced server management is", StringComparison.Ordinal) == false,
            "PIA controls have a dedicated capability gate while generic VPN remains outside it");
        const string catalogueJson = """
            {"result":{"provider":"PIA","server_info":[{"country_name":"GB","cities":[{"city_id":"1","city_name":"UK London","hostname":["London-new","London-alt"]}]},{"country_name":"US","cities":[{"city_id":"2","city_name":"Alabama","hostname":["Alabama-1"]}]}]}}
            """;
        using JsonDocument catalogueDocument = JsonDocument.Parse(catalogueJson);
        IReadOnlyList<VpnProviderServerInfo> catalogue = RouterManager.ParseProviderServerCatalogue(catalogueDocument.RootElement, 5456);
        Require(catalogue.Count == 3 && catalogue.Any(server => server.CityName == "UK London" && server.Hostname == "London-new") && catalogue.All(server => server.GroupId == 5456),
            "PIA provider catalogue parser retains only safe country/city/hostname metadata across countries and cities");
        VpnProviderServerInfo targetServer = catalogue.Single(server => server.Hostname == "London-new");
        VpnService.VpnProviderServerResolution rotated = VpnService.ResolveLogicalProviderServer(
            [new VpnProviderServerInfo { GroupId = 5456, CountryName = "GB", CityName = "UK London", Hostname = "Server-NEW" }, new VpnProviderServerInfo { GroupId = 5456, CountryName = "AD", CityName = "Andorra", Hostname = "Server-OTHER" }],
            "GB", "UK London");
        Require(rotated.Result == "FOUND" && rotated.Server?.Hostname == "Server-NEW",
            "logical country/city resolution replaces a stale hostname with the current authoritative hostname");
        Require(VpnService.ResolveLogicalProviderServer(
            [new VpnProviderServerInfo { GroupId = 5456, CountryName = "GB", CityName = "UK London", Hostname = "Server-A" }, new VpnProviderServerInfo { GroupId = 5456, CountryName = "GB", CityName = "UK London", Hostname = "Server-B" }],
            "GB", "UK London").Result == "AMBIGUOUS",
            "logical resolution fails closed when a location has multiple current hostnames");
        Require(!vpnServiceSource.Contains("GeneratePiaProviderConfigAsync(groupId, resetServer, token)", StringComparison.Ordinal) &&
                vpnServiceSource.Contains("gateway.GetPiaProviderServerCatalogueAsync(groupId, token)", StringComparison.Ordinal) &&
                vpnServiceSource.Contains("gateway.GenerateAsync(groupId, targetSelection, token, trace)", StringComparison.Ordinal) &&
                vpnServiceSource.Contains("ProviderCatalogueUnavailable", StringComparison.Ordinal) &&
                vpnServiceSource.Contains("ProviderCatalogueEmpty", StringComparison.Ordinal) &&
                vpnServiceSource.Contains("TargetLocationNotInCatalogue", StringComparison.Ordinal),
            "provider Apply resolves and generates the same logical target exactly once");
        Require(catalogue.Single(server => server.Hostname == "London-new").DisplayName == "GB — UK London — London-new",
            "PIA provider server display text uses the safe country, city, and hostname metadata");
        Require(!JsonSerializer.Serialize(catalogue).Contains("password", StringComparison.OrdinalIgnoreCase) && !JsonSerializer.Serialize(catalogue).Contains("private_key", StringComparison.OrdinalIgnoreCase),
            "PIA catalogue UI model cannot contain provider credentials or WireGuard key material");

        object refreshRequest = RouterManager.BuildProviderServerListRequest(5456, "synthetic-user", "synthetic-password");
        string refreshPayload = JsonSerializer.Serialize(refreshRequest);
        Require(refreshPayload == "{\"group_id\":5456,\"username\":\"synthetic-user\",\"password\":\"synthetic-password\"}",
            "provider server refresh request has the proven group_id/username/password payload");
        object generateRequest = RouterManager.BuildGenerateProviderConfigRequest(5456, catalogue.Single(server => server.Hostname == "London-new"));
        string generatePayload = JsonSerializer.Serialize(generateRequest);
        Require(generatePayload == "{\"group_id\":5456,\"server_info\":[{\"country_name\":\"GB\",\"cities\":[{\"city_name\":\"UK London\",\"hostname\":[\"London-new\"]}]}]}",
            "provider generation request has the proven single-server structure");

        using JsonDocument malformed = JsonDocument.Parse("{\"result\":{\"server_info\":[{\"country_name\":\"GB\",\"cities\":[{\"city_name\":\"London\",\"hostname\":null}]}]}}");
        Require(RouterManager.ParseProviderServerCatalogue(malformed.RootElement, 5456).Count == 0,
            "malformed or incomplete provider catalogues fail safely");
        using JsonDocument generated = JsonDocument.Parse("{\"result\":{\"peers\":[{\"peer_id\":999,\"name\":\"London-new\",\"location\":\"GB, UK London\",\"private_key\":\"synthetic-private\",\"preshared_key\":\"synthetic-psk\"}]}}");
        IReadOnlyList<VpnProviderGeneratedConfigInfo> configs = RouterManager.ParseGeneratedProviderConfigs(generated.RootElement);
        Require(configs.Count == 1 && RouterManager.GeneratedConfigMatchesSelection(configs[0], catalogue.Single(server => server.Hostname == "London-new")),
            "authoritative generated-config read-back matches safe catalogue metadata rather than peer ID");
        Require(!JsonSerializer.Serialize(configs).Contains("synthetic-private", StringComparison.Ordinal) && !JsonSerializer.Serialize(configs).Contains("synthetic-psk", StringComparison.Ordinal),
            "generated-config read-back discards private and preshared keys");
        using JsonDocument changedPeerId = JsonDocument.Parse("{\"result\":{\"peers\":[{\"peer_id\":1,\"name\":\"London-new\",\"location\":\"GB, UK London\"}]}}");
        Require(RouterManager.GeneratedConfigMatchesSelection(RouterManager.ParseGeneratedProviderConfigs(changedPeerId.RootElement).Single(), catalogue.Single(server => server.Hostname == "London-new")),
            "peer ID changes or reuse do not affect generated-config verification");

        // Synthetic end-to-end Apply identity chain: the Primary Tunnel starts
        // on config 100, the dropdown selects Server-B, and only fresh
        // post-generation metadata may supply config 200 for assignment.
        const int selectedGroupId = 7001;
        VpnProviderServerInfo selectedServer = new()
        {
            GroupId = selectedGroupId,
            CountryName = "XY",
            CityName = "Test City",
            Hostname = "Server-B"
        };
        using JsonDocument postGeneration = JsonDocument.Parse("{\"result\":{\"peers\":[{\"peer_id\":200,\"name\":\"Server-B\",\"location\":\"XY, Test City\"}]}}");
        List<VpnProviderGeneratedConfigInfo> selectedConfigs = RouterManager.ParseGeneratedProviderConfigs(postGeneration.RootElement)
            .Where(config => RouterManager.GeneratedConfigMatchesSelection(config, selectedServer)).ToList();
        Require(selectedConfigs.Count == 1 && selectedConfigs[0].PeerId == 200,
            "Apply resolves Server-B to its current post-generation config ID, not a prior tunnel ID");
        using JsonDocument primaryBefore = JsonDocument.Parse("""
            {"tunnel_id":91,"enabled":false,"via":{"type":"wireguard","configs":[{"group_id":7001,"id_list":[100]}]},"from":{"type":"mac","mac_list":["02:00:00:00:00:0B"]},"to":{"type":"default"}}
            """);
        RouterManager.VpnWireGuardAssignmentState? primaryBeforeState = RouterManager.ParseWireGuardAssignmentState(primaryBefore.RootElement);
        using JsonDocument selectedAssignmentPayload = JsonDocument.Parse(JsonSerializer.Serialize(
            RouterManager.BuildWireGuardProviderAssignmentRequest(primaryBeforeState!, selectedGroupId, selectedConfigs[0].PeerId)));
        Require(selectedAssignmentPayload.RootElement.GetProperty("via").GetProperty("configs")[0].GetProperty("id_list")[0].GetInt32() == 200,
            "Apply assigns the selected Server-B config ID 200 rather than the previous Primary Tunnel config ID 100");
        using JsonDocument primaryAfterSelected = JsonDocument.Parse("""
            {"tunnel_id":91,"enabled":false,"via":{"type":"wireguard","configs":[{"group_id":7001,"id_list":[200]}]},"from":{"type":"mac","mac_list":["02:00:00:00:00:0B"]},"to":{"type":"default"}}
            """);
        RouterManager.VpnWireGuardAssignmentState? primaryAfterSelectedState = RouterManager.ParseWireGuardAssignmentState(primaryAfterSelected.RootElement);
        Require(RouterManager.VerifyWireGuardProviderAssignment(primaryBeforeState, primaryAfterSelectedState, selectedGroupId, selectedConfigs[0].PeerId),
            "Apply succeeds only when authoritative Primary Tunnel read-back contains selected config ID 200 and remains disconnected");
        using JsonDocument primaryAfterOld = JsonDocument.Parse("""
            {"tunnel_id":91,"enabled":false,"via":{"type":"wireguard","configs":[{"group_id":7001,"id_list":[100]}]},"from":{"type":"mac","mac_list":["02:00:00:00:00:0B"]},"to":{"type":"default"}}
            """);
        Require(!RouterManager.VerifyWireGuardProviderAssignment(primaryBeforeState, RouterManager.ParseWireGuardAssignmentState(primaryAfterOld.RootElement), selectedGroupId, selectedConfigs[0].PeerId),
            "Apply fails verification when read-back retains config ID 100; verification cannot connect or retry");
        IReadOnlyList<VpnClientProfileInfo> selectedInventory = VpnService.ReconcilePiaProfileInventory(
            [new VpnClientProfileInfo { GroupId = selectedGroupId, Name = "PIA", Protocol = "WireGuard", CurrentPeerId = 100, CurrentLocation = "Old location" }],
            [new VpnTunnelInfo { TunnelId = 91, Name = "Primary Tunnel", Protocol = "WireGuard", Enabled = false, ProfileGroupIds = [selectedGroupId] }],
            new VpnProviderGroupInfo { GroupId = selectedGroupId },
            [new RouterManager.VpnPiaTunnelConfigResolution(91, selectedGroupId, 200, "Server-B", "XY, Test City")]);
        Require(selectedInventory.Single().CurrentPeerId == 200 && selectedInventory.Single().CurrentLocation == "XY, Test City",
            "refreshed inventory resolves the verified selected Server-B metadata rather than stale config 100 metadata");

        using JsonDocument connectTunnel = JsonDocument.Parse("""
            {"tunnel_id":73,"enabled":false,"via":{"type":"wireguard","configs":[{"group_id":6123,"id_list":[88]}]}}
            """);
        RouterManager.VpnWireGuardConnectAssociation? association = RouterManager.ParseWireGuardConnectAssociation(connectTunnel.RootElement);
        Require(association is { GroupId: 6123, ConfigId: 88 }, "WireGuard provider CONNECT uses the current authoritative tunnel config ID");
        using JsonDocument connectPayload = JsonDocument.Parse(JsonSerializer.Serialize(RouterManager.BuildWireGuardProviderConnectRequest(73, association!)));
        JsonElement payload = connectPayload.RootElement;
        Require(payload.EnumerateObject().Select(property => property.Name).OrderBy(name => name).SequenceEqual(["enabled", "tunnel_id", "via"]) &&
                payload.GetProperty("enabled").ValueKind == JsonValueKind.True && payload.GetProperty("tunnel_id").ValueKind == JsonValueKind.Number &&
                payload.GetProperty("via").GetProperty("type").GetString() == "wireguard" &&
                payload.GetProperty("via").GetProperty("configs").ValueKind == JsonValueKind.Array &&
                payload.GetProperty("via").GetProperty("configs")[0].GetProperty("group_id").ValueKind == JsonValueKind.Number &&
                payload.GetProperty("via").GetProperty("configs")[0].GetProperty("id_list")[0].ValueKind == JsonValueKind.Number &&
                !payload.TryGetProperty("from", out _) && !payload.TryGetProperty("to", out _) && !payload.TryGetProperty("killswitch", out _) && !payload.TryGetProperty("options", out _) && !payload.TryGetProperty("name", out _),
            "WireGuard provider CONNECT exactly uses enabled/tunnel_id/via with numeric current config IDs only");
        using JsonDocument ambiguousConnectTunnel = JsonDocument.Parse("""
            {"tunnel_id":73,"enabled":false,"via":{"type":"wireguard","configs":[{"group_id":6123,"id_list":[88]},{"group_id":6123,"id_list":[89]}]}}
            """);
        Require(RouterManager.ParseWireGuardConnectAssociation(ambiguousConnectTunnel.RootElement) is null,
            "ambiguous provider WireGuard associations abort before CONNECT mutation");

        using JsonDocument assignmentTunnel = JsonDocument.Parse("""
            {"tunnel_id":73,"enabled":false,"via":{"type":"wireguard","configs":[{"group_id":6123,"id_list":[41]}]},"from":{"type":"mac","mac_list":["02:00:00:00:00:01","02:00:00:00:00:02"]},"to":{"type":"default"}}
            """);
        RouterManager.VpnWireGuardAssignmentState? assignmentState = RouterManager.ParseWireGuardAssignmentState(assignmentTunnel.RootElement);
        Require(assignmentState is { TunnelId: 73, Enabled: false, IsSupportedRouting: true } && assignmentState.MacList.Count == 2,
            "fresh authoritative assignment state preserves supported selected-device routing internally");
        using JsonDocument assignmentPayload = JsonDocument.Parse(JsonSerializer.Serialize(RouterManager.BuildWireGuardProviderAssignmentRequest(assignmentState!, 6123, 88)));
        JsonElement assignment = assignmentPayload.RootElement;
        Require(assignment.EnumerateObject().Select(property => property.Name).OrderBy(name => name).SequenceEqual(["from", "to", "tunnel_id", "via"]) &&
                assignment.GetProperty("tunnel_id").ValueKind == JsonValueKind.Number && assignment.GetProperty("from").GetProperty("type").GetString() == "mac" &&
                assignment.GetProperty("from").GetProperty("mac_list").ValueKind == JsonValueKind.Array && assignment.GetProperty("from").GetProperty("mac_list").GetArrayLength() == 2 &&
                assignment.GetProperty("to").GetProperty("type").GetString() == "default" && assignment.GetProperty("via").GetProperty("type").GetString() == "wireguard" &&
                assignment.GetProperty("via").GetProperty("configs")[0].GetProperty("group_id").ValueKind == JsonValueKind.Number &&
                assignment.GetProperty("via").GetProperty("configs")[0].GetProperty("id_list")[0].ValueKind == JsonValueKind.Number &&
                !assignment.TryGetProperty("enabled", out _) && !assignment.TryGetProperty("killswitch", out _) && !assignment.TryGetProperty("options", out _) && !assignment.TryGetProperty("name", out _),
            "explicit Primary Tunnel assignment DTO matches the proven stock structural contract without extra fields");
        using JsonDocument assignedTunnel = JsonDocument.Parse("""
            {"tunnel_id":73,"enabled":false,"via":{"type":"wireguard","configs":[{"group_id":6123,"id_list":[88]}]},"from":{"type":"mac","mac_list":["02:00:00:00:00:01","02:00:00:00:00:02"]},"to":{"type":"default"}}
            """);
        RouterManager.VpnWireGuardAssignmentState? assignedState = RouterManager.ParseWireGuardAssignmentState(assignedTunnel.RootElement);
        Require(RouterManager.VerifyWireGuardProviderAssignment(assignmentState, assignedState, 6123, 88) && !RouterManager.VerifyWireGuardProviderAssignment(assignmentState, assignedState, 6123, 41),
            "authoritative read-back requires the current post-generation config ID rather than the old tunnel ID");
        using JsonDocument enabledAssignedTunnel = JsonDocument.Parse("""
            {"tunnel_id":73,"enabled":true,"via":{"type":"wireguard","configs":[{"group_id":6123,"id_list":[88]}]},"from":{"type":"mac","mac_list":["02:00:00:00:00:01","02:00:00:00:00:02"]},"to":{"type":"default"}}
            """);
        Require(!RouterManager.VerifyWireGuardProviderAssignment(assignmentState, RouterManager.ParseWireGuardAssignmentState(enabledAssignedTunnel.RootElement), 6123, 88),
            "an unexpectedly enabled tunnel is never accepted as a successful Primary Tunnel assignment");
        using JsonDocument missingViaType = JsonDocument.Parse("""
            {"tunnel_id":73,"enabled":false,"via":{"configs":[{"group_id":6123,"id_list":[88]}]},"from":{"type":"mac","mac_list":["02:00:00:00:00:01"]},"to":{"type":"default"}}
            """);
        Require(RouterManager.ParseWireGuardAssignmentState(missingViaType.RootElement) is null,
            "missing post-assignment via.type is rejected rather than treated as a verified tunnel");
        using JsonDocument clearedPrimaryVia = JsonDocument.Parse("""
            {"tunnel_id":73,"enabled":false,"via":{},"from":{"type":"mac","mac_list":["02:00:00:00:00:01"]},"to":{"type":"default"}}
            """);
        RouterManager.VpnWireGuardAssignmentState? clearedPrimaryState = RouterManager.ParseWireGuardAssignmentState(clearedPrimaryVia.RootElement);
        Require(clearedPrimaryState is { Enabled: false, IsSupportedRouting: true, References.Count: 0 } &&
                RouterManager.BuildWireGuardProviderAssignmentRequest(clearedPrimaryState, 6123, 88).Via.Configs[0].IdList.SequenceEqual([88]),
            "cleared disconnected Primary via remains a fail-closed supported base only for an explicit selected-config assignment");
        using JsonDocument changedRouting = JsonDocument.Parse("""
            {"tunnel_id":73,"enabled":false,"via":{"type":"wireguard","configs":[{"group_id":9999,"id_list":[88]}]},"from":{"type":"mac","mac_list":["02:00:00:00:00:09"]},"to":{"type":"default"}}
            """);
        Require(!RouterManager.VerifyWireGuardProviderAssignment(assignmentState, RouterManager.ParseWireGuardAssignmentState(changedRouting.RootElement), 6123, 88),
            "wrong group or changed selected-device routing fails authoritative assignment verification");
        Require(VpnService.IsExpectedProviderGenerationTransition(
                [new VpnTunnelInfo { TunnelId = 73, Enabled = false, Protocol = "Unknown", ProfileGroupIds = [], FromType = "mac", ToType = "default" }], 73),
            "generation-cleared via is accepted only for the same disconnected tunnel and preserved routing shape");
        Require(!VpnService.IsExpectedProviderGenerationTransition(
                [new VpnTunnelInfo { TunnelId = 73, Enabled = false, Protocol = "WireGuard", ProfileGroupIds = [6123], FromType = "mac", ToType = "default" }], 73) &&
                !VpnService.IsExpectedProviderGenerationTransition(
                [new VpnTunnelInfo { TunnelId = 73, Enabled = true, Protocol = "Unknown", ProfileGroupIds = [], FromType = "mac", ToType = "default" }], 73) &&
                !VpnService.IsExpectedProviderGenerationTransition(
                [new VpnTunnelInfo { TunnelId = 74, Enabled = false, Protocol = "Unknown", ProfileGroupIds = [], FromType = "mac", ToType = "default" }], 73),
            "unexpected post-generation tunnel states fail closed before assignment");

        VpnTunnelInfo linkedPiaTunnel = new() { TunnelId = 73, Name = "Primary Tunnel", Protocol = "WireGuard", Enabled = false, ProfileGroupIds = [6123] };
        IReadOnlyList<VpnClientProfileInfo> relinked = VpnService.ReconcilePiaProfileInventory(
            [new VpnClientProfileInfo { GroupId = 6123, Name = "PIA", Protocol = "WireGuard", CurrentPeerId = 41, CurrentLocation = "Old location" }],
            [linkedPiaTunnel], new VpnProviderGroupInfo { GroupId = 6123 },
            [new RouterManager.VpnPiaTunnelConfigResolution(73, 6123, 88, "London-new", "GB, UK London")]);
        Require(relinked.Single().Protocol == "WireGuard" && relinked.Single().CurrentPeerId == 88 && relinked.Single().CurrentLocation == "GB, UK London" && relinked.Single().IsUsedByTunnel,
            "current authoritative PIA tunnel group/config resolution replaces stale generated metadata after assignment");
        Require(VpnService.ReconcilePiaProfileInventory(relinked, [linkedPiaTunnel], new VpnProviderGroupInfo { GroupId = 6123 }, []).Single().CurrentPeerId == 88,
            "missing or ambiguous current resolution preserves prior inventory rather than inventing a link");
        IReadOnlyList<VpnTunnelInfo> malformedInitial = [new VpnTunnelInfo { TunnelId = 73, Protocol = "Unknown", ProfileGroupIds = [] }];
        IReadOnlyList<VpnTunnelInfo> refreshedLinked = [new VpnTunnelInfo { TunnelId = 73, Protocol = "WireGuard", ProfileGroupIds = [6123] }];
        Require(ReferenceEquals(VpnService.PreferPiaLinkedTunnelInventory(malformedInitial, refreshedLinked, 6123, new HashSet<int> { 73 }), refreshedLinked),
            "a fresh authoritative snapshot that proves the PIA group restores group-based tunnel linkage");
        IReadOnlyList<VpnTunnelInfo> changedConfigSameGroup = [new VpnTunnelInfo { TunnelId = 73, Protocol = "WireGuard", ProfileGroupIds = [6123] }];
        Require(ReferenceEquals(VpnService.PreferPiaLinkedTunnelInventory(refreshedLinked, changedConfigSameGroup, 6123, new HashSet<int> { 73 }), changedConfigSameGroup),
            "changing the ephemeral config ID does not affect provider linkage established by group ID");
        IReadOnlyList<VpnTunnelInfo> ambiguousRefresh = [new VpnTunnelInfo { TunnelId = 73, Protocol = "Unknown", ProfileGroupIds = [] }, new VpnTunnelInfo { TunnelId = 74 }];
        Require(ReferenceEquals(VpnService.PreferPiaLinkedTunnelInventory(malformedInitial, ambiguousRefresh, 6123, new HashSet<int> { 73 }), malformedInitial),
            "a mismatched tunnel inventory is retained rather than applied speculatively");

    }

    private static void RunVpnDiagnosticExportTests()
    {
        string vpnViewSource = File.ReadAllText(Path.Combine(
            Directory.GetCurrentDirectory(), "RouterPilot", "Views", "VpnView.xaml.cs"));
        Require(!vpnViewSource.Contains("Append(report, \"Server\", tunnel.LiveEndpoint)", StringComparison.Ordinal) &&
                !vpnViewSource.Contains("Append(report, \"Virtual IP\", tunnel.LiveVirtualIp)", StringComparison.Ordinal),
            "shareable VPN reports omit live endpoint and virtual IP fields");
        Require(vpnViewSource.Contains("DiagnosticRedactor.RedactForExport(BuildDiagnosticReport())", StringComparison.Ordinal) &&
                vpnViewSource.Contains("DiagnosticRedactor.RedactForExport(BuildVpnDetailsReport())", StringComparison.Ordinal),
            "copy and export VPN diagnostics use the common privacy redactor");
        string redacted = DiagnosticRedactor.RedactForExport(
            "Authorization: Bearer secret\nMAC=aa:bb:cc:dd:ee:ff\nAddress=192.168.1.9");
        Require(!redacted.Contains("secret", StringComparison.Ordinal) &&
                !redacted.Contains("aa:bb:cc:dd:ee:ff", StringComparison.Ordinal) &&
                !redacted.Contains("192.168.1.9", StringComparison.Ordinal),
            "VPN diagnostic export redacts credential and network identifiers");
    }

    private static void RunRouterCertificateTrustPolicyTests()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        using X509Certificate2 selfSigned = CreateCertificate(now.AddDays(-1), now.AddDays(30));
        const SslPolicyErrors chainError = SslPolicyErrors.RemoteCertificateChainErrors;
        Require(
            RouterCertificateTrustPolicy.Determine(selfSigned, chainError, null, now) == RouterCertificateTrustState.TrustRequired,
            "a valid self-signed certificate reaches explicit trust rather than silent acceptance");

        string fingerprint = RouterCertificateTrustPolicy.BuildFingerprint(selfSigned);
        Require(
            RouterCertificateTrustPolicy.Determine(selfSigned, chainError, fingerprint, now) == RouterCertificateTrustState.Trusted,
            "an explicitly pinned certificate is accepted through the existing trust mechanism");

        using X509Certificate2 replacement = CreateCertificate(now.AddDays(-1), now.AddDays(30));
        Require(
            RouterCertificateTrustPolicy.Determine(replacement, chainError, fingerprint, now) == RouterCertificateTrustState.CertificateChanged,
            "a replacement certificate is never silently authorized by a previous pin");

        using X509Certificate2 expired = CreateCertificate(now.AddDays(-30), now.AddDays(-1));
        Require(
            RouterCertificateTrustPolicy.Determine(expired, chainError, null, now) == RouterCertificateTrustState.Expired,
            "expired certificates have a distinct validity classification");

        using X509Certificate2 notYetValid = CreateCertificate(now.AddDays(1), now.AddDays(30));
        Require(
            RouterCertificateTrustPolicy.Determine(notYetValid, chainError, null, now) == RouterCertificateTrustState.NotYetValid,
            "not-yet-valid certificates have a distinct validity classification");

        Require(
            RouterCertificateTrustPolicy.Determine(selfSigned, SslPolicyErrors.RemoteCertificateNameMismatch, null, now) == RouterCertificateTrustState.TrustRequired &&
            RouterCertificateTrustPolicy.DescribeValidationErrors(SslPolicyErrors.RemoteCertificateNameMismatch).Contains("hostname mismatch", StringComparison.Ordinal),
            "hostname mismatch is accurately identified for the explicit trust decision");

        Require(
            RouterCertificateTrustPolicy.DescribeValidationErrors((SslPolicyErrors)16) == "unknown TLS validation failure",
            "unknown TLS failures do not fabricate certificate or clock diagnoses");
        Require(
            RouterCertificateTrustPolicy.Determine(selfSigned, SslPolicyErrors.RemoteCertificateNotAvailable, null, now) == RouterCertificateTrustState.CertificateUnavailable,
            "a missing certificate is not eligible for trust");

        static X509Certificate2 CreateCertificate(DateTimeOffset notBefore, DateTimeOffset notAfter)
        {
            using RSA key = RSA.Create(2048);
            var request = new CertificateRequest("CN=RouterPilot test", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            using X509Certificate2 certificate = request.CreateSelfSigned(notBefore, notAfter);
            return X509CertificateLoader.LoadCertificate(certificate.Export(X509ContentType.Cert));
        }
    }

    private static void RunVpnControlPresentationTests()
    {
        var providerManagement = new VpnViewModel();
        VpnProviderGroupInfo pia = new() { GroupId = 5456 };
        VpnTunnelInfo linkedDisconnected = new() { TunnelId = 38, Protocol = "WireGuard", Enabled = false, ProfileGroupIds = [5456] };
        providerManagement.VpnIsLoading = true;
        providerManagement.Replace([linkedDisconnected], [], VpnProfileInventoryState.Available);
        providerManagement.SetPiaProviderManagement(pia, [linkedDisconnected]);
        Require(!providerManagement.CanManagePiaProviderServers,
            "provider management remains disabled while VPN inventory is loading");
        bool managementNotification = false;
        providerManagement.PropertyChanged += (_, eventArgs) => managementNotification |= eventArgs.PropertyName == nameof(VpnViewModel.CanManagePiaProviderServers);
        providerManagement.VpnIsLoading = false;
        Require(managementNotification && providerManagement.CanManagePiaProviderServers,
            "ending VPN inventory loading re-notifies and enables a disconnected linked PIA WireGuard tunnel");
        VpnTunnelInfo linkedEnabled = new() { TunnelId = 38, Protocol = "WireGuard", Enabled = true, ProfileGroupIds = [5456] };
        providerManagement.Replace([linkedEnabled], [], VpnProfileInventoryState.Available);
        providerManagement.SetPiaProviderManagement(pia, [linkedEnabled]);
        Require(!providerManagement.CanManagePiaProviderServers,
            "an enabled linked PIA WireGuard tunnel remains blocked from provider management");

        VpnTunnelInfo disabled = new() { TunnelId = 38, Name = "Test tunnel", Protocol = "WireGuard", Enabled = false,
            LiveStatus = new VpnLiveStatusInfo { TunnelId = 38, Enabled = false, Status = 0 } };
        Require(disabled.ConnectionState == "Disconnected" && disabled.ActionDisplay == "Connect" && disabled.CanToggle,
            "disabled tunnel presents Connect");

        VpnTunnelInfo connecting = new() { TunnelId = 38, Name = "Test tunnel", Protocol = "WireGuard", Enabled = true,
            TransitionIntent = VpnTransitionIntent.Connecting,
            LiveStatus = new VpnLiveStatusInfo { TunnelId = 38, Enabled = true, Status = 0 } };
        Require(connecting.ConnectionState == "Connecting" && connecting.ActionDisplay == "Connecting…" && !connecting.CanToggle,
            "connect operation presents bounded Connecting state");

        VpnTunnelInfo connected = new() { TunnelId = 38, Name = "Test tunnel", Protocol = "WireGuard", Enabled = true,
            LiveStatus = new VpnLiveStatusInfo { TunnelId = 38, Enabled = true, Status = 1 } };
        Require(connected.ConnectionState == "Connected" && connected.ActionDisplay == "Disconnect" && connected.CanToggle,
            "authoritative Connected state presents Disconnect");

        VpnTunnelInfo disconnecting = new() { TunnelId = 38, Name = "Test tunnel", Protocol = "WireGuard", Enabled = true,
            TransitionIntent = VpnTransitionIntent.Disconnecting,
            LiveStatus = new VpnLiveStatusInfo { TunnelId = 38, Enabled = true, Status = 1 } };
        Require(disconnecting.ConnectionState == "Disconnecting" && disconnecting.ActionDisplay == "Disconnecting…" && !disconnecting.CanToggle,
            "disconnect operation never presents Connecting");

        Require(connecting.ConnectionState == "Connecting", "slow connect remains truthful while runtime is pending");

        VpnOperationIntentService intents = new();
        long connectGeneration = intents.Begin(38, connecting: true);
        long disconnectGeneration = intents.Begin(38, connecting: false);
        intents.Clear(38, connectGeneration);
        Require(intents.GetIntent(38) == VpnTransitionIntent.Disconnecting,
            "stale connect completion cannot clear newer disconnect intent");
        intents.Clear(38, disconnectGeneration);
        Require(intents.GetIntent(38) == VpnTransitionIntent.None,
            "current operation completion clears its intent");

        TailscaleStatus authoritativeTailscale = new(
            TailscaleState.Connected,
            "connected",
            "1.2.3",
            "router",
            "router.tailnet",
            ["192.0.2.10"],
            []);
        VpnViewModel page = new();
        page.ApplyTailscaleStatus(authoritativeTailscale);
        page.Replace([disabled], []);
        page.ApplyLiveStatuses([], vpnInventoryAuthoritative: false);
        Require(ReferenceEquals(page.TailscaleStatus, authoritativeTailscale) && page.VpnTunnels.Count == 1,
            "Unified VPN partial refresh preserves authoritative Tailscale state");
        page.ApplyTailscaleStatus(TailscaleStatus.Unavailable("temporary read failure"));
        Require(page.VpnTunnels.Count == 1, "Tailscale refresh does not clear Unified VPN inventory");

        RunVpnConnectionFailureLifecycleTests();
    }

    private static void RunVpnDisconnectReconciliationTests()
    {
        const int tunnelId = 10;
        const int piaGroupId = 913;
        VpnClientProfileInfo piaProfile = new() { GroupId = piaGroupId, Name = "PIA", Protocol = "WireGuard", CurrentLocation = "GB / London" };
        VpnLiveStatusInfo staleTransition = new() { TunnelId = tunnelId, GroupId = piaGroupId, Enabled = true, Status = 2, Protocol = "WireGuard" };

        // The router's current get_tunnel state is authoritative over a
        // delayed status=2 socket event after a successful disconnect.
        var intent = new VpnOperationIntentService();
        var page = new VpnViewModel(intent);
        VpnTunnelInfo transitioning = new() { TunnelId = tunnelId, Name = "Primary", Enabled = true, Protocol = "WireGuard", ProfileGroupIds = [piaGroupId] };
        page.Replace([transitioning], [piaProfile], VpnProfileInventoryState.Available);
        long connectGeneration = intent.Begin(tunnelId, connecting: true);
        page.ApplyTransitionIntent();
        page.BeginConnectionAttempt(page.VpnTunnels.Single());
        page.ApplyLiveStatuses([staleTransition], vpnInventoryAuthoritative: true, fromLiveStatusEvent: true);
        Require(page.VpnTunnels.Single().ConnectionState == "Connecting", "transitioning Connect is visible before Disconnect takes ownership");

        // Disconnect B supersedes Connect A before the delayed detector can
        // publish anything. The stale continuation must perform zero view
        // mutation because its operation generation is no longer current.
        page.MarkExplicitDisconnect(tunnelId);
        long disconnectGeneration = intent.Begin(tunnelId, connecting: false);
        page.ApplyTransitionIntent();
        VpnTunnelInfo disabled = new() { TunnelId = tunnelId, Name = "Primary", Enabled = false, Protocol = "WireGuard", ProfileGroupIds = [piaGroupId] };
        page.Replace([disabled], [piaProfile], VpnProfileInventoryState.Available);
        page.SetPiaProviderManagement(new VpnProviderGroupInfo { GroupId = piaGroupId }, [disabled]);
        page.ApplyLiveStatuses([staleTransition], vpnInventoryAuthoritative: true);

        int staleDetectorStateMutations = 0;
        if (intent.IsCurrent(tunnelId, connectGeneration, VpnTransitionIntent.Connecting))
        {
            page.MarkWireGuardHandshakeFailure(tunnelId);
            staleDetectorStateMutations++;
        }

        VpnTunnelInfo reconciled = page.VpnTunnels.Single();
        Require(staleDetectorStateMutations == 0 && reconciled.ConnectionState == "Disconnecting" &&
                !reconciled.HasConnectionAttemptFailure && reconciled.LiveStatus is null,
            "stale Connect detector cannot overwrite authoritative post-Disconnect state while Disconnect owns it");
        Require(!page.CanManagePiaProviderServers,
            "Refresh Servers remains disabled while the winning Disconnect operation still owns the tunnel");
        Require(intent.GetIntent(tunnelId) == VpnTransitionIntent.Disconnecting,
            "Disconnect retains ownership until its own operation completes");
        intent.Clear(tunnelId, disconnectGeneration);
        page.ApplyTransitionIntent();
        Require(page.VpnTunnels.Single().ConnectionState == "Disconnected" && page.CanManagePiaProviderServers,
            "completed authoritative Disconnect clears the transition intent and leaves Refresh Servers eligible despite stale status=2");

        int refreshEligibilityNotifications = 0;
        page.PropertyChanged += (_, eventArgs) =>
        {
            if (eventArgs.PropertyName == nameof(VpnViewModel.CanManagePiaProviderServers)) refreshEligibilityNotifications++;
        };
        page.VpnOperationTunnelId = tunnelId;
        Require(!page.CanManagePiaProviderServers, "a genuinely active VPN operation keeps Refresh Servers disabled");
        page.VpnOperationTunnelId = 0;
        Require(page.CanManagePiaProviderServers && refreshEligibilityNotifications >= 2,
            "VPN operation completion requeries Refresh Servers eligibility without polling");

        // A failed authoritative read cannot fabricate a disconnected state:
        // without the current disabled tunnel snapshot, stale runtime state is
        // intentionally not rewritten by this reconciliation rule.
        var unavailableRead = new VpnViewModel();
        unavailableRead.Replace([transitioning], [piaProfile], VpnProfileInventoryState.Available);
        unavailableRead.ApplyLiveStatuses([staleTransition], vpnInventoryAuthoritative: false);
        Require(unavailableRead.VpnTunnels.Single().ConnectionState == "Transitioning",
            "unavailable authoritative read does not fabricate a disconnected state");

        var openVpn = new VpnViewModel();
        VpnTunnelInfo openVpnDisabled = new() { TunnelId = 11, Enabled = false, Protocol = "OpenVPN", ProfileGroupIds = [77] };
        openVpn.Replace([openVpnDisabled], [new VpnClientProfileInfo { GroupId = 77, Protocol = "OpenVPN" }], VpnProfileInventoryState.Available);
        openVpn.ApplyLiveStatuses([new VpnLiveStatusInfo { TunnelId = 11, GroupId = 77, Enabled = true, Status = 2, Protocol = "OpenVPN" }], vpnInventoryAuthoritative: true);
        Require(openVpn.VpnTunnels.Single().ConnectionState == "Disconnected",
            "generic OpenVPN reconciliation also honours authoritative enabled=false");

        var missingPiaPrerequisite = new VpnViewModel();
        missingPiaPrerequisite.Replace([disabled], [piaProfile], VpnProfileInventoryState.Available);
        missingPiaPrerequisite.SetPiaProviderManagement(null, [disabled]);
        Require(!missingPiaPrerequisite.CanManagePiaProviderServers,
            "a disconnected tunnel without current PIA capability remains correctly ineligible for Refresh Servers");
    }

    private static void RunWireGuardHandshakeDetectionTests()
    {
        static VpnWireGuardHandshakeSnapshot Snapshot(string value) => RouterManager.ParseWireGuardHandshakeSnapshot(value);
        static VpnWireGuardHandshakeState Compare(string before, string after) =>
            RouterManager.CompareWireGuardHandshakeSnapshots(Snapshot(before), Snapshot(after));

        Require(Compare("peer-public-key\t0\n", "peer-public-key\t0\n") == VpnWireGuardHandshakeState.NoHandshake,
            "a zero baseline and zero post-attempt timestamp confirms no new handshake");
        Require(Compare("peer-public-key\t100\n", "peer-public-key\t100\n") == VpnWireGuardHandshakeState.NoHandshake,
            "an unchanged historical positive timestamp does not count as the current attempt succeeding");
        Require(Compare("peer-public-key\t100\n", "peer-public-key\t101\n") == VpnWireGuardHandshakeState.Successful,
            "a timestamp newer than the attempt baseline proves a current handshake");
        Require(Compare("peer-public-key\t0\n", "peer-public-key\t101\n") == VpnWireGuardHandshakeState.Successful,
            "a positive post-attempt timestamp advances a zero baseline");
        Require(Compare("SSH_CONNECTION_FAILED\n", "peer-public-key\t0\n") == VpnWireGuardHandshakeState.Unavailable &&
                Compare("peer-public-key\t0\n", "SSH_CONNECTION_FAILED\n") == VpnWireGuardHandshakeState.Unavailable,
            "unavailable baseline or post-attempt diagnostics preserve the safe fallback");
        Require(Compare("peer-a\t0\npeer-b\t100\n", "peer-b\t101\npeer-a\t0\n") == VpnWireGuardHandshakeState.Successful &&
                Compare("peer-a\t0\npeer-b\t100\n", "peer-b\t100\npeer-a\t0\n") == VpnWireGuardHandshakeState.NoHandshake,
            "sorted multi-peer timestamps are independent of output ordering");
        Require(Compare("peer-a\t100\npeer-b\t100\n", "peer-b\t100\npeer-a\t100\n") == VpnWireGuardHandshakeState.NoHandshake,
            "duplicate handshake timestamps remain stable when peer output order changes");
        Require(Compare("peer-a\t100\n", "peer-a\t100\npeer-b\t100\n") == VpnWireGuardHandshakeState.Unavailable,
            "a peer-count change is ambiguous and falls back safely");
        Require(Compare("peer-a\t0\npeer-b\t100\n", "peer-a\t50\npeer-b\t100\n") == VpnWireGuardHandshakeState.Successful,
            "an equal-count peer replacement can only suppress stuck detection, never create a failure");
        Require(!RouterManager.IsSafeWireGuardInterfaceName("wgclient1\n") && RouterManager.IsSafeWireGuardInterfaceName("wgclient1"),
            "a final-newline interface name is rejected before shell command construction");

        VpnClientProfileInfo wireGuardProfile = new() { GroupId = 101, Name = "PIA", Protocol = "WireGuard", CurrentLocation = "US / Alabama" };
        VpnTunnelInfo wireGuard = new() { TunnelId = 10, Name = "Primary", Enabled = true, Protocol = "WireGuard", InterfaceName = "wgclient1", ProfileGroupIds = [101] };
        static VpnLiveStatusInfo Transitioning(string protocol) => new() { TunnelId = 10, GroupId = 101, Enabled = true, Status = 2, Protocol = protocol };

        VpnOperationIntentService connectingIntent = new();
        connectingIntent.Begin(10, connecting: true);
        var gracePeriod = new VpnViewModel(connectingIntent);
        gracePeriod.Replace([wireGuard], [wireGuardProfile], VpnProfileInventoryState.Available);
        gracePeriod.BeginConnectionAttempt(gracePeriod.VpnTunnels.Single());
        gracePeriod.ApplyLiveStatuses([Transitioning("WireGuard")], vpnInventoryAuthoritative: true, fromLiveStatusEvent: true);
        Require(!gracePeriod.VpnTunnels.Single().HasConnectionAttemptFailure && gracePeriod.VpnTunnels.Single().ConnectionState == "Connecting",
            "a normal WireGuard transition remains Connecting during the runtime grace period");

        gracePeriod.MarkWireGuardHandshakeFailure(10);
        Require(gracePeriod.VpnTunnels.Single().HasConnectionAttemptFailure && gracePeriod.VpnTunnels.Single().HasWireGuardHandshakeFailure &&
                gracePeriod.VpnTunnels.Single().ConnectionState == "Connection did not complete" &&
                gracePeriod.VpnTunnels.Single().ConnectionFailureDetail.Contains("not completing a handshake", StringComparison.Ordinal),
            "prolonged transitioning with confirmed no handshake becomes a recoverable failure");
        gracePeriod.ApplyLiveStatuses([Transitioning("WireGuard")], vpnInventoryAuthoritative: true);
        Require(gracePeriod.VpnTunnels.Single().HasWireGuardHandshakeFailure,
            "an authoritative StatusCode=2 refresh preserves the confirmed stuck-handshake presentation");
        gracePeriod.ApplyLiveStatuses([new VpnLiveStatusInfo { TunnelId = 10, GroupId = 101, Enabled = true, Status = 1, Protocol = "WireGuard" }], vpnInventoryAuthoritative: true);
        Require(!gracePeriod.VpnTunnels.Single().HasConnectionAttemptFailure,
            "a successful subsequent handshake clears the recoverable failure");

        gracePeriod.ApplyLiveStatuses([Transitioning("WireGuard")], vpnInventoryAuthoritative: true);
        gracePeriod.ApplyLiveStatuses([new VpnLiveStatusInfo { TunnelId = 10, GroupId = 101, Enabled = true, Status = 1, Protocol = "WireGuard" }], vpnInventoryAuthoritative: true);
        gracePeriod.MarkWireGuardHandshakeFailure(10);
        Require(!gracePeriod.VpnTunnels.Single().HasConnectionAttemptFailure,
            "a tunnel that becomes Connected while a diagnostic is running cannot publish a stale failure");

        VpnOperationIntentService staleIntent = new();
        long staleGeneration = staleIntent.Begin(10, connecting: true);
        staleIntent.ClearAll();
        Require(!staleIntent.IsCurrent(10, staleGeneration, VpnTransitionIntent.Connecting),
            "cancellation or view disposal invalidates an in-flight handshake baseline");
        long firstGeneration = staleIntent.Begin(10, connecting: true);
        staleIntent.Begin(10, connecting: false);
        Require(!staleIntent.IsCurrent(10, firstGeneration, VpnTransitionIntent.Connecting),
            "Disconnect or a superseding operation invalidates the prior handshake baseline");

        var openVpn = new VpnViewModel();
        openVpn.Replace([new VpnTunnelInfo { TunnelId = 10, Enabled = true, Protocol = "OpenVPN", ProfileGroupIds = [101] }], [wireGuardProfile], VpnProfileInventoryState.Available);
        openVpn.ApplyLiveStatuses([Transitioning("OpenVPN")], vpnInventoryAuthoritative: true);
        openVpn.MarkWireGuardHandshakeFailure(10);
        Require(!openVpn.VpnTunnels.Single().HasConnectionAttemptFailure,
            "OpenVPN is unaffected by the WireGuard handshake diagnostic");

        Require(typeof(VpnWireGuardHandshakeSnapshot).GetProperties().All(property => property.PropertyType != typeof(string)),
            "WireGuard handshake snapshots retain no peer keys, endpoints, private material, or raw command output");
    }

    private static void RunVpnConnectionFailureLifecycleTests()
    {
        VpnClientProfileInfo profileA = new() { GroupId = 101, Name = "Same name", Protocol = "WireGuard", CurrentLocation = "A" };
        VpnClientProfileInfo profileB = new() { GroupId = 202, Name = "Same name", Protocol = "WireGuard", CurrentLocation = "B" };
        VpnTunnelInfo tunnelA = new() { TunnelId = 10, Name = "Primary", Enabled = false, ProfileGroupIds = [101] };
        VpnTunnelInfo tunnelB = new() { TunnelId = 10, Name = "Primary", Enabled = false, ProfileGroupIds = [202] };

        static VpnLiveStatusInfo Status(int groupId, bool enabled, int state) => new() { TunnelId = 10, GroupId = groupId, Enabled = enabled, Status = state };
        static VpnTunnelInfo Current(VpnViewModel page) => page.VpnTunnels.Single();
        static void CreateTransientFailure(VpnViewModel page)
        {
            page.ApplyLiveStatuses([Status(101, enabled: false, state: 0)], vpnInventoryAuthoritative: true);
            page.BeginConnectionAttempt(Current(page));
            page.ApplyLiveStatuses([Status(101, enabled: true, state: 0)], vpnInventoryAuthoritative: true, fromLiveStatusEvent: true);
            page.ApplyLiveStatuses([Status(101, enabled: false, state: 0)], vpnInventoryAuthoritative: true, fromLiveStatusEvent: true);
            Require(Current(page).HasConnectionAttemptFailure, "a failed connection attempt is presented while its live failure state is current");
        }

        var retry = new VpnViewModel();
        retry.Replace([tunnelA], [profileA], VpnProfileInventoryState.Available);
        CreateTransientFailure(retry);
        retry.BeginConnectionAttempt(Current(retry));
        Require(!Current(retry).HasConnectionAttemptFailure, "retry clears the previous transient connection failure before the new attempt");

        var connected = new VpnViewModel();
        connected.Replace([tunnelA], [profileA], VpnProfileInventoryState.Available);
        CreateTransientFailure(connected);
        connected.Replace([new VpnTunnelInfo { TunnelId = 10, Name = "Primary", Enabled = true, ProfileGroupIds = [101] }], [profileA], VpnProfileInventoryState.Available);
        connected.ApplyLiveStatuses([Status(101, enabled: true, state: 1)], vpnInventoryAuthoritative: true);
        Require(!Current(connected).HasConnectionAttemptFailure && Current(connected).ConnectionState == "Connected",
            "authoritative connected refresh clears a previous transient failure");

        var changedProfile = new VpnViewModel();
        changedProfile.Replace([tunnelA], [profileA], VpnProfileInventoryState.Available);
        CreateTransientFailure(changedProfile);
        changedProfile.Replace([tunnelB], [profileB], VpnProfileInventoryState.Available);
        changedProfile.ApplyLiveStatuses([Status(202, enabled: false, state: 0)], vpnInventoryAuthoritative: true);
        Require(!Current(changedProfile).HasConnectionAttemptFailure && Current(changedProfile).SelectedProfileGroupId == 202,
            "a profile change cannot inherit another profile's transient failure even when names match");

        var normalDisconnect = new VpnViewModel();
        normalDisconnect.Replace([tunnelA], [profileA], VpnProfileInventoryState.Available);
        CreateTransientFailure(normalDisconnect);
        normalDisconnect.ApplyLiveStatuses([Status(101, enabled: false, state: 0)], vpnInventoryAuthoritative: true);
        Require(!Current(normalDisconnect).HasConnectionAttemptFailure && Current(normalDisconnect).ConnectionState == "Disconnected",
            "authoritative normal disconnected refresh clears a previous transient failure");

        var currentConfigurationError = new VpnViewModel();
        currentConfigurationError.Replace([tunnelB], [profileA], VpnProfileInventoryState.Available);
        currentConfigurationError.ApplyLiveStatuses([Status(101, enabled: false, state: 0)], vpnInventoryAuthoritative: true);
        Require(Current(currentConfigurationError).HasConfigurationAttention && Current(currentConfigurationError).ConnectionState == "Configuration needs attention",
            "current authoritative configuration errors remain visible after reconciliation");
    }

    private static void RunVpnProfileInventoryTests()
    {
        VpnTunnelInfo tunnel = new() { TunnelId = 10, Name = "Primary", ProfileGroupIds = [101] };
        using JsonDocument configured = JsonDocument.Parse("""
            {"result":{"configs":{"wireguard":[{"group_id":101,"group_name":"Surfshark London","peers":[{"peer_id":501,"location":"GB,London"}]}],"openvpn":[{"group_id":202,"group_name":"Backup OpenVPN","peers":[{"client_id":601}]}]}}}
            """);
        (IReadOnlyList<VpnClientProfileInfo> profiles, VpnProfileInventoryState state) = RouterManager.ParseVpnProfileInventory(configured.RootElement, [tunnel]);
        Require(state == VpnProfileInventoryState.Available && profiles.Count == 2 && profiles.Single(profile => profile.GroupId == 101).Name == "Surfshark London",
            "configured Surfshark profile is listed by the bulk inventory without requiring active state");
        Require(profiles.Single(profile => profile.GroupId == 101).IsUsedByTunnel && !profiles.Single(profile => profile.GroupId == 202).IsUsedByTunnel,
            "tunnel association is configuration correlation, not profile existence");

        using JsonDocument zero = JsonDocument.Parse("{\"result\":{\"configs\":{\"wireguard\":[],\"openvpn\":[]}}}");
        (IReadOnlyList<VpnClientProfileInfo> emptyProfiles, VpnProfileInventoryState emptyState) = RouterManager.ParseVpnProfileInventory(zero.RootElement, []);
        Require(emptyState == VpnProfileInventoryState.Available && emptyProfiles.Count == 0,
            "available inventory with zero profiles remains a truthful empty state");

        using JsonDocument unavailable = JsonDocument.Parse("{\"result\":{}}");
        (_, VpnProfileInventoryState unavailableState) = RouterManager.ParseVpnProfileInventory(unavailable.RootElement, []);
        Require(unavailableState == VpnProfileInventoryState.Unavailable,
            "missing profile inventory schema is unavailable rather than falsely empty or unsupported");

        VpnViewModel page = new() { VpnInventoryLoadCompleted = true };
        VpnTunnelInfo activeTunnel = new() { TunnelId = tunnel.TunnelId, Name = tunnel.Name, Enabled = true, ProfileGroupIds = tunnel.ProfileGroupIds };
        page.Replace([activeTunnel], profiles, VpnProfileInventoryState.Available);
        page.ApplyLiveStatuses([new VpnLiveStatusInfo { TunnelId = 10, Enabled = true, Status = 1 }], vpnInventoryAuthoritative: true);
        Require(page.VpnProfiles.Single(profile => profile.GroupId == 101).ActivityState == VpnProfileActivityState.Active,
            "configured and active profile is visible and Active");
        Require(page.VpnProfiles.Single(profile => profile.GroupId == 202).ActivityState == VpnProfileActivityState.Inactive,
            "configured profile not assigned to an active tunnel remains visible and Inactive");

        page.Replace([tunnel], profiles, VpnProfileInventoryState.Available);
        page.ApplyLiveStatuses([new VpnLiveStatusInfo { TunnelId = 10, Enabled = false, Status = 0 }], vpnInventoryAuthoritative: true);
        Require(page.VpnProfiles.Single(profile => profile.GroupId == 101).ActivityState == VpnProfileActivityState.Inactive,
            "configured but inactive Surfshark profile remains visible and Inactive");

        page.Replace([tunnel], profiles, VpnProfileInventoryState.Available);
        page.ApplyLiveStatuses([], vpnInventoryAuthoritative: true);
        Require(page.VpnProfiles.Single(profile => profile.GroupId == 101).ActivityState == VpnProfileActivityState.Inactive,
            "authoritatively disabled tunnel remains inactive when runtime status is unavailable");

        page.Replace([], [], VpnProfileInventoryState.Available);
        Require(page.ShowNoVpnProfiles && !page.ShowVpnProfilesUnavailable,
            "empty configured-profile inventory has distinct UI semantics");
        page.Replace([], [], VpnProfileInventoryState.Unavailable);
        Require(!page.ShowNoVpnProfiles && page.ShowVpnProfilesUnavailable,
            "unavailable configured-profile inventory has distinct UI semantics");
    }

    private static void RunVpnServerSelectionRequiredTests()
    {
        const int tunnelId = 501;
        const int groupId = 701;
        VpnTunnelInfo Tunnel(bool enabled = false) => new()
        {
            TunnelId = tunnelId, Enabled = enabled, Protocol = "WireGuard", ProfileGroupIds = [groupId],
            FromType = "mac", ToType = "default", RoutingPolicyState = VpnRoutingPolicyState.Available,
            InternetRoutingScope = VpnInternetRoutingScope.SelectedDevices, RoutingDeviceIdentities = ["020000000001"]
        };
        VpnProviderServerInfo Candidate(int reference, string location, string name) => new()
        {
            GroupId = groupId, CountryName = location, CityName = name, ExistingConfigId = reference
        };
        VpnProviderServerInfo a = Candidate(41, "United Kingdom — London", "London");
        VpnProviderServerInfo b = Candidate(42, "Netherlands — Amsterdam", "Amsterdam");
        VpnProviderServerInfo sameLocationDifferentConfig = Candidate(43, "United Kingdom — London", "London alternate");

        VpnProviderServerInfo c = Candidate(44, "Germany", "Frankfurt");

        VpnPiaTunnelConfigSelection Resolved(VpnProviderServerInfo current, params VpnProviderServerInfo[] candidates) => new()
        { TunnelId = tunnelId, GroupId = groupId, State = VpnServerConfigResolutionState.Resolved, Candidates = candidates, CurrentServer = current };
        VpnPiaTunnelConfigSelection Required(params VpnProviderServerInfo[] candidates) => new()
        { TunnelId = tunnelId, GroupId = groupId, State = VpnServerConfigResolutionState.SelectionRequired, Candidates = candidates };

        IReadOnlyList<VpnProviderGeneratedConfigInfo> rawCandidates =
        [
            new VpnProviderGeneratedConfigInfo { PeerId = 41, Location = "United Kingdom — London", Name = "London" },
            new VpnProviderGeneratedConfigInfo { PeerId = 42, Location = "Netherlands — Amsterdam", Name = "Amsterdam" }
        ];
        using JsonDocument resolvedTunnelDocument = JsonDocument.Parse("""{"result":{"tunnels":[{"tunnel_id":501,"via":{"type":"wireguard","configs":[{"group_id":701,"id_list":[41]}]}}]}}""");
        using JsonDocument ambiguousTunnelDocument = JsonDocument.Parse("""{"result":{"tunnels":[{"tunnel_id":501,"via":{"type":"wireguard","configs":[{"group_id":701,"id_list":[41,42]}]}}]}}""");
        using JsonDocument clearedViaTunnelDocument = JsonDocument.Parse("""{"result":{"tunnels":[{"tunnel_id":501,"enabled":false,"via":{}}]}}""");
        using JsonDocument staleReferenceTunnelDocument = JsonDocument.Parse("""{"result":{"tunnels":[{"tunnel_id":501,"via":{"type":"wireguard","configs":[{"group_id":701,"id_list":[99]}]}}]}}""");
        using JsonDocument mixedConfigListDocument = JsonDocument.Parse("""{"result":{"peers":[{"peer_id":41,"name":"London","location":"United Kingdom"},{"peer_id":42,"name":"Amsterdam","location":"Netherlands"},{"peer_id":0,"name":"","location":""}]}}""");
        Require(RouterManager.ParsePiaTunnelConfigSelections(resolvedTunnelDocument.RootElement, groupId, rawCandidates).Single().State == VpnServerConfigResolutionState.Resolved &&
                RouterManager.ParsePiaTunnelConfigSelections(ambiguousTunnelDocument.RootElement, groupId, rawCandidates).Single().State == VpnServerConfigResolutionState.SelectionRequired,
            "router-shaped via.configs resolves one authoritative reference but represents multiple references as SelectionRequired");
        Require(RouterManager.ParsePiaTunnelConfigSelections(clearedViaTunnelDocument.RootElement, groupId, rawCandidates).Single() is { State: VpnServerConfigResolutionState.SelectionRequired, Candidates.Count: 2 },
            "Case A cleared Primary via with two authoritative existing candidates is SelectionRequired rather than unavailable");
        Require(RouterManager.ParsePiaTunnelConfigSelections(clearedViaTunnelDocument.RootElement, groupId, [rawCandidates[0]]).Single() is { State: VpnServerConfigResolutionState.SelectionRequired, Candidates.Count: 1 },
            "Case C one existing candidate without a current tunnel reference still requires explicit selection");
        Require(RouterManager.ParsePiaTunnelConfigSelections(staleReferenceTunnelDocument.RootElement, groupId, rawCandidates).Single() is { State: VpnServerConfigResolutionState.SelectionRequired, CurrentServer: null },
            "Case E stale tunnel reference cannot select an arbitrary existing candidate");
        IReadOnlyList<VpnProviderGeneratedConfigInfo> mixedParsed = RouterManager.ParseGeneratedProviderConfigs(mixedConfigListDocument.RootElement);
        Require(mixedParsed.Count == 2 && RouterManager.ParsePiaTunnelConfigSelections(clearedViaTunnelDocument.RootElement, groupId, mixedParsed).Single() is { State: VpnServerConfigResolutionState.SelectionRequired, Candidates.Count: 2 },
            "Case F malformed config entry is rejected while two valid candidates remain available");

        IReadOnlyList<VpnTunnelInfo> one = VpnService.ApplyPiaConfigResolution([Tunnel()], [Resolved(a, a)]);
        Require(one.Single().ServerConfigResolutionState == VpnServerConfigResolutionState.Resolved && one.Single().CanConnect,
            "M1 one authoritative current config resolves and preserves normal Connect eligibility");
        IReadOnlyList<VpnTunnelInfo> manyWithCurrent = VpnService.ApplyPiaConfigResolution([Tunnel()], [Resolved(a, a, b)]);
        Require(manyWithCurrent.Single().ServerConfigResolutionState == VpnServerConfigResolutionState.Resolved && manyWithCurrent.Single().ServerCandidateCount == 2,
            "M2 multiple candidates with one authoritative current config remain resolved");
        IReadOnlyList<VpnTunnelInfo> required = VpnService.ApplyPiaConfigResolution([Tunnel()], [Required(a, b)]);
        VpnTunnelInfo requiredTunnel = required.Single();
        Require(requiredTunnel.ServerConfigResolutionState == VpnServerConfigResolutionState.SelectionRequired && requiredTunnel.ServerCandidateCount == 2 &&
                requiredTunnel.ConnectionState == "Disconnected" && !requiredTunnel.CanConnect && requiredTunnel.RoutingDeviceIdentities.Count == 1,
            "M3/M5/M6 selection required preserves disconnected VPN and routing while disabling Connect");
        Require(VpnService.ApplyPiaConfigResolution([Tunnel()], [Required(a, b, sameLocationDifferentConfig)]).Single().ServerCandidateCount == 3,
            "M4 three candidates remain distinct");

        var page = new VpnViewModel();
        int makePrimaryCommandInvocations = 0;
        page.SetMakePrimaryAction(() =>
        {
            makePrimaryCommandInvocations++;
            return Task.CompletedTask;
        });
        int refreshExistingInvocations = 0;
        page.SetRefreshExistingServersAction(() =>
        {
            refreshExistingInvocations++;
            return Task.CompletedTask;
        });
        page.Replace(required, [new VpnClientProfileInfo { GroupId = groupId, Name = "PIA", Protocol = "WireGuard", ServerConfigCount = 2 }], VpnProfileInventoryState.Available);
        page.SetPiaProviderManagement(new VpnProviderGroupInfo { GroupId = groupId }, required);
        page.SetPiaConfigResolution(Required(a, b, c));
        Require(page.SupportsPiaServerManagement && page.CanManagePiaProviderServers && page.PiaServerSelectionRequired &&
                page.ExistingPiaConfigCandidates.Count == 3 && page.PiaServerCandidateCount == 3 && page.ShowExistingServerCard &&
                page.ExistingPiaConfigCandidates.All(item => !string.IsNullOrWhiteSpace(item.LocationDisplay)) &&
                page.SelectedExistingPiaConfigCandidate is null && page.CanSelectExistingPiaConfig,
            "M7/M8/M9/M10/AA/AB three real existing candidates drive the visible count, card state, and non-blank labels without auto-selection");
        page.SetPiaConfigResolution(Required(b, a));
        Require(page.SelectedExistingPiaConfigCandidate is null && page.ExistingPiaConfigCandidates.Count == 2,
            "M11 candidate order cannot choose a server implicitly");
        page.SetPiaConfigResolution(Required(a, sameLocationDifferentConfig));
        Require(page.ExistingPiaConfigCandidates.Count == 2 && page.ExistingPiaConfigCandidates.Select(item => item.CatalogueIdentity).Distinct().Count() == 2,
            "M12 same-location configurations remain separate safe candidates");
        Require(!page.CanApplyPiaProviderServer,
            "selection-required state cannot apply or connect before an explicit user choice");
        page.SetPiaConfigResolution(Required(a));
        Require(page.ExistingRouterServers.Count == 1 && page.PiaServerCandidateCount == 1 && page.ShowExistingServerCard &&
                page.PiaProviderServers.Count == 0 && !page.PiaProviderServerCatalogueReady &&
                page.SelectedExistingPiaConfigCandidate is null && page.ExistingRouterServers.All(item => !string.IsNullOrWhiteSpace(item.LocationDisplay)),
            "SingleExistingCandidateVisibleBeforeRefresh: one existing router config is visible, labelled, and unselected before provider refresh");
        page.SetPiaConfigResolution(Required(a, b));
        Require(page.ExistingRouterServers.Count == 2 && page.PiaServerCandidateCount == 2 && page.ShowExistingServerCard &&
                page.PiaProviderServers.Count == 0,
            "ExistingServerCandidatesPopulateBeforeProviderRefresh: two existing router configs are available before provider refresh");
        page.SetPiaConfigResolution(Required(a, b, c));
        Require(page.ExistingRouterServers.Count == 3 && page.PiaServerCandidateCount == 3 && page.ShowExistingServerCard &&
                page.PiaProviderServers.Count == 0 && !page.PiaProviderServerCatalogueReady,
            "ExistingServerCandidatesPopulateBeforeProviderRefresh: three existing router configs populate immediately without executing Refresh Servers");
        page.SetPiaConfigResolution(Required(a, b, c));
        page.SelectedExistingPiaConfigCandidate = page.ExistingPiaConfigCandidates[1];
        Require(page.SelectedExistingPiaConfigCandidate == page.ExistingPiaConfigCandidates[1] && page.MakePrimaryCommand.CanExecute(null) && page.CanApplyPiaProviderServer && !page.CanApplyAndConnectPiaProviderServer &&
                !requiredTunnel.CanConnect,
            "U1-U4 selecting an existing candidate is pending-only: Make Primary becomes executable while Connect and Apply & Connect remain unavailable");
        page.MakePrimaryCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Require(makePrimaryCommandInvocations == 1,
            "MakePrimaryCommand binds the selected existing candidate workflow to its registered UI service action");
        IReadOnlyList<VpnProviderServerInfo> providerCatalogue =
        [
            new VpnProviderServerInfo { GroupId = groupId, CountryName = "P1", CityName = "One", Hostname = "one" },
            new VpnProviderServerInfo { GroupId = groupId, CountryName = "P2", CityName = "Two", Hostname = "two" },
            new VpnProviderServerInfo { GroupId = groupId, CountryName = "P3", CityName = "Three", Hostname = "three" },
            new VpnProviderServerInfo { GroupId = groupId, CountryName = "P4", CityName = "Four", Hostname = "four" }
        ];
        page.BeginPiaProviderServerCatalogueRefresh();
        Require(page.ExistingPiaConfigCandidates.Count == 3 && page.SelectedExistingPiaConfigCandidate is not null,
            "provider refresh invalidates only its own catalogue and cannot clear a pending existing-router choice");
        page.FailPiaProviderServerCatalogueRefresh("Synthetic refresh failure");
        Require(page.ExistingRouterServers.Count == 3 && page.PiaProviderServers.Count == 0 && !page.PiaProviderServerCatalogueReady,
            "provider refresh failure leaves existing-router candidates intact while its own catalogue remains unavailable");
        page.ReplacePiaProviderServers(providerCatalogue);
        Require(page.ExistingPiaConfigCandidates.Count == 3 && page.PiaProviderServers.Count == 4 && page.ShowExistingServerCard &&
                page.ShowProviderServerCatalogueSelector && page.CanSelectPiaProviderServer && page.PiaProviderServers.All(item => !string.IsNullOrWhiteSpace(item.LocationDisplay)),
            "T5-T10/AC/AD successful Refresh projects four provider locations while three existing-router candidates remain visible and non-blank");
        page.SelectedPiaProviderServer = page.PiaProviderServers[2];
        Require(page.SelectedPiaProviderServer == page.PiaProviderServers[2] && page.CanApplyProviderServer && page.CanApplyAndConnectPiaProviderServer &&
                page.ExistingPiaConfigCandidates.Count == 3,
            "T11 provider selection is local, remains separate from existing candidates, and enables only normal provider Apply actions");
        page.SetPiaConfigResolution(Resolved(b, a, b, c));
        Require(page.ShowExistingServerCard && page.ExistingRouterServers.Count == 3 && page.PiaCurrentServerConfigId == 42 &&
                page.PiaCurrentServerDisplay.Length > 0 && !page.CanApplyExistingPiaConfig && page.PiaProviderServers.Count == 4,
            "resolved Primary retains existing-router management A/B/C while preserving the independent provider catalogue");
        page.SelectedExistingPiaConfigCandidate = page.ExistingRouterServers.Single(item => item.ExistingConfigId == 41);
        Require(page.CanApplyExistingPiaConfig && page.MakePrimaryCommand.CanExecute(null),
            "selecting A while B is current enables a later explicit Primary switch without changing B");
        page.RefreshExistingServersCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Require(refreshExistingInvocations == 1 && page.ExistingRouterServers.Count == 3 && page.PiaProviderServers.Count == 4,
            "Refresh Existing is read-only and leaves the provider catalogue untouched");
        VpnTunnelInfo connectedForLifecycle = Tunnel(enabled: true);
        page.Replace([connectedForLifecycle], [new VpnClientProfileInfo { GroupId = groupId, Name = "PIA", Protocol = "WireGuard" }], VpnProfileInventoryState.Available);
        page.SetPiaProviderManagement(new VpnProviderGroupInfo { GroupId = groupId }, [connectedForLifecycle]);
        page.SetPiaConfigResolution(Resolved(b, a, b, c));
        Require(page.ShowExistingServerCard && !page.CanManagePiaProviderServers && !page.MakePrimaryCommand.CanExecute(null),
            "connected lifecycle keeps existing-server inventory readable but prohibits Primary mutation");
        page.Replace([Tunnel()], [new VpnClientProfileInfo { GroupId = groupId, Name = "PIA", Protocol = "WireGuard" }], VpnProfileInventoryState.Available);
        page.SetPiaProviderManagement(new VpnProviderGroupInfo { GroupId = groupId }, [Tunnel()]);
        page.SetPiaConfigResolution(Resolved(b, a, b, c));
        page.SelectedExistingPiaConfigCandidate = page.ExistingRouterServers.Single(item => item.ExistingConfigId == 41);
        Require(page.ShowExistingServerCard && page.CanManagePiaProviderServers && page.RefreshExistingServersCommand.CanExecute(null) &&
                page.MakePrimaryCommand.CanExecute(null),
            "authoritative Disconnect restores existing-server Refresh and explicit Primary switching for A while B remains current");
        page.SetPiaConfigResolution(Required(a));
        Require(page.ExistingPiaConfigCandidates.Count == 1 && page.SelectedExistingPiaConfigCandidate?.ExistingConfigId == 41,
            "U6 refresh retains a local A selection only when A remains an existing candidate");
        page.SetPiaConfigResolution(Required(a, b, sameLocationDifferentConfig));
        Require(page.ExistingPiaConfigCandidates.Count == 3 && page.SelectedExistingPiaConfigCandidate?.ExistingConfigId == 41,
            "U7 three refreshed candidates retain the still-valid local A selection without auto-selecting another candidate");
        page.SetPiaConfigResolution(Required(b, sameLocationDifferentConfig));
        Require(page.ExistingPiaConfigCandidates.Count == 2 && page.SelectedExistingPiaConfigCandidate is null,
            "existing refresh clears a local selection only when that selected config disappeared; it never substitutes another");
        string vpnViewXaml = File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "RouterPilot", "Views", "VpnView.xaml"));
        Require(vpnViewXaml.Contains("x:Name=\"ChooseExistingServerCard\"", StringComparison.Ordinal) &&
                vpnViewXaml.Contains("x:Name=\"ManagePiaServerCard\"", StringComparison.Ordinal) &&
                vpnViewXaml.Contains("x:Name=\"ExistingRouterServerComboBox\"", StringComparison.Ordinal) &&
                vpnViewXaml.Contains("x:Name=\"PiaServerLocationComboBox\"", StringComparison.Ordinal) &&
                vpnViewXaml.Contains("ItemsSource=\"{Binding ExistingRouterServers}\"", StringComparison.Ordinal) &&
                vpnViewXaml.Contains("SelectedItem=\"{Binding SelectedExistingPiaConfigCandidate}\"", StringComparison.Ordinal) &&
                vpnViewXaml.Contains("ItemsSource=\"{Binding PiaProviderServers}\"", StringComparison.Ordinal) &&
                vpnViewXaml.Contains("Content=\"Make Primary\"", StringComparison.Ordinal) &&
                vpnViewXaml.Contains("Command=\"{Binding MakePrimaryCommand}\"", StringComparison.Ordinal) &&
                vpnViewXaml.Contains("Command=\"{Binding RefreshExistingServersCommand}\"", StringComparison.Ordinal) &&
                vpnViewXaml.Contains("Text=\"EXISTING VPN SERVERS\"", StringComparison.Ordinal) && vpnViewXaml.Contains("Text=\"MANAGE PIA SERVER\"", StringComparison.Ordinal),
            "UI1/UI2/AE two physically separate cards and ComboBoxes bind to independent existing-router and provider collections");

        RouterManager.VpnWireGuardAssignmentState beforeAssignment = new(tunnelId, false,
            [new RouterManager.VpnWireGuardConnectAssociation(groupId, 41)], ["020000000001"], "mac", "default", true);
        RouterManager.WireGuardProviderAssignmentRequest selectBRequest = RouterManager.BuildWireGuardProviderAssignmentRequest(beforeAssignment, groupId, 42);
        RouterManager.VpnWireGuardAssignmentState afterAssignment = new(tunnelId, false,
            [new RouterManager.VpnWireGuardConnectAssociation(groupId, 42)], ["020000000001"], "mac", "default", true);
        Require(selectBRequest.TunnelId == tunnelId && selectBRequest.Via.Type == "wireguard" && selectBRequest.Via.Configs.Length == 1 &&
                selectBRequest.Via.Configs[0].GroupId == groupId && selectBRequest.Via.Configs[0].IdList.SequenceEqual([42]) &&
                selectBRequest.From.Type == "mac" && selectBRequest.To.Type == "default" &&
                RouterManager.VerifyWireGuardProviderAssignment(beforeAssignment, afterAssignment, groupId, 42),
            "S2 existing candidate Apply uses the proven Primary assignment shape and requires authoritative selected-config readback");
        Require(!RouterManager.VerifyWireGuardProviderAssignment(beforeAssignment,
                new RouterManager.VpnWireGuardAssignmentState(tunnelId, false, [new RouterManager.VpnWireGuardConnectAssociation(groupId, 41)], ["020000000001"], "mac", "default", true), groupId, 42),
            "S3 ambiguous or unchanged readback cannot claim the selected candidate was applied");

        VpnTunnelInfo connected = VpnService.ApplyPiaConfigResolution([Tunnel(enabled: true)], [Required(a, b)]).Single();
        Require(connected.ConnectionState == "Transitioning" && !connected.CanConnect,
            "connected/transitioning tunnel presentation remains authoritative even when its server identity is ambiguous");
    }

    private static void RunMakePrimaryCommandEndToEndTests()
    {
        const int tunnelId = 880, groupId = 990;
        const string mac = "020000000088";
        VpnProviderServerInfo Candidate(int id, string city) => new()
        {
            GroupId = groupId, CountryName = "Synthetic", CityName = city, Hostname = city.ToLowerInvariant(), ExistingConfigId = id
        };
        VpnProviderServerInfo a = Candidate(41, "A"), b = Candidate(42, "B"), c = Candidate(43, "C");
        IReadOnlyList<VpnProviderGeneratedConfigInfo> All() =>
        [
            new VpnProviderGeneratedConfigInfo { PeerId = 41, Location = "Synthetic", Name = "A" },
            new VpnProviderGeneratedConfigInfo { PeerId = 42, Location = "Synthetic", Name = "B" },
            new VpnProviderGeneratedConfigInfo { PeerId = 43, Location = "Synthetic", Name = "C" }
        ];
        RouterManager.VpnWireGuardAssignmentState ClearedPrimary() => new(tunnelId, false, [], [mac], "mac", "default", true);
        VpnTunnelInfo Tunnel(int serverConfigCount = -1) => new()
        {
            TunnelId = tunnelId, Enabled = false, Protocol = "WireGuard", ProfileGroupIds = [groupId], FromType = "mac", ToType = "default",
            RoutingPolicyState = VpnRoutingPolicyState.Available, InternetRoutingScope = VpnInternetRoutingScope.SelectedDevices, RoutingDeviceIdentities = [mac],
            ServerConfigCount = serverConfigCount
        };
        VpnPiaTunnelConfigSelection Required(params VpnProviderServerInfo[] candidates) => new()
        { TunnelId = tunnelId, GroupId = groupId, State = VpnServerConfigResolutionState.SelectionRequired, Candidates = candidates };
        VpnPiaTunnelConfigSelection Resolved(VpnProviderServerInfo current, params VpnProviderServerInfo[] candidates) => new()
        { TunnelId = tunnelId, GroupId = groupId, State = VpnServerConfigResolutionState.Resolved, Candidates = candidates, CurrentServer = current };
        void Initialise(VpnViewModel page, params VpnProviderServerInfo[] candidates)
        {
            VpnPiaTunnelConfigSelection required = Required(candidates);
            IReadOnlyList<VpnTunnelInfo> projected = VpnService.ApplyPiaConfigResolution([Tunnel(candidates.Length)], [required]);
            page.Replace(projected, [new VpnClientProfileInfo { GroupId = groupId, Name = "PIA", Protocol = "WireGuard" }], VpnProfileInventoryState.Available);
            page.SetPiaProviderManagement(new VpnProviderGroupInfo { GroupId = groupId }, projected);
            page.SetPiaConfigResolution(required);
        }
        void ApplyAuthoritativeResolved(VpnViewModel page, VpnProviderServerInfo current, params VpnProviderServerInfo[] candidates)
        {
            VpnPiaTunnelConfigSelection resolved = Resolved(current, candidates);
            IReadOnlyList<VpnTunnelInfo> projected = VpnService.ApplyPiaConfigResolution([Tunnel(candidates.Length)], [resolved]);
            page.Replace(projected, [new VpnClientProfileInfo { GroupId = groupId, Name = "PIA", Protocol = "WireGuard" }], VpnProfileInventoryState.Available);
            page.SetPiaProviderManagement(new VpnProviderGroupInfo { GroupId = groupId }, projected);
            page.SetPiaConfigResolution(resolved);
        }

        // The pre-mutation document deliberately has a cleared via: this is the live regression shape.
        using JsonDocument clearedVia = JsonDocument.Parse("""
            {"tunnel_id":880,"enabled":false,"via":{},"from":{"type":"mac","mac_list":["02:00:00:00:00:88"]},"to":{"type":"default"}}
            """);
        Require(RouterManager.ParseWireGuardAssignmentState(clearedVia.RootElement) is { References.Count: 0, IsSupportedRouting: true },
            "MakePrimary cleared-via precondition is the safe disconnected mac/default Primary shape");

        VpnTunnelInfo alreadyPrimary = VpnService.ApplyPiaConfigResolution([Tunnel(3)], [Resolved(b, a, b, c)]).Single();
        Require(alreadyPrimary is { Enabled: false, ServerConfigResolutionState: VpnServerConfigResolutionState.Resolved, CanConnect: true, CanToggle: true },
            "an authoritative B Primary is immediately Connect-eligible without provider refresh or a pending dropdown selection");

        var successPage = new VpnViewModel();
        Initialise(successPage, a, b, c);
        var successGateway = new FakeExistingConfigAssignmentGateway(ClearedPrimary(), All(), 42);
        var successService = new VpnService(successGateway, new RouterPilotDevLog());
        VpnProviderConfigGenerationResult? successResult = null;
        successPage.SetMakePrimaryAction(async () =>
        {
            successResult = await successService.ApplyExistingPiaProviderConfigAsync(tunnelId, groupId,
                successPage.SelectedExistingPiaConfigCandidate!, () => true, CancellationToken.None);
            if (successResult.Success)
                ApplyAuthoritativeResolved(successPage, successResult.AuthoritativeServer!, a, b, c);
        });
        Require(successPage.ExistingRouterServers.Count == 3 && successPage.PiaProviderServers.Count == 0 &&
                successPage.SelectedExistingPiaConfigCandidate is null && !successPage.MakePrimaryCommand.CanExecute(null) && !successPage.VpnTunnels.Single().CanToggle,
            "ExistingServerCandidatesPopulateBeforeProviderRefresh: A/B/C populate the existing selector before provider refresh");
        successPage.SelectedExistingPiaConfigCandidate = successPage.ExistingRouterServers.Single(item => item.ExistingConfigId == 42);
        Require(successPage.MakePrimaryCommand.CanExecute(null) && successGateway.SetCalls == 0 && !successPage.VpnTunnels.Single().CanToggle,
            "MakePrimaryCommand selection of B is local, becomes executable without mutation, and does not enable Connect");
        successPage.MakePrimaryCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Require(successResult is { Success: true } && successGateway.Calls.SequenceEqual(["GetTunnel", "GetConfigs", "SetTunnel", "GetTunnel"]) &&
                successGateway.SetCalls == 1 && successGateway.LastRequest is { } request && request.TunnelId == tunnelId &&
                request.From.Type == "mac" && request.From.MacList.SequenceEqual([mac]) && request.To.Type == "default" &&
                request.Via.Type == "wireguard" && request.Via.Configs.Length == 1 && request.Via.Configs[0].GroupId == groupId && request.Via.Configs[0].IdList.SequenceEqual([42]) &&
                successPage.PiaConfigResolutionState == VpnServerConfigResolutionState.Resolved && successPage.PiaCurrentServerDisplay.Contains("B", StringComparison.Ordinal) &&
                successPage.VpnTunnels.Single() is { Enabled: false, CanConnect: true, CanToggle: true },
            "MakePrimaryCommand end-to-end: cleared via -> selected B -> exact one assignment payload -> authoritative B readback -> Resolved(B) -> Connect enabled");

        var mismatchPage = new VpnViewModel();
        Initialise(mismatchPage, a, b, c);
        var mismatchGateway = new FakeExistingConfigAssignmentGateway(ClearedPrimary(), All(), 42, transitionOnCorrectPayload: false);
        var mismatchService = new VpnService(mismatchGateway, new RouterPilotDevLog());
        VpnProviderConfigGenerationResult? mismatchResult = null;
        mismatchPage.SetMakePrimaryAction(async () => mismatchResult = await mismatchService.ApplyExistingPiaProviderConfigAsync(tunnelId, groupId,
            mismatchPage.SelectedExistingPiaConfigCandidate!, () => true, CancellationToken.None));
        mismatchPage.SelectedExistingPiaConfigCandidate = mismatchPage.ExistingRouterServers.Single(item => item.ExistingConfigId == 42);
        mismatchPage.MakePrimaryCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Require(mismatchResult is { Success: false } && mismatchGateway.SetCalls == 1 && mismatchGateway.Calls.SequenceEqual(["GetTunnel", "GetConfigs", "SetTunnel", "GetTunnel"]) &&
                mismatchPage.PiaConfigResolutionState == VpnServerConfigResolutionState.SelectionRequired && !mismatchPage.VpnTunnels.Single().CanToggle,
            "MakePrimaryReadbackMismatchFailsClosed: successful RPC without authoritative B readback remains SelectionRequired and never retries");

        var stalePage = new VpnViewModel();
        Initialise(stalePage, a, b, c);
        var staleGateway = new FakeExistingConfigAssignmentGateway(ClearedPrimary(), [All()[0], All()[2]], 42);
        var staleService = new VpnService(staleGateway, new RouterPilotDevLog());
        VpnProviderConfigGenerationResult? staleResult = null;
        stalePage.SetMakePrimaryAction(async () => staleResult = await staleService.ApplyExistingPiaProviderConfigAsync(tunnelId, groupId,
            stalePage.SelectedExistingPiaConfigCandidate!, () => true, CancellationToken.None));
        stalePage.SelectedExistingPiaConfigCandidate = stalePage.ExistingRouterServers.Single(item => item.ExistingConfigId == 42);
        stalePage.MakePrimaryCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Require(staleResult is { Success: false } && staleGateway.SetCalls == 0 && stalePage.PiaConfigResolutionState == VpnServerConfigResolutionState.SelectionRequired,
            "MakePrimaryStaleCandidateFailsClosed: stale B is never replaced by A or C");

        var singlePage = new VpnViewModel();
        Initialise(singlePage, a);
        var singleGateway = new FakeExistingConfigAssignmentGateway(ClearedPrimary(), [All()[0]], 41);
        var singleService = new VpnService(singleGateway, new RouterPilotDevLog());
        VpnProviderConfigGenerationResult? singleResult = null;
        singlePage.SetMakePrimaryAction(async () =>
        {
            singleResult = await singleService.ApplyExistingPiaProviderConfigAsync(tunnelId, groupId,
                singlePage.SelectedExistingPiaConfigCandidate!, () => true, CancellationToken.None);
            if (singleResult.Success) singlePage.SetPiaConfigResolution(Resolved(singleResult.AuthoritativeServer!, a));
        });
        Require(singlePage.ExistingRouterServers.Count == 1 && singlePage.SelectedExistingPiaConfigCandidate is null,
            "SingleExistingCandidateVisibleBeforeRefresh: explicit one-config selection remains available without auto-selection");
        singlePage.SelectedExistingPiaConfigCandidate = singlePage.ExistingRouterServers.Single();
        singlePage.MakePrimaryCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Require(singleResult is { Success: true } && singleGateway.SetCalls == 1 && singlePage.PiaConfigResolutionState == VpnServerConfigResolutionState.Resolved,
            "MakePrimaryOneExistingConfig: cleared Primary assigns explicit A once and resolves after readback");
    }

    private static void RunPiaApplyClearedPrimaryLifecycleTests()
    {
        const int tunnelId = 881, groupId = 991;
        VpnProviderServerInfo A() => new() { GroupId = groupId, CountryName = "Synthetic", CityName = "A", Hostname = "a", ExistingConfigId = 41 };
        VpnProviderServerInfo B() => new() { GroupId = groupId, CountryName = "Synthetic", CityName = "B", Hostname = "b" };
        VpnTunnelInfo ClearedTunnel() => new()
        {
            TunnelId = tunnelId, Enabled = false, Protocol = "Unknown", FromType = "mac", ToType = "default",
            RoutingPolicyState = VpnRoutingPolicyState.Available, InternetRoutingScope = VpnInternetRoutingScope.SelectedDevices,
            RoutingDeviceIdentities = ["020000000088"], ServerConfigCount = 2
        };
        VpnPiaTunnelConfigSelection Required(params VpnProviderServerInfo[] candidates) => new()
        { TunnelId = tunnelId, GroupId = groupId, State = VpnServerConfigResolutionState.SelectionRequired, Candidates = candidates };
        VpnPiaTunnelConfigSelection Resolved(VpnProviderServerInfo current, params VpnProviderServerInfo[] candidates) => new()
        { TunnelId = tunnelId, GroupId = groupId, State = VpnServerConfigResolutionState.Resolved, Candidates = candidates, CurrentServer = current };
        void Project(VpnViewModel page, VpnPiaTunnelConfigSelection selection)
        {
            VpnTunnelInfo source = selection.State == VpnServerConfigResolutionState.Resolved
                ? new VpnTunnelInfo
                {
                    TunnelId = tunnelId, Enabled = false, Protocol = "WireGuard", ProfileGroupIds = [groupId], FromType = "mac", ToType = "default",
                    RoutingPolicyState = VpnRoutingPolicyState.Available, InternetRoutingScope = VpnInternetRoutingScope.SelectedDevices,
                    RoutingDeviceIdentities = ["020000000088"], ServerConfigCount = selection.Candidates.Count
                }
                : ClearedTunnel();
            IReadOnlyList<VpnTunnelInfo> tunnels = VpnService.ApplyPiaConfigResolution([source], [selection]);
            page.Replace(tunnels, [new VpnClientProfileInfo { GroupId = groupId, Name = "PIA", Protocol = "WireGuard", ServerConfigCount = selection.Candidates.Count }], VpnProfileInventoryState.Available);
            page.SetPiaProviderManagement(new VpnProviderGroupInfo { GroupId = groupId, ProviderName = "PIA" }, tunnels);
            page.SetPiaConfigResolution(selection);
        }

        // PIA identity is group metadata, while Primary resolution is a separate state.
        VpnPiaTunnelConfigSelection clearedSelection = Required(A(), B());
        var rawClearedPage = new VpnViewModel();
        rawClearedPage.Replace([ClearedTunnel()], [new VpnClientProfileInfo { GroupId = groupId, Name = "PIA", Protocol = "WireGuard", ServerConfigCount = 2 }], VpnProfileInventoryState.Available);
        rawClearedPage.SetPiaProviderManagement(new VpnProviderGroupInfo { GroupId = groupId, ProviderName = "PIA" }, rawClearedPage.VpnTunnels, clearedSelection);
        rawClearedPage.SetPiaConfigResolution(clearedSelection);
        Require(rawClearedPage.SupportsPiaServerManagement && rawClearedPage.PiaProviderTunnelId == tunnelId && rawClearedPage.PiaProviderGroupId == groupId,
            "a validated same-snapshot cleared-via selection retains positive PIA capability instead of clearing the operation context");
        var noPrimaryPage = new VpnViewModel();
        Project(noPrimaryPage, Required(A(), B()));
        Require(noPrimaryPage.SupportsPiaServerManagement && noPrimaryPage.ShowExistingServerCard && noPrimaryPage.CanManagePiaProviderServers,
            "PIA capability survives an authoritative disconnected cleared-via/no-Primary state when the PIA group remains positively identified");

        var gateway = new FakeProviderGenerationGateway(tunnelId, groupId, 41, 42);
        VpnProviderConfigGenerationResult result = new VpnService(gateway, new RouterPilotDevLog())
            .GeneratePiaProviderConfigAsync(tunnelId, groupId, B(), () => true, CancellationToken.None).GetAwaiter().GetResult();
        VpnProviderServerInfo resolvedB = new() { GroupId = groupId, CountryName = "Synthetic", CityName = "B", Hostname = "b", ExistingConfigId = 42 };
        var finalPage = new VpnViewModel();
        Project(finalPage, Resolved(resolvedB, A(), resolvedB));
        Require(result is { Success: true, AuthoritativeServer: not null } && gateway.GenerateCalls == 1 && gateway.AssignCalls == 1 && gateway.ClearedViaObserved &&
                gateway.Calls.Count(call => call == "GetTunnel") >= 3 && finalPage.SupportsPiaServerManagement &&
                finalPage.PiaConfigResolutionState == VpnServerConfigResolutionState.Resolved && finalPage.PiaCurrentServerConfigId == 42 &&
                finalPage.VpnTunnels.Single() is { Enabled: false, CanToggle: true },
            "PiaApplyClearedPrimaryLifecycle: generate B clears A via, preserves known PIA context, assigns B exactly once, verifies B, and restores Connect eligibility");

        var failedGateway = new FakeProviderGenerationGateway(tunnelId, groupId, 41, 42, verifyAssignment: false);
        VpnProviderConfigGenerationResult failed = new VpnService(failedGateway, new RouterPilotDevLog())
            .GeneratePiaProviderConfigAsync(tunnelId, groupId, B(), () => true, CancellationToken.None).GetAwaiter().GetResult();
        var recoveryPage = new VpnViewModel();
        Project(recoveryPage, Required(A(), resolvedB));
        Require(!failed.Success && failedGateway.GenerateCalls == 1 && failedGateway.AssignCalls == 1 && failedGateway.ClearedViaObserved &&
                recoveryPage.SupportsPiaServerManagement && recoveryPage.ShowExistingServerCard && recoveryPage.CanManagePiaProviderServers &&
                recoveryPage.PiaConfigResolutionState == VpnServerConfigResolutionState.SelectionRequired && !recoveryPage.VpnTunnels.Single().CanToggle,
            "PiaApplyClearedPrimaryFailure: failed B assignment remains recoverable PIA/SelectionRequired rather than falsely becoming non-PIA");
    }

    private static void RunVpnDeviceAssignmentContractTests()
    {
        RouterManager.VpnWireGuardAssignmentState State(params string[] macs) => new(991, false, [new RouterManager.VpnWireGuardConnectAssociation(700, 41)], macs, "mac", "default", true);
        var gateway = new FakeVpnDeviceAssignmentGateway(State("020000000001"), State("020000000001", "020000000002"));
        var devLog = new RouterPilotDevLog();
        var realService = new VpnService(gateway, devLog);
        VpnDeviceAssignmentResult applied = realService.UpdateSelectedVpnDevicesAsync(991, ["02:00:00:00:00:01", "02:00:00:00:00:02"], ["02:00:00:00:00:01", "02:00:00:00:00:02"], () => true, CancellationToken.None).GetAwaiter().GetResult();
        Require(applied.Success && gateway.Calls.SequenceEqual(["GetTunnel", "SetTunnel", "GetTunnel"]) && gateway.SetCalls == 1,
            "real device-assignment service performs GetTunnel, one SetTunnel, then authoritative readback");
        Require(gateway.LastMacs.SequenceEqual(["020000000001", "020000000002"], StringComparer.OrdinalIgnoreCase) && !devLog.Entries.Any(entry => entry.DisplayText.Contains("020000000001", StringComparison.Ordinal)),
            "real service sends normalized synthetic assignments without logging identities");
        var openOnly = new FakeVpnDeviceAssignmentGateway(State("020000000001"));
        Require(openOnly.SetCalls == 0 && openOnly.Calls.Count == 0, "opening/working-copy construction has no gateway mutation before explicit Apply");
        static VpnTunnelInfo Tunnel(bool enabled = false, string protocol = "WireGuard", string from = "mac", string to = "default", VpnInternetRoutingScope scope = VpnInternetRoutingScope.SelectedDevices, VpnLiveStatusInfo? live = null) => new()
        {
            TunnelId = 991, Enabled = enabled, Protocol = protocol, FromType = from, ToType = to,
            RoutingPolicyState = VpnRoutingPolicyState.Available, InternetRoutingScope = scope, LiveStatus = live
        };
        Require(Tunnel().CanManageRoutingDevices, "disconnected WireGuard selected-device routing is eligible for device management");
        Require(!Tunnel(enabled: true).CanManageRoutingDevices && !Tunnel(live: new VpnLiveStatusInfo { TunnelId = 991, Enabled = true, Status = 2 }).CanManageRoutingDevices,
            "connected or transitioning VPN routing remains read-only");
        Require(!Tunnel(protocol: "OpenVPN").CanManageRoutingDevices && !Tunnel(from: "all").CanManageRoutingDevices &&
                !Tunnel(to: "vpn").CanManageRoutingDevices && !Tunnel(scope: VpnInternetRoutingScope.Unknown).CanManageRoutingDevices,
            "unsupported protocol or routing shape cannot enter the device mutation path");
        string knownA = ClientIdentity.NormalizeHexMac("02:00:00:00:00:01");
        string knownADuplicate = ClientIdentity.NormalizeHexMac("02-00-00-00-00-01");
        string unknown = ClientIdentity.NormalizeHexMac("02:00:00:00:00:FE");
        Require(knownA.Length == 12 && knownA == knownADuplicate && unknown.Length == 12 && ClientIdentity.NormalizeHexMac("not-a-mac").Length != 12,
            "synthetic known, unknown, duplicate, and malformed identities normalize deterministically");
        string service = File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "RouterPilot", "Services", "VpnService.cs"));
        string manager = File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "RouterPilot", "Services", "RouterManager.Vpn.cs"));
        string view = File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "RouterPilot", "Views", "VpnView.xaml.cs"));
        string xaml = File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "RouterPilot", "Views", "VpnView.xaml"));
        string editorProjection = File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "RouterPilot", "Services", "VpnDeviceEditorProjection.cs"));
        Require(xaml.Contains("Manage Devices", StringComparison.Ordinal) && xaml.Contains("MANAGE VPN DEVICES", StringComparison.Ordinal) &&
                editorProjection.Contains("IsUnknownExistingAssignment", StringComparison.Ordinal),
            "generic VPN device editor preserves an explicit non-editable unknown-assignment path");
        Require(service.Contains("gateway.GetTunnelAsync", StringComparison.Ordinal) &&
                service.Contains("gateway.SetTunnelAsync", StringComparison.Ordinal) &&
                service.Contains("before.Enabled", StringComparison.Ordinal) && service.Contains("before.IsSupportedRouting", StringComparison.Ordinal),
            "device assignment obtains a fresh disconnected supported tunnel state before its one routing mutation");
        Require(service.Contains("freshUnknown", StringComparison.Ordinal) && service.Contains("knownEditableIdentities", StringComparison.Ordinal),
            "fresh authoritative unknown assignments are preserved at the service mutation boundary without resurrecting editor state");
        Require(view.Contains("item.CanEdit && item.IsSelected", StringComparison.Ordinal) && view.Contains("knownEditable", StringComparison.Ordinal),
            "working copy changes only known selections while the service preserves fresh unknown assigned identities");
        Require(service.Contains("effective.Count == 0", StringComparison.Ordinal) && manager.Contains("macs.Count == 0", StringComparison.Ordinal),
            "empty selected-device mutation is rejected before dispatch");
        Require(view.Contains("EmptyVpnDeviceAssignmentTitle", StringComparison.Ordinal) && view.Contains("MessageBox.Show(result.Message, EmptyVpnDeviceAssignmentTitle", StringComparison.Ordinal) &&
                service.Contains("IsEmptyEffectiveAssignment = true", StringComparison.Ordinal) && service.Contains("AssignedDevices.ApplyRejected reason=empty-effective-assignment", StringComparison.Ordinal) &&
                service.Contains("Select at least one device to continue", StringComparison.Ordinal) && service.Contains("router's web interface", StringComparison.Ordinal),
            "empty effective assignment uses explicit Apply-time guidance without exposing router identities");
        Require(view.Contains("private void CancelVpnDevices_Click", StringComparison.Ordinal) && view.Contains("_viewModel.VpnDeviceEditorOpen = false", StringComparison.Ordinal) &&
                view.Contains("if (result.IsEmptyEffectiveAssignment)", StringComparison.Ordinal) && view.Contains("return;", StringComparison.Ordinal),
            "zero-device warning keeps the editor open for reselection while Cancel remains an explicit zero-mutation escape");
        int deviceMutationStart = manager.IndexOf("SetSelectedDeviceAssignmentAsync", StringComparison.Ordinal);
        string deviceMutation = deviceMutationStart >= 0 ? manager[deviceMutationStart..] : string.Empty;
        Require(deviceMutation.Contains("new WireGuardAssignmentFrom(\"mac\", macs.ToArray())", StringComparison.Ordinal) &&
                manager.Contains("new WireGuardAssignmentTo(state.ToType)", StringComparison.Ordinal) &&
                manager.Contains("state.References.Select", StringComparison.Ordinal) &&
                !deviceMutation.Contains("enabled = true", StringComparison.Ordinal),
            "device payload preserves authoritative tunnel, via, and destination without enabling the tunnel");
        Require(service.Contains("after.MacList.Select(ClientIdentity.NormalizeHexMac)", StringComparison.Ordinal) &&
                service.Contains("before.References.SequenceEqual(after.References)", StringComparison.Ordinal) &&
                service.Contains("!after.Enabled", StringComparison.Ordinal),
            "device mutation requires authoritative readback of disabled state, preserved via, and normalized membership");
        Require(service.Contains("operationStillCurrent()", StringComparison.Ordinal) && service.Contains("finally { _gate.Release(); }", StringComparison.Ordinal),
            "stale/cancelled operation checks occur before dispatch and no retry loop is present");
        Require(!service.Contains("GeneratePiaProviderConfigAsync(tunnelId", StringComparison.Ordinal) &&
                !service.Contains("SetTunnelEnabledAsync(tunnelId, true", StringComparison.Ordinal),
            "device assignment does not generate provider configuration or invoke Connect");

        string identityA = "020000000001", identityB = "020000000002", unknownU = "0200000000FE";
        RouterManager.VpnWireGuardAssignmentState StateWithUnknown(params string[] macs) => State(macs);
        var removeLastGateway = new FakeVpnDeviceAssignmentGateway(StateWithUnknown(identityA));
        VpnDeviceAssignmentResult removeLast = new VpnService(removeLastGateway, new RouterPilotDevLog())
            .UpdateSelectedVpnDevicesAsync(991, [], [identityA], () => true, CancellationToken.None).GetAwaiter().GetResult();
        Require(removeLast.IsEmptyEffectiveAssignment && !removeLast.Success && removeLastGateway.SetCalls == 0 &&
                removeLastGateway.Calls.SequenceEqual(["GetTunnel"]) && removeLast.Message.Contains("Select at least one device", StringComparison.Ordinal) &&
                removeLast.Message.Contains("router's web interface", StringComparison.Ordinal),
            "RemoveLastDevice: fresh effective-empty assignment is rejected with actionable zero-device guidance and no mutation");

        var startEmptyGateway = new FakeVpnDeviceAssignmentGateway(StateWithUnknown());
        VpnDeviceAssignmentResult startEmpty = new VpnService(startEmptyGateway, new RouterPilotDevLog())
            .UpdateSelectedVpnDevicesAsync(991, [], [identityA], () => true, CancellationToken.None).GetAwaiter().GetResult();
        Require(startEmpty.IsEmptyEffectiveAssignment && startEmptyGateway.SetCalls == 0 && startEmptyGateway.Calls.SequenceEqual(["GetTunnel"]),
            "StartEmptyDeviceAssignment: an already empty effective assignment receives the same safe guidance without mutation");

        var unknownOnlyGateway = new FakeVpnDeviceAssignmentGateway(StateWithUnknown(identityA, unknownU), StateWithUnknown(unknownU));
        VpnDeviceAssignmentResult unknownOnly = new VpnService(unknownOnlyGateway, new RouterPilotDevLog())
            .UpdateSelectedVpnDevicesAsync(991, [], [identityA], () => true, CancellationToken.None).GetAwaiter().GetResult();
        Require(unknownOnly.Success && !unknownOnly.IsEmptyEffectiveAssignment && unknownOnlyGateway.SetCalls == 1 &&
                unknownOnlyGateway.LastMacs.SequenceEqual([unknownU], StringComparer.OrdinalIgnoreCase),
            "UnknownPreservedNotZero: no checked known device is valid when fresh authoritative unknown assignment remains effective");

        var disappearedUnknownGateway = new FakeVpnDeviceAssignmentGateway(StateWithUnknown(identityA));
        VpnDeviceAssignmentResult disappearedUnknown = new VpnService(disappearedUnknownGateway, new RouterPilotDevLog())
            .UpdateSelectedVpnDevicesAsync(991, [], [identityA], () => true, CancellationToken.None).GetAwaiter().GetResult();
        Require(disappearedUnknown.IsEmptyEffectiveAssignment && disappearedUnknownGateway.SetCalls == 0 &&
                disappearedUnknownGateway.Calls.SequenceEqual(["GetTunnel"]),
            "UnknownDisappears: final fresh effective assignment becomes empty and is rejected before set_tunnel");

        var twoToOneGateway = new FakeVpnDeviceAssignmentGateway(StateWithUnknown(identityA, identityB), StateWithUnknown(identityA));
        VpnDeviceAssignmentResult twoToOne = new VpnService(twoToOneGateway, new RouterPilotDevLog())
            .UpdateSelectedVpnDevicesAsync(991, [identityA], [identityA, identityB], () => true, CancellationToken.None).GetAwaiter().GetResult();
        Require(twoToOne.Success && twoToOneGateway.SetCalls == 1 && !twoToOne.IsEmptyEffectiveAssignment,
            "TwoToOne: retaining A remains a valid normal assignment");

        var oneToDifferentGateway = new FakeVpnDeviceAssignmentGateway(StateWithUnknown(identityA), StateWithUnknown(identityB));
        VpnDeviceAssignmentResult oneToDifferent = new VpnService(oneToDifferentGateway, new RouterPilotDevLog())
            .UpdateSelectedVpnDevicesAsync(991, [identityB], [identityA, identityB], () => true, CancellationToken.None).GetAwaiter().GetResult();
        Require(oneToDifferent.Success && oneToDifferentGateway.SetCalls == 1 && oneToDifferentGateway.LastMacs.SequenceEqual([identityB], StringComparer.OrdinalIgnoreCase),
            "RecoveryAfterWarning: selecting B after removing A follows the normal verified assignment path");

        var preserveUnknownGateway = new FakeVpnDeviceAssignmentGateway(
            StateWithUnknown(identityA, unknownU), StateWithUnknown(identityA, identityB, unknownU));
        VpnDeviceAssignmentResult preserveUnknown = new VpnService(preserveUnknownGateway, new RouterPilotDevLog())
            .UpdateSelectedVpnDevicesAsync(991, [identityA, identityB], [identityA, identityB], () => true, CancellationToken.None).GetAwaiter().GetResult();
        Require(preserveUnknown.Success && preserveUnknownGateway.Calls.SequenceEqual(["GetTunnel", "SetTunnel", "GetTunnel"]) &&
                preserveUnknownGateway.SetCalls == 1 && preserveUnknownGateway.LastMacs.OrderBy(value => value).SequenceEqual(new[] { identityA, identityB, unknownU }.OrderBy(value => value)),
            "fresh authoritative unresolved identity is preserved in the single stock-compatible device mutation");

        var staleUnknownGateway = new FakeVpnDeviceAssignmentGateway(
            StateWithUnknown(identityA), StateWithUnknown(identityA, identityB));
        VpnDeviceAssignmentResult staleUnknown = new VpnService(staleUnknownGateway, new RouterPilotDevLog())
            .UpdateSelectedVpnDevicesAsync(991, [identityA, identityB], [identityA, identityB], () => true, CancellationToken.None).GetAwaiter().GetResult();
        Require(staleUnknown.Success && staleUnknownGateway.SetCalls == 1 && !staleUnknownGateway.LastMacs.Contains(unknownU, StringComparer.OrdinalIgnoreCase),
            "an unresolved identity absent from fresh authoritative state is not resurrected from the editor snapshot");

        var unknownProjectionTunnel = new VpnTunnelInfo
        {
            TunnelId = 991, Enabled = false, Protocol = "WireGuard", FromType = "mac", ToType = "default",
            RoutingDeviceIdentities = [identityA, unknownU]
        };
        var knownInventory = new Dictionary<string, ClientInfo>(StringComparer.OrdinalIgnoreCase)
        {
            [identityA] = new ClientInfo { Name = "Known A", AutomaticName = "Known A", MacAddress = "02:00:00:00:00:01" }
        };
        VpnTunnelInfo unknownProjection = VpnService.ApplyRoutingPolicy([unknownProjectionTunnel],
            new VpnRoutingPolicySnapshot { State = VpnRoutingPolicyState.Unavailable }, knownInventory, new PassthroughClientDisplayNameService()).Single();
        Require(unknownProjection.RoutingDevices.Count == 2 && unknownProjection.RoutingDevices[0].DisplayName == "Known A" &&
                unknownProjection.RoutingDevices[1].DisplayName == "Unknown device 1" && !unknownProjection.RoutingDevices.Any(device => device.DisplayName.Contains(unknownU, StringComparison.Ordinal)),
            "authoritative known plus unresolved selected-device assignments project as a friendly row plus safe Unknown device 1");
        VpnTunnelInfo unknownOnlyProjection = VpnService.ApplyRoutingPolicy([
            new VpnTunnelInfo { TunnelId = 992, Enabled = false, Protocol = "WireGuard", FromType = "mac", ToType = "default", RoutingDeviceIdentities = [unknownU] }],
            new VpnRoutingPolicySnapshot { State = VpnRoutingPolicyState.Unavailable }, new Dictionary<string, ClientInfo>(), new PassthroughClientDisplayNameService()).Single();
        Require(unknownOnlyProjection.RoutingDevices.Count == 1 && unknownOnlyProjection.RoutingDevices.Single().DisplayName == "Unknown device 1" &&
                unknownOnlyProjection.InternetRoutingScope == VpnInternetRoutingScope.SelectedDevices,
            "a disconnected unknown-only authoritative selected-device assignment remains visible rather than appearing empty");

        string unknownU2 = "0200000000FD";
        VpnTunnelInfo multipleUnknownProjection = VpnService.ApplyRoutingPolicy([
            new VpnTunnelInfo { TunnelId = 993, Enabled = false, Protocol = "WireGuard", FromType = "mac", ToType = "default", RoutingDeviceIdentities = [identityA, unknownU, "02:00:00:00:00:FE", unknownU2] }],
            new VpnRoutingPolicySnapshot { State = VpnRoutingPolicyState.Unavailable }, knownInventory, new PassthroughClientDisplayNameService()).Single();
        Require(multipleUnknownProjection.RoutingDevices.Count == 3 &&
                multipleUnknownProjection.RoutingDevices.Select(device => device.DisplayName).SequenceEqual(["Known A", "Unknown device 1", "Unknown device 2"]),
            "multiple valid unresolved assignments remain visible with deterministic safe ordinals and normalized duplicates do not create rows");

        var nowKnownInventory = new Dictionary<string, ClientInfo>(knownInventory, StringComparer.OrdinalIgnoreCase)
        {
            [unknownU] = new ClientInfo { Name = "Known U", AutomaticName = "Known U", MacAddress = "02:00:00:00:00:FE" }
        };
        VpnTunnelInfo unknownBecomesKnown = VpnService.ApplyRoutingPolicy([unknownProjectionTunnel],
            new VpnRoutingPolicySnapshot { State = VpnRoutingPolicyState.Unavailable }, nowKnownInventory, new PassthroughClientDisplayNameService()).Single();
        Require(unknownBecomesKnown.RoutingDevices.Select(device => device.DisplayName).SequenceEqual(["Known A", "Known U"]),
            "an inventory refresh upgrades an authoritative unknown assignment to its existing friendly name without a router mutation");
        var bothKnownInventory = new Dictionary<string, ClientInfo>(knownInventory, StringComparer.OrdinalIgnoreCase)
        {
            [identityB] = new ClientInfo { Name = "Known B", AutomaticName = "Known B", MacAddress = "02:00:00:00:00:02" }
        };
        VpnTunnelInfo knownBecomesUnknown = VpnService.ApplyRoutingPolicy([
            new VpnTunnelInfo { TunnelId = 994, Enabled = false, Protocol = "WireGuard", FromType = "mac", ToType = "default", RoutingDeviceIdentities = [identityA, identityB] }],
            new VpnRoutingPolicySnapshot { State = VpnRoutingPolicyState.Unavailable }, knownInventory, new PassthroughClientDisplayNameService()).Single();
        Require(bothKnownInventory.Count == 2 && knownBecomesUnknown.RoutingDevices.Count == 2 &&
                knownBecomesUnknown.RoutingDevices[1].DisplayName == "Unknown device 1",
            "a formerly known but currently unresolved authoritative assignment remains visible as a safe unknown row");

        var newUnknownGateway = new FakeVpnDeviceAssignmentGateway(
            StateWithUnknown(identityA, unknownU), StateWithUnknown(identityA, identityB, unknownU));
        RouterPilotDevLog unknownDevLog = new();
        VpnDeviceAssignmentResult newUnknown = new VpnService(newUnknownGateway, unknownDevLog)
            .UpdateSelectedVpnDevicesAsync(991, [identityA, identityB], [identityA, identityB], () => true, CancellationToken.None).GetAwaiter().GetResult();
        Require(newUnknown.Success && newUnknownGateway.LastMacs.Contains(unknownU, StringComparer.OrdinalIgnoreCase) &&
                !unknownDevLog.Entries.Any(entry => entry.DisplayText.Contains(unknownU, StringComparison.OrdinalIgnoreCase) || entry.DisplayText.Contains("mac_list", StringComparison.OrdinalIgnoreCase)),
            "an unknown added by the router after editor creation is preserved from fresh state without leaking its identity to Devlog");
        Require(manager.Contains("ReadNestedStringArray(tunnel, \"from\", \"mac_list\")", StringComparison.Ordinal) &&
                !xaml.Contains("ClientIdentity", StringComparison.Ordinal) && !xaml.Contains("Identity}", StringComparison.Ordinal),
            "authoritative tunnel MAC identities are parsed for internal correlation only and are not bound into the assigned-device UI");

        string identityC = "020000000003", identityD = "020000000004", identityE = "020000000005";
        var pickerInventory = new ClientInventoryState();
        var inventoryCoordinator = new ClientInventoryCoordinator(pickerInventory, _ => Task.FromResult<IReadOnlyList<ClientInfo>>([
            new ClientInfo { Name = "Phone", AutomaticName = "Phone", MacAddress = "02:00:00:00:00:01", ConnectionType = "Wi-Fi" },
            new ClientInfo { Name = "Laptop", AutomaticName = "Laptop", MacAddress = "02:00:00:00:00:02", ConnectionType = "Ethernet" },
            new ClientInfo { Name = string.Empty, AutomaticName = string.Empty, MacAddress = "02:00:00:00:00:03", ConnectionType = "Wi-Fi" },
            new ClientInfo { Name = "Tablet", AutomaticName = "Tablet", MacAddress = "02:00:00:00:00:04", ConnectionType = "Wi-Fi" },
            new ClientInfo { Name = "NAS", AutomaticName = "NAS", MacAddress = "02:00:00:00:00:05", ConnectionType = "Ethernet" },
            new ClientInfo { Name = "Laptop duplicate", AutomaticName = "Laptop duplicate", MacAddress = "020000000002", ConnectionType = "Ethernet" }
        ]));
        Require(inventoryCoordinator.RefreshAuthoritativeInventoryAsync().GetAwaiter().GetResult(),
            "Manage Devices uses the existing authoritative shared client-inventory reconciler before creating its local editor snapshot");
        pickerInventory.UpdateAuthoritativePresence(new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase)
        {
            [identityA] = true, [identityB] = true, [identityC] = true, [identityD] = false, [identityE] = true
        });
        IReadOnlyList<VpnDeviceEditorItem> picker = VpnDeviceEditorProjection.Build(pickerInventory.Snapshot, pickerInventory.PresenceSnapshot,
            new PassthroughClientDisplayNameService(), [identityA, unknownU]);
        IReadOnlyList<VpnDeviceEditorItem> editable = picker.Where(item => item.CanEdit).ToList();
        Require(editable.Count == 5 && editable.Single(item => item.Identity == identityA).IsSelected &&
                !editable.Single(item => item.Identity == identityB).IsSelected && !editable.Single(item => item.Identity == identityC).IsSelected &&
                !editable.Single(item => item.Identity == identityE).IsSelected,
            "full shared inventory supplies every online candidate while authoritative VPN assignment is only the checked-state overlay");
        Require(editable.Single(item => item.Identity == identityB).StatusDisplay == "Online" && editable.Single(item => item.Identity == identityE).StatusDisplay == "Online" &&
                editable.Single(item => item.Identity == identityD).StatusDisplay == "Offline" && editable.Single(item => item.Identity == identityC).DisplayName == "Unknown device",
            "wired, wireless, reliably-known offline, and unnamed shared-inventory clients remain safe picker candidates");
        Require(picker.Single(item => item.IsUnknownExistingAssignment).DisplayName == "Unknown device 1" &&
                !picker.Any(item => item.DisplayName.Contains(unknownU, StringComparison.OrdinalIgnoreCase)),
            "unresolved authoritative assignment is preserved separately from all available inventory candidates without exposing its identity");
        editable.Single(item => item.Identity == identityC).IsSelected = true;
        Require(editable.Where(item => item.IsSelected).Select(item => item.Identity).OrderBy(value => value).SequenceEqual(new[] { identityA, identityC }.OrderBy(value => value)) &&
                openOnly.SetCalls == 0 && openOnly.Calls.Count == 0,
            "a never-assigned inventory device changes only the local working selection before Apply and no gateway operation occurs");
        pickerInventory.Update(pickerInventory.Snapshot.Values.ToList());
        Require(editable.Single(item => item.Identity == identityC).IsSelected && openOnly.SetCalls == 0 && openOnly.Calls.Count == 0,
            "shared inventory refresh leaves the open editor working copy intact and performs zero VPN mutations");
    }

    private static void RunPiaManualSnapshotPresentationTests()
    {
        string viewSource = File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "RouterPilot", "Views", "VpnView.xaml.cs"));
        string managerSource = File.ReadAllText(Path.Combine(Directory.GetCurrentDirectory(), "RouterPilot", "Services", "RouterManager.Vpn.cs"));
        int handlerStart = viewSource.IndexOf("private async void CapturePiaState_Click", StringComparison.Ordinal);
        int handlerEnd = viewSource.IndexOf("private void DiagnosticsExpander_Expanded", handlerStart, StringComparison.Ordinal);
        string handler = handlerStart >= 0 && handlerEnd > handlerStart ? viewSource[handlerStart..handlerEnd] : string.Empty;
        int snapshotStart = viewSource.IndexOf("private static string BuildPiaManualStateSnapshot", StringComparison.Ordinal);
        int snapshotEnd = viewSource.IndexOf("private static string BuildVpnStateCaptureReport", snapshotStart, StringComparison.Ordinal);
        string formatter = snapshotStart >= 0 && snapshotEnd > snapshotStart ? viewSource[snapshotStart..snapshotEnd] : string.Empty;
        int readStart = managerSource.IndexOf("CapturePiaManualStateAsync", StringComparison.Ordinal);
        int readEnd = managerSource.IndexOf("// One-shot DEBUG diagnostic read", readStart, StringComparison.Ordinal);
        string readPath = readStart >= 0 && readEnd > readStart ? managerSource[readStart..readEnd] : string.Empty;

        Require(formatter.Contains("PIA_MANUAL_STATE_SNAPSHOT", StringComparison.Ordinal) &&
                formatter.Contains("PIA_MANUAL_STATE_SNAPSHOT_END", StringComparison.Ordinal) &&
                formatter.Contains("Provider.Config[", StringComparison.Ordinal) &&
                formatter.Contains("Primary.MacListCount", StringComparison.Ordinal) &&
                !formatter.Contains("Endpoint", StringComparison.Ordinal) && !formatter.Contains("PeerId", StringComparison.Ordinal),
            "manual PIA snapshot formatter emits only the allowlisted structural fields and MAC count");
        Require(formatter.Contains("password", StringComparison.OrdinalIgnoreCase) &&
                formatter.Contains("private", StringComparison.OrdinalIgnoreCase) &&
                formatter.Contains("public", StringComparison.OrdinalIgnoreCase) &&
                formatter.Contains("endpoint", StringComparison.OrdinalIgnoreCase) &&
                formatter.Contains("return \"<unavailable>\"", StringComparison.Ordinal),
            "manual PIA snapshot formatter rejects credentials, keys, endpoints, and raw structured content before presentation");
        Require(handler.IndexOf("BuildPiaManualStateSnapshot", StringComparison.Ordinal) < handler.IndexOf("Clipboard.SetText(report)", StringComparison.Ordinal) &&
                handler.Contains("ShowPiaSnapshotFallback(report)", StringComparison.Ordinal) &&
                !handler.Contains("RefreshAsync", StringComparison.Ordinal),
            "manual PIA snapshot is safely built before clipboard presentation and fallback without refresh");
        Require(readPath.Contains("GetPiaGeneratedConfigsAsync", StringComparison.Ordinal) && readPath.Contains("VpnRpcOperation.GetTunnels", StringComparison.Ordinal) &&
                !readPath.Contains("generate_provider_config", StringComparison.OrdinalIgnoreCase) &&
                !readPath.Contains("get_provider_server_list", StringComparison.OrdinalIgnoreCase) &&
                !readPath.Contains("set_tunnel", StringComparison.OrdinalIgnoreCase),
            "manual PIA snapshot read path contains only get_config_list and get_tunnel, with no mutation RPC");
    }

    private static void RunVpnRoutingPolicyTests()
    {
        const string selectedPolicy = """
            route_policy.@rule[0]=rule
            route_policy.@rule[0].tunnel_id='38'
            route_policy.@rule[0].enabled='0'
            route_policy.@rule[0].via_type='wireguard'
            route_policy.@rule[0].from_mac='aa:bb:cc:dd:ee:ff'
            """;
        VpnRoutingPolicySnapshot selected = RouterManager.ParseVpnRoutingPolicy(selectedPolicy);
        VpnTunnelRoutingPolicy selectedRule = selected.Tunnels.Single();
        Require(selected.State == VpnRoutingPolicyState.Available && selectedRule.TunnelId == 38 && selectedRule.Enabled == false &&
            selectedRule.Scope == VpnInternetRoutingScope.SelectedDevices && selectedRule.DeviceIdentities.Single() == "AABBCCDDEEFF",
            "route_policy selected-device rules retain normalized stable MAC identity even when disabled");

        const string globalPolicy = """
            route_policy.@default[0]=default
            route_policy.@default[0].type='default'
            route_policy.@default[0].tunnel_id='38'
            route_policy.@default[0].enabled='1'
            """;
        VpnRoutingPolicySnapshot global = RouterManager.ParseVpnRoutingPolicy(globalPolicy);
        Require(global.Tunnels.Single().Scope == VpnInternetRoutingScope.DefaultInternet,
            "only an enabled default rule for the same tunnel is classified as a default Internet route");
        Require(VpnInternetRoutePresentation.UsesDefaultVpnRoute(new VpnSummaryState { State = "Connected", InternetRoutingScope = VpnInternetRoutingScope.DefaultInternet }) &&
            !VpnInternetRoutePresentation.UsesDefaultVpnRoute(new VpnSummaryState { State = "Connected", InternetRoutingScope = VpnInternetRoutingScope.SelectedDevices }) &&
            !VpnInternetRoutePresentation.UsesDefaultVpnRoute(new VpnSummaryState { State = "Connected", InternetRoutingScope = VpnInternetRoutingScope.Unknown }),
            "Overview route presentation only calls a connected VPN global when the shared policy proves a default route");

        const string emptySelectedPolicy = """
            route_policy.@rule[0]=rule
            route_policy.@rule[0].tunnel_id='38'
            route_policy.@rule[0].via_type='wireguard'
            route_policy.@rule[0].from_mac=''
            """;
        Require(RouterManager.ParseVpnRoutingPolicy(emptySelectedPolicy).Tunnels.Single().Scope == VpnInternetRoutingScope.SelectedDevices &&
            RouterManager.ParseVpnRoutingPolicy(emptySelectedPolicy).Tunnels.Single().DeviceIdentities.Count == 0,
            "an authoritative empty selected-device rule is not represented as unavailable");
        Require(RouterManager.ParseVpnRoutingPolicy(string.Empty).State == VpnRoutingPolicyState.Unavailable,
            "missing optional routing policy is unavailable rather than an empty assignment");

        var tunnel = new VpnTunnelInfo { TunnelId = 38, Name = "Primary", Enabled = false };
        var clients = new Dictionary<string, ClientInfo>(StringComparer.OrdinalIgnoreCase)
        {
            ["AABBCCDDEEFF"] = new ClientInfo { Name = "PS5", AutomaticName = "PS5", MacAddress = "aa:bb:cc:dd:ee:ff" }
        };
        VpnTunnelInfo projected = VpnService.ApplyRoutingPolicy([tunnel], selected, clients, new PassthroughClientDisplayNameService()).Single();
        Require(projected.InternetRoutingScope == VpnInternetRoutingScope.SelectedDevices && projected.RoutingDevices.Single().DisplayName == "PS5" &&
            projected.RoutingDevices.Single().IsResolved && projected.RoutingDeviceIdentities.Single() == "AABBCCDDEEFF",
            "selected device resolves through existing client naming while preserving MAC identity separately");
        VpnTunnelInfo unknown = VpnService.ApplyRoutingPolicy([tunnel], selected, new Dictionary<string, ClientInfo>(), new PassthroughClientDisplayNameService()).Single();
        Require(unknown.RoutingDevices.Single().DisplayName == "Unknown device 1" && !unknown.RoutingDevices.Single().IsResolved,
            "unresolved selected device remains visible without exposing its raw identifier");

        const string persistentClientNames = """
            gl-client.@client[0]=client
            gl-client.@client[0].mac='aa:bb:cc:dd:ee:ff'
            gl-client.@client[0].alias='PS5'
            gl-client.@client[1]=client
            gl-client.@client[1].mac='11-22-33-44-55-66'
            gl-client.@client[1].alias='Living Room TV'
            """;
        IReadOnlyDictionary<string, string> storedNames = RouterManager.ParsePersistentClientNames(persistentClientNames);
        Require(storedNames.Count == 2 && storedNames["AABBCCDDEEFF"] == "PS5" && storedNames["112233445566"] == "Living Room TV",
            "persistent GL.iNet client names are normalized by MAC from the aggregate gl-client configuration");
        VpnTunnelInfo offlineNamed = VpnService.ApplyRoutingPolicy([tunnel], selected, new Dictionary<string, ClientInfo>(),
            new PassthroughClientDisplayNameService(), storedNames).Single();
        Require(offlineNamed.RoutingDevices.Single().DisplayName == "PS5" && offlineNamed.RoutingDevices.Single().IsResolved,
            "an assigned offline device retains its authoritative persistent GL.iNet name");

        const string presencePayload = """
            { "clients": [
                { "mac": "aa:bb:cc:dd:ee:ff", "iface": "br-lan", "online": false },
                { "mac": "11:22:33:44:55:66", "iface": "br-lan", "online": true }
            ] }
            """;
        GlClientPresenceSnapshot presence = RouterManager.ParseGlClientPresenceSnapshot(presencePayload);
        Require(presence.IsAvailable && !presence.Presence["AABBCCDDEEFF"] && presence.Presence["112233445566"],
            "aggregate GL.iNet client inventory preserves explicit offline and online presence independently of assignment");
        VpnTunnelInfo offlineWithPresence = VpnService.ApplyRoutingPolicy([tunnel], selected,
            new Dictionary<string, ClientInfo>(), new PassthroughClientDisplayNameService(), storedNames, presence.Presence).Single();
        Require(offlineWithPresence.RoutingDevices.Single().DisplayName == "PS5" &&
                offlineWithPresence.RoutingDevices.Single().Presence == VpnRoutingDevicePresence.Offline,
            "an offline assigned device keeps its persistent name and authoritative offline state");

        var onlineAssignment = new VpnRoutingDeviceAssignment
        {
            ClientIdentity = "112233445566", DisplayName = "Living Room TV", IsResolved = true,
            Presence = VpnRoutingDevicePresence.Online
        };
        var offlineAssignment = new VpnRoutingDeviceAssignment
        {
            ClientIdentity = "AABBCCDDEEFF", DisplayName = "PS5", IsResolved = true,
            Presence = VpnRoutingDevicePresence.Offline
        };
        var unknownAssignment = new VpnRoutingDeviceAssignment
        {
            ClientIdentity = "001122334455", DisplayName = "Unknown device 1",
            Presence = VpnRoutingDevicePresence.Unknown
        };
        Require(VpnRoutingDeviceAssignment.WithTunnelConnection(onlineAssignment, false).Status == VpnRoutingDeviceStatus.DeviceOnline &&
                VpnRoutingDeviceAssignment.WithTunnelConnection(onlineAssignment, true).Status == VpnRoutingDeviceStatus.UsingVpn &&
                VpnRoutingDeviceAssignment.WithTunnelConnection(offlineAssignment, true).Status == VpnRoutingDeviceStatus.Offline &&
                VpnRoutingDeviceAssignment.WithTunnelConnection(unknownAssignment, true).Status == VpnRoutingDeviceStatus.Unknown,
            "assigned-device status distinguishes tunnel connection from LAN presence without inferring traffic");
        Require(offlineWithPresence.RoutingDevices.Single().StatusDisplay == "Offline" &&
                VpnRoutingDeviceAssignment.WithTunnelConnection(onlineAssignment, false).StatusDisplay == "Device online" &&
                VpnRoutingDeviceAssignment.WithTunnelConnection(onlineAssignment, true).StatusDisplay == "Using VPN",
            "assigned-device presentation uses Offline, Device online, and Using VPN only in their authoritative states");
        Require(offlineWithPresence.RoutingDevicesHeading == "Devices assigned to VPN",
            "assigned-device heading does not imply VPN use while the tunnel is disconnected");
        var assignedDevicePresentation = new VpnViewModel();
        assignedDevicePresentation.Replace([new VpnTunnelInfo
        {
            TunnelId = 38, Name = "Primary", Enabled = true,
            RoutingDevices = [VpnRoutingDeviceAssignment.WithTunnelConnection(onlineAssignment, false)]
        }], []);
        assignedDevicePresentation.ApplyLiveStatuses([new VpnLiveStatusInfo { TunnelId = 38, Enabled = true, Status = 0 }], true);
        Require(assignedDevicePresentation.VpnTunnels.Single().RoutingDevices.Single().Status == VpnRoutingDeviceStatus.DeviceOnline,
            "a transitioning tunnel leaves an online assigned device as Device online");
        assignedDevicePresentation.ApplyLiveStatuses([new VpnLiveStatusInfo { TunnelId = 38, Enabled = true, Status = 1 }], true);
        Require(assignedDevicePresentation.VpnTunnels.Single().RoutingDevices.Single().Status == VpnRoutingDeviceStatus.UsingVpn,
            "an authoritative connected tunnel changes an online assigned device to Using VPN");

        Require(!projected.Enabled && projected.InternetRoutingScope == VpnInternetRoutingScope.SelectedDevices,
            "configured selected-device policy is retained while its tunnel is disconnected");

        var connectionPresentation = new VpnViewModel();
        connectionPresentation.Replace([new VpnTunnelInfo { TunnelId = 38, Name = "Primary", Enabled = true }], []);
        connectionPresentation.ApplyLiveStatuses([new VpnLiveStatusInfo { TunnelId = 38, Enabled = true, Status = 1 }], vpnInventoryAuthoritative: true);
        connectionPresentation.ApplyRoutingPolicy(VpnService.ApplyRoutingPolicy(
            connectionPresentation.VpnTunnels.ToList(),
            new VpnRoutingPolicySnapshot { State = VpnRoutingPolicyState.Unavailable },
            new Dictionary<string, ClientInfo>(), new PassthroughClientDisplayNameService()));
        connectionPresentation.ApplyLiveStatuses([new VpnLiveStatusInfo { TunnelId = 38, Enabled = true, Status = 1 }], vpnInventoryAuthoritative: true);
        Require(connectionPresentation.VpnTunnels.Single().ConnectionState == "Connected" &&
            connectionPresentation.VpnTunnels.Single().RoutingScopeDisplay == "Unavailable",
            "unavailable routing enrichment never replaces an authoritative Connected tunnel state");

        const string multiplePolicy = """
            route_policy.@rule[0].tunnel_id='38'
            route_policy.@rule[0].via_type='wireguard'
            route_policy.@rule[0].from_mac='aa:bb:cc:dd:ee:ff 11-22-33-44-55-66'
            route_policy.@rule[1].tunnel_id='38'
            route_policy.@rule[1].via_type='wireguard'
            route_policy.@rule[1].from_mac='aa:bb:cc:dd:ee:ff'
            """;
        VpnTunnelRoutingPolicy multiple = RouterManager.ParseVpnRoutingPolicy(multiplePolicy).Tunnels.Single();
        Require(multiple.Scope == VpnInternetRoutingScope.SelectedDevices && multiple.DeviceIdentities.Count == 2,
            "multiple selected-device rules are combined by stable identity without duplicate friendly-name matching");
        VpnTunnelInfo twoNamed = VpnService.ApplyRoutingPolicy([tunnel], RouterManager.ParseVpnRoutingPolicy(multiplePolicy),
            new Dictionary<string, ClientInfo>(), new PassthroughClientDisplayNameService(), storedNames, presence.Presence).Single();
        Require(twoNamed.RoutingDevices.Select(device => device.DisplayName).OrderBy(name => name).SequenceEqual(["Living Room TV", "PS5"]),
            "two assigned devices resolve independently by stable MAC without changing assignment count");
        Require(twoNamed.RoutingDevices.Single(device => device.DisplayName == "PS5").Presence == VpnRoutingDevicePresence.Offline &&
                twoNamed.RoutingDevices.Single(device => device.DisplayName == "Living Room TV").Presence == VpnRoutingDevicePresence.Online,
            "mixed online and offline assigned devices retain independent presence state");
        VpnTunnelInfo unknownPresence = VpnService.ApplyRoutingPolicy([tunnel], selected,
            new Dictionary<string, ClientInfo>(), new PassthroughClientDisplayNameService(), storedNames).Single();
        Require(unknownPresence.RoutingDevices.Single().Presence == VpnRoutingDevicePresence.Unknown,
            "missing authoritative presence remains unknown rather than being inferred as offline");

        const string unprovenBypassShape = """
            route_policy.@rule[0].tunnel_id='38'
            route_policy.@rule[0].via_type='wan'
            route_policy.@rule[0].from_mac='aa:bb:cc:dd:ee:ff'
            """;
        Require(RouterManager.ParseVpnRoutingPolicy(unprovenBypassShape).Tunnels.Count == 0,
            "a MAC policy without a proven VPN inclusion via remains unknown rather than being mislabelled as selected-device VPN routing");
    }

    private static async Task RunRuntimeValidationAsync(string targetField)
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(30));
        Console.CancelKeyPress += (_, eventArgs) => { eventArgs.Cancel = true; timeout.Cancel(); };

        try
        {
            var settings = new SettingsService();
            var profiles = new RouterProfileService(settings);
            var active = new ActiveRouterContext(profiles);
            RouterProfile profile = active.CurrentProfile;
            long generation = active.Version;
            await using var provider = new RouterManagerProvider(
                settings,
                active,
                new SshHostKeyTrustService(settings),
                new RouterCertificateTrustService(settings),
                new AdGuardTransportSecurityService(),
                new SshConnectionFactory());
            RouterManager manager = await provider.GetRouterManagerAsync(timeout.Token);
            RouterInfo identity = await manager.GetRouterInfoAsync();
            if (!identity.Model.Contains("GL-MT6000", StringComparison.OrdinalIgnoreCase) &&
                !identity.Model.Contains("Flint 2", StringComparison.OrdinalIgnoreCase))
            {
                Console.WriteLine($"Router identity rejected: {Sanitize(identity.Model)}");
                return;
            }

            var transport = new RouterTransport(manager);
            using (JsonDocument rawConfig = await transport.ReadRawAsync(timeout.Token))
            {
                Console.WriteLine("GET_CONFIG: PASS");
                PrintSanitizedShape(rawConfig.RootElement, "root", 0);
            }
            JsonObject original = await transport.ReadSettingsAsync(timeout.Token);
            if (targetField is not ("enabled" or "lan_enabled" or "wan_enabled"))
            {
                Console.WriteLine("ABORT: field must be enabled, lan_enabled or wan_enabled.");
                return;
            }
            if (!MutationCoordinator.TryReadBoolean(original, targetField, out bool originalValue, out _))
            {
                Console.WriteLine("WRITE CONTRACT NOT PROVEN");
                return;
            }

            Console.WriteLine("ROUTERPILOT VPN MUTATION VALIDATION");
            Console.WriteLine($"Router: {Sanitize(identity.Model)}");
            Console.WriteLine($"Profile: {Sanitize(profile.DisplayName)}");
            Console.WriteLine($"Target field: {targetField}");
            Console.WriteLine($"Current value: {(originalValue ? 1 : 0)}");
            Console.WriteLine($"Temporary value: {(originalValue ? 0 : 1)}");
            Console.WriteLine("The harness will restore the original value immediately after verification.");
            Console.Write("Type VALIDATE to continue: ");
            if (!string.Equals(Console.ReadLine(), "VALIDATE", StringComparison.Ordinal))
            {
                Console.WriteLine("ABORT");
                return;
            }

            if (active.Version != generation || active.CurrentProfileId != profile.Id)
            {
                Console.WriteLine("ABORT: active router/profile generation changed.");
                return;
            }

            ValidationResult result = await new MutationCoordinator(transport, () => active.Version, Console.WriteLine)
                .ValidateFieldAsync(targetField, timeout.Token);
            Console.WriteLine($"Router: {Sanitize(identity.Model)}");
            Console.WriteLine("Method: tailscale.set_config");
            Console.WriteLine($"Field: {targetField}");
            Console.WriteLine($"Original: {(originalValue ? 1 : 0)}");
            Console.WriteLine($"Temporary: {(originalValue ? 0 : 1)}");
            Console.WriteLine($"Write: {(result.WriteSucceeded ? "PASS" : "FAIL")}");
            Console.WriteLine($"Read-back: {(result.ReadBackSucceeded ? "PASS" : "FAIL")}");
            if (result.RpcErrorCode is not null)
            {
                Console.WriteLine($"RPC error code: {result.RpcErrorCode}");
                Console.WriteLine($"RPC error message: {result.RpcErrorMessage}");
                Console.WriteLine($"RPC error data shape: {result.RpcErrorDataShape}");
                Console.WriteLine("Mutation confirmed applied: NO");
            }
            Console.WriteLine($"Restoration required: {(result.RestorationRequired ? "YES" : "NO")}");
            Console.WriteLine("Backend/UCI consistency: NOT RUN");
            Console.WriteLine($"Restore: {(result.RestorationRequired ? (result.RestoreSucceeded ? "PASS" : "FAIL") : "NOT REQUIRED")}");
            Console.WriteLine($"Final read-back: {(result.FinalReadBackSucceeded ? "PASS" : "FAIL")}");
            Console.WriteLine($"ROUTER RESTORED: {(result.FinalReadBackSucceeded ? "YES" : "NO")}");
            if (result.RestorationFailed)
            {
                Console.WriteLine("RESTORATION FAILED");
                Console.WriteLine($"Field: {targetField}");
                Console.WriteLine($"Expected original: {(originalValue ? 1 : 0)}");
                Console.WriteLine("Current read-back: UNKNOWN");
            }
            Console.WriteLine($"WRITE CONTRACT: {(result.WriteSucceeded && result.ReadBackSucceeded && result.RestoreSucceeded && result.FinalReadBackSucceeded ? "PROVEN" : "UNPROVEN")}");
            if (!string.IsNullOrWhiteSpace(result.Error)) Console.WriteLine($"Result: {Sanitize(result.Error)}");
        }
        catch (OperationCanceledException)
        {
            Console.WriteLine("ABORT: cancelled or timed out; no unbounded retry was attempted.");
        }
        catch (Exception exception)
        {
            Console.WriteLine($"Runtime validation unavailable: {Sanitize(exception.Message)}");
        }
    }

    private static string Sanitize(string value) => value.Replace('\r', ' ').Replace('\n', ' ').Trim();

    private static void PrintSanitizedShape(JsonElement value, string path, int depth)
    {
        if (depth > 5)
        {
            Console.WriteLine($"{path}: {value.ValueKind} <redacted>");
            return;
        }

        if (value.ValueKind == JsonValueKind.Object)
        {
            Console.WriteLine($"{path}: object");
            foreach (JsonProperty property in value.EnumerateObject())
            {
                string childPath = path + "." + property.Name;
                if (property.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
                    PrintSanitizedShape(property.Value, childPath, depth + 1);
                else if (property.Name is "enabled" or "lan_enabled" or "wan_enabled" or "run_exit_node" or "masq")
                    Console.WriteLine($"{childPath}: {property.Value.ValueKind} {property.Value.GetRawText()}");
                else
                    Console.WriteLine($"{childPath}: {property.Value.ValueKind} <redacted>");
            }
        }
        else if (value.ValueKind == JsonValueKind.Array)
        {
            Console.WriteLine($"{path}: array");
            Console.WriteLine($"{path}.length: {value.GetArrayLength()}");
        }
        else
        {
            Console.WriteLine($"{path}: {value.ValueKind} <redacted>");
        }
    }

    private sealed class FakeTailscaleStatusService(params TailscaleStatus[] statuses) : ITailscaleStatusService
    {
        private readonly Queue<TailscaleStatus> _statuses = new(statuses);
        public int ReadCount { get; private set; }
        public Task<TailscaleStatus> GetStatusAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ReadCount++;
            return Task.FromResult(_statuses.Count > 1 ? _statuses.Dequeue() : _statuses.Peek());
        }
    }

    private sealed class TailscaleReleaseHandler(string communityVersion, string? officialVersion = "v1.104.7") : HttpMessageHandler
    {
        public int RequestCount { get; private set; }
        public bool OfficialRequestHasRouterPilotUserAgent { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RequestCount++;
            if (request.RequestUri?.Host.Equals("api.github.com", StringComparison.OrdinalIgnoreCase) == true)
                OfficialRequestHasRouterPilotUserAgent = request.Headers.UserAgent.Any(value => value.Product?.Name == "RouterPilot");
            string body = request.RequestUri?.AbsolutePath.EndsWith("/version.txt", StringComparison.Ordinal) == true
                ? communityVersion
                : officialVersion is null ? "[]" : $"[{{\"tag_name\":\"{officialVersion}\",\"draft\":false,\"prerelease\":false}}]";
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(body) });
        }
    }

    private static TailscaleStatus TailscaleStatusFor(
        string cli,
        string? installedDaemon = null,
        string? runningDaemon = null,
        TailscaleState serviceState = TailscaleState.Connected) =>
        new(serviceState, serviceState == TailscaleState.Stopped ? "Stopped" : "Connected", cli, "router", "router.example", [], [])
        { InstalledDaemonBinaryVersion = installedDaemon ?? cli, RunningDaemonVersion = serviceState == TailscaleState.Stopped ? runningDaemon ?? string.Empty : runningDaemon ?? cli };

    private static async Task RunTailscaleUpdateLifecycleTestsAsync()
    {
        using (JsonDocument officialResponse = JsonDocument.Parse("[{\"tag_name\":\"v1.106.4\",\"draft\":false,\"prerelease\":false},{\"tag_name\":\"v1.107.0-rc1\",\"draft\":false,\"prerelease\":true}]"))
            Require(TailscaleMaintenanceService.SelectLatestStableVersion(officialResponse.RootElement) == "v1.106.4",
                "official release parser selects the latest valid stable tag and ignores prereleases");

        TailscaleReleaseHandler officialReleaseHandler = new("1.102.3-tiny.by.admon.1389");
        using (HttpClient client = new(officialReleaseHandler))
        {
            TailscaleMaintenanceService service = new(new FakeTailscaleStatusService(
                TailscaleStatusFor("1.102.3-tiny.by.admon.1389", "1.102.3-tiny.by.admon.1389", null, TailscaleState.Stopped)), client);
            await service.CheckAsync();
            Require(service.Current.CommunityUpdaterVersion == "v1.102.3-tiny.by.admon.1389" && service.Current.LatestStableVersion == "v1.104.7",
                "official and community updater versions remain distinct with community build suffix preserved");
            Require(officialReleaseHandler.OfficialRequestHasRouterPilotUserAgent,
                "official GitHub request carries its own User-Agent even when using an injected client");
            Require(service.Current.UpdateStatus == TailscaleUpdateStatus.CommunityUpdaterBehindOfficial &&
                !TailscaleMaintenanceService.CanLaunchUpdater(service.Current.UpdateStatus, true, false),
                "official release newer than Admon target does not offer a repeatedly unavailable update");
        }

        using (HttpClient client = new(new TailscaleReleaseHandler("1.106.3-tiny.by.admon.1478", officialVersion: null)))
        {
            TailscaleMaintenanceService service = new(new FakeTailscaleStatusService(
                TailscaleStatusFor("1.106.3-tiny.by.admon.1478", serviceState: TailscaleState.Stopped)), client);
            await service.CheckAsync();
            Require(service.Current.UpdateStatus == TailscaleUpdateStatus.UpToDate &&
                service.Current.InstalledVersion == "1.106.3-tiny.by.admon.1478" &&
                service.Current.RunningDaemonVersion is null && service.Current.LatestStableVersion is null &&
                !TailscaleMaintenanceService.CanLaunchUpdater(service.Current.UpdateStatus, true, false),
                "matching installed Admon CLI remains up to date with stopped service and official feed unavailable");
        }

        using (HttpClient client = new(new TailscaleReleaseHandler("v1.106.3-tiny.by.admon.1400")))
        {
            TailscaleMaintenanceService service = new(new FakeTailscaleStatusService(
                TailscaleStatusFor("v1.102.3-tiny.by.admon.1389")), client);
            await service.CheckAsync();
            Require(service.Current.UpdateStatus == TailscaleUpdateStatus.UpdateAvailable &&
                TailscaleMaintenanceService.CanLaunchUpdater(service.Current.UpdateStatus, true, false),
                "newer community updater target is actionable when CLI and running daemon versions match");
        }

        using (HttpClient client = new(new TailscaleReleaseHandler("1.102.3-tiny.by.admon.1389", "v1.102.3")))
        {
            FakeTailscaleStatusService status = new(
                TailscaleStatusFor("1.100.1"),
                TailscaleStatusFor("1.102.3-tiny.by.admon.1389"));
            TailscaleMaintenanceService service = new(status, client);
            await service.CheckAsync();
            Require(service.Current.UpdateStatus == TailscaleUpdateStatus.UpdateAvailable, "initial check uses current router version snapshot");
            await service.CheckAfterUpdaterAsync(commandReportedSuccess: true);
            Require(status.ReadCount == 2 && service.Current.InstalledVersion == "1.102.3-tiny.by.admon.1389" &&
                service.Current.RunningDaemonVersion == "1.102.3-tiny.by.admon.1389" && service.Current.UpdateStatus == TailscaleUpdateStatus.UpToDate,
                "updater completion refreshes CLI and running daemon versions before reporting current state");
        }

        using (HttpClient client = new(new TailscaleReleaseHandler("1.102.3-tiny.by.admon.1389")))
        {
            TailscaleMaintenanceService service = new(new FakeTailscaleStatusService(
                TailscaleStatusFor("1.100.1")), client);
            await service.CheckAsync();
            Require(service.Current.UpdateStatus == TailscaleUpdateStatus.UpdateAvailable,
                "failed-update fixture begins with a verified community updater target");
            await service.CheckAfterUpdaterAsync(commandReportedSuccess: false);
            Require(service.Current.UpdateStatus == TailscaleUpdateStatus.InstallationFailed &&
                !TailscaleMaintenanceService.CanLaunchUpdater(service.Current.UpdateStatus, true, false),
                "failed updater with unchanged installed version warns and suppresses another automatic offer");
            await service.CheckAsync();
            Require(service.Current.UpdateStatus == TailscaleUpdateStatus.InstallationFailed,
                "unchanged failed updater target remains suppressed after refresh");
        }

        using (HttpClient client = new(new TailscaleReleaseHandler("1.102.3", officialVersion: null)))
        {
            TailscaleMaintenanceService service = new(new FakeTailscaleStatusService(
                TailscaleStatusFor("1.102.3", "1.100.1", "1.100.1")), client);
            await service.CheckAsync();
            Require(service.Current.UpdateStatus == TailscaleUpdateStatus.UpToDate &&
                service.Current.VersionIntegrityWarning is not null,
                "CLI update comparison remains independent while mismatched daemon binaries receive a separate warning");
        }

        Require(TailscaleMaintenanceService.ParseCommunityVersion("v1.102.3-tiny.by.admon.1389") == "v1.102.3-tiny.by.admon.1389" &&
            TailscaleMaintenanceService.ParseCommunityVersion("v1.102.3-rc1") is null,
            "Admon build suffix is accepted while prerelease is rejected as a stable target");
        Require(TailscaleMaintenanceService.CompareUpdaterVersions("1.106.3-tiny.by.admon.1478", "v1.106.3-tiny.by.admon.1478", out int equalBuild) && equalBuild == 0,
            "optional leading v is normalized without losing an identical Admon build identifier");
        Require(TailscaleMaintenanceService.CompareUpdaterVersions("1.106.3-tiny.by.admon.1477", "v1.106.3-tiny.by.admon.1478", out int newerAdmonBuild) && newerAdmonBuild < 0,
            "a newer Admon build identifier is detected even when the upstream version is unchanged");
        TailscaleUpdateStatus newerBuildAvailable = TailscaleMaintenanceService.ResolveUpdateStatus(
            "1.106.3-tiny.by.admon.1477", "v1.106.3", "v1.106.3-tiny.by.admon.1478", TailscaleState.Stopped,
            updaterWasRun: false, commandReportedSuccess: null, failedUpdaterTarget: null, out _);
        Require(newerBuildAvailable == TailscaleUpdateStatus.UpdateAvailable,
            "newer Admon build is updateable while the Tailscale service is stopped");
        Require(TailscaleMaintenanceService.GetVersionIntegrityWarning(
                "1.106.3-tiny.by.admon.1478", "1.106.3-tiny.by.admon.1477", null, TailscaleState.Stopped) is not null,
            "stopped service still permits independent installed daemon-binary mismatch detection");
        TailscaleUpdateStatus unknownVersion = TailscaleMaintenanceService.ResolveUpdateStatus(
            "version unknown", null, "1.106.3-tiny.by.admon.1478", TailscaleState.Stopped,
            updaterWasRun: false, commandReportedSuccess: null, failedUpdaterTarget: null, out _);
        Require(unknownVersion == TailscaleUpdateStatus.Unavailable,
            "genuinely unknown CLI version remains unavailable rather than being presented as current");

        TailscaleUpdateStatus officialCurrent = TailscaleMaintenanceService.ResolveUpdateStatus(
            "v1.104.7", "v1.104.7", "1.102.3", TailscaleState.Connected,
            updaterWasRun: false, commandReportedSuccess: null, failedUpdaterTarget: null, out _);
        Require(officialCurrent == TailscaleUpdateStatus.UpToDate,
            "an already installed verified official version is not flagged because Admon's channel is older");

        TailscaleUpdateStatus unverified = TailscaleMaintenanceService.ResolveUpdateStatus(
            null, "1.104.7", "1.102.3", TailscaleState.Stopped,
            updaterWasRun: true, commandReportedSuccess: true, failedUpdaterTarget: null, out _);
        Require(unverified == TailscaleUpdateStatus.InstallationUnverified,
            "unknown installed CLI version after updater completion does not claim success");
    }

    private static void Require(bool condition, string message)
    { if (!condition) throw new InvalidOperationException($"Harness test failed: {message}"); }

    private static void RequireThrows(Action action, string message)
    {
        try { action(); }
        catch (Exception) { return; }
        throw new InvalidOperationException($"Harness test failed: {message}");
    }
}
