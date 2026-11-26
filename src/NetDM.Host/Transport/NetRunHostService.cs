using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NetDM.Core;
using NetDM.Services;
using NetRun.Core;

namespace NetDM.Host.Transport;

/// <summary>
/// The owner of the NETRUN domain inside the Host process (ADR-0002). All access is serialized through
/// one gate, exactly like <c>ServiceRuntime</c>: the domain is not thread-safe by design, because a
/// single logical writer is what keeps its composed invariants true. The gate is never held across an
/// await or IPC I/O.
/// </summary>
internal sealed partial class NetRunHostService :  BackgroundService, INetRunTransport, IHopDistance, IRoutePlanner, IAgentNetwork
{
    /// <summary>NETRUN reads the same monotonic quantum clock as the transport, in milliseconds.</summary>
    private sealed class QuantumClock(GameNetworkService game) : ISimulationClock
    {
        public long NowMilliseconds => game.CurrentTick * 100;
    }

    private readonly NetRunRuntime _runtime;
    private readonly ISimulationClock _clock;
    private readonly GameNetworkService _game;
    private readonly ILogger<NetRunHostService> _log;
    private readonly Dictionary<string, PrincipalId> _principals = new(StringComparer.Ordinal);
    private readonly Dictionary<ulong, EndpointKey> _endpoints = [];
    private readonly object _gate = new();
    private long _ticks;
    private long _faults;

    // Lock order: this gate, then the transport session gate, then the service runtime gate. Nothing in
    // the transport knows about NETRUN, so the order cannot be reversed.
    public NetRunHostService(GameNetworkService game, ILogger<NetRunHostService> log)
    {
        ArgumentNullException.ThrowIfNull(game);
        ArgumentNullException.ThrowIfNull(log);
        _game = game;
        _log = log;
        _clock = new QuantumClock(game);
        _runtime = new NetRunRuntime(_clock);
        _runtime.Actions.AttachTransport(this);
        _runtime.Actions.AttachRange(this);
        _runtime.AttachRoutePlanner(this);
        _runtime.Agents.AttachNetwork(this);
    }

    public long TickCount => Volatile.Read(ref _ticks);

    /// <summary>Ticks that ended in a domain exception. Non-zero is a defect, never normal traffic.</summary>
    public long FaultCount => Volatile.Read(ref _faults);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(100));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                lock (_gate)
                {
                    try
                    {
                        _runtime.Tick();
                        Interlocked.Increment(ref _ticks);
                    }
                    catch (Exception failure)
                    {
                        // One domain tick failing must not stop the Host process: the transport, the round
                        // and the other subsystems keep running, and the fault is counted and logged so it
                        // is diagnosed instead of appearing as a dead server (§18.2, BRIDGE-001).
                        Interlocked.Increment(ref _faults);
                        _log.LogError(failure, "NETRUN tick {Tick} failed; the domain continues with the next quantum.",
                            Volatile.Read(ref _ticks));
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown.
        }
    }

    /// <summary>Maps a stable name from the game world to one principal for the round.</summary>
    public PrincipalId Principal(string name)
    {
        lock (_gate)
        {
            if (_principals.TryGetValue(name, out var existing))
                return existing;
            if (_principals.Count >= 65_536)
                return PrincipalId.None;
            var created = _runtime.NewPrincipal();
            if (created.IsNone)
                return PrincipalId.None;
            _principals[name] = created;
            return created;
        }
    }

    public HostResult RegisterHost(HostDefinition definition)
    {
        lock (_gate)
            return _runtime.RegisterHost(definition);
    }

    public HostResult DestroyHost(HostId id, HostGeneration generation)
    {
        lock (_gate)
            return _runtime.DestroyHost(id, generation);
    }

    public HostResult SetLifecycle(HostId id, HostGeneration generation, bool powered, bool operational)
    {
        lock (_gate)
            return _runtime.SetHostLifecycle(id, generation, powered, operational);
    }

    public AuthorizationResult Grant(PrincipalId subject, HostId target, CapabilityCategory category,
        string? serviceKey, long lifetimeMilliseconds)
    {
        lock (_gate)
            return _runtime.Authority.Grant(subject, target, category, serviceKey, lifetimeMilliseconds,
                GrantSource.Granted, PrincipalId.None);
    }

    public AuthorizationStatus Revoke(GrantId grant)
    {
        lock (_gate)
            return _runtime.Authority.Revoke(grant);
    }

    public ActionDescriptor[] Actions(int limit)
    {
        lock (_gate)
            return _runtime.Actions.Catalogue(limit);
    }

    /// <summary>
    /// Binds a principal to the network endpoint that speaks for it. A remote action travels as that
    /// endpoint, so the transport authorizes the same identity the domain authorized. The endpoint itself
    /// is attached to a node by the world, not here.
    /// </summary>
    public ServiceStatus BindEndpoint(PrincipalId principal, EndpointKey endpoint)
    {
        if (principal.IsNone || string.IsNullOrEmpty(endpoint.Id))
            return ServiceStatus.InvalidRequest;
        lock (_gate)
            _endpoints[principal.Value] = endpoint;
        return ServiceStatus.Ok;
    }

    /// <summary>
    /// Carries a remote action over NETDM. Admission here means the command was accepted by the service
    /// runtime for physical delivery; it does not mean the door moved (G-001, SVC-002).
    /// </summary>
    public RemoteDispatch Send(in ActionContext context, string serviceType, string instance, string command,
        string idempotencyKey, string argumentsJson)
    {
        EndpointKey initiator;
        lock (_gate)
        {
            if (!_endpoints.TryGetValue(context.Principal.Value, out initiator))
                return new RemoteDispatch(ActionStatus.Forbidden, "no_endpoint");
        }
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(argumentsJson);
        }
        catch (JsonException)
        {
            return new RemoteDispatch(ActionStatus.InvalidRequest, "arguments");
        }
        using (document)
        {
            var result = _game.Invoke(initiator, instance, command, idempotencyKey, document.RootElement,
                null, PacketTrafficClass.Interactive);
            return result.Status switch
            {
                ServiceStatus.Ok => new RemoteDispatch(ActionStatus.Accepted),
                ServiceStatus.Duplicate => new RemoteDispatch(ActionStatus.Accepted, "duplicate"),
                ServiceStatus.Forbidden => new RemoteDispatch(ActionStatus.Forbidden, "forbidden"),
                ServiceStatus.UnknownEndpoint => new RemoteDispatch(ActionStatus.Forbidden, "unknown_endpoint"),
                ServiceStatus.UnknownNode => new RemoteDispatch(ActionStatus.TargetDestroyed, "no_route"),
                ServiceStatus.UnknownService => new RemoteDispatch(ActionStatus.TargetDestroyed, "unknown_service"),
                ServiceStatus.UnknownCommand => new RemoteDispatch(ActionStatus.InvalidState, "unknown_command"),
                ServiceStatus.IdempotencyConflict => new RemoteDispatch(ActionStatus.IdempotencyConflict, "idempotency"),
                ServiceStatus.Busy => new RemoteDispatch(ActionStatus.Rejected, "busy"),
                ServiceStatus.LimitExceeded => new RemoteDispatch(ActionStatus.LimitExceeded, "limit"),
                _ => new RemoteDispatch(ActionStatus.Rejected, result.Status.ToString())
            };
        }
    }

    /// <summary>
    /// Imports program text and starts it as the named principal. The text carries no identity, no rights and
    /// no host from another round: the owner and the execution host come from here, and the pipeline checks
    /// every invoked action again (SCRIPT-003, AT-27).
    /// </summary>
    public (ProgramStatus Status, string? Reason, ProcessId Process, string? Name, string? Digest) StartProgram(
        string principalName, string text, HostId executionHost, string programName, bool confirm)
    {
        lock (_gate)
        {
            var principal = PrincipalLocked(principalName);
            if (principal.IsNone)
                return (ProgramStatus.InvalidDefinition, "principal", ProcessId.None, null, null);
            var host = _runtime.Hosts.Get(executionHost);
            if (host is not { Available: true })
                return (ProgramStatus.InvalidDefinition, "execution_host", ProcessId.None, null, null);
            // Starting a program spends the host's capacity, so it is a use of that host in its own right;
            // every action the program then invokes is authorized again at commit (SEC-001).
            var profile = host.Security?.Profile ?? SecurityProfile.Standard;
            if (!_runtime.Authority.Authorize(principal, executionHost, CapabilityCategory.Execution, null, profile).Allowed)
                return (ProgramStatus.Forbidden, "execution_host_right", ProcessId.None, null, null);
            var parsed = ProgramSource.TryParse(text, out var source, out var parseError);
            if (parsed != ProgramStatus.Ok || source is null)
                return (parsed == ProgramStatus.Ok ? ProgramStatus.InvalidDefinition : parsed,
                    parseError ?? "source", ProcessId.None, null, null);
            var name = string.IsNullOrEmpty(programName) ? source.Name : programName;
            if (string.IsNullOrEmpty(name) || name.Length > 64)
                return (ProgramStatus.InvalidDefinition, "name", ProcessId.None, null, null);
            // Import is not deployment (SCRIPT-003): without a confirmation the text is compiled and described,
            // and nothing runs. The caller deploys it as a second, explicit step, which revalidates everything.
            var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
            if (!confirm)
                return (ProgramStatus.InvalidDefinition, "confirmation_required", ProcessId.None, name, digest);
            var definition = new ProgramDefinition(name, executionHost, source.Steps, source.InstructionBudget);
            var started = _runtime.Programs.Start(principal, definition);
            return (started.Status, started.Reason, started.Process,
                started.Status == ProgramStatus.Ok ? name : null, digest);
        }
    }

    /// <summary>Stops a program the caller owns. A program of somebody else is not even visible here.</summary>
    public ProgramStatus StopProgram(string principalName, ProcessId process)
    {
        lock (_gate)
        {
            var snapshot = _runtime.Programs.Peek(process);
            if (snapshot is null)
                return ProgramStatus.UnknownProgram;
            var principal = PrincipalLocked(principalName);
            if (snapshot.Owner != principal)
                return ProgramStatus.NotRunning;
            return _runtime.Programs.Cancel(process).Status;
        }
    }

    /// <summary>
    /// Distance in hops as the transport sees it. A host that declares no network position cannot be placed,
    /// so its distance is unknown and the pipeline allows the action for the host it is launched from; two
    /// placed hosts are measured on the published graph, and an unreachable pair is refused.
    /// </summary>
    public int Distance(HostId from, HostId to)
    {
        if (from == to)
            return 0;
        var fromNode = _runtime.Hosts.Get(from)?.Network?.Node;
        var toNode = _runtime.Hosts.Get(to)?.Network?.Node;
        if (fromNode is null || toNode is null)
            return 0;
        var route = FindRoute(fromNode.Value, toNode.Value);
        return route is { } found ? found : -1;
    }

    /// <summary>
    /// Plans travel between two placed hosts: the route the transport finds, priced at one second per hop. An
    /// unplaced host or an unreachable pair has no plan, and a presence then cannot move there (§8.1).
    /// </summary>
    public RoutePlan? Plan(HostId from, HostId to)
    {
        if (from == to)
            return new RoutePlan(0, 0);
        var fromNode = _runtime.Hosts.Get(from)?.Network?.Node;
        var toNode = _runtime.Hosts.Get(to)?.Network?.Node;
        if (fromNode is null || toNode is null)
            return null;
        if (FindRoute(fromNode.Value, toNode.Value) is not { } hops)
            return null;
        return new RoutePlan(hops, (long)hops * 1_000);
    }

    /// <summary>
    /// Hops between two placed nodes, or null when no route exists. A cable link carries traffic both ways, so a
    /// route published in one direction still connects the pair.
    /// </summary>
    private int? FindRoute(NetDM.Core.NodeId from, NetDM.Core.NodeId to)
    {
        var physical = _game.Snapshot.Physical;
        var route = Router.Find(physical, from, to);
        if (!route.Found || route.Path.Count < 2)
            route = Router.Find(physical, to, from);
        return route.Found && route.Path.Count >= 2 ? route.Path.Count - 1 : null;
    }

    /// <summary>
    /// Hosts adjacent to this one on the published graph. A virus spreads only where a cable already runs, so
    /// its reach is the network's reach (§12.1); a host without a node has no neighbours.
    /// </summary>
    public HostId[] Neighbours(HostId host)
    {
        var node = _runtime.Hosts.Get(host)?.Network?.Node;
        if (node is null)
            return [];
        var physical = _game.Snapshot.Physical;
        if (!physical.Nodes.TryGetValue(node.Value, out var placed))
            return [];
        var result = new List<HostId>();
        foreach (var neighbour in placed.Links.Keys)
            foreach (var candidate in _runtime.Hosts.All(4_096))
                if (candidate.Network?.Node == neighbour)
                    result.Add(candidate.Id);
        return [.. result.Distinct()];
    }

    /// <summary>Finalizes an accepted remote operation with what the world reported.</summary>
    public ActionOutcome Complete(OperationId operation, ActionStatus status, string? reason, string? result)
    {
        lock (_gate)
            return _runtime.Actions.Complete(operation, status, reason, result);
    }

    /// <summary>Runs one registered action through the pipeline for a named principal.</summary>
    public ActionOutcome Execute(string principalName, string actionId, HostId executionHost, HostId targetHost,
        string idempotencyKey, IdentityId identity = default, ulong controlGeneration = 0)
    {
        lock (_gate)
        {
            var principal = PrincipalLocked(principalName);
            if (principal.IsNone)
                return new ActionOutcome(ActionStatus.InvalidRequest, OperationId.None, ActionKind.Query,
                    ActionCategory.Perception, Reason: "principal");
            var action = _runtime.Actions.GetAction(actionId);
            if (action is null)
                return new ActionOutcome(ActionStatus.UnknownAction, OperationId.None, ActionKind.Query,
                    ActionCategory.Perception, Reason: "unknown_action");
            var request = new ActionRequest(principal, executionHost, targetHost, EntityId.None, ProcessId.None,
                CorrelationId.None, idempotencyKey, identity, controlGeneration);
            return _runtime.Actions.Execute(request, action);
        }
    }

    /// <summary>A bounded projection of the domain for diagnostics and the UI.</summary>
    public NetRunStateView State(int hostLimit)
    {
        lock (_gate)
        {
            var hosts = _runtime.Hosts.All(hostLimit);
            var views = new HostStateView[hosts.Length];
            for (var i = 0; i < hosts.Length; i++)
            {
                var host = hosts[i];
                var resources = _runtime.Resources.Snapshot(host.Id);
                views[i] = new HostStateView(host.Id.Value, host.Generation.Value, host.Name, host.Class.ToString(),
                    host.Powered, host.Operational, host.Compute?.CapacityCu ?? 0, host.Compute?.RateCuPerSecond ?? 0,
                    resources?.BufferCu ?? 0, resources?.MemoryHeld ?? 0, host.Memory?.Slots ?? 0,
                    _runtime.Effects.On(host.Id, 8).Length, _runtime.Alerts.Level(host.Id).ToString());
            }
            return new NetRunStateView(_runtime.NowMilliseconds, TickCount, views,
                _runtime.Actions.ActionCount, _runtime.Actions.OperationCount);
        }
    }

    // ---- Digital lives (§13): the round''s identities are allocated here, not by the client -------------------

    public (IdentityId Identity, LifeResult Result) CreateLife(PrincipalId controller, HostId host)
    {
        lock (_gate)
        {
            var identity = _runtime.NewIdentity();
            return identity.IsNone
                ? (IdentityId.None, new LifeResult(LifeStatus.InvalidRequest, null, "limit"))
                : (identity, _runtime.Lives.Create(identity, controller, host));
        }
    }

    public LifeResult Migrate(IdentityId identity, HostId destination, bool commit, ulong control, string? reason)
    {
        lock (_gate)
        {
            if (!commit && destination.IsNone && control == 0)
                return _runtime.Lives.CancelMigration(identity, reason ?? "cancelled");
            if (!commit)
                return _runtime.Lives.BeginMigration(identity, destination);
            return _runtime.Lives.CommitMigration(identity, control);
        }
    }

    public (CoreBackup? Backup, LifeResult Result) Backup(IdentityId identity, HostId storage)
    {
        lock (_gate)
        {
            var taken = _runtime.Lives.Snapshot(identity, storage);
            return (taken.Backup, new LifeResult(taken.Status, _runtime.Lives.Get(identity), taken.Reason));
        }
    }

    // ---- Presence and travel (§8.1, PLAY-001): where a life stands, and how it gets somewhere ---------------

    public PresenceResult EnterPresence(IdentityId identity, HostId host)
    {
        lock (_gate)
            return _runtime.Presences.Enter(identity, host);
    }

    public PresenceResult MovePresence(IdentityId identity, HostId destination)
    {
        lock (_gate)
            return _runtime.Presences.Move(identity, destination);
    }

    public PresenceResult AbortPresence(IdentityId identity)
    {
        lock (_gate)
            return _runtime.Presences.Abort(identity, "aborted");
    }

    public PresenceResult LeavePresence(IdentityId identity)
    {
        lock (_gate)
            return _runtime.Presences.Leave(identity);
    }

    public PresenceSnapshot? PresenceOf(IdentityId identity)
    {
        lock (_gate)
            return _runtime.Presences.Get(identity);
    }

    // ---- Agents: viruses and ICE (§12) -----------------------------------------------------------------------

    public AgentResult DeployAgent(PrincipalId owner, HostId host, AgentDefinition definition, long budget, int integrity)
    {
        lock (_gate)
            return _runtime.Agents.Deploy(owner, host, definition, budget, integrity);
    }

    public AgentSnapshot[] AgentsOn(HostId host, int limit)
    {
        lock (_gate)
            return _runtime.Agents.On(host, limit);
    }

    public AgentSnapshot[] AgentsOf(PrincipalId owner, int limit)
    {
        lock (_gate)
            return _runtime.Agents.OwnedBy(owner, limit);
    }

    public AgentResult CleanAgent(PrincipalId actor, ulong id)
    {
        lock (_gate)
            return _runtime.Agents.Clean(actor, id);
    }

    public int PurgeAgentsOn(HostId host)
    {
        lock (_gate)
            return _runtime.Agents.Purge(host);
    }

    /// <summary>The backups one identity holds, newest first. The window needs them to offer a restore.</summary>
    public (NetRun.Core.CoreBackup[] Backups, LifeResult Result) LifeBackups(IdentityId identity, int limit)
    {
        lock (_gate)
        {
            var core = _runtime.Lives.Get(identity);
            return core is null
                ? ([], new LifeResult(LifeStatus.UnknownIdentity, null))
                : (_runtime.Lives.Backups(identity, limit), new LifeResult(LifeStatus.Ok, core));
        }
    }

    public LifeResult RestoreLife(IdentityId identity, HostId host, int integrity)
    {
        lock (_gate)
            return _runtime.Lives.Restore(identity, host, integrity);
    }

    public LifeResult RestoreFromBackup(IdentityId identity, ulong backup, HostId host, int integrity)
    {
        lock (_gate)
            return _runtime.Lives.RestoreFromBackup(identity, backup, host, integrity);
    }

    /// <summary>Backups of the observer's own core, newest first, bounded for the window.</summary>
    private object[] BackupsFor(PrincipalId principal, int limit)
    {
        var cores = _runtime.Lives.ControlledBy(principal, 1);
        if (cores.Length == 0)
            return [];
        return _runtime.Lives.Backups(cores[0].Identity, limit).Select(backup => (object)new
        {
            id = backup.Id,
            host = backup.StoredOn.Value,
            integrity = backup.Integrity,
            control = backup.ControlGeneration,
            takenAt = backup.TakenAtMilliseconds
        }).ToArray();
    }

    /// <summary>Recent operations, newest first.</summary>
    public ActionOutcome[] RecentOperations(int limit)
    {
        lock (_gate)
            return _runtime.Actions.Recent(limit);
    }

    private PrincipalId PrincipalLocked(string name)
    {
        if (_principals.TryGetValue(name, out var existing))
            return existing;
        if (_principals.Count >= 65_536)
            return PrincipalId.None;
        var created = _runtime.NewPrincipal();
        if (created.IsNone)
            return PrincipalId.None;
        _principals[name] = created;
        return created;
    }
}

/// <summary>One host as an observer may see it. A name appears only when the identity was established.</summary>
internal sealed record ObservationView(
    ulong Host, string Name, ulong Node, string HostClass, string Level, int Confidence, long AgeMs, bool Stale,
    bool Available, double BufferCu, int Effects, bool Identified,
    // The host's own alert level (§9.3), so a known host shows whether it is on guard.
    string Alert);

internal sealed record HostStateView(
    ulong Host, ulong Generation, string Name, string HostClass, bool Powered, bool Operational,
    int ComputeCapacity, int ComputeRate, double BufferCu, int MemoryHeld, int MemorySlots, int Effects,
    // The host's own alert level (§9.3): Normal, Suspicious, Alert, Hostile or Lockdown.
    string Alert);

internal sealed record NetRunStateView(
    long NowMilliseconds, long Ticks, HostStateView[] Hosts, int Actions, int Operations);
