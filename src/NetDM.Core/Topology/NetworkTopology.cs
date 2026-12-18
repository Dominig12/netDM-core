using System.Collections.Immutable;

namespace NetDM.Core;

public readonly record struct AdjacentLink(
    LinkId Link,
    NodeId Destination,
    uint RoutingCost,
    uint BaseLatencyTicks,
    uint BytesPerTick,
    ulong Generation,
    ulong QueueCapacityBytes = 4096)
{
    public LinkTransportParameters Transport =>
        new(BaseLatencyTicks, BytesPerTick, QueueCapacityBytes, Generation);
}

public readonly record struct TopologyLink(NodeId Source, AdjacentLink Adjacent);

public interface ITopologySnapshot
{
    TopologyVersion Version { get; }
    bool ContainsNode(NodeId node);
    bool IsForwarding(NodeId node);
    int LinkCount { get; }
    ReadOnlySpan<AdjacentLink> GetOutgoing(NodeId node);
    bool TryGetLink(LinkId link, NodeId source, NodeId destination, out AdjacentLink value);
}

/// <summary>
/// Immutable, versioned connectivity snapshot. Readers can retain it without locks while the
/// authoritative writer publishes a new snapshot through a volatile swap.
/// </summary>
public sealed class ImmutableNetworkTopology : ITopologySnapshot
{
    private readonly ImmutableDictionary<NodeId, ImmutableArray<AdjacentLink>> _outgoing;
    private readonly ImmutableDictionary<LinkId, TopologyLink> _links;
    private readonly ImmutableDictionary<NodeId, bool> _forwarding;

    public static ImmutableNetworkTopology Empty { get; } = new(
        new TopologyVersion(1),
        ImmutableDictionary<NodeId, ImmutableArray<AdjacentLink>>.Empty,
        ImmutableDictionary<LinkId, TopologyLink>.Empty,
        ImmutableDictionary<NodeId, bool>.Empty);

    internal ImmutableNetworkTopology(
        TopologyVersion version,
        ImmutableDictionary<NodeId, ImmutableArray<AdjacentLink>> outgoing,
        ImmutableDictionary<LinkId, TopologyLink> links,
        ImmutableDictionary<NodeId, bool> forwarding)
    {
        Version = version;
        _outgoing = outgoing;
        _links = links;
        _forwarding = forwarding;
    }

    public TopologyVersion Version { get; }
    public int NodeCount => _forwarding.Count;
    public int LinkCount => _links.Count;
    public ImmutableDictionary<NodeId, ImmutableArray<AdjacentLink>> Outgoing => _outgoing;
    public ImmutableDictionary<LinkId, TopologyLink> Links => _links;
    public ImmutableDictionary<NodeId, bool> Forwarding => _forwarding;

    public bool ContainsNode(NodeId node) => _forwarding.ContainsKey(node);

    public bool IsForwarding(NodeId node) =>
        _forwarding.TryGetValue(node, out var value) && value;

    public ReadOnlySpan<AdjacentLink> GetOutgoing(NodeId node) =>
        _outgoing.TryGetValue(node, out var links) ? links.AsSpan() : ReadOnlySpan<AdjacentLink>.Empty;

    public bool TryGetLink(LinkId link, NodeId source, NodeId destination, out AdjacentLink value)
    {
        if (_links.TryGetValue(link, out var found) &&
            found.Source == source && found.Adjacent.Destination == destination)
        {
            value = found.Adjacent;
            return true;
        }
        value = default;
        return false;
    }

    public bool TryGetLink(LinkId link, out TopologyLink value) =>
        _links.TryGetValue(link, out value);
}
