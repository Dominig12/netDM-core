using System.Text.Json;
using NetDM.Services;
using NetRun.Core;
using NetRun.Runtime;

namespace NetDM.Host.Transport;

internal sealed partial class NetRunHostService
{
    private const long OperatorIdleMilliseconds = 60_000;
    private const int OperatorIntentWindow = 64;

    private readonly record struct OperatorIntent(string Action, HostId Target, bool Preset, string? ServiceLine = null);

    private sealed record OperatorIntentReceipt(int Number, OperatorIntent Intent,
        ActionOutcome? Action = null, ProgramResult? Program = null, JsonElement? ServiceOutput = null);

    private sealed record OperatorSession(string Name, long Sequence, IdentityId Identity, HostId Deck, EndpointKey Endpoint,
        Guid StreamId)
    {
        public long ExpiresAt { get; set; }
        private int _lastIntent;
        private readonly OperatorIntentReceipt?[] _receipts = new OperatorIntentReceipt?[OperatorIntentWindow];
        private readonly List<GrantId> _grants = [];

        /// <summary>Only the grants this operator session issued are revoked when it ends.</summary>
        public void TrackGrant(GrantId grant)
        {
            if (!grant.IsNone)
                _grants.Add(grant);
        }

        public GrantId[] SessionGrants => [.. _grants];

        public string? CheckIntent(int number, OperatorIntent intent, out OperatorIntentReceipt? receipt)
        {
            receipt = null;
            if (number <= 0)
                return "invalid_intent";
            if (number > _lastIntent)
                return null;
            var previous = _receipts[number % OperatorIntentWindow];
            if (_lastIntent - number >= OperatorIntentWindow || previous?.Number != number)
                return "stale_intent";
            if (previous.Intent != intent)
                return "intent_conflict";
            receipt = previous;
            return null;
        }

        public void RememberIntent(OperatorIntentReceipt receipt)
        {
            _lastIntent = receipt.Number;
            _receipts[receipt.Number % OperatorIntentWindow] = receipt;
        }
    }

    private readonly Dictionary<ulong, OperatorSession> _operatorSessions = [];
    private readonly Dictionary<ulong, long> _latestOperatorSessions = [];

    public PresenceResult OperatorPresence(string name, EndpointKey endpoint, long sequence, string action,
        HostId deck, HostId destination)
    {
        lock (_gate)
        {
            RefreshDeviceHosts();
            RefreshOperatorSessions();
            var principal = action == "enter" ? PrincipalLocked(name) : _principals.GetValueOrDefault(name);
            if (principal.IsNone)
                return new PresenceResult(PresenceStatus.UnknownIdentity, null);
            _operatorSessions.TryGetValue(principal.Value, out var session);
            if (session is null || session.Endpoint != endpoint || session.Sequence != sequence)
            {
                if (action == "enter" && sequence > _latestOperatorSessions.GetValueOrDefault(principal.Value))
                    return EnterOperator(name, principal, deck, endpoint, sequence, session);
                return new PresenceResult(PresenceStatus.UnknownIdentity, null, "stale_operator_session");
            }
            switch (action)
            {
                case "enter":
                    RenewOperator(session);
                    return new PresenceResult(PresenceStatus.Ok, _runtime.Presences.Get(session.Identity));
                case "move":
                    if (!_runtime.Knowledge.Holds(principal, destination, KnowledgeLevel.Observed))
                        return new PresenceResult(PresenceStatus.InvalidRequest, null, "not_known");
                    var position = _runtime.Presences.Get(session.Identity)!;
                    if (Distance(session.Deck, position.Host) < 0 || Distance(session.Deck, destination) < 0)
                        return new PresenceResult(PresenceStatus.NoRoute, position, "entry_disconnected");
                    var moved = _runtime.Presences.Move(session.Identity, destination);
                    if (moved.Succeeded)
                        ObserveRemoteCommands();
                    return moved;
                case "abort":
                    return _runtime.Presences.Abort(session.Identity);
                case "leave":
                    EndOperator(principal, session);
                    ObserveRemoteCommands();
                    return new PresenceResult(PresenceStatus.Ok, null);
                default:
                    return new PresenceResult(PresenceStatus.InvalidRequest, null, "action");
            }
        }
    }

    private PresenceResult EnterOperator(string name, PrincipalId principal, HostId deck, EndpointKey endpoint, long sequence,
        OperatorSession? previous = null)
    {
        var transport = _game.CaptureSession();
        if (_runtime.Hosts.Get(deck) is not { Available: true, Network.Node: { } node } ||
            transport.Services.AttachedNode(endpoint) != node)
            return new PresenceResult(PresenceStatus.HostUnavailable, null, "entry_host");

        // DM allows at most one bound workspace per operator. A fresh binding can replace a session
        // whose final leave could not be queued. Departures from the old endpoint will no longer match.
        if (previous is not null)
        {
            EndOperator(principal, previous);
            ObserveRemoteCommands();
        }
        var identity = _runtime.NewIdentity();
        var result = _runtime.Presences.EnterOperator(identity, principal, deck);
        if (!result.Succeeded)
            return result;

        _runtime.Authority.Prune(0);
        var permission = _runtime.Authority.Grant(principal, deck, CapabilityCategory.Execution, null,
            6 * 60 * 60 * 1_000, GrantSource.Physical, PrincipalId.None);
        if (!permission.Allowed)
        {
            _runtime.Presences.Leave(identity);
            return new PresenceResult(PresenceStatus.LimitExceeded, null, "entry_grant");
        }
        var session = new OperatorSession(name, sequence, identity, deck, endpoint,
            transport.Packets.ReceiptStreamId);
        session.TrackGrant(permission.Token.Grant);
        RenewOperator(session);
        _operatorSessions.Add(principal.Value, session);
        _latestOperatorSessions[principal.Value] = sequence;
        _runtime.Knowledge.Remember(principal, deck, KnowledgeLevel.Identified, 100);
        return result;
    }

    private void RefreshOperatorSessions()
    {
        var transport = _game.CaptureSession();
        var stream = transport.Packets.ReceiptStreamId;
        var now = _runtime.NowMilliseconds;
        var wiring = _game.Wiring;
        foreach (var (id, session) in _operatorSessions)
        {
            if (session.StreamId != stream || session.ExpiresAt <= now || _runtime.Presences.Get(session.Identity) is null ||
                _runtime.Hosts.Get(session.Deck) is not { Available: true, Network.Node: { } node } ||
                transport.Services.AttachedNode(session.Endpoint) != node || !wiring.CanExecute(node))
                EndOperator(new PrincipalId(id), session);
        }
    }

    private void RenewOperator(OperatorSession session) =>
        session.ExpiresAt = _runtime.NowMilliseconds + OperatorIdleMilliseconds;

    private void EndOperator(PrincipalId principal, OperatorSession session)
    {
        _operatorSessions.Remove(principal.Value);
        _runtime.Presences.Leave(session.Identity);
        _programs.CancelSession(principal, session.Sequence);
        // Only prepared work and grants owned by this session are cancelled. Independence grants issued by
        // content or another source on the same principal survive (D-033/session boundary).
        _runtime.Actions.CancelSession(principal, session.Sequence, "operator_session_ended");
        foreach (var grant in session.SessionGrants)
            _runtime.Authority.Revoke(grant);
        _runtime.Knowledge.ForgetObserver(principal);
    }

    public bool CanDiscover(PrincipalId principal, HostSnapshot host)
    {
        if (!_operatorSessions.TryGetValue(principal.Value, out var session) ||
            host.Services is not { } services || host.Id == session.Deck)
            return true;
        var network = _game.CaptureSession();
        return services.Instances.Values.Any(instance =>
            network.Services.DiscoverableProvider(session.Endpoint, instance) is { } provider &&
            provider.Node == host.Network?.Node);
    }

    private OperatorSession? ActiveOperator(PrincipalId principal, EndpointKey endpoint, long sequence)
    {
        RefreshOperatorSessions();
        if (!_operatorSessions.TryGetValue(principal.Value, out var session) ||
            session.Endpoint != endpoint || session.Sequence != sequence)
            return null;
        RenewOperator(session);
        return session;
    }

    private HostId OperatorOrigin(OperatorSession session)
    {
        var origin = _runtime.Presences.HostOf(session.Identity);
        return !origin.IsNone && Distance(session.Deck, origin) >= 0 ? origin : HostId.None;
    }

    public ActionOutcome ExecuteOperator(string name, EndpointKey endpoint, long sequence, string actionId, HostId target,
        bool doorAccess, int intent, string? commandAccess)
    {
        lock (_gate)
        {
            var principal = _principals.GetValueOrDefault(name);
            var session = ActiveOperator(principal, endpoint, sequence);
            var action = _runtime.Actions.GetAction(actionId);
            if (session is null || action is null)
                return new ActionOutcome(ActionStatus.InvalidState, OperationId.None, ActionKind.Query,
                    ActionCategory.Perception, Reason: "operator_not_ready");
            var requestIntent = new OperatorIntent(actionId, actionId == "net.scan" ? HostId.None : target, Preset: false);
            if (session.CheckIntent(intent, requestIntent, out var receipt) is { } intentError)
                return new ActionOutcome(ActionStatus.InvalidState, OperationId.None, action.Descriptor.Kind,
                    action.Descriptor.Category, Reason: intentError);
            if (receipt?.Action is { } original)
                return _runtime.Actions.Operation(original.OperationId) ?? (original.Status == ActionStatus.Accepted
                    ? original with { Status = ActionStatus.UnknownOutcome, Reason = "intent_outcome_unavailable" }
                    : original);

            var origin = OperatorOrigin(session);
            ActionOutcome outcome;
            if (origin.IsNone)
                outcome = new ActionOutcome(ActionStatus.InvalidState, OperationId.None, action.Descriptor.Kind,
                    action.Descriptor.Category, Reason: "operator_not_ready");
            else if (action is IRemoteGameAction && ((action is RemoteDoorAction ? !doorAccess : commandAccess is null) ||
                action.Descriptor.ServiceKey is not { } service || !AuthorizeOperatorDevice(principal, target, session, service)))
                outcome = new ActionOutcome(ActionStatus.Forbidden, OperationId.None, action.Descriptor.Kind,
                    action.Descriptor.Category, Reason: "access_denied");
            else
            {
                var key = $"op-{session.StreamId:N}-{session.Identity.Value:x}-{intent:x}";
                var request = new ActionRequest(principal, session.Deck, actionId == "net.scan" ? origin : target,
                    EntityId.None, ProcessId.None, CorrelationId.None, key, OriginHost: origin, OperatorSession: session.Sequence,
                    CommandAccess: commandAccess);
                outcome = _runtime.Actions.Execute(request, action);
            }
            session.RememberIntent(new OperatorIntentReceipt(intent, requestIntent, Action: outcome));
            return outcome;
        }
    }

    public ProgramResult StartDoorPreset(string name, EndpointKey endpoint, long sequence, string preset,
        HostId target, bool doorAccess, int intent)
    {
        lock (_gate)
        {
            var principal = _principals.GetValueOrDefault(name);
            var session = ActiveOperator(principal, endpoint, sequence);
            var action = preset switch
            {
                "open" => "device.door.open",
                "close" => "device.door.close",
                _ => null
            };
            if (session is null || action is null || target.IsNone)
                return new ProgramResult(ProgramStatus.InvalidDefinition, ProcessId.None, "operator_not_ready");
            var requestIntent = new OperatorIntent(action, target, Preset: true);
            if (session.CheckIntent(intent, requestIntent, out var receipt) is { } intentError)
                return new ProgramResult(ProgramStatus.InvalidDefinition, ProcessId.None, intentError);
            if (receipt?.Program is { } original)
                return original.Status == ProgramStatus.Ok
                    ? original with { Status = ProgramStatus.Duplicate, Reason = "already_started" }
                    : original;

            var origin = OperatorOrigin(session);
            ProgramResult outcome;
            if (origin.IsNone)
                outcome = new ProgramResult(ProgramStatus.InvalidDefinition, ProcessId.None, "operator_not_ready");
            else if (!doorAccess || !AuthorizeOperatorDevice(principal, target, session, RemoteDoorAction.ServiceType))
                outcome = new ProgramResult(ProgramStatus.Forbidden, ProcessId.None, "access_denied");
            else
            {
                var definition = new ProgramDefinition(action, session.Deck, [ProgramStep.Invoke(action, target)],
                    OriginHost: origin, OperatorSession: session.Sequence);
                outcome = _programs.Start(principal, definition);
            }
            session.RememberIntent(new OperatorIntentReceipt(intent, requestIntent, Program: outcome));
            return outcome;
        }
    }

    private bool AuthorizeOperatorDevice(PrincipalId principal, HostId target, OperatorSession session, string service)
    {
        var transport = _game.CaptureSession();
        if (transport.Packets.ReceiptStreamId != session.StreamId ||
            !_runtime.Knowledge.Holds(principal, target, KnowledgeLevel.Observed) ||
            _runtime.Hosts.Get(target) is not { Available: true, Services: { } services } host ||
            !services.TryInstance(service, out var instance) ||
            FindDeviceProvider(transport, session.Endpoint, host, service, instance) is null)
            return false;
        if (_runtime.Authority.Authorize(principal, target, CapabilityCategory.Control, service).Allowed)
            return true;
        _runtime.Authority.Prune(0);
        var grant = _runtime.Authority.Grant(principal, target, CapabilityCategory.Control, service,
            45_000, GrantSource.Physical, PrincipalId.None);
        if (grant.Allowed)
            session.TrackGrant(grant.Token.Grant);
        return grant.Allowed;
    }
}
