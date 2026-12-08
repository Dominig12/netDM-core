using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace NetRun.Core;

/// <summary>The universal operation kinds of §6.1.</summary>
public enum ActionKind : byte
{
    Query, Command, Event, Subscription, Transfer
}

/// <summary>The primitive groups of §7.1. The group organizes the UI and the catalogue; it grants nothing.</summary>
public enum ActionCategory : byte
{
    Perception, Connectivity, Data, Programs, Resources, Security, Effects, Execution
}

public enum ParameterType : byte
{
    Integer, Number, Text, Enum, Boolean
}

/// <summary>One declared parameter, used to build forms and documentation from the same source (SVC-001).</summary>
public sealed record ActionParameter(
    string Name,
    ParameterType Type,
    bool Required,
    string Description,
    double Min = -9_007_199_254_740_991,
    double Max = 9_007_199_254_740_991,
    IReadOnlyList<string>? Values = null);

/// <summary>
/// The complete description of one action: identity, version, contract, rights, cost, reach and the
/// documentation a player reads. Context menus, the API reference and the visual builder are generated
/// from this record, so no second copy of the parameters can drift (SVC-001, ADR-0003).
/// </summary>
public sealed record ActionDescriptor(
    string Id,
    int Version,
    ActionKind Kind,
    ActionCategory Category,
    CapabilityCategory RequiredCapability,
    string CooldownGroup,
    int ComputeCost,
    int MemoryCost,
    int CooldownMilliseconds,
    int RangeHops,
    string DisplayName,
    string Documentation,
    IReadOnlyList<ActionParameter>? Parameters = null,
    string? ServiceKey = null)
{
    /// <summary>
    /// Stable description digest; two registrations with the same digest describe the same action. Computed
    /// on read so a copied descriptor never carries a stale digest.
    /// </summary>
    public string Digest => DigestOf(Id, Version, Kind, Category, RequiredCapability, CooldownGroup,
        ComputeCost, MemoryCost, CooldownMilliseconds, RangeHops, ServiceKey);

    private static string DigestOf(string id, int version, ActionKind kind, ActionCategory category,
        CapabilityCategory capability, string cooldownGroup, int computeCost, int memoryCost, int cooldown,
        int range, string? serviceKey)
    {
        var text = string.Create(CultureInfo.InvariantCulture,
            $"{id}|{version}|{(byte)kind}|{(byte)category}|{(byte)capability}|{cooldownGroup}|{computeCost}|{memoryCost}|{cooldown}|{range}|{serviceKey ?? "*"}");
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }
}

/// <summary>
/// Everything the trusted environment establishes about one attempt. None of these fields can be chosen
/// by a user program: the pipeline fills them from the authenticated session, the process and the host.
/// </summary>
public sealed record ActionContext(
    OperationId OperationId,
    PrincipalId Principal,
    HostId ExecutionHost,
    HostId TargetHost,
    EntityId Entity,
    ProcessId Process,
    CorrelationId Correlation,
    long IssuedAtMilliseconds,
    HostId OriginHost = default,
    long OperatorSession = 0,
    string? CommandAccess = null);

public readonly record struct ActionRequest(
    PrincipalId Principal,
    HostId ExecutionHost,
    HostId TargetHost,
    EntityId Entity,
    ProcessId Process,
    CorrelationId Correlation,
    string IdempotencyKey,
    /// <summary>The digital identity acting, when the caller is a presence rather than a raw principal.</summary>
    IdentityId Identity = default,
    /// <summary>The controlling generation of that identity. An older generation may not act (LIFE-001).</summary>
    ulong ControlGeneration = 0,
    HostId OriginHost = default,
    long OperatorSession = 0,
    string? CommandAccess = null);

public enum ActionStatus : byte
{
    Ok, Committed, Prepared, Accepted, Cancelled,
    UnknownAction, Forbidden, InvalidRequest, InvalidState,
    TargetDestroyed, HostUnavailable, OutOfRange, InsufficientCompute, InsufficientMemory,
    Cooldown, Duplicate, IdempotencyConflict, LimitExceeded, Rejected, UnknownOutcome
}

public sealed record ActionValidation(ActionStatus Status, string? Reason = null)
{
    public static ActionValidation Pass { get; } = new(ActionStatus.Ok);

    public bool Succeeded => Status == ActionStatus.Ok;
}

public sealed record ActionExecution(ActionStatus Status, string? Reason = null, string? Result = null)
{
    public static ActionExecution Ok { get; } = new(ActionStatus.Ok);

    public bool Succeeded => Status == ActionStatus.Ok;
}

/// <summary>Read side of the world that an action may inspect during validation and commit.</summary>
public interface INetRunWorldReader
{
    long NowMilliseconds { get; }

    HostSnapshot? Host(HostId host);

    ResourceSnapshot? Resources(HostId host);

    EffectInstance[] Effects(HostId target, int limit);

    /// <summary>Agents living on a host, bounded (§12).</summary>
    AgentSnapshot[] Agents(HostId host, int limit);

    /// <summary>
    /// Hosts this principal may discover, bounded. A host it may not discover never appears, so a
    /// selector can never reveal a hidden object through a count or an error (PRIM-002, AT-12).
    /// </summary>
    HostSnapshot[] VisibleHosts(PrincipalId principal, int limit, HostId origin = default, int radius = 0);

    /// <summary>What this observer actually holds about a host; <see cref="KnowledgeLevel.Unknown"/> otherwise.</summary>
    KnowledgeLevel KnowledgeOf(PrincipalId principal, HostId host);

    /// <summary>Whether the observer holds the level and the record is still fresh enough to act on.</summary>
    bool Knows(PrincipalId principal, HostId host, KnowledgeLevel level);
}

/// <summary>Write side offered to an action at commit time. Everything goes through the registered domains.</summary>
public interface INetRunMutationScope
{
    HostId TargetHost { get; }

    PrincipalId Principal { get; }

    long NowMilliseconds { get; }

    /// <summary>The read model of the committing host, so a result can be built from authoritative state.</summary>
    INetRunWorldReader World { get; }

    /// <summary>Removes every agent on a host, as a repair. Returns how many were removed.</summary>
    int PurgeAgents(HostId host);

    /// <summary>Applies a registered effect within its server-side definition bounds.</summary>
    EffectResult ApplyEffect(EffectKind kind, HostId target, int magnitude, int durationMilliseconds, string origin);

    /// <summary>Records a domain event after the authoritative change; the owner publishes it.</summary>
    void Emit(string topic, string payload);

    /// <summary>Stores what the acting principal has just learned, for example from a scan.</summary>
    void Remember(HostId host, KnowledgeLevel level, int confidence);

    /// <summary>
    /// Stores what another observer has just learned. A defender that traced an intrusion learns where the
    /// attempt came from; the intruder cannot write into somebody else's knowledge by asking to (§9.4).
    /// </summary>
    void RememberFor(PrincipalId observer, HostId host, KnowledgeLevel level, int confidence);

    /// <summary>The alert level of the committing target (§9.3); Normal when nothing raised it.</summary>
    HostAlertLevel AlertLevel();

    /// <summary>Raises the target's alert by one or more steps and returns the new level.</summary>
    HostAlertLevel RaiseAlert(int steps, string reason);

    /// <summary>
    /// Issues a capability as the outcome of a committed action, for example a breach. The grant is ordinary:
    /// it expires, it can be revoked, and it is rechecked at every later commit.
    /// </summary>
    AuthorizationResult GrantCapability(CapabilityCategory category, string? serviceKey, long lifetimeMilliseconds,
        GrantSource source);
}

/// <summary>
/// One action implementation. Implementations are constructed with their parameters, so a caller never
/// passes an untyped bag of values, and the pipeline handles the invariants that are the same for every
/// action: identity, rights, cost, cooldown, idempotency and the operation state machine.
/// </summary>
public interface IGameAction
{
    ActionDescriptor Descriptor { get; }

    /// <summary>Digest of the bound parameters, used only to tell a retry from a different request.</summary>
    string ContentDigest { get; }

    ActionValidation Validate(in ActionContext context, INetRunWorldReader world);

    ActionExecution Commit(in ActionContext context, INetRunMutationScope scope);
}

/// <summary>How a remote action reports what the transport accepted. Acceptance is not execution.</summary>
public readonly record struct RemoteDispatch(ActionStatus Status, string? Reason = null, string? Result = null,
    bool TransportOwnsCompletion = false)
{
    public bool Accepted => Status is ActionStatus.Accepted or ActionStatus.Committed;

    public static RemoteDispatch Rejected(ActionStatus status, string reason) => new(status, reason);
}

/// <summary>
/// The write side of a remote command: the action states the intent and the adapter carries it over
/// NETDM. The pipeline never talks to the transport itself, which is what keeps the game layer free of
/// transport knowledge (ADR-0001) while still using the single transport for every remote effect.
/// </summary>
public interface INetRunDispatchScope
{
    HostId TargetHost { get; }

    /// <summary>What the domain knows about the target at dispatch time. Null when it was destroyed.</summary>
    HostSnapshot? TargetHostSnapshot { get; }

    PrincipalId Principal { get; }

    long NowMilliseconds { get; }

    /// <summary>
    /// Sends a command to one service instance of the target. Arguments are the canonical JSON object of
    /// the service schema. A refusal here means nothing was sent, so the caller can release its reserves.
    /// </summary>
    RemoteDispatch Send(string serviceType, string instance, string command, string idempotencyKey,
        string argumentsJson);
}

/// <summary>
/// The transport side of remote actions, supplied by the composition root. It is the only place where
/// NETRUN meets NETDM: admission over the service runtime, never a direct call to a game object.
/// </summary>
public interface INetRunTransport
{
    RemoteDispatch Send(in ActionContext context, string serviceType, string instance, string command,
        string idempotencyKey, string argumentsJson);
}

/// <summary>
/// An action whose authoritative change happens at the target rather than in the caller's process. Its
/// commit only dispatches; the operation stays accepted until the target acknowledges, and a lost answer
/// ends as an unknown outcome instead of being repeated (SVC-002, §6.2).
/// </summary>
public interface IRemoteGameAction : IGameAction
{
    RemoteDispatch Dispatch(in ActionContext context, INetRunDispatchScope scope);
}

/// <summary>An operation that passed validation and holds its reserves, waiting for commit or cancellation.</summary>
public sealed record PreparedAction(
    OperationId OperationId,
    ActionContext Context,
    IGameAction Action,
    CapabilityToken Token,
    ReservationId ComputeReservation,
    ReservationId MemoryReservation,
    long PrepareExpiresAtMilliseconds);

/// <summary>The terminal view of one operation, as its initiator may read it.</summary>
public sealed record ActionOutcome(
    ActionStatus Status,
    OperationId OperationId,
    ActionKind Kind,
    ActionCategory Category,
    long CooldownRemainingMilliseconds = 0,
    string? Reason = null,
    string? Result = null);

/// <summary>An event produced by a committed action, waiting for the owner to publish it.</summary>
public sealed record ActionEvent(string Topic, string Payload, OperationId Operation, long AtMilliseconds);

/// <summary>
/// One operation as the traffic view needs it: what was asked, between which hosts, when, and how it ended.
/// It is a projection of the operation log, not a record of packets: NETDM decides how the request travels
/// and this model never claims to know a route it did not see (§15.2, §15.3).
/// </summary>
public sealed record ActionTrace(
    OperationId OperationId,
    ActionKind Kind,
    ActionCategory Category,
    ActionStatus Status,
    HostId ExecutionHost,
    HostId TargetHost,
    long IssuedAtMilliseconds,
    long CompletedAtMilliseconds,
    string? Reason);

public sealed record ActionPipelineOptions(
    int MaxOperations = 16_384,
    long PrepareLifetimeMilliseconds = 5_000,
    int MaxRetiredIdempotencyKeys = 16_384,
    int MaxPendingEvents = 256,
    long RemoteTimeoutMilliseconds = 30_000);

/// <summary>Result of the prepare step: either a pending operation or the reason it did not start.</summary>
public sealed record PrepareOutcome(ActionStatus Status, OperationId OperationId, PreparedAction? Prepared,
    long CooldownRemainingMilliseconds = 0, string? Reason = null)
{
    public bool Succeeded => Status == ActionStatus.Prepared;
}

/// <summary>
/// The action pipeline of §6.2 and the single registry of §7.1. Player, NPC, terminal and later the VM go
/// through the same instance, so a capability, a cost or a cooldown cannot be bypassed by choosing a
/// different client (PRIM-001). The pipeline owns no game state: it validates, reserves, dispatches and
/// finalizes, while the authoritative change happens in the action at commit.
/// </summary>
public sealed class ActionPipeline(
    ISimulationClock clock,
    HostRegistry hosts,
    ResourceLedger resources,
    CapabilityAuthority authority,
    ActionPipelineOptions? options = null)
{
    private sealed class OperationRecord(OperationId id, ActionDescriptor descriptor, in ActionRequest request,
        string digest, long createdAt)
    {
        public readonly OperationId Id = id;
        public readonly ActionDescriptor Descriptor = descriptor;
        public readonly PrincipalId Principal = request.Principal;
        public readonly long OperatorSession = request.OperatorSession;
        public readonly HostId ExecutionHost = request.ExecutionHost;
        public readonly HostId TargetHost = request.TargetHost;
        public readonly string IdempotencyKey = request.IdempotencyKey;
        public readonly string Digest = digest;
        public readonly long CreatedAt = createdAt;
        public OperationState State;
        public string? Reason;
        public string? Result;
        public GrantId PreparedGrant;
        public long CompletedAt;
        public ulong ProgressOrder;
        public long InTransitDeadline;
        // The exact holds this operation made, so a timeout or a cancel returns its own capacity and never
        // a neighbour's (RES-001). None means the action cost nothing in that pool.
        public ReservationId ComputeReservation = ReservationId.None;
        public ReservationId MemoryReservation = ReservationId.None;
        /// <summary>When a prepared operation stops holding its window; 0 when it was never prepared.</summary>
        public long PrepareExpiresAt;
    }

    private enum OperationState : byte
    {
        Created, Preparing, InTransit, Executing, Committed, Completed, Cancelled, Failed, UnknownOutcome
    }

    private readonly ISimulationClock _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    private readonly HostRegistry _hosts = hosts ?? throw new ArgumentNullException(nameof(hosts));
    private readonly ResourceLedger _resources = resources ?? throw new ArgumentNullException(nameof(resources));
    private readonly CapabilityAuthority _authority = authority ?? throw new ArgumentNullException(nameof(authority));
    private readonly ActionPipelineOptions _options = options ?? new ActionPipelineOptions();
    private readonly Dictionary<string, IGameAction> _actions = new(StringComparer.Ordinal);
    private readonly Dictionary<ulong, OperationRecord> _operations = [];
    private readonly Dictionary<(ulong Principal, string Key), ulong> _idempotency = [];
    private readonly HashSet<(ulong Principal, string Key)> _retired = [];
    private readonly Queue<(ulong Principal, string Key)> _retiredOrder = new();
    private readonly Queue<ulong> _finishedOrder = new();
    private readonly Dictionary<string, long> _cooldowns = new(StringComparer.Ordinal);
    private readonly SortedSet<(long At, ulong Operation)> _prepared = [];
    private readonly Queue<ActionEvent> _events = new();
    private EffectRegistry? _effects;
    private KnowledgeStore? _knowledge;
    private INetRunTransport? _transport;
    private IHopDistance? _hops;
    private DigitalLifeRegistry? _lives;
    private AgentRegistry? _agents;
    private ulong _nextOperation;
    private ulong _progressOrder;

    public int ActionCount => _actions.Count;

    public int OperationCount => _operations.Count;

    public long NowMilliseconds => _clock.NowMilliseconds;

    /// <summary>Connects the effect registry so actions can read and apply effects through the pipeline.</summary>
    public void AttachEffects(EffectRegistry effects) => _effects = effects ?? throw new ArgumentNullException(nameof(effects));

    /// <summary>
    /// Connects the transport that carries remote commands. The composition root supplies it; the domain
    /// never references NETDM directly, it only states the intent and reports what the transport accepted.
    /// </summary>
    public void AttachTransport(INetRunTransport transport) =>
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));

    /// <summary>
    /// Connects the transport's idea of distance, so an action cannot reach further than it declares. Without it
    /// the declared range is not enforced, which is why the composition root always attaches it.
    /// </summary>
    public void AttachRange(IHopDistance hops) => _hops = hops ?? throw new ArgumentNullException(nameof(hops));

    /// <summary>Connects the agents, so a repair can clear a host.</summary>
    public void AttachAgents(AgentRegistry agents) => _agents = agents ?? throw new ArgumentNullException(nameof(agents));

    public void AttachAlerts(AlertRegistry alerts) => _alerts = alerts ?? throw new ArgumentNullException(nameof(alerts));

    /// <summary>Connects the digital lives, so an operation is fenced to the generation that controls them.</summary>
    public void AttachLives(DigitalLifeRegistry lives) => _lives = lives ?? throw new ArgumentNullException(nameof(lives));

    /// <summary>Connects the per-observer knowledge store so perception actions can read and record it.</summary>
    public void AttachKnowledge(KnowledgeStore knowledge) =>
        _knowledge = knowledge ?? throw new ArgumentNullException(nameof(knowledge));

    /// <summary>Registers an action. A conflicting duplicate fails at composition time, not at run time.</summary>
    public void Register(IGameAction action)
    {
        ArgumentNullException.ThrowIfNull(action);
        var descriptor = action.Descriptor;
        if (!IsValidId(descriptor.Id) || descriptor.Version < 1 || !Enum.IsDefined(descriptor.Kind) ||
            !Enum.IsDefined(descriptor.Category) || !Enum.IsDefined(descriptor.RequiredCapability) ||
            descriptor.ComputeCost is < 0 or > 100_000 || descriptor.MemoryCost is < 0 or > 1_000_000 ||
            descriptor.CooldownMilliseconds is < 0 or > 3_600_000 || descriptor.RangeHops is < 0 or > 64 ||
            string.IsNullOrWhiteSpace(descriptor.DisplayName) || string.IsNullOrWhiteSpace(descriptor.CooldownGroup))
            throw new ArgumentException($"Invalid descriptor for action '{descriptor.Id}'.", nameof(action));
        if (_actions.TryGetValue(descriptor.Id, out var existing))
        {
            if (existing.Descriptor.Digest == descriptor.Digest)
                return;
            throw new ArgumentException($"Action '{descriptor.Id}' is already registered with another contract.", nameof(action));
        }
        _actions[descriptor.Id] = action;
    }

    public ActionDescriptor? Describe(string actionId) =>
        _actions.TryGetValue(actionId, out var action) ? action.Descriptor : null;

    /// <summary>The registered instance of an action, or null. Callers execute this exact instance.</summary>
    public IGameAction? GetAction(string actionId) =>
        _actions.TryGetValue(actionId, out var action) ? action : null;

    /// <summary>Bounded catalogue for the UI and the API reference, in registration order.</summary>
    public ActionDescriptor[] Catalogue(int limit)
    {
        var count = Math.Min(Math.Max(limit, 0), _actions.Count);
        var result = new ActionDescriptor[count];
        var index = 0;
        foreach (var action in _actions.Values)
        {
            if (index >= count)
                break;
            result[index++] = action.Descriptor;
        }
        return result;
    }

    /// <summary>Runs an action from validation to commit in one call, for local operations.</summary>
    public ActionOutcome Execute(in ActionRequest request, IGameAction action)
    {
        var prepared = Prepare(request, action);
        return prepared.Prepared is { } pending
            ? Commit(pending)
            : new ActionOutcome(prepared.Status, prepared.OperationId, action.Descriptor.Kind,
                action.Descriptor.Category, prepared.CooldownRemainingMilliseconds, prepared.Reason);
    }

    /// <summary>
    /// Steps 1–3 of the pipeline: verify identity, action, host, rights, cooldown and arguments, then
    /// reserve the budget. Nothing authoritative changes here, so a prepared operation can be cancelled.
    /// </summary>
    public PrepareOutcome Prepare(in ActionRequest request, IGameAction action)
    {
        ArgumentNullException.ThrowIfNull(action);
        var descriptor = action.Descriptor;
        var now = _clock.NowMilliseconds;

        if (!_actions.TryGetValue(descriptor.Id, out var registered) || !ReferenceEquals(registered, action))
            return new PrepareOutcome(ActionStatus.UnknownAction, OperationId.None, null, Reason: "not_registered");
        if (!IsValidId(request.IdempotencyKey))
            return new PrepareOutcome(ActionStatus.InvalidRequest, OperationId.None, null, Reason: "idempotency_key");
        if (request.Principal.IsNone)
            return new PrepareOutcome(ActionStatus.InvalidRequest, OperationId.None, null, Reason: "principal");

        // A presence of a digital life acts only with the generation that currently controls it: a message
        // from before a migration describes a controller that no longer exists (LIFE-001).
        if (!request.Identity.IsNone && _lives is not null && !_lives.Owns(request.Identity, request.ControlGeneration))
            return new PrepareOutcome(ActionStatus.Forbidden, OperationId.None, null, Reason: "life_generation");

        var executionHost = _hosts.Get(request.ExecutionHost);
        if (executionHost is null)
            return new PrepareOutcome(ActionStatus.TargetDestroyed, OperationId.None, null, Reason: "execution_host");
        if (!executionHost.Available)
            return new PrepareOutcome(ActionStatus.HostUnavailable, OperationId.None, null, Reason: "execution_host_offline");
        // Spending a host's compute is itself a right. A session that was never granted execution there
        // cannot use it as a launchpad, whatever it may do on the target.
        var executionRight = _authority.Authorize(request.Principal, request.ExecutionHost,
            CapabilityCategory.Execution, null, executionHost.Security?.Profile ?? SecurityProfile.Standard);
        if (!executionRight.Allowed)
            return new PrepareOutcome(ActionStatus.Forbidden, OperationId.None, null, Reason: "execution_host_right");

        var digest = DigestOf(request, descriptor, action.ContentDigest);
        if (LookupIdempotency(request.Principal, request.IdempotencyKey) is { } prior)
        {
            return prior.Digest != digest
                ? new PrepareOutcome(ActionStatus.IdempotencyConflict, prior.Id, null, Reason: "content")
                : new PrepareOutcome(ActionStatus.Duplicate, prior.Id, null, Reason: "already_requested");
        }
        if (_retired.Contains((request.Principal.Value, request.IdempotencyKey)))
            return new PrepareOutcome(ActionStatus.UnknownOutcome, OperationId.None, null, Reason: "idempotency_window_expired");

        // A missing target is not refused here yet: the action validates first, so that "you may not see it"
        // and "it does not exist" produce the same answer and an error cannot reveal a hidden object (§6.4).
        var targetHost = _hosts.Get(request.TargetHost);
        var profile = targetHost?.Security?.Profile ?? SecurityProfile.Standard;
        var authorization = _authority.Authorize(request.Principal, request.TargetHost,
            descriptor.RequiredCapability, descriptor.ServiceKey, profile,
            lockdown: LockedDown(request.TargetHost));
        if (!authorization.Allowed)
            // One refusal for every way of not being allowed: the code and the reason must not tell an
            // observer whether the target exists or which policy refused it (PRIM-002, AT-12).
            return new PrepareOutcome(ActionStatus.Forbidden, OperationId.None, null, Reason: "denied");

        if (_operations.Count >= _options.MaxOperations && !TryEvictFinishedOperation())
            return new PrepareOutcome(ActionStatus.LimitExceeded, OperationId.None, null, Reason: "active_operations");

        var operationId = new OperationId(++_nextOperation);
        var origin = request.OriginHost.IsNone ? request.ExecutionHost : request.OriginHost;
        var context = new ActionContext(operationId, request.Principal, request.ExecutionHost, request.TargetHost,
            request.Entity, request.Process, request.Correlation, now, origin, request.OperatorSession, request.CommandAccess);

        // Validate before the cooldown: a wrong target or missing service is the real reason an attempt
        // cannot work, and reporting "cooldown" instead would hide it (SVC-001, §6.4).
        var validation = action.Validate(context, new WorldReader(this, now));
        if (!validation.Succeeded)
        {
            Record(operationId, descriptor, request, digest, OperationState.Failed, validation.Reason ?? validation.Status.ToString());
            return new PrepareOutcome(validation.Status, operationId, null, Reason: validation.Reason);
        }

        // A missing target answers exactly like a target the caller may not touch, so probing identifiers
        // cannot reveal which of them exist (PRIM-002, AT-12).
        if (targetHost is null)
            return new PrepareOutcome(ActionStatus.Forbidden, OperationId.None, null, Reason: "denied");

        var cooldownKey = CooldownKey(request.Principal, descriptor);
        if (_cooldowns.TryGetValue(cooldownKey, out var readyAt) && readyAt > now)
            return new PrepareOutcome(ActionStatus.Cooldown, OperationId.None, null, readyAt - now, "cooldown");

        // Reach is a property of the action, not a suggestion: a target the transport cannot reach, or one
        // further than the declared range, is refused before anything is spent (PRIM-003, §8.2).
        if (_hops is not null)
        {
            var hops = _hops.Distance(origin, request.TargetHost);
            if (hops < 0 || (origin != request.ExecutionHost && _hops.Distance(request.ExecutionHost, origin) < 0))
                return new PrepareOutcome(ActionStatus.OutOfRange, OperationId.None, null, Reason: "no_route");
            if (hops > descriptor.RangeHops)
                return new PrepareOutcome(ActionStatus.OutOfRange, OperationId.None, null,
                    Reason: "range");
        }

        var compute = Reserve(request.ExecutionHost, request.Principal, ResourceKind.Compute, descriptor.ComputeCost);
        if (compute.Status != ReservationStatus.Ok)
            return new PrepareOutcome(Map(compute.Status), operationId, null, Reason: compute.Status.ToString());

        var memory = Reserve(request.ExecutionHost, request.Principal, ResourceKind.Memory, descriptor.MemoryCost);
        if (memory.Status != ReservationStatus.Ok)
        {
            if (!compute.Reservation.IsNone)
                _resources.Release(compute.Reservation, request.Principal);
            return new PrepareOutcome(Map(memory.Status), operationId, null, Reason: memory.Status.ToString());
        }

        var prepareExpiresAt = checked(now + _options.PrepareLifetimeMilliseconds);
        var prepared = new PreparedAction(operationId, context, action, authorization.Token,
            compute.Reservation, memory.Reservation, prepareExpiresAt);
        Record(operationId, descriptor, request, digest, OperationState.Preparing, null,
            compute.Reservation, memory.Reservation, prepareExpiresAt, authorization.Token.Grant);
        _prepared.Add((prepared.PrepareExpiresAtMilliseconds, operationId.Value));
        return new PrepareOutcome(ActionStatus.Prepared, operationId, prepared);
    }

    /// <summary>
    /// Steps 4–6: recheck the grant at the commit boundary, run the authoritative change, spend the
    /// reserves and start the cooldown. A revocation ordered before this call stops the commit.
    /// </summary>
    public ActionOutcome Commit(PreparedAction prepared)
    {
        ArgumentNullException.ThrowIfNull(prepared);
        var operationId = prepared.OperationId;
        var descriptor = prepared.Action.Descriptor;
        if (!_operations.TryGetValue(operationId.Value, out var record) || record.State != OperationState.Preparing)
            return new ActionOutcome(ActionStatus.InvalidState, operationId, descriptor.Kind, descriptor.Category,
                Reason: "not_prepared");

        // A grant is rechecked at the commit boundary. An implicit grant has no token to recheck, so the
        // decision is repeated: revocation and a changed policy must stop the commit either way (SVC-003).
        var fence = prepared.Token.IsNone
            ? RecheckImplicit(prepared)
            : _authority.Recheck(prepared.Token);
        if (fence != AuthorizationStatus.Ok)
        {
            Cancel(prepared, fence.ToString());
            return new ActionOutcome(ActionStatus.Forbidden, operationId, descriptor.Kind, descriptor.Category,
                Reason: fence.ToString());
        }

        record.State = OperationState.Executing;
        _prepared.Remove((prepared.PrepareExpiresAtMilliseconds, operationId.Value));

        // A remote action only dispatches here. Its authoritative change happens at the target, so the
        // operation stays accepted until the target answers or the deadline passes.
        if (prepared.Action is IRemoteGameAction remote)
        {
            if (_transport is null)
            {
                ReleaseReserves(prepared);
                ClearReserves(record);
                record.State = OperationState.Failed;
                record.Reason = "no_transport";
                RememberCompletion(record, _clock.NowMilliseconds);
                return new ActionOutcome(ActionStatus.InvalidState, operationId, descriptor.Kind,
                    descriptor.Category, Reason: "no_transport");
            }
            var dispatched = remote.Dispatch(prepared.Context,
                new DispatchScope(this, prepared.Context, _transport, _hosts.Get(prepared.Context.TargetHost)));
            if (!dispatched.Accepted)
            {
                ReleaseReserves(prepared);
                ClearReserves(record);
                record.State = dispatched.Status == ActionStatus.UnknownOutcome
                    ? OperationState.UnknownOutcome : OperationState.Failed;
                record.Reason = dispatched.Reason ?? dispatched.Status.ToString();
                RememberCompletion(record, _clock.NowMilliseconds);
                return new ActionOutcome(dispatched.Status, operationId, descriptor.Kind, descriptor.Category,
                    Reason: record.Reason);
            }
            ConsumeReserves(prepared);
            ClearReserves(record);
            record.State = OperationState.InTransit;
            record.Result = dispatched.Result;
            record.InTransitDeadline = dispatched.TransportOwnsCompletion ? long.MaxValue
                : _clock.NowMilliseconds + _options.RemoteTimeoutMilliseconds;
            StartCooldown(prepared.Context.Principal, descriptor);
            return new ActionOutcome(ActionStatus.Accepted, operationId, descriptor.Kind, descriptor.Category,
                Result: dispatched.Result);
        }

        var executed = prepared.Action.Commit(prepared.Context, new MutationScope(this, prepared.Context));
        if (!executed.Succeeded)
        {
            ReleaseReserves(prepared);
            ClearReserves(record);
            record.State = OperationState.Failed;
            record.Reason = executed.Reason ?? executed.Status.ToString();
            RememberCompletion(record, _clock.NowMilliseconds);
            return new ActionOutcome(executed.Status, operationId, descriptor.Kind, descriptor.Category,
                Reason: record.Reason);
        }

        ConsumeReserves(prepared);
        ClearReserves(record);
        record.State = OperationState.Committed;
        record.Result = executed.Result;
        RememberCompletion(record, _clock.NowMilliseconds);
        StartCooldown(prepared.Context.Principal, descriptor);
        return new ActionOutcome(ActionStatus.Committed, operationId, descriptor.Kind, descriptor.Category,
            Result: executed.Result);
    }

    /// <summary>
    /// Finalizes an accepted remote operation with what the target reported. A lost or timed-out answer is
    /// never turned into a success, and the same answer applied twice changes nothing.
    /// </summary>
    public ActionOutcome Complete(OperationId id, ActionStatus status, string? reason = null, string? result = null)
    {
        var kind = ActionKind.Command;
        var category = ActionCategory.Execution;
        if (!_operations.TryGetValue(id.Value, out var record))
            return new ActionOutcome(ActionStatus.InvalidState, id, kind, category, Reason: "unknown_operation");
        kind = record.Descriptor.Kind;
        category = record.Descriptor.Category;
        if (record.State != OperationState.InTransit)
            return new ActionOutcome(ActionStatus.InvalidState, id, kind, category, Reason: "not_in_transit");
        record.State = status switch
        {
            ActionStatus.Committed or ActionStatus.Ok => OperationState.Committed,
            ActionStatus.Cancelled => OperationState.Cancelled,
            ActionStatus.UnknownOutcome => OperationState.UnknownOutcome,
            _ => OperationState.Failed
        };
        record.Reason = reason;
        record.Result = result ?? record.Result;
        RememberCompletion(record, _clock.NowMilliseconds);
        return new ActionOutcome(status, id, kind, category, Reason: reason, Result: record.Result);
    }

    /// <summary>
    /// Ends accepted operations whose answer never arrived as an unknown outcome. They are never repeated:
    /// the caller learns that the effect may or may not have happened.
    /// </summary>
    public int ExpireRemote(long nowMilliseconds)
    {
        var expired = 0;
        foreach (var record in _operations.Values.ToArray())
        {
            if (record.State != OperationState.InTransit || record.InTransitDeadline > nowMilliseconds)
                continue;
            record.State = OperationState.UnknownOutcome;
            record.Reason = "unknown_outcome";
            RememberCompletion(record, nowMilliseconds);
            expired++;
        }
        return expired;
    }

    private void StartCooldown(PrincipalId principal, ActionDescriptor descriptor)
    {
        if (descriptor.CooldownMilliseconds > 0)
            _cooldowns[CooldownKey(principal, descriptor)] = _clock.NowMilliseconds + descriptor.CooldownMilliseconds;
    }

    /// <summary>Cancels a prepared operation before commit. Its reserves return and its cooldown never starts.</summary>
    public ActionOutcome Cancel(PreparedAction prepared, string? reason = null)
    {
        ArgumentNullException.ThrowIfNull(prepared);
        var descriptor = prepared.Action.Descriptor;
        if (!_operations.TryGetValue(prepared.OperationId.Value, out var record) ||
            record.State != OperationState.Preparing)
            return new ActionOutcome(ActionStatus.InvalidState, prepared.OperationId, descriptor.Kind,
                descriptor.Category, Reason: "not_prepared");
        ReleaseReserves(prepared);
        ClearReserves(record);
        record.State = OperationState.Cancelled;
        record.Reason = reason ?? "cancelled";
        RememberCompletion(record, _clock.NowMilliseconds);
        _prepared.Remove((prepared.PrepareExpiresAtMilliseconds, prepared.OperationId.Value));
        return new ActionOutcome(ActionStatus.Cancelled, prepared.OperationId, descriptor.Kind, descriptor.Category,
            Reason: reason ?? "cancelled");
    }

    /// <summary>Cancels every prepared operation whose window elapsed. Called by the owner with game time.</summary>
    public int ExpirePrepared(long nowMilliseconds)
    {
        var expired = 0;
        while (_prepared.Count > 0 && _prepared.Min.At <= nowMilliseconds)
        {
            var at = _prepared.Min;
            _prepared.Remove(at);
            if (!_operations.TryGetValue(at.Operation, out var record) || record.State != OperationState.Preparing)
                continue;
            ReclaimReserves(record);
            record.State = OperationState.Cancelled;
            record.Reason = "prepare_timeout";
            RememberCompletion(record, nowMilliseconds);
            expired++;
        }
        return expired;
    }

    /// <summary>Cancels every operation a principal prepared but did not commit, for example when it disconnects.</summary>
    public int CancelPrincipal(PrincipalId principal, string reason)
    {
        var cancelled = 0;
        foreach (var record in _operations.Values.ToArray())
        {
            if (record.Principal != principal || record.State != OperationState.Preparing)
                continue;
            ReclaimReserves(record);
            record.State = OperationState.Cancelled;
            record.Reason = reason;
            RememberCompletion(record, _clock.NowMilliseconds);
            cancelled++;
        }
        return cancelled;
    }

    /// <summary>
    /// Cancels prepared work owned by one operator session only. Grants or operations of the same principal
    /// from another source are untouched (D-033 session boundary).
    /// </summary>
    public int CancelSession(PrincipalId principal, long operatorSession, string reason)
    {
        var cancelled = 0;
        foreach (var record in _operations.Values.ToArray())
        {
            if (record.Principal != principal || record.OperatorSession != operatorSession ||
                record.State != OperationState.Preparing)
                continue;
            ReclaimReserves(record);
            record.State = OperationState.Cancelled;
            record.Reason = reason;
            RememberCompletion(record, _clock.NowMilliseconds);
            cancelled++;
        }
        return cancelled;
    }

    /// <summary>Cancels prepared operations that name a host as their target, for example when it is destroyed.</summary>
    public int CancelTarget(HostId target, string reason)
    {
        var cancelled = 0;
        foreach (var record in _operations.Values.ToArray())
        {
            if (record.State != OperationState.Preparing || record.TargetHost != target)
                continue;
            ReclaimReserves(record);
            record.State = OperationState.Cancelled;
            record.Reason = reason;
            RememberCompletion(record, _clock.NowMilliseconds);
            cancelled++;
        }
        return cancelled;
    }

    /// <summary>
    /// Closes preparations authorized by the revoked grant. The transport owns dispatched operations.
    /// </summary>
    public int CancelRevoked(GrantId grant, string reason)
    {
        if (grant.IsNone)
            return 0;
        var cancelled = 0;
        foreach (var record in _operations.Values.ToArray())
        {
            if (record.State != OperationState.Preparing || record.PreparedGrant != grant)
                continue;
            ReclaimReserves(record);
            _prepared.Remove((record.PrepareExpiresAt, record.Id.Value));
            record.State = OperationState.Cancelled;
            record.Reason = reason;
            RememberCompletion(record, _clock.NowMilliseconds);
            cancelled++;
        }
        return cancelled;
    }

    /// <summary>The principal that started an operation, or none when it is not this runtime's.</summary>
    public PrincipalId OwnerOf(OperationId id) =>
        _operations.TryGetValue(id.Value, out var record) ? record.Principal : PrincipalId.None;

    public bool WaitingOnTransport(OperationId id) =>
        _operations.TryGetValue(id.Value, out var record) &&
        record.State == OperationState.InTransit && record.InTransitDeadline == long.MaxValue;

    public ActionOutcome? Operation(OperationId id)
    {
        if (!_operations.TryGetValue(id.Value, out var record))
            return null;
        return new ActionOutcome(MapState(record.State), record.Id, record.Descriptor.Kind,
            record.Descriptor.Category, Reason: record.Reason, Result: record.Result);
    }

    /// <summary>Bounded history, newest first, for the events tab.</summary>
    public ActionOutcome[] Recent(int limit, PrincipalId owner = default, long? operatorSession = null)
    {
        return _operations.Values
            .Where(record => (owner.IsNone || record.Principal == owner) &&
                (!operatorSession.HasValue || record.OperatorSession == operatorSession.Value))
            .OrderByDescending(record => record.ProgressOrder)
            .Take(limit)
            .Select(record => new ActionOutcome(MapState(record.State), record.Id, record.Descriptor.Kind,
                record.Descriptor.Category, Reason: record.Reason, Result: record.Result))
            .ToArray();
    }

    /// <summary>
    /// The operations of one principal, newest first, with the hosts they went between and when they ended.
    /// A request to a host the observer may not see is still its own request, so it is reported to its owner
    /// and to nobody else (§15.3).
    /// </summary>
    public ActionTrace[] RecentTraces(PrincipalId principal, int limit, long? operatorSession = null)
    {
        if (principal.IsNone || limit <= 0)
            return [];
        var result = new List<ActionTrace>(Math.Min(limit, 32));
        foreach (var record in _operations.Values.OrderByDescending(record => record.ProgressOrder))
        {
            if (result.Count >= limit)
                break;
            if (record.Principal != principal ||
                (operatorSession.HasValue && record.OperatorSession != operatorSession.Value))
                continue;
            result.Add(new ActionTrace(record.Id, record.Descriptor.Kind, record.Descriptor.Category,
                MapState(record.State), record.ExecutionHost, record.TargetHost, record.CreatedAt,
                record.CompletedAt, record.Reason));
        }
        return result.ToArray();
    }

    /// <summary>
    /// Publishes an event a program produced. A program speaks in its own namespace only: a topic outside
    /// <c>program.</c> is prefixed rather than accepted, so a script cannot forge a system event such as
    /// the alarm topic by naming it (PRIM-004, AT-18).
    /// </summary>
    public void PublishProgramEvent(string topic, string payload) =>
        EmitEvent(topic.StartsWith("program.", StringComparison.Ordinal) ? topic : "program." + topic, payload);

    /// <summary>Events discarded because the bounded queue was full. Non-zero is a finding, not noise.</summary>
    public long DroppedEvents { get; private set; }

    /// <summary>Drains the events produced by committed actions. The owner publishes them after commit.</summary>
    public ActionEvent[] DrainEvents()
    {
        if (_events.Count == 0)
            return [];
        var drained = new ActionEvent[_events.Count];
        var index = 0;
        while (_events.Count > 0)
            drained[index++] = _events.Dequeue();
        return drained;
    }

    internal EffectInstance[] EffectsReader(HostId target, int limit) => _effects?.On(target, limit) ?? [];

    private static (ReservationStatus Status, ReservationId Reservation) ReserveDefault() =>
        (ReservationStatus.Ok, ReservationId.None);

    private (ReservationStatus Status, ReservationId Reservation) Reserve(HostId host, PrincipalId principal,
        ResourceKind kind, int amount)
    {
        if (amount <= 0)
            return ReserveDefault();
        var result = kind == ResourceKind.Compute
            ? _resources.ReserveCompute(host, principal, amount, _options.PrepareLifetimeMilliseconds)
            : _resources.ReserveMemory(host, principal, amount, _options.PrepareLifetimeMilliseconds);
        return (result.Status, result.Reservation?.Id ?? ReservationId.None);
    }

    private OperationRecord? LookupIdempotency(PrincipalId principal, string key) =>
        _idempotency.TryGetValue((principal.Value, key), out var id) && _operations.TryGetValue(id, out var record)
            ? record
            : null;

    private void ConsumeReserves(PreparedAction prepared)
    {
        if (!prepared.ComputeReservation.IsNone)
            _resources.Consume(prepared.ComputeReservation);
        if (!prepared.MemoryReservation.IsNone)
            _resources.Consume(prepared.MemoryReservation);
    }

    private void ReleaseReserves(PreparedAction prepared)
    {
        if (!prepared.ComputeReservation.IsNone)
            _resources.Release(prepared.ComputeReservation, prepared.Context.Principal);
        if (!prepared.MemoryReservation.IsNone)
            _resources.Release(prepared.MemoryReservation, prepared.Context.Principal);
    }

    /// <summary>
    /// Returns the holds of one cancelled operation. Release is idempotent, and only this operation's own
    /// reservations are named: a principal may have several operations prepared on the same host, and
    /// releasing all of them would let a neighbour commit for free (RES-001, SVC-002).
    /// </summary>
    private void ReclaimReserves(OperationRecord record)
    {
        if (!record.ComputeReservation.IsNone)
            _resources.Release(record.ComputeReservation, record.Principal);
        if (!record.MemoryReservation.IsNone)
            _resources.Release(record.MemoryReservation, record.Principal);
        ClearReserves(record);
    }

    private static void ClearReserves(OperationRecord record)
    {
        record.ComputeReservation = ReservationId.None;
        record.MemoryReservation = ReservationId.None;
    }

    private void Record(OperationId id, ActionDescriptor descriptor, in ActionRequest request, string digest,
        OperationState state, string? reason, ReservationId computeReservation = default,
        ReservationId memoryReservation = default, long prepareExpiresAt = 0, GrantId preparedGrant = default)
    {
        var now = _clock.NowMilliseconds;
        var record = new OperationRecord(id, descriptor, request, digest, now)
        {
            State = state,
            Reason = reason,
            PreparedGrant = preparedGrant,
            ComputeReservation = computeReservation,
            MemoryReservation = memoryReservation,
            PrepareExpiresAt = prepareExpiresAt,
            ProgressOrder = ++_progressOrder
        };
        _operations[id.Value] = record;
        _idempotency[(request.Principal.Value, request.IdempotencyKey)] = id.Value;
        if (state == OperationState.Failed)
            RememberCompletion(record, now);
    }

    private void RememberCompletion(OperationRecord record, long now)
    {
        record.CompletedAt = now;
        record.ProgressOrder = ++_progressOrder;
        _finishedOrder.Enqueue(record.Id.Value);
    }

    private bool TryEvictFinishedOperation()
    {
        if (!_finishedOrder.TryDequeue(out var oldest))
            return false;

        var evicted = _operations[oldest];
        _operations.Remove(oldest);
        _idempotency.Remove((evicted.Principal.Value, evicted.IdempotencyKey));
        if (_options.MaxRetiredIdempotencyKeys > 0)
        {
            if (_retired.Count >= _options.MaxRetiredIdempotencyKeys)
                _retired.Remove(_retiredOrder.Dequeue());
            var key = (evicted.Principal.Value, evicted.IdempotencyKey);
            _retired.Add(key);
            _retiredOrder.Enqueue(key);
        }
        return true;
    }

    /// <summary>
    /// The commit-time decision for an operation that was allowed by the host profile rather than by a grant.
    /// </summary>
    private AuthorizationStatus RecheckImplicit(PreparedAction prepared)
    {
        var descriptor = prepared.Action.Descriptor;
        var host = _hosts.Get(prepared.Context.TargetHost);
        if (host is null)
            return AuthorizationStatus.Denied;
        var profile = host.Security?.Profile ?? SecurityProfile.Standard;
        var check = _authority.Authorize(prepared.Context.Principal, prepared.Context.TargetHost,
            descriptor.RequiredCapability, descriptor.ServiceKey, profile,
            lockdown: LockedDown(prepared.Context.TargetHost));
        return check.Allowed ? AuthorizationStatus.Ok : check.Status;
    }

    private static string CooldownKey(PrincipalId principal, ActionDescriptor descriptor) =>
        $"{principal.Value}|{descriptor.CooldownGroup}";

    private static string DigestOf(in ActionRequest request, ActionDescriptor descriptor, string contentDigest)
    {
        var text = string.Create(CultureInfo.InvariantCulture,
            $"{request.Principal.Value}|{descriptor.Id}|{descriptor.Version}|{request.OperatorSession}|{request.ExecutionHost.Value}|{request.OriginHost.Value}|{request.TargetHost.Value}|{contentDigest}");
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    private static bool IsValidId(string? value) =>
        value is { Length: > 0 and <= 96 } && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-' or ':');

    private static ActionStatus Map(ReservationStatus status) => status switch
    {
        ReservationStatus.Ok => ActionStatus.Ok,
        ReservationStatus.InsufficientCompute => ActionStatus.InsufficientCompute,
        ReservationStatus.InsufficientMemory => ActionStatus.InsufficientMemory,
        ReservationStatus.UnknownHost => ActionStatus.TargetDestroyed,
        _ => ActionStatus.Rejected
    };

    private static ActionStatus MapState(OperationState state) => state switch
    {
        OperationState.Committed or OperationState.Completed => ActionStatus.Committed,
        OperationState.Cancelled => ActionStatus.Cancelled,
        OperationState.InTransit => ActionStatus.Accepted,
        OperationState.UnknownOutcome => ActionStatus.UnknownOutcome,
        OperationState.Preparing or OperationState.Executing => ActionStatus.Prepared,
        _ => ActionStatus.Rejected
    };

    private sealed class WorldReader(ActionPipeline pipeline, long now) : INetRunWorldReader
    {
        public long NowMilliseconds => now;

        public HostSnapshot? Host(HostId host) => pipeline._hosts.Get(host);

        public ResourceSnapshot? Resources(HostId host) => pipeline._resources.Snapshot(host);

        public EffectInstance[] Effects(HostId target, int limit) => pipeline.EffectsReader(target, limit);
        public AgentSnapshot[] Agents(HostId host, int limit) => pipeline._agents?.On(host, limit) ?? [];

        public KnowledgeLevel KnowledgeOf(PrincipalId principal, HostId host) =>
            pipeline._knowledge?.Level(principal, host) ?? KnowledgeLevel.Unknown;

        public bool Knows(PrincipalId principal, HostId host, KnowledgeLevel level) =>
            pipeline._knowledge?.Holds(principal, host, level) ?? false;

        public HostSnapshot[] VisibleHosts(PrincipalId principal, int limit, HostId origin = default, int radius = 0)
        {
            if (principal.IsNone || limit <= 0)
                return [];
            // The registry is asked for a bounded page; each candidate is then checked against the same
            // authority that guards a direct call, so a filtered list and a refused call always agree.
            var network = !origin.IsNone ? pipeline._hops as IHostNeighborhood : null;
            var candidates = network is not null
                ? pipeline._hosts.InNeighborhood(network.ReachableNodes(origin, radius))
                : pipeline._hosts.All(Math.Min(limit * 4, 1_024));
            var visible = new List<HostSnapshot>(limit);
            foreach (var host in candidates)
            {
                if (visible.Count >= limit)
                    break;
                var profile = host.Security?.Profile ?? SecurityProfile.Standard;
                if (host.Available &&
                    pipeline._authority.Authorize(principal, host.Id, CapabilityCategory.Discovery, null, profile).Allowed &&
                    (network?.CanDiscover(principal, host) ?? true))
                    visible.Add(host);
            }
            return visible.ToArray();
        }
    }

    private sealed class DispatchScope(ActionPipeline pipeline, ActionContext context, INetRunTransport transport,
        HostSnapshot? target) : INetRunDispatchScope
    {
        public HostId TargetHost => context.TargetHost;

        public HostSnapshot? TargetHostSnapshot => target;

        public PrincipalId Principal => context.Principal;

        public long NowMilliseconds => pipeline._clock.NowMilliseconds;

        public RemoteDispatch Send(string serviceType, string instance, string command, string idempotencyKey,
            string argumentsJson) =>
            transport.Send(context, serviceType, instance, command, idempotencyKey, argumentsJson);
    }

    private AlertRegistry? _alerts;

    /// <summary>Whether the host raised its own alert to Lockdown (§9.3): ordinary authority then stops.</summary>
    private bool LockedDown(HostId host) =>
        (_alerts?.Level(host) ?? HostAlertLevel.Normal) >= HostAlertLevel.Lockdown;

    private sealed class MutationScope(ActionPipeline pipeline, ActionContext context) : INetRunMutationScope
    {
        public HostId TargetHost => context.TargetHost;

        public PrincipalId Principal => context.Principal;

        public long NowMilliseconds => pipeline._clock.NowMilliseconds;

        public INetRunWorldReader World => new WorldReader(pipeline, pipeline._clock.NowMilliseconds);

        public int PurgeAgents(HostId host) => pipeline._agents?.Purge(host) ?? 0;

        public EffectResult ApplyEffect(EffectKind kind, HostId target, int magnitude, int durationMilliseconds,
            string origin) =>
            pipeline._effects?.Apply(kind, target, context.Principal, magnitude, durationMilliseconds, origin)
            ?? new EffectResult(EffectStatus.UnknownKind, null);

        public void Emit(string topic, string payload) => pipeline.EmitEvent(topic, payload);

        public void Remember(HostId host, KnowledgeLevel level, int confidence) =>
            pipeline._knowledge?.Remember(context.Principal, host, level, confidence);

        public void RememberFor(PrincipalId observer, HostId host, KnowledgeLevel level, int confidence)
        {
            if (observer.IsNone)
                return;
            pipeline._knowledge?.Remember(observer, host, level, confidence);
        }

        public HostAlertLevel AlertLevel() =>
            pipeline._alerts?.Level(context.TargetHost) ?? HostAlertLevel.Normal;

        public HostAlertLevel RaiseAlert(int steps, string reason) =>
            pipeline._alerts?.Raise(context.TargetHost, steps, reason).Level ?? HostAlertLevel.Normal;

        public AuthorizationResult GrantCapability(CapabilityCategory category, string? serviceKey,
            long lifetimeMilliseconds, GrantSource source) =>
            pipeline._authority.Grant(context.Principal, context.TargetHost, category, serviceKey,
                lifetimeMilliseconds, source, PrincipalId.None);
    }

    private void EmitEvent(string topic, string payload)
    {
        if (string.IsNullOrEmpty(topic))
            return;
        // The queue is bounded and the oldest event is dropped when it is full. The drop is counted so the
        // owner can see it instead of a silently lost event being taken for delivered (ARCH-004).
        _events.Enqueue(new ActionEvent(topic, payload, OperationId.None, _clock.NowMilliseconds));
        while (_events.Count > _options.MaxPendingEvents)
        {
            _events.Dequeue();
            DroppedEvents++;
        }
    }
}
