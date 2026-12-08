using NetRun.Core;
using NetRun.Observability;

namespace NetDM.Host.Transport;

/// <summary>
/// Thin Host-side wrappers around the stateless <see cref="NetRunProjector"/>: the projectors are pure and
/// live in NetRun.Observability, while these methods keep the transport contract (a principal name resolves
/// to the round's principal id) and take the one domain gate. The projections themselves own no state.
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
    public bool IsStale(KnowledgeRecord record)
    {
        lock (_gate)
            return _projector.IsStale(_runtime, record);
    }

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
            return _projector.View(_runtime, principal, limit);
        }
    }

    /// <summary>
    /// One bounded payload for a client refresh: what the observer may see, the actions it may attempt and
    /// its own recent operations. Filtering happens before serialization, so a hidden host never reaches
    /// the client even if the client would not draw it (UI-003, §15.3).
    /// </summary>
    public object Panel(string principalName, int hostLimit, int actionLimit, int operationLimit,
        NetDM.Services.EndpointKey? endpoint = null, int? operatorSession = null)
    {
        lock (_gate)
        {
            var principal = _principals.TryGetValue(principalName, out var known) ? known : PrincipalId.None;
            Func<HostSnapshot, IReadOnlyDictionary<string, string>>? serviceInstances = null;
            if (operatorSession.HasValue)
            {
                RefreshOperatorSessions();
                if (_operatorSessions.TryGetValue(principal.Value, out var actor) && actor.Endpoint == endpoint &&
                    actor.Sequence == operatorSession.Value)
                {
                    RenewOperator(actor);
                    var transport = _game.CaptureSession();
                    serviceInstances = host => DeviceServiceInstances(transport, principal, actor, host);
                }
                else
                {
                    principal = PrincipalId.None;
                    operatorSession = 0;
                }
            }
            // Real packet receipts of the transport, aged on the transport's own quantum. The projector
            // filters them to the nodes this observer may see before they reach the client (UI-003).
            var nowTick = _game.CurrentTick;
            var packets = _game.RecentPackets(1_024)
                .Select(receipt => new TrafficPacketView(receipt.From, receipt.To, receipt.Bytes,
                    receipt.Status.ToString().ToLowerInvariant(),
                    Math.Max(0, (nowTick - receipt.CompletedTick) * 100)))
                .ToArray();
            return _projector.Panel(_runtime, _programs, principal, TickCount, hostLimit, actionLimit,
                operationLimit, _game.Snapshot.Physical, packets, operatorSession, serviceInstances);
        }
    }
}
