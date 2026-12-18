namespace NetDM.Core;

public enum NetworkRequestState : byte
{
    Submitted, AwaitingRoute, InTransit, AwaitingHandler, Returning,
    Completed, Failed, TimedOut, Cancelled
}

public enum NetworkFailureCode : byte
{
    None, NoRoute, DestinationRemoved, ServiceNotFound, EndpointNotFound,
    RouteQueueFull, TransportQueueFull, RequestQueueFull, TtlExpired, LinkChanged,
    HandlerTimeout, HostRestarted, Cancelled, ProtocolError, UncertainOutcome,
    EventQueueFull
}

public enum HandlerOutcome : byte
{
    Pending, Applied, Rejected
}

public readonly record struct RequestSnapshot(
    RequestId Id,
    NodeId Source,
    NodeId Destination,
    ServiceId ServiceId,
    string ServiceName,
    string Endpoint,
    NetworkRequestState State,
    NetworkFailureCode Failure,
    HandlerOutcome HandlerOutcome,
    string? Detail,
    long CreatedTick,
    long DeadlineTick,
    int PayloadBytes);

public sealed class NetworkRequestRecord
{
    internal NetworkRequestRecord(RequestId id, NodeId source, ulong sourceGeneration,
        NodeId destination, ulong destinationGeneration, ServiceId serviceId, ulong serviceGeneration,
        string serviceName, string serviceVersion, string endpoint, byte[] payload, string payloadDigest,
        ushort ttl, PacketTrafficClass trafficClass, long createdTick, long deadlineTick)
    {
        Id = id;
        Source = source;
        SourceGeneration = sourceGeneration;
        Destination = destination;
        DestinationGeneration = destinationGeneration;
        ServiceId = serviceId;
        ServiceGeneration = serviceGeneration;
        ServiceName = serviceName;
        ServiceVersion = serviceVersion;
        Endpoint = endpoint;
        Payload = payload;
        PayloadDigest = payloadDigest;
        Ttl = ttl;
        TrafficClass = trafficClass;
        CreatedTick = createdTick;
        DeadlineTick = deadlineTick;
        State = NetworkRequestState.Submitted;
    }

    public RequestId Id { get; }
    public NodeId Source { get; }
    public ulong SourceGeneration { get; }
    public NodeId Destination { get; }
    public ulong DestinationGeneration { get; }
    public ServiceId ServiceId { get; }
    public ulong ServiceGeneration { get; }
    public string ServiceName { get; }
    public string ServiceVersion { get; }
    public string Endpoint { get; }
    public ushort Ttl { get; }
    public PacketTrafficClass TrafficClass { get; }
    public long CreatedTick { get; }
    public long DeadlineTick { get; }
    public int PayloadBytes => Payload.Length;
    public NetworkRequestState State { get; internal set; }
    public NetworkFailureCode Failure { get; internal set; }
    public string? Detail { get; internal set; }
    public HandlerOutcome HandlerOutcome { get; internal set; }
    public long? TerminalTick { get; internal set; }
    public ulong TopologyVersion { get; internal set; }
    public long? ForwardDeliveryId { get; internal set; }
    public long? ReverseDeliveryId { get; internal set; }
    internal readonly byte[] Payload;
    internal string PayloadDigest;
    internal byte[]? ResponsePayload;
    internal bool TerminalSeen;
    internal CancellationTokenSource? RouteCancellation;

    public bool Terminal => State is NetworkRequestState.Completed or NetworkRequestState.Failed
        or NetworkRequestState.TimedOut or NetworkRequestState.Cancelled;

    public RequestSnapshot Snapshot() => new(Id, Source, Destination, ServiceId, ServiceName,
        Endpoint, State, Failure, HandlerOutcome, Detail, CreatedTick, DeadlineTick, PayloadBytes);
}

public enum RequestAdmissionStatus : byte
{
    Accepted, Duplicate, Conflict, LimitExceeded, InvalidRequest
}

/// <summary>
/// Generic request state machine. Terminal transitions are idempotent and preserve the first outcome.
/// Owned by the authoritative writer.
/// </summary>
public sealed class RequestLifecycleTable
{
    private readonly Dictionary<RequestId, NetworkRequestRecord> _requests = new();
    private readonly Queue<RequestId> _terminalOrder = new();
    private int _active;
    private int _maxPending, _maxTerminalHistory;
    private long _completed, _failed, _timedOut, _cancelled;

    public int Active => _active;
    public int Retained => _requests.Count;
    public long Completed => _completed;
    public long Failed => _failed;
    public long TimedOut => _timedOut;
    public long Cancelled => _cancelled;

    public void Configure(int maxPending, int maxTerminalHistory)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxPending);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxTerminalHistory);
        _maxPending = maxPending;
        _maxTerminalHistory = maxTerminalHistory;
    }

    public RequestAdmissionStatus TryCreate(NetworkRequestRecord candidate,
        out NetworkRequestRecord? existing)
    {
        existing = null;
        if (candidate.Id.Value == 0 || candidate.Source.Value == 0 ||
            candidate.Destination.Value == 0 || candidate.ServiceId.Value == 0 ||
            candidate.DeadlineTick <= candidate.CreatedTick)
            return RequestAdmissionStatus.InvalidRequest;
        if (_requests.TryGetValue(candidate.Id, out var found))
        {
            existing = found;
            return found.PayloadDigest == candidate.PayloadDigest
                ? RequestAdmissionStatus.Duplicate : RequestAdmissionStatus.Conflict;
        }
        if (_active >= _maxPending)
            return RequestAdmissionStatus.LimitExceeded;
        _requests.Add(candidate.Id, candidate);
        _active++;
        return RequestAdmissionStatus.Accepted;
    }

    public bool TryGet(RequestId id, out NetworkRequestRecord record) =>
        _requests.TryGetValue(id, out record!);

    public RequestSnapshot[] Capture(Func<NetworkRequestRecord, bool>? filter = null)
    {
        IEnumerable<NetworkRequestRecord> source = _requests.Values;
        if (filter is not null)
            source = source.Where(filter);
        return source.OrderBy(record => record.Id.Value).Select(record => record.Snapshot()).ToArray();
    }

    public bool TryTransition(NetworkRequestRecord record, NetworkRequestState next,
        NetworkFailureCode failure = NetworkFailureCode.None, string? detail = null)
    {
        if (record.Terminal)
            return false;
        if (!Allowed(record.State, next))
            return false;
        record.State = next;
        if (next is NetworkRequestState.Failed or NetworkRequestState.TimedOut
            or NetworkRequestState.Cancelled)
        {
            record.Failure = failure;
            record.Detail = detail;
        }
        return true;
    }

    public bool TryTerminal(NetworkRequestRecord record, NetworkRequestState next,
        NetworkFailureCode failure = NetworkFailureCode.None, string? detail = null,
        long? tick = null)
    {
        if (record.Terminal)
            return false;
        if (!IsTerminal(next) || !Allowed(record.State, next))
            return false;
        record.State = next;
        record.Failure = next == NetworkRequestState.Completed ? NetworkFailureCode.None : failure;
        record.Detail = detail;
        record.TerminalTick = tick;
        record.RouteCancellation?.Cancel();
        record.TerminalSeen = true;
        _active--;
        if (next == NetworkRequestState.Completed) _completed++;
        else if (next == NetworkRequestState.TimedOut) _timedOut++;
        else if (next == NetworkRequestState.Cancelled) _cancelled++;
        else _failed++;
        _terminalOrder.Enqueue(record.Id);
        PruneTerminalHistory();
        return true;
    }

    public void PruneTick(long tick, long retentionTicks)
    {
        while (_terminalOrder.TryPeek(out var id) &&
            _requests.TryGetValue(id, out var record) &&
            record.TerminalTick is { } ended &&
            tick - ended >= retentionTicks)
        {
            _terminalOrder.Dequeue();
            _requests.Remove(id);
        }
    }

    public int FailAllPending(NetworkFailureCode failure, string detail, long tick)
    {
        var failed = 0;
        foreach (var record in _requests.Values.Where(record => !record.Terminal).ToArray())
        {
            var state = failure == NetworkFailureCode.Cancelled
                ? NetworkRequestState.Cancelled
                : failure == NetworkFailureCode.HandlerTimeout
                    ? NetworkRequestState.TimedOut : NetworkRequestState.Failed;
            if (TryTerminal(record, state, failure, detail, tick))
                failed++;
        }
        return failed;
    }

    public void ClearHistory()
    {
        _requests.Clear();
        _terminalOrder.Clear();
        _active = 0;
    }

    private void PruneTerminalHistory()
    {
        while (_terminalOrder.Count > _maxTerminalHistory &&
            _terminalOrder.TryDequeue(out var id))
            _requests.Remove(id);
    }

    private static bool IsTerminal(NetworkRequestState state) =>
        state is NetworkRequestState.Completed or NetworkRequestState.Failed
            or NetworkRequestState.TimedOut or NetworkRequestState.Cancelled;

    private static bool Allowed(NetworkRequestState current, NetworkRequestState next)
    {
        if (next == NetworkRequestState.Completed)
            return current == NetworkRequestState.Returning;
        if (next is NetworkRequestState.Failed or NetworkRequestState.TimedOut)
            return !IsTerminal(current);
        if (next == NetworkRequestState.Cancelled)
            return current is NetworkRequestState.Submitted or NetworkRequestState.AwaitingRoute
                or NetworkRequestState.InTransit or NetworkRequestState.Returning;
        return (current, next) switch
        {
            (NetworkRequestState.Submitted, NetworkRequestState.AwaitingRoute) => true,
            (NetworkRequestState.AwaitingRoute, NetworkRequestState.InTransit) => true,
            (NetworkRequestState.InTransit, NetworkRequestState.AwaitingHandler) => true,
            (NetworkRequestState.AwaitingHandler, NetworkRequestState.Returning) => true,
            (NetworkRequestState.Returning, NetworkRequestState.Completed) => true,
            _ => false
        };
    }
}
