using System.Text.Json;
using NetDM.Services;
using NetRun.Core;

namespace NetDM.Host.Transport;

internal sealed partial class NetRunHostService
{
    private sealed record RemoteCommand(GameNetworkService.Session Session, long TransportId,
        ActionContext Context, HostGeneration OriginGeneration, HostGeneration TargetGeneration,
        EndpointKey Endpoint, CapabilityToken Execution, CapabilityToken Control, TrustedCommandPermit Permit);

    private readonly Dictionary<OperationId, RemoteCommand> _remoteCommands = [];

    public RemoteDispatch Send(in ActionContext context, string serviceType, string instance, string command,
        string idempotencyKey, string argumentsJson)
    {
        if (serviceType != RemoteDoorAction.ServiceType || command != RemoteDoorAction.Command)
            return RemoteDispatch.Rejected(ActionStatus.InvalidState, "unknown_command");

        lock (_gate)
        {
            var session = _game.CaptureSession();
            if (!_operatorSessions.TryGetValue(context.Principal.Value, out var actor) ||
                actor.Sequence != context.OperatorSession || actor.StreamId != session.Packets.ReceiptStreamId)
                return RemoteDispatch.Rejected(ActionStatus.Forbidden, "no_endpoint");
            var originId = context.OriginHost.IsNone ? context.ExecutionHost : context.OriginHost;
            if (actor.Deck != context.ExecutionHost || _runtime.Presences.HostOf(actor.Identity) != originId ||
                Distance(actor.Deck, originId) < 0)
                return RemoteDispatch.Rejected(ActionStatus.Forbidden, "operator_not_ready");
            if (_runtime.Hosts.Get(originId) is not { Available: true, Network.Node: { } source } origin ||
                _runtime.Hosts.Get(context.TargetHost) is not { Available: true, Network.Node: { } destination } target)
                return RemoteDispatch.Rejected(ActionStatus.OutOfRange, "no_route");
            var execution = ExecutionRight(context);
            var control = DoorControlRight(context, target);
            if (!execution.Allowed || !control.Allowed)
                return RemoteDispatch.Rejected(ActionStatus.Forbidden, "access_revoked");

            var deadline = Math.Min(Expiration(execution.Token), Expiration(control.Token)) / 100;
            var permit = new TrustedCommandPermit(actor.Name, source, destination, deadline, actor.Sequence);
            using var arguments = JsonDocument.Parse(argumentsJson);
            var invoked = _game.InvokeTrusted(session, actor.Endpoint, instance, command, idempotencyKey,
                arguments.RootElement, permit);
            if (invoked is { Status: ServiceStatus.Ok, Operation: { } operation })
            {
                _remoteCommands.Add(context.OperationId, new RemoteCommand(session, operation.OperationId, context,
                    origin.Generation, target.Generation, actor.Endpoint, execution.Token, control.Token, permit));
                return new RemoteDispatch(ActionStatus.Accepted, TransportOwnsCompletion: true);
            }

            return invoked.Status switch
            {
                ServiceStatus.Duplicate => RemoteDispatch.Rejected(ActionStatus.UnknownOutcome, "duplicate_transport_operation"),
                ServiceStatus.Forbidden or ServiceStatus.UnknownEndpoint or ServiceStatus.StaleGeneration =>
                    RemoteDispatch.Rejected(ActionStatus.Forbidden, "access_revoked"),
                ServiceStatus.UnknownNode => RemoteDispatch.Rejected(ActionStatus.OutOfRange, "no_route"),
                ServiceStatus.UnknownService => RemoteDispatch.Rejected(ActionStatus.TargetDestroyed, "unknown_service"),
                ServiceStatus.UnknownCommand => RemoteDispatch.Rejected(ActionStatus.InvalidState, "unknown_command"),
                ServiceStatus.IdempotencyConflict => RemoteDispatch.Rejected(ActionStatus.IdempotencyConflict, "idempotency"),
                ServiceStatus.Busy => RemoteDispatch.Rejected(ActionStatus.Rejected, "busy"),
                ServiceStatus.LimitExceeded => RemoteDispatch.Rejected(ActionStatus.LimitExceeded, "limit"),
                _ => RemoteDispatch.Rejected(ActionStatus.Rejected, ServiceNames.Code(invoked.Status))
            };
        }
    }

    private AuthorizationResult ExecutionRight(ActionContext context)
    {
        var execution = _runtime.Hosts.Get(context.ExecutionHost);
        return execution is { Available: true }
            ? _runtime.Authority.Authorize(context.Principal, context.ExecutionHost, CapabilityCategory.Execution,
                null, execution.Security?.Profile ?? SecurityProfile.Standard)
            : new AuthorizationResult(AuthorizationStatus.Denied, CapabilityToken.None);
    }

    private AuthorizationResult DoorControlRight(ActionContext context, HostSnapshot target) =>
        _runtime.Authority.Authorize(context.Principal, target.Id, CapabilityCategory.Control,
            RemoteDoorAction.ServiceType, target.Security?.Profile ?? SecurityProfile.Standard,
            lockdown: _runtime.Alerts.Level(target.Id) >= HostAlertLevel.Lockdown);

    private long Expiration(CapabilityToken token) => _runtime.Authority.Get(token.Grant)?.ExpiresAtMilliseconds ?? long.MaxValue;

    private bool CanPresent(RemoteCommand remote) =>
        _operatorSessions.TryGetValue(remote.Context.Principal.Value, out var actor) && actor.Endpoint == remote.Endpoint &&
        actor.Sequence == remote.Context.OperatorSession &&
        _runtime.Presences.HostOf(actor.Identity) == remote.Context.OriginHost &&
        _runtime.Hosts.Get(remote.Context.OriginHost.IsNone ? remote.Context.ExecutionHost : remote.Context.OriginHost) is
            { Available: true, Network.Node: { } source } origin &&
        origin.Generation == remote.OriginGeneration && source == remote.Permit.Source &&
        _runtime.Hosts.Get(remote.Context.TargetHost) is { Available: true, Network.Node: { } destination } target &&
        target.Generation == remote.TargetGeneration && destination == remote.Permit.Target &&
        (remote.Execution.IsNone || _runtime.Authority.Recheck(remote.Execution) == AuthorizationStatus.Ok) &&
        (remote.Control.IsNone || _runtime.Authority.Recheck(remote.Control) == AuthorizationStatus.Ok) &&
        ExecutionRight(remote.Context).Allowed && DoorControlRight(remote.Context, target).Allowed;

    private static void AbandonRemoteCommand(RemoteCommand remote)
    {
        remote.Permit.Revoke();
        remote.Session.Services.ReleaseTrustedOperation(remote.TransportId, remote.Permit);
    }

    private void ObserveRemoteCommands()
    {
        if (_remoteCommands.Count == 0)
            return;
        var session = _game.CaptureSession();
        // .NET permits removing the current entry from a Dictionary during enumerations.
        foreach (var (id, remote) in _remoteCommands)
        {
            if (_runtime.Actions.Operation(id) is not { Status: ActionStatus.Accepted })
            {
                AbandonRemoteCommand(remote);
                _remoteCommands.Remove(id);
                continue;
            }
            if (!ReferenceEquals(remote.Session, session))
            {
                AbandonRemoteCommand(remote);
                _runtime.Actions.Complete(id, ActionStatus.UnknownOutcome, "stream_changed");
                _remoteCommands.Remove(id);
                continue;
            }
            if (!CanPresent(remote))
                remote.Permit.Revoke();

            var (operation, result) = session.Services.TrustedOperation(remote.TransportId, remote.Permit);
            var (status, reason) = operation switch
            {
                null => (ActionStatus.UnknownOutcome, "unknown_transport_operation"),
                { Outcome: CommandOutcome.Pending } or { Result: ResultLeg.InTransit } => (ActionStatus.Accepted, null),
                { Outcome: CommandOutcome.Applied, Result: ResultLeg.Delivered, ResultReason: null } when result is not null =>
                    (ActionStatus.Committed, operation.OutcomeReason),
                { Outcome: CommandOutcome.RejectedByWorld, Result: ResultLeg.Delivered, ResultReason: null } =>
                    (ActionStatus.Rejected, operation.OutcomeReason),
                { Outcome: CommandOutcome.NotApplied, OutcomeReason: "access_revoked" } =>
                    (ActionStatus.Cancelled, operation.OutcomeReason),
                { Outcome: CommandOutcome.NotApplied } => (ActionStatus.Rejected, operation.OutcomeReason),
                _ => (ActionStatus.UnknownOutcome, operation.ResultReason ?? operation.OutcomeReason)
            };
            if (status == ActionStatus.Accepted)
                continue;
            _runtime.Actions.Complete(id, status, reason, result);
            session.Services.ReleaseTrustedOperation(remote.TransportId, remote.Permit);
            _remoteCommands.Remove(id);
        }
    }
}
