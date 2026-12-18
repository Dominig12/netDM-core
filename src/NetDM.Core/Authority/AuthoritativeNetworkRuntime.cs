using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Channels;

namespace NetDM.Core;

public sealed record NetworkAuthorityOptions(
    int CommandQueueCapacity = 4096,
    int MaxRouteInFlight = 256,
    int MaxPendingRequests = 8192,
    int MaxTerminalRequestHistory = 16_384,
    int MaxEvents = 32_768,
    int MaxEventBytes = 16 * 1024 * 1024,
    int MaxPayloadBytes = 1_000_000,
    long TerminalRetentionTicks = 1200,
    HostEpoch? HostEpoch = null)
{
    public void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(CommandQueueCapacity);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxRouteInFlight);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxPendingRequests);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxTerminalRequestHistory);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxEvents);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxEventBytes);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxPayloadBytes);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(TerminalRetentionTicks);
        if (MaxEvents < MaxPendingRequests * 2)
            throw new ArgumentOutOfRangeException(nameof(MaxEvents),
                "The event queue must be able to hold terminal and handler events for all pending requests.");
    }
}

public sealed record NetworkCommandReceipt(bool Ok, string? Error, object? Value = null);

public sealed record MutationResult(string Status, object? Value = null);

public abstract record NetworkCommand;

public sealed record RegisterNodeCommand(NetworkNodeDescriptor Descriptor) : NetworkCommand;

public sealed record UpdateNodeCommand(NodeId Id, ulong Generation,
    IReadOnlyList<NetworkInterfaceDescriptor>? Interfaces = null, bool? CanForward = null,
    string? Metadata = null) : NetworkCommand;

public sealed record RemoveNodeCommand(NodeId Id, ulong Generation) : NetworkCommand;

public sealed record SetLinkCommand(LinkId Id, NodeId Source, NodeId Destination,
    uint RoutingCost, LinkTransportParameters Transport) : NetworkCommand;

public sealed record RemoveLinkCommand(LinkId Id, ulong Generation) : NetworkCommand;

public sealed record RegisterServiceCommand(ServiceDescriptor Descriptor) : NetworkCommand;

public sealed record UpdateServiceCommand(ServiceId Id, NodeId Owner, ulong ExpectedGeneration,
    string Name, string Version, IReadOnlyList<string> Endpoints, ulong NewGeneration) : NetworkCommand;

public sealed record RemoveServiceCommand(ServiceId Id, NodeId Owner, ulong ExpectedGeneration) : NetworkCommand;

public sealed record AdvanceClockCommand(long Tick) : NetworkCommand;

public sealed record SubmitServiceRequestCommand(
    RequestId Id,
    NodeId Source,
    ulong SourceGeneration,
    ServiceId? TargetServiceId,
    string? ServiceName,
    NodeId? TargetOwner,
    string Endpoint,
    ReadOnlyMemory<byte> Payload,
    ushort Ttl = 64,
    int TimeoutTicks = 600,
    PacketTrafficClass TrafficClass = PacketTrafficClass.Interactive) : NetworkCommand;

public sealed record HandlerResponseCommand(
    RequestId Id,
    NodeId HandlerNode,
    ulong HandlerNodeGeneration,
    bool Applied,
    string? Reason,
    ReadOnlyMemory<byte> Payload) : NetworkCommand;

public sealed record CancelRequestCommand(RequestId Id, string? Reason = null) : NetworkCommand;

public sealed record NetworkSnapshotLink(
    LinkId Id,
    NodeId Source,
    NodeId Destination,
    uint RoutingCost,
    LinkTransportParameters Transport);

public sealed record NetworkSnapshotService(ServiceDescriptor Descriptor, ulong OwnerNodeGeneration);

public sealed record NetworkSnapshotData(
    IReadOnlyList<NetworkNodeDescriptor> Nodes,
    IReadOnlyList<NetworkSnapshotLink> Links,
    IReadOnlyList<NetworkSnapshotService> Services);

public sealed record ReplaceNetworkSnapshotCommand(NetworkSnapshotData Data) : NetworkCommand;

public sealed record BeginSessionCommand(RoundEpoch RoundEpoch, bool AbandonPending = true) : NetworkCommand;

public sealed record ReconcileCommand : NetworkCommand;

public sealed record DrainEventsCommand(int MaxCount = 64, int MaxBytes = 262_144) : NetworkCommand;

public enum NetworkEventKind : byte
{
    HandlerInvoke, RequestCompleted
}

public sealed record NetworkEvent(
    long Sequence,
    NetworkEventKind Kind,
    HostEpoch HostEpoch,
    RoundEpoch RoundEpoch,
    RequestId RequestId,
    NodeId Node,
    ulong NodeGeneration,
    ServiceId ServiceId,
    string ServiceName,
    string ServiceVersion,
    string Endpoint,
    NetworkRequestState State,
    NetworkFailureCode Failure,
    HandlerOutcome HandlerOutcome,
    string? Detail,
    ReadOnlyMemory<byte> Payload,
    long GameTick);

public sealed record NetworkAuthorityMetrics(
    HostEpoch HostEpoch,
    RoundEpoch RoundEpoch,
    long GameTick,
    TopologyVersion TopologyVersion,
    int Nodes,
    int Links,
    int Services,
    int ActiveRequests,
    int QueuedCommands,
    long CommandsAccepted,
    long CommandsRejected,
    long RouteQueueRejections,
    int RouteJobsInFlight,
    int PendingEvents,
    long QueuedEventBytes,
    long EventsDelivered,
    long EventsDropped,
    long CompletedRequests,
    long FailedRequests,
    long TimedOutRequests,
    long CancelledRequests,
    TransportCounters Transport,
    WorkSchedulerCounters Routing);

/// <summary>
/// Generic network authority. A single writer task owns nodes, topology, services, request
/// lifecycle, transport queues and event outbox. Route workers only read immutable snapshots and
/// post proposals back through the bounded channel; they never mutate authoritative state.
/// </summary>
public sealed class AuthoritativeNetworkRuntime : IAsyncDisposable
{
    private sealed record CommandItem(NetworkCommand Command,
        TaskCompletionSource<NetworkCommandReceipt> Completion);
    private sealed record RouteWorkResult(RequestId RequestId, bool Reverse,
        TopologyVersion SnapshotVersion, RouteResolution Resolution, string? Error);
    private sealed record RouteCompletedItem(RouteWorkResult Result);
    private sealed record DeliveryKey(RequestId RequestId, bool Reverse);

    private readonly NetworkAuthorityOptions _options;
    private readonly PriorityWorkScheduler _scheduler;
    private readonly IRouteResolver _resolver;
    private readonly Channel<object> _items;
    private readonly CancellationTokenSource _shutdown = new();
    private readonly SemaphoreSlim _eventSignal = new(0, 1);
    private NodeRegistry _nodes = new();
    private ServiceRegistry _services = new();
    private readonly RequestLifecycleTable _requests = new();
    private readonly DiscreteEventTransport _transport;
    private ImmutableNetworkTopology _topology = ImmutableNetworkTopology.Empty;
    private readonly Queue<NetworkEvent> _events = new();
    private readonly Dictionary<DeliveryKey, RequestId> _deliveryOwners = new();
    private readonly PriorityQueue<(long DueTick, long Sequence, RequestId Id), (long, long)> _deadlines = new();
    private readonly Dictionary<RequestId, long> _deadlineSequences = new();
    private long _nextEventSequence, _nextDeadlineSequence;
    private long _gameTick;
    private long _roundEpoch;
    private long _queuedCommands, _routeOutstanding;
    private long _commandsAccepted, _commandsRejected, _routeQueueRejections;
    private long _eventCount, _eventBytes, _eventsDelivered, _eventsDropped;
    private long _activeRequests, _completedRequests, _failedRequests, _timedOutRequests, _cancelledRequests;
    private volatile bool _started;
    private volatile bool _stopping;
    private Task? _writerTask;
    private CancellationTokenSource? _linkedLifetime;

    public AuthoritativeNetworkRuntime(NetworkAuthorityOptions options, PriorityWorkScheduler scheduler,
        IRouteResolver? resolver = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(scheduler);
        options.Validate();
        _options = options;
        _scheduler = scheduler;
        _resolver = resolver ?? new DijkstraRouteResolver();
        HostEpoch = options.HostEpoch ??
            new HostEpoch((ulong)Random.Shared.NextInt64(1, long.MaxValue));
        _transport = new DiscreteEventTransport(options.MaxPendingRequests * 2, options.MaxPayloadBytes);
        _requests.Configure(options.MaxPendingRequests, options.MaxTerminalRequestHistory);
        _items = Channel.CreateBounded<object>(new BoundedChannelOptions(
            options.CommandQueueCapacity + options.MaxRouteInFlight)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.Wait
        });
    }

    public HostEpoch HostEpoch { get; }
    public RoundEpoch RoundEpoch => new((ulong)Interlocked.Read(ref _roundEpoch));
    public long GameTick => Interlocked.Read(ref _gameTick);
    public bool IsRunning => _started && !_stopping && _writerTask is { IsCompleted: false };
    public ImmutableNetworkTopology Topology => Volatile.Read(ref _topology);
    public IReadOnlyDictionary<NodeId, NetworkNodeDescriptor> Nodes => _nodes.Snapshot;
    public IReadOnlyDictionary<ServiceId, ServiceDescriptor> Services => _services.Snapshot;

    public Task StartAsync(CancellationToken lifetime = default)
    {
        if (_started)
            return Task.CompletedTask;
        _started = true;
        if (lifetime.CanBeCanceled)
        {
            _linkedLifetime = CancellationTokenSource.CreateLinkedTokenSource(lifetime, _shutdown.Token);
            _writerTask = Task.Run(() => WriterLoopAsync(_linkedLifetime.Token));
        }
        else
        {
            _writerTask = Task.Run(() => WriterLoopAsync(_shutdown.Token));
        }
        return Task.CompletedTask;
    }

    public bool TryEnqueue(NetworkCommand command, out Task<NetworkCommandReceipt> completion)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (!_started || _stopping || Volatile.Read(ref _queuedCommands) >= _options.CommandQueueCapacity)
        {
            Interlocked.Increment(ref _commandsRejected);
            completion = Task.FromResult(new NetworkCommandReceipt(false, "busy"));
            return false;
        }
        var source = new TaskCompletionSource<NetworkCommandReceipt>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        Interlocked.Increment(ref _queuedCommands);
        if (!_items.Writer.TryWrite(new CommandItem(command, source)))
        {
            Interlocked.Decrement(ref _queuedCommands);
            Interlocked.Increment(ref _commandsRejected);
            completion = Task.FromResult(new NetworkCommandReceipt(false, "busy"));
            return false;
        }
        completion = source.Task;
        return true;
    }

    public async ValueTask<NetworkCommandReceipt> ExecuteAsync(NetworkCommand command,
        CancellationToken cancellationToken = default)
    {
        if (!TryEnqueue(command, out var receipt))
            return await receipt.ConfigureAwait(false);
        return await receipt.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    public bool TryDrainEvents(int maxCount, int maxBytes, out NetworkEvent[] events)
    {
        // Event dequeue is authoritative-state mutation, so it is also posted through the writer.
        events = Array.Empty<NetworkEvent>();
        if (!TryEnqueue(new DrainEventsCommand(maxCount, maxBytes), out var completion))
            return false;
        if (!completion.Wait(TimeSpan.FromSeconds(5)))
            return false;
        if (completion.Result is { Ok: true, Value: NetworkEvent[] drained })
        {
            events = drained;
            return true;
        }
        return false;
    }

    public async ValueTask<NetworkEvent[]> DrainEventsAsync(int maxCount = 64,
        int maxBytes = 262_144, CancellationToken cancellationToken = default)
    {
        if (!TryEnqueue(new DrainEventsCommand(maxCount, maxBytes), out var completion))
            return Array.Empty<NetworkEvent>();
        var receipt = await completion.WaitAsync(cancellationToken).ConfigureAwait(false);
        return receipt is { Ok: true, Value: NetworkEvent[] drained }
            ? drained : Array.Empty<NetworkEvent>();
    }

    public ValueTask WaitForEventsAsync(CancellationToken cancellationToken) =>
        new(_eventSignal.WaitAsync(cancellationToken));

    public async ValueTask<IReadOnlyList<RequestSnapshot>> ReconcileAsync(
        CancellationToken cancellationToken = default)
    {
        var receipt = await ExecuteAsync(new ReconcileCommand(), cancellationToken).ConfigureAwait(false);
        return receipt.Value as IReadOnlyList<RequestSnapshot> ?? Array.Empty<RequestSnapshot>();
    }

    public NetworkAuthorityMetrics CaptureMetrics()
    {
        var topology = Topology;
        return new NetworkAuthorityMetrics(
            HostEpoch, RoundEpoch, GameTick, topology.Version,
            _nodes.Count, topology.LinkCount, _services.Count,
            (int)Math.Min(int.MaxValue, Interlocked.Read(ref _activeRequests)),
            (int)Math.Min(int.MaxValue, Interlocked.Read(ref _queuedCommands)),
            Interlocked.Read(ref _commandsAccepted), Interlocked.Read(ref _commandsRejected),
            Interlocked.Read(ref _routeQueueRejections),
            (int)Math.Min(int.MaxValue, Interlocked.Read(ref _routeOutstanding)),
            (int)Math.Min(int.MaxValue, Interlocked.Read(ref _eventCount)),
            Interlocked.Read(ref _eventBytes), Interlocked.Read(ref _eventsDelivered),
            Interlocked.Read(ref _eventsDropped), Interlocked.Read(ref _completedRequests),
            Interlocked.Read(ref _failedRequests), Interlocked.Read(ref _timedOutRequests),
            Interlocked.Read(ref _cancelledRequests), _transport.Capture(), _scheduler.Capture());
    }

    private async Task WriterLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var item in _items.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                if (cancellationToken.IsCancellationRequested)
                    break;
                switch (item)
                {
                    case CommandItem command:
                        Interlocked.Decrement(ref _queuedCommands);
                        Interlocked.Increment(ref _commandsAccepted);
                        ExecuteCommand(command);
                        break;
                    case RouteCompletedItem route:
                        Interlocked.Decrement(ref _routeOutstanding);
                        ProcessRouteResult(route.Result);
                        break;
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        finally
        {
            while (_items.Reader.TryRead(out var pending))
            {
                if (pending is CommandItem command)
                    command.Completion.TrySetResult(new NetworkCommandReceipt(false, "host_stopping"));
            }
            foreach (var request in _requests.Capture().Where(item => !IsTerminal(item.State)))
            {
                if (_requests.TryGet(request.Id, out var record))
                {
                    record.RouteCancellation?.Cancel();
                    record.RouteCancellation?.Dispose();
                    record.RouteCancellation = null;
                }
            }
        }
    }

    private void ExecuteCommand(CommandItem item)
    {
        try
        {
            var receipt = item.Command switch
            {
                RegisterNodeCommand command => HandleRegisterNode(command),
                UpdateNodeCommand command => HandleUpdateNode(command),
                RemoveNodeCommand command => HandleRemoveNode(command),
                SetLinkCommand command => HandleSetLink(command),
                RemoveLinkCommand command => HandleRemoveLink(command),
                RegisterServiceCommand command => HandleRegisterService(command),
                UpdateServiceCommand command => HandleUpdateService(command),
                RemoveServiceCommand command => HandleRemoveService(command),
                AdvanceClockCommand command => HandleAdvanceClock(command),
                SubmitServiceRequestCommand command => HandleServiceRequest(command),
                HandlerResponseCommand command => HandleHandlerResponse(command),
                CancelRequestCommand command => HandleCancelRequest(command),
                ReplaceNetworkSnapshotCommand command => HandleReplaceSnapshot(command),
                BeginSessionCommand command => HandleBeginSession(command),
                ReconcileCommand => new NetworkCommandReceipt(true, null,
                    _requests.Capture()),
                DrainEventsCommand command => HandleDrainEvents(command),
                _ => new NetworkCommandReceipt(false, "unknown_operation")
            };
            item.Completion.TrySetResult(receipt);
        }
        catch (Exception ex)
        {
            item.Completion.TrySetResult(new NetworkCommandReceipt(false, "internal_error", ex.Message));
        }
    }

    private NetworkCommandReceipt HandleRegisterNode(RegisterNodeCommand command)
    {
        var status = _nodes.Register(command.Descriptor, out var stored);
        if (status is not (NodeRegistryStatus.Ok or NodeRegistryStatus.Duplicate))
            return new(false, NodeError(status));
        if (status == NodeRegistryStatus.Ok)
        {
            _services.OnNodeRegistered(stored!.Id, stored.Generation);
            var current = Topology;
            var forwarding = current.Forwarding.SetItem(stored.Id, stored.CanForward);
            PublishTopology(current.Outgoing, current.Links, forwarding, bump: true);
        }
        return new(true, null, new MutationResult(
            status == NodeRegistryStatus.Duplicate ? "duplicate" : "ok", stored));
    }

    private NetworkCommandReceipt HandleUpdateNode(UpdateNodeCommand command)
    {
        var before = _nodes.TryGet(command.Id, out var old) ? old : null;
        var status = _nodes.UpdateMetadata(command.Id, command.Generation, command.Interfaces,
            command.CanForward, command.Metadata, out var stored);
        if (status is not (NodeRegistryStatus.Ok or NodeRegistryStatus.Duplicate))
            return new(false, NodeError(status));
        if (status == NodeRegistryStatus.Ok && stored is not null &&
            before is not null && before.CanForward != stored.CanForward)
        {
            var current = Topology;
            PublishTopology(current.Outgoing, current.Links,
                current.Forwarding.SetItem(stored.Id, stored.CanForward), bump: true);
        }
        return new(true, null, new MutationResult(
            status == NodeRegistryStatus.Duplicate ? "duplicate" : "ok", stored));
    }

    private NetworkCommandReceipt HandleRemoveNode(RemoveNodeCommand command)
    {
        var status = _nodes.Remove(command.Id, command.Generation, out var removed);
        if (status != NodeRegistryStatus.Ok)
            return new(false, NodeError(status));
        _services.OnNodeRemoved(command.Id);
        var current = Topology;
        var outgoing = current.Outgoing.ToBuilder();
        var links = current.Links.ToBuilder();
        if (outgoing.TryGetValue(command.Id, out var own))
        {
            foreach (var edge in own)
                links.Remove(edge.Link);
            outgoing.Remove(command.Id);
        }
        foreach (var source in current.Outgoing.Keys.ToArray())
        {
            if (!outgoing.TryGetValue(source, out var edges))
                continue;
            var kept = edges.Where(edge => edge.Destination != command.Id).ToArray();
            if (kept.Length == edges.Length)
                continue;
            if (source == command.Id)
                outgoing.Remove(source);
            else
                outgoing[source] = kept.ToImmutableArray();
            foreach (var edge in edges.Where(edge => edge.Destination == command.Id))
                links.Remove(edge.Link);
        }
        foreach (var dead in links.Where(pair => pair.Value.Source == command.Id ||
            pair.Value.Adjacent.Destination == command.Id).Select(pair => pair.Key).ToArray())
            links.Remove(dead);
        var forwarding = current.Forwarding.Remove(command.Id);
        PublishTopology(outgoing.ToImmutable(), links.ToImmutable(), forwarding, bump: true, force: true);
        FailRequestsForRemovedNode(command.Id);
        return new(true, null, new MutationResult("ok", removed));
    }

    private NetworkCommandReceipt HandleSetLink(SetLinkCommand command)
    {
        var link = command;
        if (link.Id.Value == 0 || link.Source.Value == 0 || link.Destination.Value == 0 ||
            link.Source == link.Destination || link.RoutingCost == 0 ||
            link.Transport.BytesPerTick == 0 || link.Transport.QueueCapacityBytes == 0 ||
            link.Transport.Generation == 0)
            return new(false, "invalid_request");
        var current = Topology;
        if (!current.ContainsNode(link.Source) || !current.ContainsNode(link.Destination))
            return new(false, "unknown_node");
        if (current.TryGetLink(link.Id, out var existing))
        {
            if (existing.Source != link.Source || existing.Adjacent.Destination != link.Destination)
                return new(false, "conflict");
            var next = new AdjacentLink(link.Id, link.Destination, link.RoutingCost,
                link.Transport.BaseLatencyTicks, link.Transport.BytesPerTick,
                link.Transport.Generation, link.Transport.QueueCapacityBytes);
            if (SkyEquals(existing.Adjacent, next))
                return new(true, null, new MutationResult("duplicate", next));
            if (link.Transport.Generation <= existing.Adjacent.Generation)
                return new(false, "stale_generation");
            return PublishLinkChange(current, existing.Source, existing.Adjacent, next);
        }
        var added = new AdjacentLink(link.Id, link.Destination, link.RoutingCost,
            link.Transport.BaseLatencyTicks, link.Transport.BytesPerTick,
            link.Transport.Generation, link.Transport.QueueCapacityBytes);
        return PublishLinkChange(current, link.Source, null, added);
    }

    private NetworkCommandReceipt PublishLinkChange(ImmutableNetworkTopology current,
        NodeId source, AdjacentLink? oldEdge, AdjacentLink next)
    {
        var outgoing = current.Outgoing.ToBuilder();
        var links = current.Links.ToBuilder();
        var edges = outgoing.TryGetValue(source, out var existing)
            ? existing.Where(edge => edge.Link != next.Link && (oldEdge is null || edge.Link != oldEdge.Value.Link)).ToList()
            : [];
        if (oldEdge is { } previous)
            links.Remove(previous.Link);
        edges.Add(next);
        edges.Sort(static (left, right) =>
        {
            var destination = left.Destination.Value.CompareTo(right.Destination.Value);
            return destination != 0 ? destination : left.Link.Value.CompareTo(right.Link.Value);
        });
        outgoing[source] = edges.ToImmutableArray();
        links[next.Link] = new TopologyLink(source, next);
        PublishTopology(outgoing.ToImmutable(), links.ToImmutable(), current.Forwarding, bump: true);
        return new(true, null, new MutationResult("ok", next));
    }

    private NetworkCommandReceipt HandleRemoveLink(RemoveLinkCommand command)
    {
        var current = Topology;
        if (!current.TryGetLink(command.Id, out var existing))
            return new(false, "unknown_link");
        if (existing.Adjacent.Generation != command.Generation)
            return new(false, "stale_generation");
        var outgoing = current.Outgoing.ToBuilder();
        if (outgoing.TryGetValue(existing.Source, out var edges))
        {
            var kept = edges.Where(edge => edge.Link != command.Id).ToImmutableArray();
            if (kept.Length == 0)
                outgoing.Remove(existing.Source);
            else
                outgoing[existing.Source] = kept;
        }
        var links = current.Links.Remove(command.Id);
        PublishTopology(outgoing.ToImmutable(), links, current.Forwarding, bump: true);
        return new(true, null, new MutationResult("ok", existing.Adjacent));
    }

    private NetworkCommandReceipt HandleRegisterService(RegisterServiceCommand command)
    {
        var status = _services.Register(command.Descriptor, out var stored);
        if (status is not (ServiceRegistryStatus.Ok or ServiceRegistryStatus.Duplicate))
            return new(false, ServiceError(status));
        return new(true, null, new MutationResult(
            status == ServiceRegistryStatus.Duplicate ? "duplicate" : "ok", stored));
    }

    private NetworkCommandReceipt HandleUpdateService(UpdateServiceCommand command)
    {
        var status = _services.Update(command.Id, command.Owner, command.ExpectedGeneration,
            command.Name, command.Version, command.Endpoints, command.NewGeneration, out var stored);
        if (status != ServiceRegistryStatus.Ok)
            return new(false, ServiceError(status));
        FailRequestsForChangedService(command.Id, stored!);
        return new(true, null, new MutationResult("ok", stored));
    }

    private NetworkCommandReceipt HandleRemoveService(RemoveServiceCommand command)
    {
        var status = _services.Remove(command.Id, command.Owner, command.ExpectedGeneration,
            out var removed);
        if (status != ServiceRegistryStatus.Ok)
            return new(false, ServiceError(status));
        FailRequestsForChangedService(command.Id, removed!);
        return new(true, null, new MutationResult("ok", removed));
    }

    private NetworkCommandReceipt HandleAdvanceClock(AdvanceClockCommand command)
    {
        var current = Interlocked.Read(ref _gameTick);
        if (command.Tick < current)
            return new(false, "non_monotonic_clock");
        Interlocked.Exchange(ref _gameTick, command.Tick);
        var topology = Topology;
        var receipts = _transport.Advance(command.Tick, topology);
        foreach (var receipt in receipts)
            ProcessTransportReceipt(receipt);
        ProcessDeadlines(command.Tick);
        _requests.PruneTick(command.Tick, _options.TerminalRetentionTicks);
        return new(true, null, new { gameTick = command.Tick });
    }

    private NetworkCommandReceipt HandleServiceRequest(SubmitServiceRequestCommand command)
    {
        if (command.Id.Value == 0 || command.Source.Value == 0 ||
            command.Endpoint is not { Length: > 0 and <= 128 } ||
            command.TimeoutTicks <= 0 || command.Ttl == 0 ||
            command.Payload.Length > _options.MaxPayloadBytes)
            return new(false, "invalid_request");
        if (!_nodes.TryGet(command.Source, out var source) ||
            source.Generation != command.SourceGeneration)
            return new(false, source is null ? "unknown_node" : "stale_generation");
        ServiceDescriptor? descriptor = null;
        if (command.TargetServiceId is { } id)
        {
            _services.TryGet(id, out descriptor!);
        }
        else if (command.ServiceName is { Length: > 0 } name)
        {
            var matches = _services.FindByName(name);
            if (command.TargetOwner is { } owner)
                matches = matches.Where(item => item.Owner == owner).ToArray();
            if (matches.Length == 1)
                descriptor = matches[0];
            else if (matches.Length > 1)
                return new(false, "ambiguous_service");
        }
        if (descriptor is null)
            return new(false, "unknown_service");
        if (!_nodes.TryGet(descriptor.Owner, out var destination))
            return new(false, "unknown_node");
        if (!descriptor.Endpoints.Contains(command.Endpoint))
            return new(false, "unknown_endpoint");
        if (_eventCount + 2 > _options.MaxEvents ||
            _eventBytes + (long)command.Payload.Length * 2 + 512 > _options.MaxEventBytes)
            return new(false, "event_queue_full");
        var tick = GameTick;
        long deadline;
        try { deadline = checked(tick + command.TimeoutTicks); }
        catch (OverflowException) { return new(false, "invalid_request"); }
        var payload = command.Payload.IsEmpty ? Array.Empty<byte>() : command.Payload.ToArray();
        var digest = Convert.ToHexString(SHA256.HashData(payload));
        var record = new NetworkRequestRecord(command.Id, command.Source, command.SourceGeneration,
            descriptor.Owner, destination.Generation, descriptor.Id, descriptor.Generation, descriptor.Name,
            descriptor.Version, command.Endpoint, payload, digest, command.Ttl,
            command.TrafficClass, tick, deadline);
        var admission = _requests.TryCreate(record, out var existing);
        if (admission == RequestAdmissionStatus.Duplicate)
            return new(true, null, new MutationResult("duplicate", existing!.Snapshot()));
        if (admission == RequestAdmissionStatus.Conflict)
            return new(false, "idempotency_conflict");
        if (admission == RequestAdmissionStatus.LimitExceeded)
            return new(false, "request_queue_full");
        if (admission != RequestAdmissionStatus.Accepted)
            return new(false, "invalid_request");
        Interlocked.Increment(ref _activeRequests);
        _deadlineSequences[record.Id] = ++_nextDeadlineSequence;
        _deadlines.Enqueue((record.DeadlineTick, _deadlineSequences[record.Id], record.Id),
            (record.DeadlineTick, _deadlineSequences[record.Id]));
        if (!_requests.TryTransition(record, NetworkRequestState.AwaitingRoute))
        {
            FinishRequest(record, NetworkRequestState.Failed, NetworkFailureCode.ProtocolError,
                "invalid_state");
            return new(false, "invalid_request");
        }
        ScheduleRoute(record, reverse: false);
        return new(true, null, record.Snapshot());
    }

    private NetworkCommandReceipt HandleHandlerResponse(HandlerResponseCommand command)
    {
        if (!_requests.TryGet(command.Id, out var record))
            return new(false, "unknown_request");
        if (record.Terminal)
            return new(true, null, new MutationResult("duplicate", record.Snapshot()));
        if (record.State != NetworkRequestState.AwaitingHandler)
            return new(false, "invalid_state");
        if (command.HandlerNode != record.Destination ||
            command.HandlerNodeGeneration != record.DestinationGeneration ||
            !_nodes.TryGet(command.HandlerNode, out var node) ||
            node.Generation != record.DestinationGeneration)
            return new(false, "stale_generation");
        if (command.Payload.Length > _options.MaxPayloadBytes)
            return new(false, "payload_too_large");
        record.HandlerOutcome = command.Applied ? HandlerOutcome.Applied : HandlerOutcome.Rejected;
        record.ResponsePayload = command.Payload.IsEmpty
            ? Array.Empty<byte>() : command.Payload.ToArray();
        if (!string.IsNullOrWhiteSpace(command.Reason))
            record.Detail = command.Reason!.Length <= 256
                ? command.Reason : command.Reason[..256];
        if (!_requests.TryTransition(record, NetworkRequestState.Returning))
            return new(false, "invalid_state");
        ScheduleRoute(record, reverse: true);
        return new(true, null, record.Snapshot());
    }

    private NetworkCommandReceipt HandleCancelRequest(CancelRequestCommand command)
    {
        if (!_requests.TryGet(command.Id, out var record))
            return new(false, "unknown_request");
        if (record.Terminal)
            return new(true, null, new MutationResult("duplicate", record.Snapshot()));
        if (record.State == NetworkRequestState.AwaitingHandler)
            return new(false, "effect_presented");
        if (!_requests.TryTerminal(record, NetworkRequestState.Cancelled,
            NetworkFailureCode.Cancelled, command.Reason ?? "cancelled", GameTick))
            return new(false, "invalid_state");
        CancelRequestResources(record);
        Interlocked.Increment(ref _cancelledRequests);
        Interlocked.Decrement(ref _activeRequests);
        EmitCompleted(record);
        return new(true, null, record.Snapshot());
    }

    private NetworkCommandReceipt HandleBeginSession(BeginSessionCommand command)
    {
        if (command.RoundEpoch.Value == 0)
            return new(false, "invalid_request");
        Interlocked.Exchange(ref _roundEpoch, (long)command.RoundEpoch.Value);
        var abandoned = 0;
        if (command.AbandonPending)
        {
            foreach (var record in ActiveRecords())
            {
                var failure = record.State == NetworkRequestState.AwaitingHandler
                    ? NetworkFailureCode.UncertainOutcome : NetworkFailureCode.HostRestarted;
                if (_requests.TryTerminal(record, NetworkRequestState.Failed, failure,
                    "session_replaced", GameTick))
                {
                    CancelRequestResources(record);
                    Interlocked.Increment(ref _failedRequests);
                    Interlocked.Decrement(ref _activeRequests);
                    abandoned++;
                }
            }
        }
        ClearEvents();
        return new(true, null, new { abandoned, hostEpoch = HostEpoch.ToString() });
    }

    private NetworkCommandReceipt HandleReplaceSnapshot(ReplaceNetworkSnapshotCommand command)
    {
        var data = command.Data ?? throw new ArgumentNullException(nameof(command));
        if (data.Nodes.Count > 65_536 || data.Links.Count > 262_144 || data.Services.Count > ServiceRegistry.MaxServices)
            return new(false, "limit_exceeded");
        var nodes = new NodeRegistry();
        var nodeMap = new Dictionary<NodeId, NetworkNodeDescriptor>();
        foreach (var descriptor in data.Nodes)
        {
            if (descriptor is null || descriptor.Id.Value == 0 || descriptor.Generation == 0 ||
                !NodeRegistry.IsValidInterfaces(descriptor.Interfaces) ||
                nodeMap.ContainsKey(descriptor.Id))
                return new(false, "invalid_request");
            if (nodes.Register(descriptor, out var stored) != NodeRegistryStatus.Ok)
                return new(false, "invalid_request");
            nodeMap[descriptor.Id] = stored!;
        }
        var outgoing = new Dictionary<NodeId, List<AdjacentLink>>();
        var links = new Dictionary<LinkId, TopologyLink>();
        foreach (var link in data.Links)
        {
            if (link is null || link.Id.Value == 0 ||
                link.Source.Value == 0 || link.Destination.Value == 0 ||
                link.Source == link.Destination ||
                link.RoutingCost == 0 || link.Transport.BytesPerTick == 0 ||
                link.Transport.QueueCapacityBytes == 0 || link.Transport.Generation == 0 ||
                !nodeMap.ContainsKey(link.Source) || !nodeMap.ContainsKey(link.Destination) ||
                links.ContainsKey(link.Id))
                return new(false, "invalid_request");
            var adjacent = new AdjacentLink(link.Id, link.Destination, link.RoutingCost,
                link.Transport.BaseLatencyTicks, link.Transport.BytesPerTick,
                link.Transport.Generation, link.Transport.QueueCapacityBytes);
            links.Add(link.Id, new TopologyLink(link.Source, adjacent));
            if (!outgoing.TryGetValue(link.Source, out var list))
            {
                list = [];
                outgoing[link.Source] = list;
            }
            list.Add(adjacent);
        }
        var services = new ServiceRegistry();
        foreach (var node in nodeMap.Values)
            services.OnNodeRegistered(node.Id, node.Generation);
        foreach (var item in data.Services)
        {
            if (item is null || item.Descriptor is null ||
                !nodeMap.TryGetValue(item.Descriptor.Owner, out var owner) ||
                owner.Generation != item.OwnerNodeGeneration)
                return new(false, "invalid_request");
            var status = services.Register(item.Descriptor, out _);
            if (status is not (ServiceRegistryStatus.Ok or ServiceRegistryStatus.Duplicate))
                return new(false, "invalid_request");
        }
        // The writer is the only thread mutating these references; readers see immutable snapshots.
        _nodes = nodes;
        _services = services;
        var outgoingImmutable = outgoing.ToDictionary(pair => pair.Key, pair =>
        {
            pair.Value.Sort(static (left, right) =>
            {
                var destination = left.Destination.Value.CompareTo(right.Destination.Value);
                return destination != 0 ? destination : left.Link.Value.CompareTo(right.Link.Value);
            });
            return pair.Value.ToImmutableArray();
        });
        var forwarding = nodeMap.Values.ToImmutableDictionary(node => node.Id, node => node.CanForward);
        PublishTopology(outgoingImmutable.ToImmutableDictionary(), links.ToImmutableDictionary(),
            forwarding, bump: true, force: true);
        foreach (var record in ActiveRecords())
        {
            if (_requests.TryTerminal(record, NetworkRequestState.Failed,
                NetworkFailureCode.HostRestarted, "snapshot_replaced", GameTick))
            {
                CancelRequestResources(record);
                Interlocked.Increment(ref _failedRequests);
                Interlocked.Decrement(ref _activeRequests);
            }
        }
        return new(true, null, new MutationResult("ok",
            new { nodes = nodeMap.Count, links = links.Count, services = services.Count }));
    }

    private NetworkCommandReceipt HandleDrainEvents(DrainEventsCommand command)
    {
        if (command.MaxCount <= 0 || command.MaxBytes <= 0)
            return new(false, "invalid_request");
        var drained = new List<NetworkEvent>(Math.Min(command.MaxCount, _events.Count));
        var bytes = 0;
        while (drained.Count < command.MaxCount && _events.TryPeek(out var next))
        {
            var size = next.Payload.Length + 256;
            if (drained.Count > 0 && bytes + size > command.MaxBytes)
                break;
            _events.Dequeue();
            drained.Add(next);
            bytes += size;
            Interlocked.Decrement(ref _eventCount);
            Interlocked.Add(ref _eventBytes, -size);
            Interlocked.Increment(ref _eventsDelivered);
        }
        if (_events.Count > 0)
            SignalEvent();
        return new(true, null, drained.ToArray());
    }

    private void ScheduleRoute(NetworkRequestRecord record, bool reverse)
    {
        if (record.Terminal)
            return;
        if (Interlocked.Increment(ref _routeOutstanding) > _options.MaxRouteInFlight)
        {
            Interlocked.Decrement(ref _routeOutstanding);
            Interlocked.Increment(ref _routeQueueRejections);
            FinishRequest(record, NetworkRequestState.Failed, NetworkFailureCode.RouteQueueFull,
                "route_queue_full");
            return;
        }
        record.RouteCancellation?.Cancel();
        record.RouteCancellation?.Dispose();
        var cancellation = new CancellationTokenSource();
        record.RouteCancellation = cancellation;
        var snapshot = Topology;
        var source = reverse ? record.Destination : record.Source;
        var destination = reverse ? record.Source : record.Destination;
        var id = record.Id;
        var snapshotVersion = snapshot.Version;
        var priority = record.TrafficClass == PacketTrafficClass.Interactive
            ? WorkPriority.Interactive : WorkPriority.Background;
        var options = new RouteOptions();
        if (!_scheduler.TrySchedule(token =>
            {
                try
                {
                    var resolution = _resolver.ResolveAsync(snapshot, source, destination,
                        options, token).AsTask().GetAwaiter().GetResult();
                    return new RouteWorkResult(id, reverse, snapshotVersion, resolution, null);
                }
                catch (Exception ex)
                {
                    return new RouteWorkResult(id, reverse, snapshotVersion,
                        RouteResolution.Missing(RouteStatus.NoRoute, snapshotVersion), ex.Message);
                }
            }, priority, cancellation.Token, out Task<RouteWorkResult>? task))
        {
            Interlocked.Decrement(ref _routeOutstanding);
            Interlocked.Increment(ref _routeQueueRejections);
            record.RouteCancellation.Dispose();
            record.RouteCancellation = null;
            FinishRequest(record, NetworkRequestState.Failed, NetworkFailureCode.RouteQueueFull,
                "route_queue_full");
            return;
        }
        _ = ObserveRouteAsync(task!, id, reverse, snapshotVersion);
    }

    private async Task ObserveRouteAsync(Task<RouteWorkResult> task, RequestId id, bool reverse,
        TopologyVersion snapshotVersion)
    {
        RouteWorkResult result;
        try
        {
            result = await task.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            result = new RouteWorkResult(id, reverse, snapshotVersion,
                RouteResolution.Missing(RouteStatus.Cancelled, snapshotVersion), null);
        }
        catch (Exception ex)
        {
            result = new RouteWorkResult(id, reverse, snapshotVersion,
                RouteResolution.Missing(RouteStatus.NoRoute, snapshotVersion), ex.Message);
        }
        _items.Writer.TryWrite(new RouteCompletedItem(result));
    }

    private void ProcessRouteResult(RouteWorkResult result)
    {
        if (!_requests.TryGet(result.RequestId, out var record))
            return;
        record.RouteCancellation?.Dispose();
        record.RouteCancellation = null;
        if (record.Terminal)
            return;
        if (record.State != (result.Reverse
                ? NetworkRequestState.Returning : NetworkRequestState.AwaitingRoute))
            return;
        if (result.Error is not null)
        {
            FinishRequest(record, NetworkRequestState.Failed, NetworkFailureCode.ProtocolError,
                result.Error);
            return;
        }
        if (result.Resolution.Status == RouteStatus.Cancelled)
        {
            FinishRequest(record, NetworkRequestState.Cancelled, NetworkFailureCode.Cancelled,
                "route_cancelled");
            return;
        }
        if (result.Resolution.Status != RouteStatus.Found)
        {
            FinishRequest(record, NetworkRequestState.Failed, NetworkFailureCode.NoRoute,
                "no_route");
            return;
        }
        var topology = Topology;
        if (result.Resolution.Version != topology.Version)
        {
            FinishRequest(record, NetworkRequestState.Failed, NetworkFailureCode.LinkChanged,
                "stale_route");
            return;
        }
        if (!result.Reverse)
        {
            if (!_requests.TryTransition(record, NetworkRequestState.InTransit))
            {
                FinishRequest(record, NetworkRequestState.Failed, NetworkFailureCode.ProtocolError,
                    "invalid_transition");
                return;
            }
            var payload = record.Payload;
            var submission = _transport.Submit(new TransportEnvelope(record.Id, record.Source,
                record.Destination, record.Ttl, payload, record.DeadlineTick),
                result.Resolution, GameTick, topology);
            if (!submission.Accepted)
            {
                var failure = FailureFromTransport(submission.Status);
                FinishRequest(record, NetworkRequestState.Failed, failure,
                    TransportDetail(submission.Status));
                return;
            }
            record.TopologyVersion = (ulong)result.Resolution.Version.Value;
            record.ForwardDeliveryId = submission.DeliveryId;
            _deliveryOwners[new DeliveryKey(record.Id, false)] = record.Id;
        }
        else
        {
            var payload = record.ResponsePayload ?? Array.Empty<byte>();
            var submission = _transport.Submit(new TransportEnvelope(record.Id, record.Destination,
                record.Source, record.Ttl, payload, record.DeadlineTick),
                result.Resolution, GameTick, topology);
            if (!submission.Accepted)
            {
                var failure = FailureFromTransport(submission.Status);
                FinishRequest(record, NetworkRequestState.Failed, failure,
                    TransportDetail(submission.Status));
                return;
            }
            record.TopologyVersion = (ulong)result.Resolution.Version.Value;
            record.ReverseDeliveryId = submission.DeliveryId;
            _deliveryOwners[new DeliveryKey(record.Id, true)] = record.Id;
        }
    }

    private void ProcessTransportReceipt(TransportReceipt receipt)
    {
        if (!_requests.TryGet(receipt.CorrelationId, out var record) || record.Terminal)
            return;
        bool reverse;
        if (record.ReverseDeliveryId == receipt.DeliveryId)
            reverse = true;
        else if (record.ForwardDeliveryId == receipt.DeliveryId)
            reverse = false;
        else
            return;
        _deliveryOwners.Remove(new DeliveryKey(record.Id, reverse));
        if (!reverse)
        {
            if (receipt.Status != TransportDeliveryStatus.Delivered)
            {
                FinishRequest(record, NetworkRequestState.Failed,
                    FailureFromTransport(receipt.Status), TransportDetail(receipt.Status));
                return;
            }
            if (!_nodes.TryGet(record.Destination, out var destination) ||
                destination.Generation != record.DestinationGeneration)
            {
                FinishRequest(record, NetworkRequestState.Failed,
                    NetworkFailureCode.DestinationRemoved, "destination_changed");
                return;
            }
            if (!_services.TryGet(record.ServiceId, out var service) ||
                service.Owner != record.Destination || service.Name != record.ServiceName ||
                service.Generation != record.ServiceGeneration ||
                !service.Endpoints.Contains(record.Endpoint) ||
                !_services.TryGetOwnerGeneration(record.Destination, out var ownerGeneration) ||
                ownerGeneration != destination.Generation)
            {
                FinishRequest(record, NetworkRequestState.Failed,
                    NetworkFailureCode.ServiceNotFound, "service_changed");
                return;
            }
            if (!_requests.TryTransition(record, NetworkRequestState.AwaitingHandler))
            {
                FinishRequest(record, NetworkRequestState.Failed, NetworkFailureCode.ProtocolError,
                    "invalid_transition");
                return;
            }
            if (!EmitHandlerInvoke(record))
                FinishRequest(record, NetworkRequestState.Failed,
                    NetworkFailureCode.EventQueueFull, "event_queue_full");
            return;
        }
        if (receipt.Status == TransportDeliveryStatus.Delivered)
            FinishRequest(record, NetworkRequestState.Completed, NetworkFailureCode.None, null);
        else
            FinishRequest(record, NetworkRequestState.Failed,
                FailureFromTransport(receipt.Status), TransportDetail(receipt.Status));
    }

    private void ProcessDeadlines(long tick)
    {
        while (_deadlines.TryPeek(out var due, out var priority) && priority.Item1 <= tick)
        {
            _deadlines.Dequeue();
            _deadlineSequences.Remove(due.Id);
            if (!_requests.TryGet(due.Id, out var record) || record.Terminal)
                continue;
            if (record.State == NetworkRequestState.AwaitingHandler)
                FinishRequest(record, NetworkRequestState.TimedOut,
                    NetworkFailureCode.HandlerTimeout, "handler_timeout");
            else
                FinishRequest(record, NetworkRequestState.TimedOut,
                    NetworkFailureCode.TtlExpired, "deadline");
        }
    }

    private void FinishRequest(NetworkRequestRecord record, NetworkRequestState state,
        NetworkFailureCode failure, string? detail, bool emit = true)
    {
        if (!_requests.TryTerminal(record, state, failure, detail, GameTick))
            return;
        CancelRequestResources(record);
        switch (state)
        {
            case NetworkRequestState.Completed: Interlocked.Increment(ref _completedRequests); break;
            case NetworkRequestState.TimedOut: Interlocked.Increment(ref _timedOutRequests); break;
            case NetworkRequestState.Cancelled: Interlocked.Increment(ref _cancelledRequests); break;
            default: Interlocked.Increment(ref _failedRequests); break;
        }
        Interlocked.Decrement(ref _activeRequests);
        if (emit)
            EmitCompleted(record);
    }

    private void CancelRequestResources(NetworkRequestRecord record)
    {
        if (record.RouteCancellation is { } cts)
        {
            cts.Cancel();
            // In-flight route completion owns disposal; the writer cleans it when the result arrives.
        }
        if (record.ForwardDeliveryId is { } forward && _deliveryOwners.Remove(
                new DeliveryKey(record.Id, false)))
            _transport.CancelDelivery(forward);
        if (record.ReverseDeliveryId is { } reverse && _deliveryOwners.Remove(
                new DeliveryKey(record.Id, true)))
            _transport.CancelDelivery(reverse);
        _transport.Cancel(record.Id, GameTick);
    }

    private bool EmitHandlerInvoke(NetworkRequestRecord record)
    {
        var evt = new NetworkEvent(++_nextEventSequence, NetworkEventKind.HandlerInvoke,
            HostEpoch, RoundEpoch, record.Id, record.Destination, record.DestinationGeneration,
            record.ServiceId, record.ServiceName, record.ServiceVersion, record.Endpoint,
            NetworkRequestState.AwaitingHandler, NetworkFailureCode.None,
            HandlerOutcome.Pending, null, record.Payload, GameTick);
        return EnqueueEvent(evt);
    }

    private void EmitCompleted(NetworkRequestRecord record)
    {
        var evt = new NetworkEvent(++_nextEventSequence, NetworkEventKind.RequestCompleted,
            HostEpoch, RoundEpoch, record.Id, record.Source, record.SourceGeneration,
            record.ServiceId, record.ServiceName, record.ServiceVersion, record.Endpoint,
            record.State, record.Failure, record.HandlerOutcome, record.Detail,
            record.ResponsePayload ?? Array.Empty<byte>(), GameTick);
        EnqueueEvent(evt);
    }

    private bool EnqueueEvent(NetworkEvent evt)
    {
        var bytes = evt.Payload.Length + 256L;
        if (_eventCount + 1 > _options.MaxEvents || _eventBytes + bytes > _options.MaxEventBytes)
        {
            Interlocked.Increment(ref _eventsDropped);
            return false;
        }
        _events.Enqueue(evt);
        Interlocked.Increment(ref _eventCount);
        Interlocked.Add(ref _eventBytes, bytes);
        SignalEvent();
        return true;
    }

    private void ClearEvents()
    {
        _events.Clear();
        Interlocked.Exchange(ref _eventCount, 0);
        Interlocked.Exchange(ref _eventBytes, 0);
    }

    private void SignalEvent()
    {
        try { _eventSignal.Release(); }
        catch (SemaphoreFullException) { }
    }

    private IEnumerable<NetworkRequestRecord> ActiveRecords() =>
        _requests.Capture(record => !IsTerminal(record.State))
            .Select(snapshot => _requests.TryGet(snapshot.Id, out var record) ? record : null)
            .Where(record => record is not null)!
            .Select(record => record!);

    private void FailRequestsForRemovedNode(NodeId node)
    {
        foreach (var record in ActiveRecords().ToArray())
        {
            if (record.Source == node || record.Destination == node)
                FinishRequest(record, NetworkRequestState.Failed,
                    record.Destination == node ? NetworkFailureCode.DestinationRemoved
                        : NetworkFailureCode.NoRoute, "node_removed");
        }
    }

    private void FailRequestsForChangedService(ServiceId service, ServiceDescriptor descriptor)
    {
        foreach (var record in ActiveRecords().ToArray())
        {
            if (record.ServiceId != service)
                continue;
            if (record.State is NetworkRequestState.AwaitingRoute or NetworkRequestState.InTransit)
                FinishRequest(record, NetworkRequestState.Failed,
                    NetworkFailureCode.ServiceNotFound, "service_changed");
        }
    }

    private void PublishTopology(
        ImmutableDictionary<NodeId, ImmutableArray<AdjacentLink>> outgoing,
        ImmutableDictionary<LinkId, TopologyLink> links,
        ImmutableDictionary<NodeId, bool> forwarding,
        bool bump, bool force = false)
    {
        var current = Topology;
        if (!bump && !force)
            return;
        var version = new TopologyVersion(checked(current.Version.Value + 1));
        Volatile.Write(ref _topology, new ImmutableNetworkTopology(version, outgoing, links, forwarding));
    }

    private static bool IsTerminal(NetworkRequestState state) =>
        state is NetworkRequestState.Completed or NetworkRequestState.Failed
            or NetworkRequestState.TimedOut or NetworkRequestState.Cancelled;

    private static bool SkyEquals(AdjacentLink left, AdjacentLink right) =>
        left.Link == right.Link && left.Destination == right.Destination &&
        left.RoutingCost == right.RoutingCost &&
        left.BaseLatencyTicks == right.BaseLatencyTicks &&
        left.BytesPerTick == right.BytesPerTick &&
        left.Generation == right.Generation &&
        left.QueueCapacityBytes == right.QueueCapacityBytes;

    private static NetworkFailureCode FailureFromTransport(TransportDeliveryStatus status) =>
        status switch
        {
            TransportDeliveryStatus.NoRoute => NetworkFailureCode.NoRoute,
            TransportDeliveryStatus.TtlExpired => NetworkFailureCode.TtlExpired,
            TransportDeliveryStatus.LinkChanged => NetworkFailureCode.LinkChanged,
            TransportDeliveryStatus.QueueFull => NetworkFailureCode.TransportQueueFull,
            TransportDeliveryStatus.Cancelled => NetworkFailureCode.Cancelled,
            TransportDeliveryStatus.DestinationRemoved => NetworkFailureCode.DestinationRemoved,
            TransportDeliveryStatus.PayloadTooLarge => NetworkFailureCode.ProtocolError,
            TransportDeliveryStatus.InvalidRoute => NetworkFailureCode.NoRoute,
            _ => NetworkFailureCode.ProtocolError
        };

    private static string? TransportDetail(TransportDeliveryStatus status) =>
        status switch
        {
            TransportDeliveryStatus.NoRoute => "no_route",
            TransportDeliveryStatus.TtlExpired => "ttl_expired",
            TransportDeliveryStatus.LinkChanged => "link_changed",
            TransportDeliveryStatus.QueueFull => "transport_queue_full",
            TransportDeliveryStatus.Cancelled => "cancelled",
            TransportDeliveryStatus.DestinationRemoved => "destination_removed",
            TransportDeliveryStatus.PayloadTooLarge => "payload_too_large",
            TransportDeliveryStatus.InvalidRoute => "invalid_route",
            _ => null
        };

    private static string NodeError(NodeRegistryStatus status) => status switch
    {
        NodeRegistryStatus.InvalidRequest => "invalid_request",
        NodeRegistryStatus.StaleGeneration => "stale_generation",
        NodeRegistryStatus.UnknownNode => "unknown_node",
        NodeRegistryStatus.Conflict => "conflict",
        _ => "invalid_request"
    };

    private static string ServiceError(ServiceRegistryStatus status) => status switch
    {
        ServiceRegistryStatus.InvalidRequest => "invalid_request",
        ServiceRegistryStatus.UnknownOwner => "unknown_node",
        ServiceRegistryStatus.UnknownService => "unknown_service",
        ServiceRegistryStatus.StaleGeneration => "stale_generation",
        ServiceRegistryStatus.Conflict => "conflict",
        ServiceRegistryStatus.LimitExceeded => "limit_exceeded",
        _ => "invalid_request"
    };

    public async ValueTask DisposeAsync()
    {
        if (_stopping)
            return;
        _stopping = true;
        _shutdown.Cancel();
        _items.Writer.TryComplete();
        if (_writerTask is { } writer)
        {
            try { await writer.ConfigureAwait(false); }
            catch (OperationCanceledException) { }
        }
        _eventSignal.Dispose();
        _linkedLifetime?.Dispose();
        _shutdown.Dispose();
    }
}
