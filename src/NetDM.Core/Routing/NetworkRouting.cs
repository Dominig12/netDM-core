namespace NetDM.Core;

public sealed record RouteOptions(int MaxExplored = 100_000);

public enum RouteStatus : byte
{
    Found, NoRoute, Cancelled
}

public readonly record struct RouteHop(
    NodeId From,
    NodeId To,
    LinkId Link,
    uint Cost,
    uint BaseLatencyTicks,
    uint BytesPerTick,
    ulong QueueCapacityBytes,
    ulong Generation);

public sealed record RouteResolution(
    RouteStatus Status,
    TopologyVersion Version,
    IReadOnlyList<RouteHop> Hops,
    ulong TotalCost,
    int Explored)
{
    public static RouteResolution Missing(RouteStatus status, TopologyVersion version, int explored = 0) =>
        new(status, version, Array.Empty<RouteHop>(), 0, explored);
}

public interface IRouteResolver
{
    ValueTask<RouteResolution> ResolveAsync(
        ITopologySnapshot snapshot,
        NodeId source,
        NodeId destination,
        RouteOptions options,
        CancellationToken cancellationToken);
}

/// <summary>Dijkstra is the correctness baseline for all other route resolvers.</summary>
public sealed class DijkstraRouteResolver : IRouteResolver
{
    public ValueTask<RouteResolution> ResolveAsync(ITopologySnapshot snapshot, NodeId source,
        NodeId destination, RouteOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(options);
        return ValueTask.FromResult(Resolve(snapshot, source, destination, options.MaxExplored,
            cancellationToken));
    }

    public static RouteResolution Resolve(ITopologySnapshot snapshot, NodeId source,
        NodeId destination, int maxExplored = 100_000,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxExplored);
        if (source.Value == 0 || destination.Value == 0 ||
            !snapshot.ContainsNode(source) || !snapshot.ContainsNode(destination))
            return RouteResolution.Missing(RouteStatus.NoRoute, snapshot.Version);

        if (source == destination)
            return new RouteResolution(RouteStatus.Found, snapshot.Version,
                Array.Empty<RouteHop>(), 0, 1);

        var costs = new Dictionary<NodeId, ulong> { [source] = 0 };
        var previous = new Dictionary<NodeId, (NodeId From, AdjacentLink Link)>();
        var queue = new PriorityQueue<NodeId, (ulong Cost, ulong Node)>();
        queue.Enqueue(source, (0, source.Value));
        var explored = 0;
        try
        {
            while (queue.TryDequeue(out var current, out var priority))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!costs.TryGetValue(current, out var best) || best != priority.Cost)
                    continue;
                if (++explored > maxExplored)
                    return RouteResolution.Missing(RouteStatus.NoRoute, snapshot.Version, explored);
                if (current == destination)
                    return Build(snapshot.Version, source, destination, best, previous, explored);

                var outgoing = snapshot.GetOutgoing(current);
                for (var i = 0; i < outgoing.Length; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var edge = outgoing[i];
                    if (edge.Destination.Value == 0 || edge.Destination == current ||
                        edge.RoutingCost == 0 || edge.BytesPerTick == 0)
                        continue;
                    if (edge.Destination != destination && !snapshot.IsForwarding(edge.Destination))
                        continue;
                    ulong nextCost;
                    try { nextCost = checked(best + edge.RoutingCost); }
                    catch (OverflowException) { continue; }
                    if (costs.TryGetValue(edge.Destination, out var known) && known <= nextCost)
                        continue;
                    costs[edge.Destination] = nextCost;
                    previous[edge.Destination] = (current, edge);
                    queue.Enqueue(edge.Destination, (nextCost, edge.Destination.Value));
                }
            }
            return RouteResolution.Missing(RouteStatus.NoRoute, snapshot.Version, explored);
        }
        catch (OperationCanceledException)
        {
            return RouteResolution.Missing(RouteStatus.Cancelled, snapshot.Version, explored);
        }
    }

    private static RouteResolution Build(TopologyVersion version, NodeId source, NodeId destination,
        ulong totalCost, Dictionary<NodeId, (NodeId From, AdjacentLink Link)> previous, int explored)
    {
        var reversed = new List<RouteHop>();
        var cursor = destination;
        while (cursor != source)
        {
            var step = previous[cursor];
            var edge = step.Link;
            reversed.Add(new RouteHop(step.From, cursor, edge.Link, edge.RoutingCost,
                edge.BaseLatencyTicks, edge.BytesPerTick, edge.QueueCapacityBytes, edge.Generation));
            cursor = step.From;
        }
        reversed.Reverse();
        return new RouteResolution(RouteStatus.Found, version, reversed, totalCost, explored);
    }
}
