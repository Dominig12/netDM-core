using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using NetDM.Core;
using NetDM.Services;
using NetRun.Content;
using NetRun.Core;
using NetRun.Observability;
using NetRun.Runtime;

namespace NetDM.Host.Transport;

/// <summary>
/// The owner of the NETRUN domain inside the Host process (ADR-0002). All access is serialized through
/// one gate, exactly like <c>ServiceRuntime</c>: the domain is not thread-safe by design, because a
/// single logical writer is what keeps its composed invariants true. The gate is never held across an
/// await or IPC I/O.
/// </summary>
internal sealed partial class NetRunHostService : BackgroundService, INetRunTransport, IHostNeighborhood, IRoutePlanner, IAgentNetwork
{
    private NetRunRuntime _runtime;
    private ProgramScheduler _programs;
    private readonly ISimulationClock _clock;
    private Guid _round;
    private readonly NetRunProjector _projector;
    private readonly ShellCommandService _shell;
    private readonly GameNetworkService _game;
    private readonly ILogger<NetRunHostService> _log;
    private readonly Dictionary<string, PrincipalId> _principals = new(StringComparer.Ordinal);
    private readonly object _gate = new();
    private readonly NetRunMetrics _metrics = new();
    private long _ticks;
    private long _faults;

    // Lock order: this gate, then the transport session gate, then the service runtime gate. Nothing in
    // the transport knows about NETRUN, so the order cannot be reversed.
    public NetRunHostService(GameNetworkService game, ILogger<NetRunHostService> log, ISimulationClock clock,
        NetRunProjector projector, GameplayContent content)
    {
        ArgumentNullException.ThrowIfNull(game);
        ArgumentNullException.ThrowIfNull(log);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(projector);
        _game = game;
        _log = log;
        _clock = clock;
        _projector = projector;
        _shell = content.Shell;
        _runtime = CreateRuntime();
        _programs = new ProgramScheduler(_clock, _runtime.Actions);
    }

    private NetRunRuntime CreateRuntime()
    {
        var runtime = new NetRunRuntime(_clock);
        runtime.Actions.Register(new RemotePumpAction(enabled: true));
        runtime.Actions.Register(new RemotePumpAction(enabled: false));
        runtime.Actions.AttachTransport(this);
        runtime.Actions.AttachRange(this);
        runtime.AttachRoutePlanner(this);
        runtime.Agents.AttachNetwork(this);
        return runtime;
    }

    public void OpenRound(Guid round)
    {
        lock (_gate)
        {
            if (_round == round)
                return;
            foreach (var remote in _remoteCommands.Values)
                AbandonRemoteCommand(remote);
            _remoteCommands.Clear();
            _operatorSessions.Clear();
            _latestOperatorSessions.Clear();
            _devices.Clear();
            _principals.Clear();
            _runtime = CreateRuntime();
            _programs = new ProgramScheduler(_clock, _runtime.Actions);
            _round = round;
        }
    }

    public long TickCount => Volatile.Read(ref _ticks);

    /// <summary>Ticks that ended in a domain exception. Non-zero is a defect, never normal traffic.</summary>
    public long FaultCount => Volatile.Read(ref _faults);
    /// <summary>The live latency windows for the tick, route search and NETRUN IPC calls.</summary>
    public object Metrics() => _metrics.Snapshot();

    internal void RecordIpc(bool ok, long micros) => _metrics.Ipc(ok, micros);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(100));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                var waitStarted = Stopwatch.GetTimestamp();
                Monitor.Enter(_gate);
                var holdStarted = Stopwatch.GetTimestamp();
                long domainMicros = 0, programMicros = 0;
                try
                {
                    try
                    {
                        // Domain first, then programs over the committed state. Reap before advance (the order the
                        // domain used to run them in): programs finished last quantum leave the table now, while
                        // what this advance completes or faults stays observable for one quantum.
                        RefreshDeviceHosts();
                        RefreshOperatorSessions();
                        ObserveRemoteCommands();
                        var domainStarted = System.Diagnostics.Stopwatch.GetTimestamp();
                        _runtime.Tick();
                        domainMicros = NetRunMetrics.ElapsedMicros(domainStarted);
                        var programsStarted = System.Diagnostics.Stopwatch.GetTimestamp();
                        var now = _runtime.NowMilliseconds;
                        _programs.Reap();
                        _programs.Advance(now);
                        programMicros = NetRunMetrics.ElapsedMicros(programsStarted);
                        Interlocked.Increment(ref _ticks);
                    }
                    catch (Exception failure)
                    {
                        // One domain tick failing must not stop the Host process: the transport, the round
                        // and the other subsystems keep running, and the fault is counted and logged so it
                        // is diagnosed instead of appearing as a dead server (§18.2, BRIDGE-001).
                        Interlocked.Increment(ref _faults);
                        _metrics.Fault();
                        _log.LogError(failure, "NETRUN tick {Tick} failed; the domain continues with the next quantum.",
                            Volatile.Read(ref _ticks));
                    }
                }
                finally
                {
                    var holdEnded = Stopwatch.GetTimestamp();
                    Monitor.Exit(_gate);
                    _metrics.Tick(NetRunMetrics.ElapsedMicros(waitStarted, holdStarted),
                        NetRunMetrics.ElapsedMicros(holdStarted, holdEnded), domainMicros, programMicros);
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
        {
            var result = _runtime.DestroyHost(id, generation);
            // Program execution is a separate executor: the domain no longer knows about programs, so the
            // service cancels the programs of a destroyed host itself (their launchpad is gone).
            if (result.Status == HostStatus.Ok)
                _programs.CancelHost(id);
            return result;
        }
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
        {
            var status = _runtime.Authority.Revoke(grant);
            ObserveRemoteCommands();
            return status;
        }
    }

    public ActionDescriptor[] Actions(int limit)
    {
        lock (_gate)
            return _runtime.Actions.Catalogue(limit);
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
            var started = _programs.Start(principal, definition);
            return (started.Status, started.Reason, started.Process,
                started.Status == ProgramStatus.Ok ? name : null, digest);
        }
    }

    /// <summary>Stops a program the caller owns. A program of somebody else is not even visible here.</summary>
    public ProgramStatus StopProgram(string principalName, ProcessId process)
    {
        lock (_gate)
        {
            var snapshot = _programs.Peek(process);
            if (snapshot is null)
                return ProgramStatus.UnknownProgram;
            var principal = PrincipalLocked(principalName);
            if (snapshot.Owner != principal)
                return ProgramStatus.NotRunning;
            return _programs.Cancel(process).Status;
        }
    }

    /// <summary>
    /// Distance in hops on the same shared medium used for real transport.
    /// </summary>
    public int Distance(HostId from, HostId to)
    {
        if (from == to)
            return 0;
        var fromNode = _runtime.Hosts.Get(from)?.Network?.Node;
        var toNode = _runtime.Hosts.Get(to)?.Network?.Node;
        if (fromNode is null || toNode is null)
            return -1;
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

    private int? FindRoute(NetDM.Core.NodeId from, NetDM.Core.NodeId to)
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var route = SharedMediumNetwork.Route(_game.Snapshot, from, to, 4_096, out _);
        _metrics.Route(NetRunMetrics.ElapsedMicros(started));
        return route is { Count: > 0 } ? route.Count - 1 : null;
    }

    public IReadOnlyDictionary<NodeId, int> ReachableNodes(HostId origin, int radius)
    {
        if (_runtime.Hosts.Get(origin)?.Network?.Node is not { } node)
            return new Dictionary<NodeId, int>();
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var reachable = SharedMediumNetwork.Neighborhood(_game.Snapshot, node, radius, 4_096, out _);
        _metrics.Route(NetRunMetrics.ElapsedMicros(started));
        return reachable;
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
            return _projector.State(_runtime, TickCount, hostLimit);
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
