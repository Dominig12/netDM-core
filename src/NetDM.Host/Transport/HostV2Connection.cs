using System.Globalization;
using System.Text.Json;
using System.Threading.Channels;
using NetDM.Core;
using NetDM.Core.Contracts;
using ServiceDescriptor = NetDM.Core.ServiceDescriptor;

namespace NetDM.Host.Transport;

/// <summary>
/// Generic IPC v2 session. It owns no game rules: commands are translated to the neutral
/// authoritative runtime, events are pushed through the existing native enqueue/poll bridge.
/// </summary>
internal sealed class HostV2Connection(
    AuthoritativeNetworkRuntime authority,
    SemaphoreSlim ownerGate,
    ILogger log,
    HostV2IdAllocator allocator,
    Action? onSessionOpened = null,
    Action? onActivity = null)
{
    public const int ProtocolMajor = IpcV2Contract.ProtocolMajor;
    public const int ProtocolMinor = IpcV2Contract.ProtocolMinor;
    private const int MaxFrameBytes = IpcV2Contract.MaxFrameBytes;
    private const int MaxPendingFrames = IpcV2Contract.MaxPendingFrames;
    private const int MaxPendingBytes = IpcV2Contract.MaxPendingBytes;
    private const int MaxBatch = IpcV2Contract.MaxBatch;
    private const int MaxSnapshotNodes = IpcV2Contract.MaxSnapshotNodes;
    private const int MaxSnapshotLinks = IpcV2Contract.MaxSnapshotLinks;
    private const int MaxSnapshotServices = IpcV2Contract.MaxSnapshotServices;
    private const int MaxPayloadBytes = IpcV2Contract.MaxPayloadBytes;
    private const int MaxCorrelationHistory = 16_384;
    private static readonly JsonSerializerOptions WireJson = new(JsonSerializerDefaults.Web);

    private readonly Dictionary<RequestId, string> _requestCorrelations = new();
    private readonly Dictionary<string, RequestId> _correlationRequests = new(StringComparer.Ordinal);
    private readonly Queue<string> _correlationOrder = new();
    private readonly object _correlationGate = new();
    private SnapshotStage? _stage;

    private sealed class SnapshotStage(string id)
    {
        public string Id { get; } = id;
        public List<NetworkNodeDescriptor> Nodes { get; } = [];
        public List<NetworkSnapshotLink> Links { get; } = [];
        public List<NetworkSnapshotService> Services { get; } = [];
    }

    private sealed record OperationResult(bool Ok, string? Error, object? Value = null);

    public async Task ServeAsync(IpcFrames wire, byte[] firstBody, CancellationToken stoppingToken)
    {
        JsonDocument first;
        try
        {
            first = JsonDocument.Parse(firstBody);
        }
        catch (JsonException)
        {
            await TryWriteSingleAsync(wire, ErrorEnvelope(null, "invalid_json"), stoppingToken);
            return;
        }
        using (first)
        {
            var hello = first.RootElement;
            var id = GetStringOrNull(hello, "id");
            if (!hello.TryGetProperty("protocolMajor", out var majorElement) ||
                !majorElement.TryGetInt32(out var major) || major != ProtocolMajor ||
                !hello.TryGetProperty("protocolMinor", out var minorElement) ||
                !minorElement.TryGetInt32(out var minor) || minor != ProtocolMinor)
            {
                await TryWriteSingleAsync(wire,
                    ErrorEnvelope(id, "unsupported_protocol"), stoppingToken);
                return;
            }
            if (!TryGetString(hello, "serverId", out var serverId) ||
                string.IsNullOrWhiteSpace(serverId) || serverId.Length > 64 ||
                !TryGetUlong(hello, out var roundEpoch, "roundEpoch") || roundEpoch == 0)
            {
                await TryWriteSingleAsync(wire,
                    ErrorEnvelope(id, "invalid_session_identity"), stoppingToken);
                return;
            }
            if (!ownerGate.Wait(0))
            {
                await TryWriteSingleAsync(wire, ErrorEnvelope(id, "owner_busy"), stoppingToken);
                return;
            }
            var ownsOwner = true;
            try
            {
                var begin = await authority.ExecuteAsync(
                    new BeginSessionCommand(new RoundEpoch(roundEpoch), AbandonPending: true),
                    stoppingToken).ConfigureAwait(false);
                if (!begin.Ok)
                {
                    await TryWriteSingleAsync(wire,
                        ErrorEnvelope(id, begin.Error ?? "invalid_request"), stoppingToken);
                    return;
                }
                onSessionOpened?.Invoke();
                var sessionId = Guid.NewGuid().ToString("N");
                var ownerFence = Guid.NewGuid().ToString("N");
                var streamId = sessionId;
                var hostEpoch = authority.HostEpoch.ToString();
                var currentRound = roundEpoch.ToString(CultureInfo.InvariantCulture);
                using var session = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                var outbox = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(MaxPendingFrames)
                {
                    SingleReader = true,
                    SingleWriter = false,
                    FullMode = BoundedChannelFullMode.Wait
                });
                long pendingBytes = 0;
                ulong nextSequence = 1;
                ulong nextEventSequence = 0;
                var writerTask = WriteFramesAsync();
                var eventTask = PumpEventsAsync();
                var welcome = new
                {
                    id,
                    ok = true,
                    protocol = "netdm-ipc",
                    version = 2,
                    hostEpoch,
                    roundEpoch = currentRound,
                    sessionId,
                    streamId,
                    ownerFence,
                    kind = "welcome",
                    session = new
                    {
                        protocolMajor = ProtocolMajor,
                        protocolMinor = ProtocolMinor,
                        serverId,
                        roundEpoch = currentRound,
                        hostEpoch,
                        sessionId,
                        streamId,
                        ownerFence,
                        maxFrameBytes = MaxFrameBytes,
                        maxBatchSize = MaxBatch,
                        nextSequence = "1",
                        capabilities = IpcV2Contract.Capabilities
                    }
                };
                try
                {
                    await EnqueueFrameAsync(JsonSerializer.SerializeToUtf8Bytes(welcome, WireJson), session.Token)
                        .ConfigureAwait(false);
                    while (!session.IsCancellationRequested)
                    {
                        byte[]? body;
                        using (var readDeadline = CancellationTokenSource.CreateLinkedTokenSource(session.Token))
                        {
                            readDeadline.CancelAfter(TimeSpan.FromSeconds(30));
                            try { body = await wire.ReadAsync(readDeadline.Token).ConfigureAwait(false); }
                            catch (OperationCanceledException) when (!session.IsCancellationRequested)
                            {
                                break;
                            }
                        }
                        if (body is null)
                            break;
                        onActivity?.Invoke();
                        await HandleFrameAsync(body).ConfigureAwait(false);
                    }
                }
                finally
                {
                    session.Cancel();
                    outbox.Writer.TryComplete();
                    try { await writerTask.ConfigureAwait(false); }
                    catch (OperationCanceledException) { }
                    outbox.Writer.TryComplete();
                    try { await eventTask.ConfigureAwait(false); }
                    catch (OperationCanceledException) { }
                }

                async Task HandleFrameAsync(byte[] body)
                {
                    JsonDocument document;
                    try { document = JsonDocument.Parse(body); }
                    catch (JsonException)
                    {
                        await EnqueueFrameAsync(ErrorEnvelope(null, "invalid_json",
                            nextSequence: nextSequence), session.Token).ConfigureAwait(false);
                        return;
                    }
                    using (document)
                    {
                        var root = document.RootElement;
                        if (root.ValueKind != JsonValueKind.Object)
                        {
                            await EnqueueFrameAsync(ErrorEnvelope(null, "invalid_request",
                                nextSequence: nextSequence), session.Token).ConfigureAwait(false);
                            return;
                        }
                        var commandId = GetStringOrNull(root, "id");
                        if (commandId?.Length > 128)
                        {
                            await EnqueueFrameAsync(ErrorEnvelope(null, "invalid_request_id",
                                nextSequence: nextSequence), session.Token).ConfigureAwait(false);
                            return;
                        }
                        if (!TryGetString(root, "protocol", out var protocol) ||
                            protocol != "netdm-ipc" ||
                            !root.TryGetProperty("version", out var versionElement) ||
                            !versionElement.TryGetInt32(out var version) || version != 2 ||
                            !TryGetString(root, "hostEpoch", out var frameHostEpoch) ||
                            frameHostEpoch != hostEpoch ||
                            !TryGetString(root, "roundEpoch", out var frameRoundEpoch) ||
                            frameRoundEpoch != currentRound ||
                            !TryGetString(root, "sessionId", out var frameSessionId) ||
                            frameSessionId != sessionId)
                        {
                            await EnqueueFrameAsync(ErrorEnvelope(commandId, "stale_session",
                                nextSequence: nextSequence), session.Token).ConfigureAwait(false);
                            if (!TryGetString(root, "hostEpoch", out var candidate) || candidate != hostEpoch)
                                session.Cancel();
                            return;
                        }
                        if (!TryGetUlong(root, out var sequence, "sequence") || sequence != nextSequence)
                        {
                            await EnqueueFrameAsync(ErrorEnvelope(commandId, "sequence_mismatch",
                                nextSequence: nextSequence), session.Token).ConfigureAwait(false);
                            return;
                        }
                        nextSequence++;
                        var outerCorrelation = GetStringOrNull(root, "correlationId");
                        if (root.TryGetProperty("batch", out var batch) &&
                            batch.ValueKind == JsonValueKind.Array)
                        {
                            if (batch.GetArrayLength() is 0 or > MaxBatch)
                            {
                                await EnqueueFrameAsync(ErrorEnvelope(commandId, "invalid_request",
                                    sequence: sequence, nextSequence: nextSequence),
                                    session.Token).ConfigureAwait(false);
                                return;
                            }
                            var results = new List<object>();
                            var allOk = true;
                            foreach (var item in batch.EnumerateArray())
                            {
                                var itemResult = await DispatchEnvelopeItemAsync(item,
                                    nextSequence: nextSequence).ConfigureAwait(false);
                                allOk &= itemResult.Ok;
                                results.Add(new
                                {
                                    itemResult.Ok,
                                    itemResult.Error,
                                    correlationId = GetStringOrNull(item, "correlationId"),
                                    operation = GetStringOrNull(item, "operation"),
                                    result = itemResult.Value
                                });
                            }
                            await EnqueueFrameAsync(SerializeAck(commandId, allOk,
                                allOk ? null : "batch_partial_failure", results,
                                sequence, nextSequence, outerCorrelation, "batch"),
                                session.Token).ConfigureAwait(false);
                            return;
                        }
                        var result = await DispatchEnvelopeItemAsync(root,
                            nextSequence: nextSequence).ConfigureAwait(false);
                        await EnqueueFrameAsync(SerializeAck(commandId, result.Ok, result.Error,
                            result.Value, sequence, nextSequence, outerCorrelation,
                            GetStringOrNull(root, "operation") ?? "unknown"),
                            session.Token).ConfigureAwait(false);
                    }
                }

                async Task<OperationResult> DispatchEnvelopeItemAsync(JsonElement item, ulong nextSequence)
                {
                    if (item.ValueKind != JsonValueKind.Object ||
                        !TryGetString(item, "operation", out var operation) ||
                        string.IsNullOrWhiteSpace(operation) || operation.Length > 128)
                        return new(false, "invalid_request");
                    JsonElement payload = default;
                    if (item.TryGetProperty("payload", out var payloadElement))
                        payload = payloadElement.Clone();
                    var correlationId = GetStringOrNull(item, "correlationId");
                    return await DispatchAsync(operation, payload, correlationId, session.Token)
                        .ConfigureAwait(false);
                }

                byte[] SerializeAck(string? commandId, bool ok, string? error, object? result,
                    ulong sequence, ulong next, string? correlationId, string operation)
                {
                    var response = new
                    {
                        id = commandId,
                        ok,
                        error,
                        protocol = "netdm-ipc",
                        version = 2,
                        hostEpoch,
                        roundEpoch = currentRound,
                        sessionId,
                        streamId,
                        kind = "ack",
                        correlationId,
                        operation,
                        sequence = sequence.ToString(CultureInfo.InvariantCulture),
                        nextSequence = next.ToString(CultureInfo.InvariantCulture),
                        result
                    };
                    return JsonSerializer.SerializeToUtf8Bytes(response, WireJson);
                }

                async Task PumpEventsAsync()
                {
                    try
                    {
                        while (!session.IsCancellationRequested)
                        {
                            var events = await authority.DrainEventsAsync(64, 1 << 20, session.Token)
                                .ConfigureAwait(false);
                            foreach (var evt in events)
                            {
                                var eventSequence = ++nextEventSequence;
                                var correlation = GetCorrelation(evt.RequestId);
                                object payload;
                                if (evt.Kind == NetworkEventKind.HandlerInvoke)
                                {
                                    payload = new
                                    {
                                        requestId = evt.RequestId.ToString(),
                                        correlationId = correlation,
                                        nodeId = evt.Node.ToString(),
                                        nodeGeneration = evt.NodeGeneration.ToString(),
                                        serviceId = evt.ServiceId.ToString(),
                                        service = evt.ServiceName,
                                        serviceVersion = evt.ServiceVersion,
                                        endpoint = evt.Endpoint,
                                        body = ToJsonPayload(evt.Payload)
                                    };
                                }
                                else
                                {
                                    payload = new
                                    {
                                        requestId = evt.RequestId.ToString(),
                                        correlationId = correlation,
                                        serviceId = evt.ServiceId.ToString(),
                                        service = evt.ServiceName,
                                        serviceVersion = evt.ServiceVersion,
                                        endpoint = evt.Endpoint,
                                        state = Snake(evt.State),
                                        outcome = Snake(evt.HandlerOutcome),
                                        failure = Snake(evt.Failure),
                                        reason = evt.Detail,
                                        body = ToJsonPayload(evt.Payload)
                                    };
                                }
                                var envelope = new
                                {
                                    protocol = "netdm-ipc",
                                    version = 2,
                                    hostEpoch,
                                    roundEpoch = currentRound,
                                    sessionId,
                                    streamId,
                                    eventSequence = eventSequence.ToString(CultureInfo.InvariantCulture),
                                    kind = "event",
                                    operation = evt.Kind == NetworkEventKind.HandlerInvoke
                                        ? "handler.invoke" : "request.completed",
                                    correlationId = correlation,
                                    requestId = evt.RequestId.ToString(),
                                    payload
                                };
                                await EnqueueFrameAsync(JsonSerializer.SerializeToUtf8Bytes(envelope, WireJson),
                                    session.Token).ConfigureAwait(false);
                            }
                            using var wait = CancellationTokenSource.CreateLinkedTokenSource(session.Token);
                            wait.CancelAfter(TimeSpan.FromMilliseconds(50));
                            try { await authority.WaitForEventsAsync(wait.Token).ConfigureAwait(false); }
                            catch (OperationCanceledException) when (!session.IsCancellationRequested) { }
                        }
                    }
                    catch (OperationCanceledException) when (session.IsCancellationRequested) { }
                    catch (Exception ex)
                    {
                        log.LogWarning(ex, "IPC v2 event pump stopped.");
                        session.Cancel();
                    }
                }

                async Task WriteFramesAsync()
                {
                    try
                    {
                        while (await outbox.Reader.WaitToReadAsync(session.Token).ConfigureAwait(false))
                        {
                            while (outbox.Reader.TryRead(out var frame))
                            {
                                Interlocked.Add(ref pendingBytes, -frame.Length);
                                using var write = CancellationTokenSource.CreateLinkedTokenSource(session.Token);
                                write.CancelAfter(TimeSpan.FromSeconds(5));
                                await wire.WriteAsync(frame, write.Token).ConfigureAwait(false);
                            }
                        }
                    }
                    catch (OperationCanceledException) when (session.IsCancellationRequested) { }
                    catch (Exception ex)
                    {
                        log.LogWarning(ex, "IPC v2 response writer stopped.");
                        session.Cancel();
                    }
                }

                async Task EnqueueFrameAsync(byte[] frame, CancellationToken ct)
                {
                    var length = frame.Length;
                    while (Interlocked.Add(ref pendingBytes, length) > MaxPendingBytes)
                    {
                        Interlocked.Add(ref pendingBytes, -length);
                        await Task.Delay(5, ct).ConfigureAwait(false);
                    }
                    try
                    {
                        await outbox.Writer.WriteAsync(frame, ct).ConfigureAwait(false);
                    }
                    catch
                    {
                        Interlocked.Add(ref pendingBytes, -length);
                        throw;
                    }
                }

                async Task<OperationResult> DispatchAsync(string operation, JsonElement payload,
                    string? correlationId, CancellationToken ct)
                {
                    switch (operation)
                    {
                        case "node.register":
                            if (!TryParseNode(payload, out var node, out var nodeError))
                                return new(false, nodeError);
                            return ToResult(await ExecuteAsync(new RegisterNodeCommand(node), ct)
                                .ConfigureAwait(false));
                        case "node.update":
                        {
                            if (!TryGetNodeId(payload, out var nodeId, "id", "nodeId") ||
                                !TryGetUlong(payload, out var generation, "generation"))
                                return new(false, "invalid_request");
                            bool? canForward = payload.TryGetProperty("canForward", out var forward)
                                ? GetBool(forward) : null;
                            string? metadata = GetStringOrNull(payload, "metadata");
                            IReadOnlyList<NetworkInterfaceDescriptor>? interfaces = null;
                            if (payload.TryGetProperty("interfaces", out var list))
                            {
                                if (!TryParseInterfaces(list, out var parsed))
                                    return new(false, "invalid_request");
                                interfaces = parsed;
                            }
                            return ToResult(await ExecuteAsync(new UpdateNodeCommand(nodeId,
                                generation, interfaces, canForward, metadata), ct).ConfigureAwait(false));
                        }
                        case "node.remove":
                            if (!TryGetNodeId(payload, out var removeId, "id", "nodeId") ||
                                !TryGetUlong(payload, out var removeGeneration, "generation"))
                                return new(false, "invalid_request");
                            return ToResult(await ExecuteAsync(new RemoveNodeCommand(removeId,
                                removeGeneration), ct).ConfigureAwait(false));
                        case "topology.add_link":
                            if (!TryParseLink(payload, out var link, out var linkError))
                                return new(false, linkError);
                            return ToResult(await ExecuteAsync(new SetLinkCommand(link.Id,
                                link.Source, link.Destination, link.RoutingCost, link.Transport), ct)
                                .ConfigureAwait(false));
                        case "topology.remove_link":
                            if (!TryGetLinkId(payload, out var linkId, "id", "linkId") ||
                                !TryGetUlong(payload, out var linkGeneration, "generation"))
                                return new(false, "invalid_request");
                            return ToResult(await ExecuteAsync(new RemoveLinkCommand(linkId,
                                linkGeneration), ct).ConfigureAwait(false));
                        case "service.register":
                            if (!TryParseServiceForRegister(payload, out var descriptor, out var serviceError))
                                return new(false, serviceError);
                            var registered = await ExecuteAsync(new RegisterServiceCommand(descriptor), ct)
                                .ConfigureAwait(false);
                            return ToResult(registered);
                        case "service.update":
                        {
                            if (!TryGetServiceId(payload, out var serviceId, "serviceId", "id") ||
                                !TryGetNodeId(payload, out var owner, "owner", "nodeId") ||
                                !TryGetUlong(payload, out var expected, "expectedGeneration") ||
                                !TryGetString(payload, "name", out var name) ||
                                !TryGetString(payload, "version", out var version) ||
                                !TryParseEndpoints(payload, out var endpoints))
                                return new(false, "invalid_request");
                            ulong newGeneration;
                            if (!payload.TryGetProperty("newGeneration", out _) &&
                                !payload.TryGetProperty("generation", out _))
                            {
                                newGeneration = authority.Services.TryGetValue(serviceId,
                                    out var existing) ? existing.Generation + 1 : 1;
                            }
                            else if (!TryGetUlong(payload, out newGeneration, "newGeneration", "generation"))
                                return new(false, "invalid_request");
                            return ToResult(await ExecuteAsync(new UpdateServiceCommand(serviceId,
                                owner, expected, name, version, endpoints, newGeneration), ct)
                                .ConfigureAwait(false));
                        }
                        case "service.remove":
                            if (!TryGetServiceId(payload, out var removeService, "serviceId", "id") ||
                                !TryGetNodeId(payload, out var serviceOwner, "owner", "nodeId") ||
                                !TryGetUlong(payload, out var serviceGeneration, "generation"))
                                return new(false, "invalid_request");
                            return ToResult(await ExecuteAsync(new RemoveServiceCommand(removeService,
                                serviceOwner, serviceGeneration), ct).ConfigureAwait(false));
                        case "clock.advance":
                            if (!TryGetLong(payload, out var tick, "tick") || tick < 0)
                                return new(false, "invalid_request");
                            return ToResult(await ExecuteAsync(new AdvanceClockCommand(tick), ct)
                                .ConfigureAwait(false));
                        case "service.request":
                            return await HandleServiceRequestAsync(payload, correlationId, ct)
                                .ConfigureAwait(false);
                        case "handler.response":
                            return await HandleHandlerResponseAsync(payload, correlationId, ct)
                                .ConfigureAwait(false);
                        case "cancel.request":
                            if (!TryResolveRequest(payload, out var cancelId))
                                return new(false, "invalid_request");
                            return ToResult(await ExecuteAsync(new CancelRequestCommand(cancelId,
                                GetStringOrNull(payload, "reason")), ct).ConfigureAwait(false));
                        case "snapshot.begin":
                            if (!TryGetString(payload, "snapshotId", out var snapshotId) ||
                                string.IsNullOrWhiteSpace(snapshotId) || snapshotId.Length > 64)
                                return new(false, "invalid_request");
                            _stage = new SnapshotStage(snapshotId);
                            return new(true, null, new { snapshotId, status = "open" });
                        case "snapshot.item":
                            return HandleSnapshotItem(payload);
                        case "snapshot.commit":
                            return await HandleSnapshotCommitAsync(payload, ct).ConfigureAwait(false);
                        case "snapshot.abort":
                            if (!TryGetString(payload, "snapshotId", out var abortId) ||
                                _stage is null || _stage.Id != abortId)
                                return new(false, "invalid_request");
                            _stage = null;
                            return new(true, null, new { snapshotId = abortId, status = "aborted" });
                        case "reconcile":
                        {
                            var receipt = await authority.ExecuteAsync(new ReconcileCommand(), ct)
                                .ConfigureAwait(false);
                            if (!receipt.Ok)
                                return new(false, receipt.Error ?? "invalid_request");
                            return new(true, null, new
                            {
                                hostEpoch = hostEpoch,
                                roundEpoch = currentRound,
                                gameTick = authority.GameTick.ToString(CultureInfo.InvariantCulture),
                                requests = receipt.Value
                            });
                        }
                        case "ping":
                            return new(true, null, new
                            {
                                hostEpoch = hostEpoch,
                                roundEpoch = currentRound,
                                gameTick = authority.GameTick.ToString(CultureInfo.InvariantCulture)
                            });
                        default:
                            return new(false, "unknown_operation");
                    }
                }

                async Task<OperationResult> HandleServiceRequestAsync(JsonElement payload,
                    string? outerCorrelation, CancellationToken ct)
                {
                    if (!TryGetNodeId(payload, out var source, "source", "sourceNode", "nodeId") ||
                        !TryGetUlong(payload, out var sourceGeneration, "sourceGeneration", "nodeGeneration") ||
                        !TryGetString(payload, "endpoint", out var endpoint) ||
                        string.IsNullOrWhiteSpace(endpoint) || endpoint.Length > 128)
                        return new(false, "invalid_request");
                    ServiceId? targetId = null;
                    if (payload.TryGetProperty("serviceId", out _))
                    {
                        if (!TryGetServiceId(payload, out var parsedId, "serviceId"))
                            return new(false, "invalid_request");
                        targetId = parsedId;
                    }
                    string? serviceName = GetStringOrNull(payload, "service") ??
                        GetStringOrNull(payload, "serviceName");
                    if (targetId is null && string.IsNullOrWhiteSpace(serviceName))
                        return new(false, "invalid_request");
                    NodeId? owner = null;
                    if (payload.TryGetProperty("owner", out _) || payload.TryGetProperty("targetOwner", out _))
                    {
                        if (!TryGetNodeId(payload, out var parsedOwner, "owner", "targetOwner"))
                            return new(false, "invalid_request");
                        owner = parsedOwner;
                    }
                    var correlation = GetStringOrNull(payload, "requestId") ??
                        GetStringOrNull(payload, "correlationId") ?? outerCorrelation;
                    RequestId requestId;
                    if (!string.IsNullOrWhiteSpace(correlation))
                    {
                        lock (_correlationGate)
                        {
                            if (!_correlationRequests.TryGetValue(correlation, out requestId))
                            {
                                requestId = allocator.NextRequestId();
                                _correlationRequests[correlation] = requestId;
                                _requestCorrelations[requestId] = correlation;
                                RememberCorrelationLocked(correlation);
                            }
                        }
                    }
                    else
                    {
                        requestId = allocator.NextRequestId();
                        correlation = requestId.ToString();
                        lock (_correlationGate)
                        {
                            _correlationRequests[correlation] = requestId;
                            _requestCorrelations[requestId] = correlation;
                            RememberCorrelationLocked(correlation);
                        }
                    }
                    var body = payload.TryGetProperty("payload", out var payloadElement)
                        ? JsonSerializer.SerializeToUtf8Bytes(payloadElement)
                        : payload.TryGetProperty("body", out var bodyElement)
                            ? JsonSerializer.SerializeToUtf8Bytes(bodyElement)
                            : "{}"u8.ToArray();
                    if (body.Length > MaxPayloadBytes)
                        return new(false, "payload_too_large");
                    var ttl = payload.TryGetProperty("ttl", out _) && TryGetUlong(payload, out var parsedTtl, "ttl")
                        ? (ushort)Math.Min(parsedTtl, ushort.MaxValue) : (ushort)64;
                    var timeout = payload.TryGetProperty("timeoutTicks", out _)
                        ? TryGetLong(payload, out var parsedTimeout, "timeoutTicks") ? (int)Math.Clamp(parsedTimeout, 1, 10_000_000) : -1
                        : 600;
                    if (timeout <= 0)
                        return new(false, "invalid_request");
                    var trafficClass = payload.TryGetProperty("trafficClass", out var trafficElement) &&
                        trafficElement.TryGetInt32(out var traffic) && traffic == 0
                            ? PacketTrafficClass.Background : PacketTrafficClass.Interactive;
                    var receipt = await ExecuteAsync(new SubmitServiceRequestCommand(requestId, source,
                        sourceGeneration, targetId, serviceName, owner, endpoint,
                        body, ttl, timeout, trafficClass), ct).ConfigureAwait(false);
                    if (!receipt.Ok)
                        return new(false, receipt.Error);
                    return new(true, null, new
                    {
                        requestId = requestId.ToString(),
                        correlationId = correlation,
                        result = ToWireValue(receipt.Value)
                    });
                }

                async Task<OperationResult> HandleHandlerResponseAsync(JsonElement payload,
                    string? outerCorrelation, CancellationToken ct)
                {
                    if (!TryGetNodeId(payload, out var node, "nodeId", "handlerNode", "node") ||
                        !TryGetUlong(payload, out var generation, "nodeGeneration", "generation") ||
                        !TryResolveRequest(payload, out var requestId))
                        return new(false, "invalid_request");
                    var applied = !payload.TryGetProperty("applied", out var appliedElement) ||
                        GetBool(appliedElement);
                    var reason = GetStringOrNull(payload, "reason");
                    var body = payload.TryGetProperty("payload", out var payloadElement)
                        ? JsonSerializer.SerializeToUtf8Bytes(payloadElement)
                        : payload.TryGetProperty("body", out var bodyElement)
                            ? JsonSerializer.SerializeToUtf8Bytes(bodyElement)
                            : Array.Empty<byte>();
                    if (body.Length > MaxPayloadBytes)
                        return new(false, "payload_too_large");
                    return ToResult(await ExecuteAsync(new HandlerResponseCommand(requestId, node,
                        generation, applied, reason, body), ct).ConfigureAwait(false));
                }

                OperationResult HandleSnapshotItem(JsonElement payload)
                {
                    if (_stage is null || !TryGetString(payload, "snapshotId", out var snapshotId) ||
                        _stage.Id != snapshotId ||
                        !TryGetString(payload, "kind", out var kind))
                        return new(false, "invalid_request");
                    JsonElement item = payload.TryGetProperty("item", out var nested) ? nested : payload;
                    switch (kind)
                    {
                        case "node":
                            if (_stage.Nodes.Count >= MaxSnapshotNodes)
                                return new(false, "limit_exceeded");
                            if (!TryParseNode(item, out var node, out var nodeError))
                                return new(false, nodeError ?? "invalid_request");
                            _stage.Nodes.Add(node);
                            break;
                        case "link":
                            if (_stage.Links.Count >= MaxSnapshotLinks)
                                return new(false, "limit_exceeded");
                            if (!TryParseLink(item, out var link, out var linkError))
                                return new(false, linkError ?? "invalid_request");
                            _stage.Links.Add(link);
                            break;
                        case "service":
                            if (_stage.Services.Count >= MaxSnapshotServices)
                                return new(false, "limit_exceeded");
                            if (!TryParseSnapshotService(item, out var service, out var serviceError))
                                return new(false, serviceError ?? "invalid_request");
                            _stage.Services.Add(service);
                            break;
                        default:
                            return new(false, "invalid_request");
                    }
                    return new(true, null, new
                    {
                        snapshotId,
                        items = _stage.Nodes.Count + _stage.Links.Count + _stage.Services.Count
                    });
                }

                async Task<OperationResult> HandleSnapshotCommitAsync(JsonElement payload,
                    CancellationToken ct)
                {
                    if (_stage is null || !TryGetString(payload, "snapshotId", out var snapshotId) ||
                        _stage.Id != snapshotId)
                        return new(false, "invalid_request");
                    var data = new NetworkSnapshotData([.. _stage.Nodes], [.. _stage.Links],
                        [.. _stage.Services]);
                    var receipt = await ExecuteAsync(new ReplaceNetworkSnapshotCommand(data), ct)
                        .ConfigureAwait(false);
                    if (!receipt.Ok)
                        return new(false, receipt.Error);
                    var counts = new
                    {
                        snapshotId,
                        nodes = _stage.Nodes.Count,
                        links = _stage.Links.Count,
                        services = _stage.Services.Count,
                        topologyVersion = authority.Topology.Version.ToString()
                    };
                    _stage = null;
                    return new(true, null, counts);
                }

                async Task<NetworkCommandReceipt> ExecuteAsync(NetworkCommand command, CancellationToken ct)
                {
                    try { return await authority.ExecuteAsync(command, ct).ConfigureAwait(false); }
                    catch (OperationCanceledException) { return new(false, "cancelled"); }
                }

                void RememberCorrelationLocked(string correlation)
                {
                    _correlationOrder.Enqueue(correlation);
                    while (_correlationOrder.Count > MaxCorrelationHistory &&
                        _correlationOrder.TryDequeue(out var oldest))
                    {
                        if (!_correlationRequests.Remove(oldest, out var oldId))
                            continue;
                        if (_requestCorrelations.TryGetValue(oldId, out var current) &&
                            current == oldest)
                            _requestCorrelations.Remove(oldId);
                    }
                }

                bool TryParseServiceForRegister(JsonElement payload, out ServiceDescriptor descriptor,
                    out string? error)
                {
                    descriptor = null!;
                    error = null;
                    if (!TryGetNodeId(payload, out var owner, "owner", "nodeId") ||
                        !TryGetUlong(payload, out var ownerNodeGeneration, "nodeGeneration",
                            "ownerNodeGeneration") ||
                        !TryGetString(payload, "name", out var name) ||
                        !TryGetString(payload, "version", out var version) ||
                        !TryParseEndpoints(payload, out var endpoints))
                    {
                        error = "invalid_request";
                        return false;
                    }
                    if (!authority.Nodes.TryGetValue(owner, out var node) ||
                        node.Generation != ownerNodeGeneration)
                    {
                        error = node is null ? "unknown_node" : "stale_generation";
                        return false;
                    }
                    ServiceId serviceId;
                    if (payload.TryGetProperty("serviceId", out _))
                    {
                        if (!TryGetServiceId(payload, out serviceId, "serviceId"))
                        {
                            error = "invalid_request";
                            return false;
                        }
                    }
                    else
                    {
                        var existing = authority.Services.Values.FirstOrDefault(item =>
                            item.Owner == owner && item.Name == name);
                        if (existing is not null)
                        {
                            if (existing.Version == version && existing.Endpoints.SetEquals(endpoints))
                            {
                                descriptor = existing;
                                return true;
                            }
                            error = "service_exists";
                            return false;
                        }
                        serviceId = allocator.NextServiceId(id => authority.Services.ContainsKey(id));
                    }
                    var generation = payload.TryGetProperty("generation", out _)
                        ? TryGetUlong(payload, out var parsed, "generation") ? parsed : 0
                        : 1;
                    if (generation == 0)
                    {
                        error = "invalid_request";
                        return false;
                    }
                    descriptor = ServiceDescriptor.Create(serviceId, owner, name, version,
                        endpoints, generation);
                    return true;
                }

                bool TryParseSnapshotService(JsonElement item, out NetworkSnapshotService service,
                    out string? error)
                {
                    service = null!;
                    error = null;
                    if (!TryGetServiceId(item, out var serviceId, "serviceId", "id") ||
                        !TryGetNodeId(item, out var owner, "owner", "nodeId") ||
                        !TryGetUlong(item, out var ownerGeneration, "ownerNodeGeneration",
                            "nodeGeneration") ||
                        !TryGetUlong(item, out var generation, "generation") ||
                        !TryGetString(item, "name", out var name) ||
                        !TryGetString(item, "version", out var version) ||
                        !TryParseEndpoints(item, out var endpoints))
                    {
                        error = "invalid_request";
                        return false;
                    }
                    service = new NetworkSnapshotService(ServiceDescriptor.Create(serviceId, owner,
                        name, version, endpoints, generation), ownerGeneration);
                    return true;
                }
            }
            finally
            {
                if (ownsOwner)
                    ownerGate.Release();
            }
        }
    }

    private static OperationResult ToResult(NetworkCommandReceipt receipt) =>
        receipt.Ok ? new(true, null, ToWireValue(receipt.Value)) : new(false, receipt.Error);

    private static object? ToWireValue(object? value) => value switch
    {
        null => null,
        MutationResult mutation => new { status = mutation.Status, value = mutation.Value },
        RequestSnapshot request => new
        {
            requestId = request.Id.ToString(),
            source = request.Source.ToString(),
            destination = request.Destination.ToString(),
            serviceId = request.ServiceId.ToString(),
            service = request.ServiceName,
            endpoint = request.Endpoint,
            state = Snake(request.State),
            failure = Snake(request.Failure),
            outcome = Snake(request.HandlerOutcome),
            reason = request.Detail,
            gameTick = request.CreatedTick.ToString(CultureInfo.InvariantCulture)
        },
        _ => value
    };

    private static byte[] ErrorEnvelope(string? id, string error, ulong? nextSequence = null,
        ulong? sequence = null) => JsonSerializer.SerializeToUtf8Bytes(new
        {
            id,
            ok = false,
            error,
            protocol = "netdm-ipc",
            version = 2,
            kind = "error",
            sequence = sequence?.ToString(CultureInfo.InvariantCulture),
            nextSequence = nextSequence?.ToString(CultureInfo.InvariantCulture)
        }, WireJson);

    private static async Task TryWriteSingleAsync(IpcFrames wire, byte[] frame,
        CancellationToken cancellationToken)
    {
        try { await wire.WriteAsync(frame, cancellationToken).ConfigureAwait(false); }
        catch (OperationCanceledException) { }
        catch (IOException) { }
    }

    private static bool TryParseNode(JsonElement payload, out NetworkNodeDescriptor node,
        out string? error)
    {
        node = null!;
        error = null;
        if (!TryGetNodeId(payload, out var id, "id", "nodeId") ||
            !TryGetUlong(payload, out var generation, "generation"))
        {
            error = "invalid_request";
            return false;
        }
        var canForward = !payload.TryGetProperty("canForward", out var forward) || GetBool(forward);
        var metadata = GetStringOrNull(payload, "metadata");
        if (payload.TryGetProperty("interfaces", out var interfacesElement))
        {
            if (!TryParseInterfaces(interfacesElement, out var interfaces))
            {
                error = "invalid_request";
                return false;
            }
            node = NetworkNodeDescriptor.Create(id, generation, interfaces, canForward, metadata);
        }
        else
        {
            node = NetworkNodeDescriptor.Create(id, generation, null, canForward, metadata);
        }
        return true;
    }

    private static bool TryParseInterfaces(JsonElement element,
        out List<NetworkInterfaceDescriptor> interfaces)
    {
        interfaces = [];
        if (element.ValueKind != JsonValueKind.Array || element.GetArrayLength() > 64)
            return false;
        foreach (var item in element.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object ||
                !TryGetUlong(item, out var id, "id", "interfaceId") ||
                !TryGetString(item, "medium", out var medium))
                return false;
            NetworkPosition? position = null;
            if (item.TryGetProperty("position", out var positionElement) &&
                positionElement.ValueKind == JsonValueKind.Object)
            {
                if (!TryGetInt(positionElement, out var x, "x") ||
                    !TryGetInt(positionElement, out var y, "y"))
                    return false;
                var z = positionElement.TryGetProperty("z", out var zElement) &&
                    zElement.TryGetInt32(out var parsedZ) ? parsedZ : 0;
                position = new NetworkPosition(x, y, z);
            }
            else if (item.TryGetProperty("x", out _) && item.TryGetProperty("y", out _))
            {
                if (!TryGetInt(item, out var x, "x") || !TryGetInt(item, out var y, "y"))
                    return false;
                var z = item.TryGetProperty("z", out var zElement) &&
                    zElement.TryGetInt32(out var parsedZ) ? parsedZ : 0;
                position = new NetworkPosition(x, y, z);
            }
            var enabled = !item.TryGetProperty("enabled", out var enabledElement) ||
                GetBool(enabledElement);
            interfaces.Add(new NetworkInterfaceDescriptor(new InterfaceId(id), medium,
                GetStringOrNull(item, "attachment"), position, enabled));
        }
        return true;
    }

    private static bool TryParseLink(JsonElement payload, out NetworkSnapshotLink link,
        out string? error)
    {
        link = null!;
        error = null;
        if (!TryGetLinkId(payload, out var id, "id", "linkId") ||
            !TryGetNodeId(payload, out var source, "source", "from", "a") ||
            !TryGetNodeId(payload, out var destination, "destination", "to", "b"))
        {
            error = "invalid_request";
            return false;
        }
        var cost = payload.TryGetProperty("cost", out _) ||
            payload.TryGetProperty("routingCost", out _)
            ? TryGetUlong(payload, out var parsedCost, "cost", "routingCost")
                ? (uint)Math.Min(parsedCost, uint.MaxValue) : 0
            : 1;
        var latency = payload.TryGetProperty("baseLatencyTicks", out _)
            ? TryGetUlong(payload, out var parsedLatency, "baseLatencyTicks")
                ? (uint)Math.Min(parsedLatency, uint.MaxValue) : 0
            : 1;
        var bytesPerTick = payload.TryGetProperty("bytesPerTick", out _)
            ? TryGetUlong(payload, out var parsedRate, "bytesPerTick")
                ? (uint)Math.Min(parsedRate, uint.MaxValue) : 0
            : 64;
        var queue = payload.TryGetProperty("queueCapacityBytes", out _)
            ? TryGetUlong(payload, out var parsedQueue, "queueCapacityBytes") ? parsedQueue : 0
            : 4096;
        var generation = payload.TryGetProperty("generation", out _)
            ? TryGetUlong(payload, out var parsedGeneration, "generation") ? parsedGeneration : 0
            : 1;
        if (cost == 0 || bytesPerTick == 0 || queue == 0 || generation == 0)
        {
            error = "invalid_request";
            return false;
        }
        link = new NetworkSnapshotLink(id, source, destination, cost,
            new LinkTransportParameters(latency, bytesPerTick, queue, generation));
        return true;
    }

    private bool TryResolveRequest(JsonElement payload, out RequestId id)
    {
        id = default;
        if (payload.TryGetProperty("correlationId", out var corr) &&
            corr.ValueKind == JsonValueKind.String)
        {
            lock (_correlationGate)
            {
                if (_correlationRequests.TryGetValue(corr.GetString()!, out id))
                    return true;
            }
        }
        if (!payload.TryGetProperty("requestId", out var requestElement))
            return false;
        if (requestElement.ValueKind == JsonValueKind.Number &&
            requestElement.TryGetUInt64(out var numeric))
        {
            id = new RequestId(numeric);
            return true;
        }
        if (requestElement.ValueKind != JsonValueKind.String)
            return false;
        var text = requestElement.GetString()!;
        lock (_correlationGate)
        {
            if (_correlationRequests.TryGetValue(text, out id))
                return true;
        }
        if (TryParseUlong(text, out var parsed))
        {
            id = new RequestId(parsed);
            return true;
        }
        return false;
    }

    private string GetCorrelation(RequestId requestId)
    {
        lock (_correlationGate)
        {
            return _requestCorrelations.TryGetValue(requestId, out var known)
                ? known : requestId.ToString();
        }
    }

    private static bool TryParseEndpoints(JsonElement payload, out string[] endpoints)
    {
        endpoints = [];
        if (!payload.TryGetProperty("endpoints", out var element))
            return false;
        if (element.ValueKind == JsonValueKind.Array)
        {
            var list = new List<string>();
            foreach (var item in element.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String ||
                    string.IsNullOrWhiteSpace(item.GetString()) || item.GetString()!.Length > 128)
                    return false;
                list.Add(item.GetString()!);
            }
            endpoints = [.. list];
            return endpoints.Length is > 0 and <= ServiceRegistry.MaxEndpointsPerService;
        }
        if (element.ValueKind == JsonValueKind.String)
        {
            endpoints = element.GetString()!.Split(',', StringSplitOptions.RemoveEmptyEntries |
                StringSplitOptions.TrimEntries);
            return endpoints.Length is > 0 and <= ServiceRegistry.MaxEndpointsPerService;
        }
        return false;
    }

    private static bool TryGetNodeId(JsonElement element, out NodeId id, params string[] names)
    {
        if (TryGetNamedUlong(element, out var value, names) && value != 0)
        {
            id = new NodeId(value);
            return true;
        }
        id = default;
        return false;
    }

    private static bool TryGetLinkId(JsonElement element, out LinkId id, params string[] names)
    {
        if (TryGetNamedUlong(element, out var value, names) && value != 0)
        {
            id = new LinkId(value);
            return true;
        }
        id = default;
        return false;
    }

    private static bool TryGetServiceId(JsonElement element, out ServiceId id, params string[] names)
    {
        if (TryGetNamedUlong(element, out var value, names) && value != 0)
        {
            id = new ServiceId(value);
            return true;
        }
        id = default;
        return false;
    }

    private static bool TryGetUlong(JsonElement element, out ulong value, params string[] names) =>
        TryGetNamedUlong(element, out value, names);

    private static bool TryGetNamedUlong(JsonElement element, out ulong value, params string[] names)
    {
        value = 0;
        if (element.ValueKind != JsonValueKind.Object)
            return false;
        foreach (var name in names)
        {
            if (!element.TryGetProperty(name, out var property))
                continue;
            if (property.ValueKind == JsonValueKind.Number && property.TryGetUInt64(out value))
                return true;
            if (property.ValueKind == JsonValueKind.String &&
                TryParseUlong(property.GetString()!, out value))
                return true;
            return false;
        }
        return false;
    }

    private static bool TryGetLong(JsonElement element, out long value, params string[] names)
    {
        value = 0;
        if (!TryGetNamedText(element, out var text, names))
            return false;
        return long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }

    private static bool TryGetInt(JsonElement element, out int value, params string[] names)
    {
        value = 0;
        if (!TryGetLong(element, out var parsed, names) || parsed is < int.MinValue or > int.MaxValue)
            return false;
        value = (int)parsed;
        return true;
    }

    private static bool TryGetNamedText(JsonElement element, out string text, params string[] names)
    {
        text = "";
        foreach (var name in names)
        {
            if (!element.TryGetProperty(name, out var property))
                continue;
            if (property.ValueKind == JsonValueKind.String)
            {
                text = property.GetString()!;
                return true;
            }
            if (property.ValueKind == JsonValueKind.Number)
            {
                text = property.GetRawText();
                return true;
            }
            return false;
        }
        return false;
    }

    private static bool TryGetUlong(JsonElement element, out ulong value, string name) =>
        TryGetNamedUlong(element, out value, name);

    private static bool TryGetString(JsonElement element, string name, out string value)
    {
        value = "";
        if (element.ValueKind != JsonValueKind.Object ||
            !element.TryGetProperty(name, out var property) ||
            property.ValueKind != JsonValueKind.String)
            return false;
        value = property.GetString() ?? "";
        return true;
    }

    private static string? GetStringOrNull(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(name, out var property) &&
        property.ValueKind == JsonValueKind.String
            ? property.GetString() : null;

    private static bool TryParseUlong(string text, out ulong value)
    {
        text = text.Trim();
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return ulong.TryParse(text[2..], NumberStyles.AllowHexSpecifier,
                CultureInfo.InvariantCulture, out value);
        return ulong.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value) ||
            ulong.TryParse(text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture,
                out value);
    }

    private static bool GetBool(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Number when element.TryGetInt32(out var value) && value is 0 or 1 => value == 1,
        _ => false
    };

    private static JsonElement? ToJsonPayload(ReadOnlyMemory<byte> payload)
    {
        if (payload.IsEmpty)
            return null;
        try
        {
            using var document = JsonDocument.Parse(payload);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return JsonSerializer.SerializeToElement(new
            {
                base64 = Convert.ToBase64String(payload.Span)
            });
        }
    }

    private static string Snake<T>(T value) where T : struct, Enum
    {
        var text = value.ToString();
        var builder = new System.Text.StringBuilder(text.Length + 8);
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (i > 0 && char.IsUpper(c))
                builder.Append('_');
            builder.Append(char.ToLowerInvariant(c));
        }
        return builder.ToString();
    }
}

/// <summary>Process-lifetime IDs for generic IPC requests and automatically allocated services.</summary>
public sealed class HostV2IdAllocator
{
    private long _requestId;
    private long _serviceId;
    public RequestId NextRequestId() => new((ulong)Interlocked.Increment(ref _requestId));
    public ServiceId NextServiceId(Func<ServiceId, bool> inUse)
    {
        ServiceId id;
        do { id = new ServiceId((ulong)Interlocked.Increment(ref _serviceId)); }
        while (inUse(id));
        return id;
    }
}
