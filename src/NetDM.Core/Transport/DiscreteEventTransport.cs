namespace NetDM.Core;

public readonly record struct LinkTransportParameters(
    uint BaseLatencyTicks,
    uint BytesPerTick,
    ulong QueueCapacityBytes,
    ulong Generation);

public sealed record TransportEnvelope(
    RequestId CorrelationId,
    NodeId Source,
    NodeId Destination,
    ushort Ttl,
    ReadOnlyMemory<byte> Payload,
    long ExpiresAtTick = long.MaxValue);

public enum TransportDeliveryStatus : byte
{
    Queued, Delivered, NoRoute, TtlExpired, LinkChanged, QueueFull,
    Cancelled, DestinationRemoved, InvalidRoute, PayloadTooLarge
}

public readonly record struct TransportSubmitResult(
    bool Accepted,
    TransportDeliveryStatus Status,
    long DeliveryId);

public sealed record TransportReceipt(
    long DeliveryId,
    RequestId CorrelationId,
    NodeId Source,
    NodeId Destination,
    TransportDeliveryStatus Status,
    long StartedTick,
    long CompletedTick,
    int HopsCompleted,
    int HopsTotal,
    int Bytes,
    string? Detail = null);

public sealed record TransportCounters(
    int ActiveDeliveries,
    long QueuedBytes,
    long Accepted,
    long Delivered,
    long Failed,
    long TtlExpired,
    long LinkChanged,
    long QueueCongestion,
    long PeakQueuedBytesPerLink,
    int ScheduledEvents,
    long Cancelled);

/// <summary>
/// Per-hop discrete-event transport on the game clock. The class is owned by the authoritative
/// writer: Submit, Advance and Cancel must be called only from that writer.
/// </summary>
public sealed class DiscreteEventTransport
{
    public const int DefaultMaxActiveDeliveries = 32_768;
    public const int DefaultMaxPayloadBytes = 1_000_000;
    private const int MaxHops = 256;

    private enum EventKind : byte { Hop, Deadline }
    private readonly record struct ScheduledEvent(long DueTick, long Sequence, long DeliveryId, EventKind Kind);
    private sealed class LinkQueueState
    {
        public ulong Generation;
        public long BusyUntilTick;
        public readonly Queue<(long FreeTick, int Bytes)> Pending = new();
        public long PendingBytes;
    }
    private sealed class DeliveryRecord
    {
        public long Id;
        public RequestId CorrelationId;
        public NodeId Source, Destination;
        public ushort Ttl;
        public long ExpiresAtTick;
        public long StartedTick;
        public byte[] Payload = [];
        public RouteHop[] Hops = [];
        public int NextHop;
        public int HopsCompleted;
        public bool Terminal;
    }
    private sealed record QueueRelease(long FreeTick, long Sequence, LinkId Link, ulong Generation, int Bytes);

    private readonly int _maxActiveDeliveries;
    private readonly int _maxPayloadBytes;
    private readonly Dictionary<long, DeliveryRecord> _active = new();
    private readonly Dictionary<RequestId, HashSet<long>> _byRequest = new();
    private readonly Dictionary<LinkId, LinkQueueState> _linkQueues = new();
    private readonly PriorityQueue<ScheduledEvent, (long DueTick, long Sequence)> _events = new();
    private readonly PriorityQueue<QueueRelease, (long FreeTick, long Sequence)> _releases = new();
    private long _nextDelivery, _nextSequence, _nextReleaseSequence;
    private long _queuedBytes, _accepted, _delivered, _failed, _ttlExpired, _linkChanged; 
    private long _congestion, _peakPerLink, _cancelled;
    private int _activeCount;
    private int _scheduledEvents;

    public DiscreteEventTransport(int maxActiveDeliveries = DefaultMaxActiveDeliveries,
        int maxPayloadBytes = DefaultMaxPayloadBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxActiveDeliveries);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxPayloadBytes);
        _maxActiveDeliveries = maxActiveDeliveries;
        _maxPayloadBytes = maxPayloadBytes;
    }

    public int ActiveDeliveries => Volatile.Read(ref _activeCount);
    public long LastAdvancedTick { get; private set; }

    public TransportCounters Capture() => new(
        ActiveDeliveries, Interlocked.Read(ref _queuedBytes),
        Interlocked.Read(ref _accepted), Interlocked.Read(ref _delivered),
        Interlocked.Read(ref _failed), Interlocked.Read(ref _ttlExpired),
        Interlocked.Read(ref _linkChanged), Interlocked.Read(ref _congestion),
        Interlocked.Read(ref _peakPerLink), Volatile.Read(ref _scheduledEvents),
        Interlocked.Read(ref _cancelled));

    public TransportSubmitResult Submit(TransportEnvelope envelope, RouteResolution route,
        long startTick, ITopologySnapshot topology)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        ArgumentNullException.ThrowIfNull(route);
        ArgumentNullException.ThrowIfNull(topology);
        if (envelope.Source.Value == 0 || envelope.Destination.Value == 0 ||
            envelope.Payload.Length > _maxPayloadBytes)
            return new(false, envelope.Payload.Length > _maxPayloadBytes
                ? TransportDeliveryStatus.PayloadTooLarge : TransportDeliveryStatus.InvalidRoute, 0);
        if (route.Status != RouteStatus.Found || route.Hops.Count > MaxHops ||
            route.Version != topology.Version)
            return new(false, RouteStatusToTransport(route.Status), 0);
        if (route.Hops.Count > envelope.Ttl)
            return new(false, TransportDeliveryStatus.TtlExpired, 0);
        if (!topology.ContainsNode(envelope.Source) || !topology.ContainsNode(envelope.Destination))
            return new(false, TransportDeliveryStatus.DestinationRemoved, 0);
        if (envelope.ExpiresAtTick <= startTick)
            return new(false, TransportDeliveryStatus.TtlExpired, 0);
        if (_active.Count >= _maxActiveDeliveries)
            return new(false, TransportDeliveryStatus.QueueFull, 0);
        for (var i = 0; i < route.Hops.Count; i++)
        {
            var hop = route.Hops[i];
            if (!topology.TryGetLink(hop.Link, hop.From, hop.To, out var current) ||
                current.Generation != hop.Generation || current.RoutingCost != hop.Cost ||
                current.BytesPerTick != hop.BytesPerTick ||
                current.BaseLatencyTicks != hop.BaseLatencyTicks ||
                current.QueueCapacityBytes != hop.QueueCapacityBytes ||
                current.Generation != hop.Generation)
                return new(false, TransportDeliveryStatus.LinkChanged, 0);
            if (!topology.ContainsNode(hop.To))
                return new(false, TransportDeliveryStatus.DestinationRemoved, 0);
        }

        AdvanceQueues(startTick);
        var id = ++_nextDelivery;
        var record = new DeliveryRecord
        {
            Id = id,
            CorrelationId = envelope.CorrelationId,
            Source = envelope.Source,
            Destination = envelope.Destination,
            Ttl = envelope.Ttl,
            ExpiresAtTick = envelope.ExpiresAtTick,
            StartedTick = startTick,
            Payload = envelope.Payload.IsEmpty ? Array.Empty<byte>() : envelope.Payload.ToArray(),
            Hops = route.Hops.ToArray(),
        };
        if (record.Hops.Length > 0)
        {
            var status = ScheduleHop(record, startTick, topology);
            if (status != TransportDeliveryStatus.Queued)
                return new(false, status, 0);
        }
        else
        {
            EnqueueEvent(new ScheduledEvent(checked(startTick + 1), ++_nextSequence, id, EventKind.Hop));
        }
        if (record.ExpiresAtTick != long.MaxValue)
            EnqueueEvent(new ScheduledEvent(record.ExpiresAtTick, ++_nextSequence, id, EventKind.Deadline));
        _active.Add(id, record);
        Interlocked.Increment(ref _activeCount);
        if (!_byRequest.TryGetValue(record.CorrelationId, out var ids))
        {
            ids = [];
            _byRequest[record.CorrelationId] = ids;
        }
        ids.Add(id);
        _accepted++;
        return new(true, TransportDeliveryStatus.Queued, id);
    }

    public IReadOnlyList<TransportReceipt> Advance(long gameTick, ITopologySnapshot topology)
    {
        ArgumentNullException.ThrowIfNull(topology);
        if (gameTick < LastAdvancedTick)
            throw new ArgumentOutOfRangeException(nameof(gameTick), "Game clock must be monotonic.");
        List<TransportReceipt>? receipts = null;
        while (_events.TryPeek(out var scheduled, out var priority) && priority.DueTick <= gameTick)
        {
            _events.Dequeue();
            Interlocked.Decrement(ref _scheduledEvents);
            var eventTick = Math.Max(scheduled.DueTick, LastAdvancedTick);
            AdvanceQueues(eventTick);
            if (!_active.TryGetValue(scheduled.DeliveryId, out var delivery) || delivery.Terminal)
                continue;
            if (scheduled.Kind == EventKind.Deadline)
            {
                if (delivery.ExpiresAtTick <= eventTick)
                {
                    (receipts ??= []).Add(Complete(delivery,
                        TransportDeliveryStatus.TtlExpired, eventTick, "deadline"));
                }
                continue;
            }
            if (delivery.ExpiresAtTick <= eventTick)
            {
                (receipts ??= []).Add(Complete(delivery,
                    TransportDeliveryStatus.TtlExpired, eventTick, "deadline"));
                continue;
            }
            if (delivery.NextHop >= delivery.Hops.Length)
            {
                (receipts ??= []).Add(Complete(delivery,
                    TransportDeliveryStatus.Delivered, eventTick, null));
                continue;
            }
            var hop = delivery.Hops[delivery.NextHop];
            if (!topology.ContainsNode(hop.To))
            {
                (receipts ??= []).Add(Complete(delivery,
                    TransportDeliveryStatus.DestinationRemoved, eventTick, "destination_removed"));
                continue;
            }
            if (!topology.TryGetLink(hop.Link, hop.From, hop.To, out var current) ||
                current.Generation != hop.Generation)
            {
                (receipts ??= []).Add(Complete(delivery,
                    TransportDeliveryStatus.LinkChanged, eventTick, "link_changed"));
                continue;
            }
            delivery.HopsCompleted++;
            delivery.NextHop++;
            if (delivery.NextHop >= delivery.Hops.Length)
            {
                (receipts ??= []).Add(Complete(delivery,
                    TransportDeliveryStatus.Delivered, eventTick, null));
                continue;
            }
            var status = ScheduleHop(delivery, eventTick, topology);
            if (status != TransportDeliveryStatus.Queued)
                (receipts ??= []).Add(Complete(delivery, status, eventTick, StatusDetail(status)));
        }
        LastAdvancedTick = Math.Max(LastAdvancedTick, gameTick);
        AdvanceQueues(gameTick);
        return receipts ?? (IReadOnlyList<TransportReceipt>)Array.Empty<TransportReceipt>();
    }

    public bool Cancel(RequestId correlationId, long gameTick)
    {
        if (!_byRequest.TryGetValue(correlationId, out var ids))
            return false;
        var cancelled = false;
        foreach (var id in ids.ToArray())
        {
            if (!_active.TryGetValue(id, out var delivery) || delivery.Terminal)
                continue;
            delivery.Terminal = true;
            _active.Remove(id);
            Interlocked.Decrement(ref _activeCount);
            _cancelled++;
            cancelled = true;
        }
        _byRequest.Remove(correlationId);
        return cancelled;
    }

    public bool CancelDelivery(long deliveryId)
    {
        if (!_active.Remove(deliveryId, out var delivery))
            return false;
        delivery.Terminal = true;
        Interlocked.Decrement(ref _activeCount);
        if (_byRequest.TryGetValue(delivery.CorrelationId, out var ids))
        {
            ids.Remove(deliveryId);
            if (ids.Count == 0)
                _byRequest.Remove(delivery.CorrelationId);
        }
        _cancelled++;
        return true;
    }

    private TransportDeliveryStatus ScheduleHop(DeliveryRecord delivery, long tick,
        ITopologySnapshot topology)
    {
        var hop = delivery.Hops[delivery.NextHop];
        if (!topology.ContainsNode(hop.To))
            return TransportDeliveryStatus.DestinationRemoved;
        if (!topology.TryGetLink(hop.Link, hop.From, hop.To, out var current) ||
            current.Generation != hop.Generation || current.RoutingCost != hop.Cost)
            return TransportDeliveryStatus.LinkChanged;
        if (current.BytesPerTick == 0 || current.QueueCapacityBytes == 0)
            return TransportDeliveryStatus.QueueFull;
        var bytes = delivery.Payload.Length;
        if (!_linkQueues.TryGetValue(hop.Link, out var queue))
        {
            queue = new LinkQueueState { Generation = current.Generation };
            _linkQueues[hop.Link] = queue;
        }
        else if (queue.Generation != current.Generation)
        {
            Interlocked.Add(ref _queuedBytes, -queue.PendingBytes);
            queue.Pending.Clear();
            queue.PendingBytes = 0;
            queue.BusyUntilTick = 0;
            queue.Generation = current.Generation;
        }
        PruneLink(queue, tick);
        if ((ulong)queue.PendingBytes + (ulong)bytes > current.QueueCapacityBytes)
        {
            _congestion++;
            return TransportDeliveryStatus.QueueFull;
        }
        var start = Math.Max(tick, queue.BusyUntilTick);
        var ticks = Math.Max(1UL, ((ulong)bytes + current.BytesPerTick - 1UL) / current.BytesPerTick);
        var finishLong = start + (long)Math.Min(ticks, int.MaxValue);
        var finish = finishLong < start ? long.MaxValue : finishLong;
        var dueLong = finish + current.BaseLatencyTicks;
        var due = dueLong < finish ? long.MaxValue : dueLong;
        if (due >= delivery.ExpiresAtTick)
            return TransportDeliveryStatus.TtlExpired;
        queue.Pending.Enqueue((finish, bytes));
        queue.PendingBytes += bytes;
        queue.BusyUntilTick = finish;
        _peakPerLink = Math.Max(_peakPerLink, queue.PendingBytes);
        Interlocked.Add(ref _queuedBytes, bytes);
        _releases.Enqueue(new QueueRelease(finish, ++_nextReleaseSequence, hop.Link,
            current.Generation, bytes), (finish, _nextReleaseSequence));
        EnqueueEvent(new ScheduledEvent(due, ++_nextSequence, delivery.Id, EventKind.Hop));
        return TransportDeliveryStatus.Queued;
    }

    private void AdvanceQueues(long tick)
    {
        while (_releases.TryPeek(out var release, out var priority) && priority.FreeTick <= tick)
        {
            _releases.Dequeue();
            if (_linkQueues.TryGetValue(release.Link, out var queue) &&
                queue.Generation == release.Generation)
            {
                Interlocked.Add(ref _queuedBytes, -release.Bytes);
                PruneLink(queue, tick);
            }
        }
    }

    private static void PruneLink(LinkQueueState queue, long tick)
    {
        while (queue.Pending.TryPeek(out var head) && head.FreeTick <= tick)
        {
            queue.Pending.Dequeue();
            queue.PendingBytes -= head.Bytes;
        }
        if (queue.Pending.Count == 0)
            queue.BusyUntilTick = Math.Min(queue.BusyUntilTick, tick);
    }

    private void EnqueueEvent(ScheduledEvent value)
    {
        _events.Enqueue(value, (value.DueTick, value.Sequence));
        Interlocked.Increment(ref _scheduledEvents);
    }

    private TransportReceipt Complete(DeliveryRecord delivery, TransportDeliveryStatus status,
        long gameTick, string? detail)
    {
        delivery.Terminal = true;
        _active.Remove(delivery.Id);
        Interlocked.Decrement(ref _activeCount);
        if (_byRequest.TryGetValue(delivery.CorrelationId, out var ids))
        {
            ids.Remove(delivery.Id);
            if (ids.Count == 0)
                _byRequest.Remove(delivery.CorrelationId);
        }
        if (status == TransportDeliveryStatus.Delivered)
            _delivered++;
        else
        {
            _failed++;
            if (status == TransportDeliveryStatus.TtlExpired)
                _ttlExpired++;
            if (status == TransportDeliveryStatus.LinkChanged)
                _linkChanged++;
        }
        return new TransportReceipt(delivery.Id, delivery.CorrelationId, delivery.Source,
            delivery.Destination, status, delivery.StartedTick, gameTick,
            delivery.HopsCompleted, delivery.Hops.Length, delivery.Payload.Length, detail);
    }

    private static TransportDeliveryStatus RouteStatusToTransport(RouteStatus status) =>
        status switch
        {
            RouteStatus.NoRoute => TransportDeliveryStatus.NoRoute,
            RouteStatus.Cancelled => TransportDeliveryStatus.Cancelled,
            _ => TransportDeliveryStatus.InvalidRoute
        };

    private static string? StatusDetail(TransportDeliveryStatus status) =>
        status switch
        {
            TransportDeliveryStatus.QueueFull => "queue_full",
            TransportDeliveryStatus.LinkChanged => "link_changed",
            TransportDeliveryStatus.DestinationRemoved => "destination_removed",
            TransportDeliveryStatus.TtlExpired => "ttl_expired",
            _ => null
        };
}
