using NetRun.Core;

namespace NetDM.Host.Transport;

/// <summary>
/// Player-facing projections of the NETRUN domain: what one observer may read, already filtered by its own
/// knowledge. They live in the same class as the mutations because they must take the same gate, and their
/// size is the reason the service is split into partial files rather than one monolith.
/// </summary>
internal sealed partial class NetRunHostService
{
    /// <summary>Reads the current effect list of a host, for projections.</summary>
    public EffectInstance[] Effects(HostId host, int limit)
    {
        lock (_gate)
            return _runtime.Effects.On(host, limit);
    }

    /// <summary>Reads the live resources of one host.</summary>
    public ResourceSnapshot? Resources(HostId host)
    {
        lock (_gate)
            return _runtime.Resources.Snapshot(host);
    }

    /// <summary>Reads one host.</summary>
    public HostSnapshot? Host(HostId host)
    {
        lock (_gate)
            return _runtime.Hosts.Get(host);
    }

    /// <summary>What one principal knows, freshest first. Age and staleness are computed by the caller.</summary>
    public KnowledgeRecord[] Knowledge(string principalName, int limit)
    {
        lock (_gate)
            return _principals.TryGetValue(principalName, out var principal)
                ? _runtime.Knowledge.Known(principal, limit)
                : [];
    }

    /// <summary>Whether a record is older than the freshness window, using the domain clock.</summary>
    public bool IsStale(KnowledgeRecord record) => _runtime.Knowledge.IsStale(record);

    /// <summary>
    /// What one observer may see of the digital world: only hosts it holds knowledge of, never the name of a
    /// host it has merely scanned, and never a hidden host at all. This is the projection the client draws
    /// (UI-003, AT-12); a developer can still read the unfiltered state separately.
    /// </summary>
    public ObservationView[] View(string principalName, int limit)
    {
        lock (_gate)
        {
            if (!_principals.TryGetValue(principalName, out var principal))
                return [];
            var records = _runtime.Knowledge.Known(principal, limit);
            var views = new List<ObservationView>(records.Length);
            var now = _runtime.NowMilliseconds;
            foreach (var record in records)
            {
                var host = _runtime.Hosts.Get(record.Host);
                if (host is null)
                    continue;
                var resources = _runtime.Resources.Snapshot(host.Id);
                var identified = record.Level >= KnowledgeLevel.Identified;
                views.Add(new ObservationView(
                    host.Id.Value,
                    identified ? host.Name : string.Empty,
                    host.Network?.Node?.Value ?? 0,
                    host.Class.ToString(),
                    record.Level.ToString().ToLowerInvariant(),
                    record.Confidence,
                    record.AgeMilliseconds(now),
                    _runtime.Knowledge.IsStale(record),
                    host.Powered && host.Operational,
                    resources?.BufferCu ?? 0,
                    _runtime.Effects.On(host.Id, 8).Length,
                    identified,
                    _runtime.Alerts.Level(host.Id).ToString()));
            }
            return views.ToArray();
        }
    }

    /// <summary>
    /// One bounded payload for a client refresh: what the observer may see, the actions it may attempt and
    /// its own recent operations. Filtering happens here, before serialization, so a hidden host never
    /// reaches the client even if the client would not draw it (UI-003, §15.3).
    /// </summary>
    public object Panel(string principalName, int hostLimit, int actionLimit, int operationLimit)
    {
        lock (_gate)
        {
            var views = View(principalName, hostLimit);
            var principal = _principals.TryGetValue(principalName, out var known) ? known : PrincipalId.None;
            // Only this observer's own history: another runner's operations, programs and lives are its own
            // business (G-006). Recent() is bounded, so filtering after it cannot return somebody else's result.
            var operations = principal.IsNone
                ? []
                : _runtime.Actions.Recent(operationLimit * 4)
                    .Where(operation => _runtime.Actions.OwnerOf(operation.OperationId) == principal)
                    .Take(operationLimit)
                    .ToArray();
            var records = principal.IsNone ? [] : _runtime.Knowledge.Known(principal, hostLimit);
            var stale = 0;
            foreach (var record in records)
                if (_runtime.Knowledge.IsStale(record))
                    stale++;
            return new
            {
                now = _runtime.NowMilliseconds,
                ticks = TickCount,
                principal = principal.Value,
                hosts = views,
                links = Links(views),
                // Real movement the observer may see, for the map layer (§15.2). Nothing here is invented.
                visuals = Visuals(principal, views, operationLimit),
                actions = _runtime.Actions.Catalogue(actionLimit).Select(action => new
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
                    : _runtime.Actions.RecentTraces(principal, operationLimit).Select(trace => new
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
                programs = _runtime.Programs.OwnedBy(principal, operationLimit).Select(program => new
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
                presences = _runtime.Presences.ControlledBy(principal, operationLimit).Select(presence => new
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
                presence = _runtime.Presences.ControlledBy(principal, 1).Select(presence => new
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
                agents = _runtime.Agents.OwnedBy(principal, 16).Select(agent => new
                {
                    id = agent.Id,
                    strain = agent.Strain,
                    kind = agent.Kind == AgentKind.Ice ? "ice" : "virus",
                    host = agent.Host.Value,
                    generation = agent.Generation,
                    integrity = agent.Integrity,
                    spreads = agent.SpreadsLeft
                }).ToArray(),
                backups = BackupsFor(principal, 8),
                lives = _runtime.Lives.ControlledBy(principal, operationLimit).Select(core => new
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
    }

    /// <summary>
    /// Movement an observer may see (UI-003, §15.2, AT-12): its own presence always, and any other presence only
    /// while it is actually moving between two hosts the observer already knows. A resting stranger is never
    /// drawn, and neither end of a traced move is a host the projection did not already contain.
    /// </summary>
    private object[] Visuals(PrincipalId principal, ObservationView[] views, int limit)
    {
        if (limit <= 0)
            return [];
        var known = new HashSet<ulong>(views.Length);
        foreach (var view in views)
            known.Add(view.Host);
        var result = new List<object>(Math.Min(limit, 16));
        if (!principal.IsNone)
        {
            foreach (var own in _runtime.Presences.ControlledBy(principal, limit))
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
        foreach (var other in _runtime.Presences.All(Math.Max(limit, 16)))
        {
            if (result.Count >= limit)
                break;
            if (other.Controller == principal || !other.Moving)
                continue;
            var from = other.Host.Value;
            var to = other.Destination.Value;
            // A cloak hides what stands on a host from other observers; the owner of the presence always sees
            // its own move, because hiding from yourself would only break the window (§8.2, §9.4).
            if (_runtime.Effects.IsMasked(other.Host))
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
    private (ulong A, ulong B, uint Cost)[] Links(ObservationView[] views)
    {
        if (views.Length < 2)
            return [];
        var topology = _game.Snapshot.Physical;
        var byNode = new Dictionary<ulong, ulong>(views.Length);
        foreach (var view in views)
            if (view.Node != 0)
                byNode[view.Node] = view.Host;
        var links = new List<(ulong, ulong, uint)>();
        foreach (var view in views)
        {
            if (view.Node == 0 || !topology.Nodes.TryGetValue(new NetDM.Core.NodeId(view.Node), out var node))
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
