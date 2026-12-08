using System.Text.Json;
using NetDM.Core;
using NetRun.Core;
using NetRun.Runtime;

namespace NetRun.Observability;

/// <summary>
/// Player-facing projections of the NETRUN domain: what one observer may read, already filtered by its own
/// knowledge. Every method is a pure function over the domain the caller passes in: the projector owns no
/// state, so a Host can call it under its single domain gate and a test can call it without one.
/// The shapes of these payloads are the DM/TGUI contract; changes here are wire changes.
/// </summary>
public sealed class NetRunProjector
{
    /// <summary>A bounded projection of the domain for diagnostics and the UI.</summary>
    public NetRunStateView State(NetRunRuntime runtime, long ticks, int hostLimit)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        var hosts = runtime.Hosts.All(hostLimit);
        var views = new HostStateView[hosts.Length];
        for (var i = 0; i < hosts.Length; i++)
        {
            var host = hosts[i];
            var resources = runtime.Resources.Snapshot(host.Id);
            views[i] = new HostStateView(host.Id.Value, host.Generation.Value, host.Name, host.Class.ToString(),
                host.Powered, host.Operational, host.Compute?.CapacityCu ?? 0, host.Compute?.RateCuPerSecond ?? 0,
                resources?.BufferCu ?? 0, resources?.MemoryHeld ?? 0, host.Memory?.Slots ?? 0,
                runtime.Effects.On(host.Id, 8).Length, runtime.Alerts.Level(host.Id).ToString(), host.EndpointType, host.DisplayName);
        }
        return new NetRunStateView(runtime.NowMilliseconds, ticks, views,
            runtime.Actions.ActionCount, runtime.Actions.OperationCount);
    }

    /// <summary>Whether a record is older than the freshness window, using the domain clock.</summary>
    public bool IsStale(NetRunRuntime runtime, KnowledgeRecord record)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        return runtime.Knowledge.IsStale(record);
    }

    /// <summary>
    /// What one observer may see of the digital world: only hosts it holds knowledge of, never the name of a
    /// host it has merely scanned, and never a hidden host at all. This is the projection the client draws
    /// (UI-003, AT-12); a developer can still read the unfiltered state separately.
    /// </summary>
    public ObservationView[] View(NetRunRuntime runtime, PrincipalId principal, int limit,
        Func<HostSnapshot, IReadOnlyDictionary<string, string>>? serviceInstances = null)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        var records = runtime.Knowledge.Known(principal, limit);
        var views = new List<ObservationView>(records.Length);
        var now = runtime.NowMilliseconds;
        foreach (var record in records)
        {
            var host = runtime.Hosts.Get(record.Host);
            if (host is null)
                continue;
            var resources = runtime.Resources.Snapshot(host.Id);
            var identified = record.Level >= KnowledgeLevel.Identified;
            views.Add(new ObservationView(
                host.Id.Value,
                identified ? host.DisplayName ?? host.Name : string.Empty,
                host.Network?.Node?.Value ?? 0,
                host.Class.ToString(),
                record.Level.ToString().ToLowerInvariant(),
                record.Confidence,
                record.AgeMilliseconds(now),
                runtime.Knowledge.IsStale(record),
                host.Powered && host.Operational,
                resources?.BufferCu ?? 0,
                runtime.Effects.On(host.Id, 8).Length,
                identified,
                runtime.Alerts.Level(host.Id).ToString(),
                host.Services?.Instances.Keys.ToArray() ?? [],
                serviceInstances?.Invoke(host),
                identified ? host.EndpointType : null));
        }
        return views.ToArray();
    }

    /// <summary>
    /// One bounded payload for a client refresh: what the observer may see, the actions it may attempt and
    /// its own recent operations. Filtering happens here, before serialization, so a hidden host never
    /// reaches the client even if the client would not draw it (UI-003, §15.3).
    /// </summary>
    public object Panel(NetRunRuntime runtime, ProgramScheduler programs, PrincipalId principal, long ticks,
        int hostLimit, int actionLimit, int operationLimit, TopologySnapshot physical,
        IReadOnlyList<TrafficPacketView> packets, long? operatorSession = null,
        Func<HostSnapshot, IReadOnlyDictionary<string, string>>? serviceInstances = null)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        ArgumentNullException.ThrowIfNull(programs);
        ArgumentNullException.ThrowIfNull(physical);
        ArgumentNullException.ThrowIfNull(packets);
        var views = View(runtime, principal, hostLimit, serviceInstances);
        var operations = principal.IsNone
            ? []
            : runtime.Actions.Recent(operationLimit, principal, operatorSession);
        var records = principal.IsNone ? [] : runtime.Knowledge.Known(principal, hostLimit);
        var stale = 0;
        foreach (var record in records)
            if (runtime.Knowledge.IsStale(record))
                stale++;
        return new
        {
            now = runtime.NowMilliseconds,
            ticks,
            principal = principal.Value,
            operatorSession,
            // The physical network under the digital overlay: the same map the netDM window draws, limited to
            // the nodes of hosts this observer actually knows, with their real world coordinates and the
            // physical links between them. NETRUN is an overlay over NETDM, not a second schematic world.
            network = NetworkView(physical, views),
            hosts = views,
            links = Links(physical, views),
            // Real movement the observer may see, for the map layer (§15.2). Nothing here is invented.
            visuals = Visuals(runtime, principal, views, operationLimit),
            // Short-lived packets between nodes this observer may see, aged for a local animation (UI-003).
            packets = VisiblePackets(packets, views),
            actions = runtime.Actions.Catalogue(actionLimit).Select(action => new
            {
                id = action.Id,
                kind = action.Kind.ToString().ToLowerInvariant(),
                category = action.Category.ToString().ToLowerInvariant(),
                capability = action.RequiredCapability.ToString().ToLowerInvariant(),
                computeCost = action.ComputeCost,
                memoryCost = action.MemoryCost,
                cooldownMs = action.CooldownMilliseconds,
                rangeHops = action.RangeHops,
                displayName = action.DisplayName,
                documentation = action.Documentation
            }).ToArray(),
            operations = operations.Select(operation => new
            {
                operation = operation.OperationId.Value,
                status = operation.Status.ToString().ToLowerInvariant(),
                kind = operation.Kind.ToString().ToLowerInvariant(),
                category = operation.Category.ToString().ToLowerInvariant(),
                reason = operation.Reason,
                result = operation.Result
            }).ToArray(),
            // The traffic tab (§15.1): this observer's own requests, with the hosts they went between and
            // when each one ended. NETDM decides the route; this is the request, not a packet trace.
            traffic = principal.IsNone
                ? []
                : runtime.Actions.RecentTraces(principal, operationLimit, operatorSession).Select(trace => new
                {
                    operation = trace.OperationId.Value,
                    kind = trace.Kind.ToString().ToLowerInvariant(),
                    category = trace.Category.ToString().ToLowerInvariant(),
                    status = trace.Status.ToString().ToLowerInvariant(),
                    from = trace.ExecutionHost.Value,
                    to = trace.TargetHost.Value,
                    at = trace.IssuedAtMilliseconds,
                    doneAt = trace.CompletedAtMilliseconds,
                    reason = trace.Reason
                }).ToArray(),
            programs = programs.OwnedBy(principal, operationLimit).Select(program => new
            {
                process = program.Process.Value,
                definition = program.DefinitionId,
                state = program.State.ToString().ToLowerInvariant(),
                instructions = program.InstructionCount,
                runs = program.CompletedRuns,
                fault = program.Fault,
                lastAction = program.LastAction,
                lastOutcome = program.LastOutcome
            }).ToArray(),
            presences = runtime.Presences.ControlledBy(principal, operationLimit).Select(presence => new
            {
                identity = presence.Identity.Value,
                host = presence.Host.Value,
                state = presence.State.ToString().ToLowerInvariant(),
                destination = presence.Destination.Value,
                hops = presence.Hops,
                arriveAt = presence.ArriveAtMilliseconds,
                reason = presence.Reason
            }).ToArray(),
            // The window needs to know its own presence to offer travel; the array is for the map.
            presence = runtime.Presences.ControlledBy(principal, 1).Select(presence => new
            {
                identity = presence.Identity.Value,
                host = presence.Host.Value,
                state = presence.State.ToString().ToLowerInvariant(),
                destination = presence.Destination.Value,
                hops = presence.Hops,
                arriveAt = presence.ArriveAtMilliseconds
            }).FirstOrDefault(),
            // The backups of the observer's own core: what it may restore, and when each copy was taken.
            // The observer's own strains: what it planted and what still lives.
            agents = runtime.Agents.OwnedBy(principal, 16).Select(agent => new
            {
                id = agent.Id,
                strain = agent.Strain,
                kind = agent.Kind == AgentKind.Ice ? "ice" : "virus",
                host = agent.Host.Value,
                generation = agent.Generation,
                integrity = agent.Integrity,
                spreads = agent.SpreadsLeft
            }).ToArray(),
            backups = BackupsFor(runtime, principal, 8),
            lives = runtime.Lives.ControlledBy(principal, operationLimit).Select(core => new
            {
                identity = core.Identity.Value,
                host = core.Host.Value,
                generation = core.HostGeneration.Value,
                control = core.ControlGeneration,
                integrity = core.Integrity,
                state = core.State.ToString().ToLowerInvariant(),
                migrating = core.Migrating,
                destination = core.MigrationDestination.Value
            }).ToArray(),
            presets = ProgramPresets.All.Select(preset => new
            {
                name = preset.Name,
                text = preset.ToText()
            }).ToArray(),
            knowledge = new { known = views.Length, stale, total = records.Length }
        };
    }

    /// <summary>Backups of the observer's own core, newest first, bounded for the window.</summary>
    private static object[] BackupsFor(NetRunRuntime runtime, PrincipalId principal, int limit)
    {
        var cores = runtime.Lives.ControlledBy(principal, 1);
        if (cores.Length == 0)
            return [];
        return runtime.Lives.Backups(cores[0].Identity, limit).Select(backup => (object)new
        {
            id = backup.Id,
            host = backup.StoredOn.Value,
            integrity = backup.Integrity,
            control = backup.ControlGeneration,
            takenAt = backup.TakenAtMilliseconds
        }).ToArray();
    }

    /// <summary>
    /// Movement an observer may see (UI-003, §15.2, AT-12): its own presence always, and any other presence only
    /// while it is actually moving between two hosts the observer already knows. A resting stranger is never
    /// drawn, and neither end of a traced move is a host the projection did not already contain.
    /// </summary>
    /// <summary>
    /// The physical map under the NETRUN overlay: nodes of the digital hosts this observer knows, at their
    /// real published positions, plus the physical links between them. A node the observer never learned
    /// about is not sent; the client filters nothing on its own (§15.3, UI-003).
    /// </summary>
    private static object NetworkView(TopologySnapshot physical, ObservationView[] views)
    {
        var known = new HashSet<NodeId>();
        foreach (var view in views)
            if (view.Node != 0)
                known.Add(new NodeId(view.Node));
        if (known.Count == 0)
            return new { levels = Array.Empty<int>(), nodes = Array.Empty<object>(), edges = Array.Empty<object>() };
        var nodes = new List<object>(known.Count);
        var visible = new HashSet<ulong>();
        var levels = new SortedSet<int>();
        foreach (var node in physical.Nodes.Values)
        {
            if (!known.Contains(node.Id) || node.Position is not { } at)
                continue;
            visible.Add(node.Id.Value);
            levels.Add(at.Z);
            nodes.Add(new { id = node.Id.Value, x = at.X, y = at.Y, z = at.Z });
        }
        var edges = new List<object>();
        foreach (var node in physical.Nodes.Values)
        {
            if (!visible.Contains(node.Id.Value))
                continue;
            foreach (var link in node.Links.Values)
                if (node.Id.Value < link.To.Value && visible.Contains(link.To.Value))
                    edges.Add(new { a = node.Id.Value, b = link.To.Value });
        }
        return new { levels = levels.ToArray(), nodes = nodes.ToArray(), edges = edges.ToArray() };
    }

    /// <summary>
    /// Packets whose both endpoints are nodes of hosts this observer already knows. Filtering happens here,
    /// before serialization: a hidden node never reaches the client, not even as an endpoint of a real packet
    /// (UI-003, §15.3).
    /// </summary>
    private static object[] VisiblePackets(IReadOnlyList<TrafficPacketView> packets, ObservationView[] views)
    {
        if (packets.Count == 0 || views.Length == 0)
            return [];
        var visible = new HashSet<NodeId>();
        foreach (var view in views)
            if (view.Node != 0)
                visible.Add(new NodeId(view.Node));
        var result = new List<object>(Math.Min(packets.Count, 1_024));
        foreach (var packet in packets)
        {
            if (!visible.Contains(packet.From) || !visible.Contains(packet.To))
                continue;
            result.Add(new
            {
                from = packet.From.Value,
                to = packet.To.Value,
                bytes = packet.Bytes,
                status = packet.Status,
                ageMs = packet.AgeMilliseconds
            });
            if (result.Count >= 1_024)
                break;
        }
        return result.ToArray();
    }

    private static object[] Visuals(NetRunRuntime runtime, PrincipalId principal, ObservationView[] views, int limit)
    {
        if (limit <= 0)
            return [];
        var known = new HashSet<ulong>(views.Length);
        foreach (var view in views)
            known.Add(view.Host);
        var result = new List<object>(Math.Min(limit, 16));
        if (!principal.IsNone)
        {
            foreach (var own in runtime.Presences.ControlledBy(principal, limit))
            {
                if (result.Count >= limit)
                    break;
                result.Add(new
                {
                    kind = "presence",
                    own = true,
                    host = own.Host.Value,
                    destination = own.Destination.Value,
                    state = own.State.ToString().ToLowerInvariant(),
                    hops = own.Hops,
                    startedAt = own.StartedAtMilliseconds,
                    arriveAt = own.ArriveAtMilliseconds
                });
            }
        }
        foreach (var other in runtime.Presences.All(Math.Max(limit, 16)))
        {
            if (result.Count >= limit)
                break;
            if (other.Controller == principal || !other.Moving)
                continue;
            var from = other.Host.Value;
            var to = other.Destination.Value;
            // A cloak hides what stands on a host from other observers; the owner of the presence always sees
            // its own move, because hiding from yourself would only break the window (§8.2, §9.4).
            if (runtime.Effects.IsMasked(other.Host))
                continue;
            // An edge to an unknown host would disclose that the host exists, so only a fully known move is
            // reported even though the transport itself knows about every packet (AT-12).
            if (!known.Contains(from) || !known.Contains(to))
                continue;
            result.Add(new
            {
                kind = "travel",
                own = false,
                host = from,
                destination = to,
                state = other.State.ToString().ToLowerInvariant(),
                hops = other.Hops,
                startedAt = other.StartedAtMilliseconds,
                arriveAt = other.ArriveAtMilliseconds
            });
        }
        return result.ToArray();
    }

    /// <summary>
    /// Wired adjacencies between hosts the observer may see. Only a connection whose both ends are visible is
    /// reported, so an edge never discloses that a hidden host exists (UI-003).
    /// </summary>
    private static (ulong A, ulong B, uint Cost)[] Links(TopologySnapshot physical, ObservationView[] views)
    {
        if (views.Length < 2)
            return [];
        var byNode = new Dictionary<ulong, ulong>(views.Length);
        foreach (var view in views)
            if (view.Node != 0)
                byNode[view.Node] = view.Host;
        var links = new List<(ulong, ulong, uint)>();
        foreach (var view in views)
        {
            if (view.Node == 0 || !physical.Nodes.TryGetValue(new NodeId(view.Node), out var node))
                continue;
            foreach (var (to, edge) in node.Links)
            {
                if (!byNode.TryGetValue(to.Value, out var other) || other <= view.Host)
                    continue;
                links.Add((view.Host, other, edge.Cost));
            }
        }
        return links.ToArray();
    }
}

/// <summary>
/// One terminal packet receipt as the traffic layer needs it: the two nodes of the route it actually took,
/// its size, outcome and age. Carries no payload and no service identity (UI-003).
/// </summary>
public sealed record TrafficPacketView(NodeId From, NodeId To, int Bytes, string Status, long AgeMilliseconds);

/// <summary>One host as an observer may see it. A name appears only when the identity was established.</summary>
public sealed record ObservationView(
    ulong Host, string Name, ulong Node, string HostClass, string Level, int Confidence, long AgeMs, bool Stale,
    bool Available, double BufferCu, int Effects, bool Identified,
    // The host's own alert level (§9.3), so a known host shows whether it is on guard.
    string Alert,
    string[] Services, IReadOnlyDictionary<string, string>? ServiceInstances = null, string? EndpointType = null);

public sealed record HostStateView(
    ulong Host, ulong Generation, string Name, string HostClass, bool Powered, bool Operational,
    int ComputeCapacity, int ComputeRate, double BufferCu, int MemoryHeld, int MemorySlots, int Effects,
    // The host's own alert level (§9.3): Normal, Suspicious, Alert, Hostile or Lockdown.
    string Alert, string? EndpointType = null, string? DisplayName = null);

public sealed record NetRunStateView(
    long NowMilliseconds, long Ticks, HostStateView[] Hosts, int Actions, int Operations);
