using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using RouterPilot.Models;

namespace RouterPilot.Services;

public sealed class PortForwardService : IPortForwardService
{
    private readonly IRouterManagerProvider _provider;
    private readonly TimelineService _timeline;
    private readonly IActiveRouterContext _activeRouter;
    private readonly PassLockService _passLock;
    private readonly SemaphoreSlim _operationGate = new(1, 1);

    public PortForwardService(IRouterManagerProvider provider, TimelineService timeline, IActiveRouterContext activeRouter, PassLockService passLock)
    {
        _provider = provider;
        _timeline = timeline;
        _activeRouter = activeRouter;
        _passLock = passLock;
    }

    public async Task<IReadOnlyList<PortForwardRuleInfo>> GetRulesAsync(CancellationToken token) =>
        (await GetDiscoveryAsync(token)).Rules;

    public async Task<PortForwardDiscoveryResult> GetDiscoveryAsync(CancellationToken token) =>
        await (await _provider.GetRouterManagerAsync(token)).GetPortForwardDiscoveryAsync(token);

    public async Task<PortForwardOperationResult> AddAsync(PortForwardRuleRequest request, CancellationToken token)
    {
        if (_passLock.RequiresUnlock(PassLockArea.PortForwarding)) return Failure("PassLockRequired", "Unlock PassLock before changing port forwarding.");
        await _operationGate.WaitAsync(token);
        try
        {
            RouterManager manager = await _provider.GetRouterManagerAsync(token);
            IReadOnlyList<PortForwardRuleInfo> before = (await manager.GetPortForwardDiscoveryAsync(token)).Rules;
            string? validation = await ValidateAsync(manager, request, before, null, token);
            if (validation is not null) return await CompleteAsync(Failure(validation), "Add", request.Name, token);
            if (_passLock.RequiresUnlock(PassLockArea.PortForwarding)) return await CompleteAsync(Failure("PassLockRequired", "Unlock PassLock before changing port forwarding."), "Add", request.Name, token);

            PortForwardOperationResult applied = await manager.MutatePortForwardAsync(PortForwardRpcOperation.Add, null, request, token);
            IReadOnlyList<PortForwardRuleInfo> after = await manager.GetPortForwardRulesAsync(token);
            List<PortForwardRuleInfo> matches = after.Where(rule => Same(rule, request)).ToList();
            if (applied.Success && matches.Count == 1)
                return await CompleteAsync(new PortForwardOperationResult { Success = true, RuleId = matches[0].Id }, "Add", request.Name, token);

            // A router-side add can succeed even if its acknowledgement is interrupted.
            // Remove only an unambiguous rule that exactly matches this request.
            if (matches.Count == 1)
            {
                PortForwardOperationResult rollback = await manager.MutatePortForwardAsync(PortForwardRpcOperation.Delete, matches[0].Id, null, token);
                bool removed = rollback.Success && !(await manager.GetPortForwardRulesAsync(token)).Any(rule => rule.Id == matches[0].Id);
                return await CompleteAsync(new PortForwardOperationResult
                {
                    FailureCategory = "VerificationFailed", Message = "RouterPilot could not verify the new port forward.",
                    RollbackAttempted = true, RollbackVerified = removed, RuleId = matches[0].Id
                }, "Add", request.Name, token);
            }

            return await CompleteAsync(applied.Success
                ? Failure("VerificationFailed", "RouterPilot could not verify the new port forward.")
                : applied, "Add", request.Name, token);
        }
        finally { _operationGate.Release(); }
    }

    public async Task<PortForwardOperationResult> UpdateAsync(string id, PortForwardRuleRequest request, CancellationToken token,
        PortForwardRuleInfo? expectedCurrent = null)
    {
        if (_passLock.RequiresUnlock(PassLockArea.PortForwarding)) return Failure("PassLockRequired", "Unlock PassLock before changing port forwarding.");
        await _operationGate.WaitAsync(token);
        try
        {
            string profileId = _activeRouter.CurrentProfileId;
            long contextVersion = _activeRouter.Version;
            bool IsCurrentContext() => profileId == _activeRouter.CurrentProfileId && contextVersion == _activeRouter.Version;
            RouterManager manager = await _provider.GetRouterManagerAsync(token);
            if (!IsCurrentContext()) return await CompleteAsync(Failure("ContextChanged"), "Update", request.Name, token);
            IReadOnlyList<PortForwardRuleInfo> before = (await manager.GetPortForwardDiscoveryAsync(token)).Rules;
            PortForwardRuleInfo? original = before.SingleOrDefault(rule => rule.Id == id);
            if (original is null) return await CompleteAsync(Failure("RuleNotFound"), "Update", request.Name, token);
            if (expectedCurrent is not null && !SameSnapshot(original, expectedCurrent))
                return await CompleteAsync(Failure("ConfigurationConflict", "This forwarding rule changed on the router. Refresh the list and review it before applying another change."), "Update", request.Name, token);
            string? validation = await ValidateAsync(manager, request, before, id, token);
            if (validation is not null) return await CompleteAsync(Failure(validation), "Update", request.Name, token);
            if (!IsCurrentContext()) return await CompleteAsync(Failure("ContextChanged"), "Update", request.Name, token);
            if (_passLock.RequiresUnlock(PassLockArea.PortForwarding)) return await CompleteAsync(Failure("PassLockRequired", "Unlock PassLock before changing port forwarding."), "Update", request.Name, token);

            PortForwardOperationResult applied = await manager.MutatePortForwardAsync(PortForwardRpcOperation.Update, id, request, token);
            PortForwardRuleInfo? updated = (await manager.GetPortForwardRulesAsync(token)).SingleOrDefault(rule => rule.Id == id);
            if (!IsCurrentContext())
                return await CompleteAsync(Failure("UnknownOutcome", "The active router changed while the update was being verified. Reconnect to the original router and inspect its current rule state."), "Update", request.Name, token);
            if (PortForwardRuleVerification.IsUpdateVerified(applied.Success, id, request, updated is null ? [] : [updated]))
            {
                string operation = original.Enabled != request.Enabled ? (request.Enabled ? "Enable" : "Disable") : "Update";
                return await CompleteAsync(new PortForwardOperationResult { Success = true, RuleId = id }, operation, request.Name, token);
            }

            // Restore the captured full rule only when the id still identifies one rule.
            bool rollbackAttempted = updated is not null;
            bool rollbackVerified = false;
            if (rollbackAttempted)
            {
                PortForwardOperationResult restore = await manager.MutatePortForwardAsync(PortForwardRpcOperation.Update, id, ToRequest(original), token);
                PortForwardRuleInfo? restored = (await manager.GetPortForwardRulesAsync(token)).SingleOrDefault(rule => rule.Id == id);
                rollbackVerified = restore.Success && restored is not null && Same(restored, ToRequest(original));
            }
            return await CompleteAsync(new PortForwardOperationResult
            {
                FailureCategory = "VerificationFailed", Message = "RouterPilot could not verify the updated port forward.",
                RollbackAttempted = rollbackAttempted, RollbackVerified = rollbackVerified, RuleId = id
            }, "Update", request.Name, token);
        }
        finally { _operationGate.Release(); }
    }

    public async Task<PortForwardOperationResult> DeleteAsync(string id, CancellationToken token)
    {
        if (_passLock.RequiresUnlock(PassLockArea.PortForwarding)) return Failure("PassLockRequired", "Unlock PassLock before changing port forwarding.");
        await _operationGate.WaitAsync(token);
        try
        {
            RouterManager manager = await _provider.GetRouterManagerAsync(token);
            PortForwardRuleInfo? original = (await manager.GetPortForwardRulesAsync(token)).SingleOrDefault(rule => rule.Id == id);
            if (original is null) return await CompleteAsync(Failure("RuleNotFound"), "Delete", null, token);
            if (_passLock.RequiresUnlock(PassLockArea.PortForwarding)) return await CompleteAsync(Failure("PassLockRequired", "Unlock PassLock before changing port forwarding."), "Delete", original.Name, token);
            PortForwardOperationResult applied = await manager.MutatePortForwardAsync(PortForwardRpcOperation.Delete, id, null, token);
            bool absent = !(await manager.GetPortForwardRulesAsync(token)).Any(rule => rule.Id == id);
            if (applied.Success && absent)
                return await CompleteAsync(new PortForwardOperationResult { Success = true, RuleId = id }, "Delete", original.Name, token);

            // Never recreate after an ambiguous delete: a duplicate forward is worse
            // than requiring the user to refresh and review the current router state.
            return await CompleteAsync(applied.Success
                ? Failure("VerificationFailed", "RouterPilot could not verify deletion of the port forward.")
                : applied, "Delete", original.Name, token);
        }
        finally { _operationGate.Release(); }
    }

    private static async Task<string?> ValidateAsync(RouterManager manager, PortForwardRuleRequest request, IReadOnlyList<PortForwardRuleInfo> rules, string? selfId, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Length > 64 || request.Name.Any(char.IsControl)) return "InvalidName";
        if (request.Protocol is not ("tcp" or "udp" or "tcp udp")) return "InvalidProtocol";
        if (!ValidPort(request.ExternalPort) || !ValidPort(request.InternalPort)) return "InvalidPort";
        if (!IPAddress.TryParse(request.DestinationIp, out IPAddress? address) || address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork) return "InvalidDestinationIp";
        if (rules.Any(rule => rule.Id != selfId && ProtocolsOverlap(rule.Protocol, request.Protocol) && rule.ExternalPort == request.ExternalPort)) return "PortConflict";

        try
        {
            DhcpSnapshot snapshot = await manager.GetDhcpSnapshotAsync();
            if (snapshot.Scopes.Count > 0 && !snapshot.Scopes.Any(scope => scope.ContainsUsableHost(request.DestinationIp))) return "OutsideKnownLanScope";
        }
        catch
        {
            // Scope data improves validation when available; it must not turn a
            // temporary DHCP read failure into an unrelated firewall write failure.
        }
        return null;
    }

    private async Task<PortForwardOperationResult> CompleteAsync(PortForwardOperationResult result, string operation, string? name, CancellationToken token)
    {
        string verb = operation switch { "Add" => "added", "Update" => "edited", "Delete" => "deleted", "Enable" => "enabled", "Disable" => "disabled", _ => "changed" };
        string title = result.Success ? $"Port forward {verb}" : "Port forward operation failed";
        try
        {
            await _timeline.AddAsync(new TimelineEvent
            {
                Category = TimelineCategory.Router,
                EventType = result.Success ? TimelineEventType.MaintenanceCompleted : TimelineEventType.MaintenanceFailed,
                Title = title,
                Message = string.IsNullOrWhiteSpace(name) ? "Port forwarding" : name,
                Severity = result.Success ? TimelineSeverity.Success : TimelineSeverity.Warning,
                Source = "Port Forwarding"
            }, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Unable to record port-forward timeline entry ({DiagnosticRedactor.FailureCategory(ex)}).");
        }
        return result;
    }

    private static PortForwardOperationResult Failure(string category, string? message = null) => new() { FailureCategory = category, Message = message ?? "RouterPilot could not apply the port forward." };
    private static bool ValidPort(string value) => int.TryParse(value, out int port) && port is > 0 and <= 65535;
    private static bool ProtocolsOverlap(string left, string right) => ProtocolParts(left).Overlaps(ProtocolParts(right));
    private static HashSet<string> ProtocolParts(string value) => value.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
    private static PortForwardRuleRequest ToRequest(PortForwardRuleInfo rule) => new() { Name = rule.Name, Protocol = rule.Protocol, SourceZone = rule.SourceZone, ExternalPort = rule.ExternalPort, DestinationZone = rule.DestinationZone, DestinationIp = rule.DestinationIp, InternalPort = rule.InternalPort, Enabled = rule.Enabled };
    private static bool Same(PortForwardRuleInfo rule, PortForwardRuleRequest request) => rule.Name == request.Name && rule.Protocol == request.Protocol && rule.SourceZone == request.SourceZone && rule.ExternalPort == request.ExternalPort && rule.DestinationZone == request.DestinationZone && rule.DestinationIp == request.DestinationIp && rule.InternalPort == request.InternalPort && rule.Enabled == request.Enabled;
    private static bool SameSnapshot(PortForwardRuleInfo current, PortForwardRuleInfo expected) =>
        current.Id == expected.Id && current.Name == expected.Name && current.Protocol == expected.Protocol &&
        current.SourceZone == expected.SourceZone && current.ExternalPort == expected.ExternalPort &&
        current.DestinationZone == expected.DestinationZone && current.DestinationIp == expected.DestinationIp &&
        current.InternalPort == expected.InternalPort && current.Enabled == expected.Enabled &&
        current.OpenWrtSectionId == expected.OpenWrtSectionId && current.SourceAddress == expected.SourceAddress &&
        current.AddressFamily == expected.AddressFamily && current.AdditionalOptions.OrderBy(pair => pair.Key)
            .SequenceEqual(expected.AdditionalOptions.OrderBy(pair => pair.Key));
}
