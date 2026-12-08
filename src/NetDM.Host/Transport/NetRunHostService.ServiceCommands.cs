using System.Text.Json;
using NetDM.Services;
using NetRun.Core;

namespace NetDM.Host.Transport;

internal sealed partial class NetRunHostService
{
    public (JsonElement? Output, string? Error) RunOperatorService(string name, EndpointKey endpoint, int sequence,
        HostId targetId, int intent, string line, string? commandAccess)
    {
        lock (_gate)
        {
            var principal = _principals.GetValueOrDefault(name);
            if (ActiveOperator(principal, endpoint, sequence) is not { } actor)
                return (null, "operator_not_ready");
            var request = new OperatorIntent("service", targetId, Preset: false, ServiceLine: line);
            if (actor.CheckIntent(intent, request, out var previous) is { } intentError)
                return (null, intentError);
            if (previous is { ServiceOutput: { } output })
                return (output, null);

            var originId = OperatorOrigin(actor);
            if (_runtime.Hosts.Get(originId) is not { Available: true, Network.Node: { } source } origin)
                return (null, "operator_not_ready");
            if (_runtime.Hosts.Get(targetId) is not { Available: true, Network.Node: { } destination } target)
                return (null, "unknown_service");
            var session = _game.CaptureSession();
            if (actor.StreamId != session.Packets.ReceiptStreamId)
                return (null, "operator_not_ready");
            var services = DeviceServiceInstances(session, principal, actor, target);
            if (services.Count == 0)
                return (null, "unknown_service");

            var key = $"op-{actor.StreamId:N}-{actor.Identity.Value:x}-{intent:x}";
            var context = new ActionContext(OperationId.None, principal, actor.Deck, targetId, EntityId.None,
                ProcessId.None, CorrelationId.None, _runtime.NowMilliseconds, originId, actor.Sequence, commandAccess);
            var reply = _shell.RunDeviceLine(_game, session, actor.Endpoint, source, actor.Sequence, line, key, services, tool =>
            {
                var service = services.FirstOrDefault(pair => pair.Value == tool.Target).Key;
                if (service is null || FindDeviceProvider(session, actor.Endpoint, target, service, tool.Target) is not { } provider)
                    return new NetworkToolResult(ServiceStatus.UnknownService);
                if (commandAccess is null)
                    return new NetworkToolResult(ServiceStatus.Forbidden);
                var execution = ExecutionRight(context);
                if (!execution.Allowed)
                    return new NetworkToolResult(ServiceStatus.Forbidden);

                var permit = new TrustedCommandPermit(actor.Name, source, destination,
                    Math.Min(actor.ExpiresAt, Expiration(execution.Token)) / 100, actor.Sequence)
                {
                    Provider = provider, CommandAccess = commandAccess, CatalogueCommand = true
                };
                var invoked = _game.InvokeTrusted(session, actor.Endpoint, tool.Target, tool.Command, tool.Key, tool.Payload, permit);
                if (invoked is { Status: ServiceStatus.Ok, Operation: { } operation })
                {
                    _remoteCommands.Add((actor.StreamId, operation.OperationId), new RemoteCommand(session, operation.OperationId,
                        context, origin.Generation, target.Generation, actor.Endpoint, service, tool.Target,
                        execution.Token, CapabilityToken.None, permit));
                }
                return new NetworkToolResult(invoked.Status, Operation: invoked.Operation?.OperationId ?? 0);
            });
            actor.RememberIntent(new OperatorIntentReceipt(intent, request, ServiceOutput: reply));
            return (reply, null);
        }
    }

    private Dictionary<string, string> DeviceServiceInstances(GameNetworkService.Session session, PrincipalId principal,
        OperatorSession actor, HostSnapshot host)
    {
        var services = new Dictionary<string, string>(StringComparer.Ordinal);
        if (actor.StreamId != session.Packets.ReceiptStreamId ||
            !_runtime.Knowledge.Holds(principal, host.Id, KnowledgeLevel.Observed) || host.Services is null)
            return services;
        foreach (var (type, instance) in host.Services.Instances)
        {
            if (FindDeviceProvider(session, actor.Endpoint, host, type, instance) is null)
                continue;
            var registry = session.Services.Schemas;
            if (registry.CommandNames(type).Any(name =>
                registry.FindCommand(type, name) is { } command && session.Services.IsDeviceCatalogueCommand(command)))
                services.Add(type, instance);
        }
        return services;
    }
}
