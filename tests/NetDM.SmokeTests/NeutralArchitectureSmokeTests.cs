using System.Diagnostics;
using System.Text;
using NetDM.Core;

internal static class NeutralArchitectureSmokeTests
{
    public static async Task RunAsync()
    {
        CheckPrimitivesAndRegistries();
        await CheckRoutingAndTransportAsync();
        await CheckVerticalRequestResponseAsync();
        await CheckNegativePathsAsync();
        await CheckSenderAndReceiverBackpressureAsync();
        await CheckStaleRouteProposalAsync();
        await CheckSnapshotAndSessionBoundariesAsync();
        Console.WriteLine("Neutral network layers, Game Clock, discrete transport and IPC-ready runtime passed.");
    }

    private static void CheckPrimitivesAndRegistries()
    {
        Ensure(new NodeId(1) != new NodeId(2));
        Ensure(new InterfaceId(1) != new InterfaceId(2));
        Ensure(new LinkId(1) != new LinkId(2));
        Ensure(new ServiceId(1) != new ServiceId(2));
        Ensure(new RequestId(1) != new RequestId(2));
        Ensure(new HostEpoch(1) != new HostEpoch(2));
        Ensure(new RoundEpoch(1) != new RoundEpoch(2));
        Ensure(new TopologyVersion(1) != new TopologyVersion(2));

        var nodes = new NodeRegistry();
        var a = new NodeId(1);
        var descriptor = NetworkNodeDescriptor.Create(a, 1,
            [new NetworkInterfaceDescriptor(new InterfaceId(1), "wired", "cable", new NetworkPosition(1, 2, 3), true)]);
        Ensure(nodes.Register(descriptor, out var first) == NodeRegistryStatus.Ok);
        Ensure(first is not null && first.Generation == 1);
        Ensure(nodes.Register(descriptor, out _) == NodeRegistryStatus.Duplicate);
        Ensure(nodes.UpdateMetadata(a, 2, null, false, "stale", out _) == NodeRegistryStatus.StaleGeneration);
        Ensure(nodes.UpdateMetadata(a, 1, null, false, "role", out var updated) == NodeRegistryStatus.Ok);
        Ensure(updated is { CanForward: false });
        Ensure(nodes.Remove(a, 1, out _) == NodeRegistryStatus.Ok);
        Ensure(nodes.Register(NetworkNodeDescriptor.Create(a, 1), out _) == NodeRegistryStatus.StaleGeneration);
        Ensure(nodes.Register(NetworkNodeDescriptor.Create(a, 2), out _) == NodeRegistryStatus.Ok);

        var services = new ServiceRegistry();
        var owner = new NodeId(10);
        services.OnNodeRegistered(owner, 1);
        var service = ServiceDescriptor.Create(new ServiceId(1), owner, "research", "1.0",
            ["query", "buy"], 1);
        Ensure(services.Register(service, out var stored) == ServiceRegistryStatus.Ok && stored is not null);
        Ensure(services.Register(service, out _) == ServiceRegistryStatus.Duplicate);
        Ensure(services.Register(service with { Name = "other", Generation = 2 }, out _) ==
            ServiceRegistryStatus.Conflict);
        Ensure(services.Update(new ServiceId(1), owner, 1, "research", "2.0",
            ["query"], 2, out var updatedService) == ServiceRegistryStatus.Ok);
        Ensure(updatedService is { Generation: 2 } && updatedService.Endpoints.SetEquals(["query"]));
        Ensure(services.Update(new ServiceId(1), owner, 1, "research", "3.0",
            ["query"], 3, out _) == ServiceRegistryStatus.StaleGeneration);
        Ensure(services.FindByName("research").Length == 1);
        Ensure(services.TryFind(owner, "research", out var byOwner) && byOwner.Generation == 2);
        Ensure(services.FindByEndpoint(new ServiceId(1), owner, "buy") is null);
        Ensure(services.Remove(new ServiceId(1), owner, 2, out _) == ServiceRegistryStatus.Ok);
        Ensure(services.Register(ServiceDescriptor.Create(new ServiceId(1), owner, "research",
            "4.0", ["query"], 2), out _) == ServiceRegistryStatus.StaleGeneration);
        Ensure(services.Register(ServiceDescriptor.Create(new ServiceId(1), owner, "research",
            "4.0", ["query"], 3), out _) == ServiceRegistryStatus.Ok);
        Ensure(services.OnNodeRemoved(owner) == 1 && services.Count == 0);
        Ensure(services.Register(ServiceDescriptor.Create(new ServiceId(2), owner, "research",
            "1.0", ["query"], 1), out _) == ServiceRegistryStatus.UnknownOwner);
    }

    private static async Task CheckRoutingAndTransportAsync()
    {
        var resolver = new DijkstraRouteResolver();
        await using var scheduler = new PriorityWorkScheduler(new WorkSchedulerOptions(
            Workers: 1, QueueCapacity: 16, BudgetMillisecondsPer100Ms: 0));
        var runtime = new AuthoritativeNetworkRuntime(Options(), scheduler);
        runtime.StartAsync().GetAwaiter().GetResult();
        try
        {
            var a = new NodeId(1);
            var b = new NodeId(2);
            var c = new NodeId(3);
            Ensure(runtime.ExecuteAsync(new RegisterNodeCommand(
                NetworkNodeDescriptor.Create(a, 1))).GetAwaiter().GetResult().Ok);
            Ensure(runtime.ExecuteAsync(new RegisterNodeCommand(
                NetworkNodeDescriptor.Create(b, 1))).GetAwaiter().GetResult().Ok);
            Ensure(runtime.ExecuteAsync(new RegisterNodeCommand(
                NetworkNodeDescriptor.Create(c, 1))).GetAwaiter().GetResult().Ok);
            Ensure(runtime.ExecuteAsync(new SetLinkCommand(new LinkId(1), a, b, 1,
                new LinkTransportParameters(0, 1, 64, 1))).GetAwaiter().GetResult().Ok);
            Ensure(runtime.ExecuteAsync(new SetLinkCommand(new LinkId(2), b, c, 1,
                new LinkTransportParameters(0, 1, 64, 1))).GetAwaiter().GetResult().Ok);
            Ensure(runtime.ExecuteAsync(new SetLinkCommand(new LinkId(3), a, c, 10,
                new LinkTransportParameters(0, 1, 64, 1))).GetAwaiter().GetResult().Ok);
            var snapshot = runtime.Topology;
            var route = resolver.ResolveAsync(snapshot, a, c, new RouteOptions(),
                CancellationToken.None).AsTask().GetAwaiter().GetResult();
            Ensure(route is { Status: RouteStatus.Found, TotalCost: 2 } && route.Hops.Count == 2);
            var direct = resolver.ResolveAsync(snapshot, c, a, new RouteOptions(),
                CancellationToken.None).AsTask().GetAwaiter().GetResult();
            Ensure(direct.Status == RouteStatus.NoRoute);

            var transport = new DiscreteEventTransport(maxActiveDeliveries: 8, maxPayloadBytes: 64);
            var payload = Encoding.UTF8.GetBytes("hello");
            var submit = transport.Submit(new TransportEnvelope(new RequestId(1), a, c, 8,
                payload, ExpiresAtTick: 100), route, 0, snapshot);
            Ensure(submit.Accepted && submit.DeliveryId == 1);
            Ensure(transport.Advance(0, snapshot).Count == 0);
            var firstHop = transport.Advance(4, snapshot);
            Ensure(firstHop.Count == 0);
            var delivered = transport.Advance(10, snapshot);
            Ensure(delivered.Count == 1 && delivered[0].Status == TransportDeliveryStatus.Delivered &&
                delivered[0].HopsCompleted == 2 && delivered[0].Bytes == payload.Length);

            // A bounded link byte queue reports an explicit refusal.
            var tinyA = new NodeId(5);
            var tinyB = new NodeId(6);
            Ensure(runtime.ExecuteAsync(new RegisterNodeCommand(
                NetworkNodeDescriptor.Create(tinyA, 1))).GetAwaiter().GetResult().Ok);
            Ensure(runtime.ExecuteAsync(new RegisterNodeCommand(
                NetworkNodeDescriptor.Create(tinyB, 1))).GetAwaiter().GetResult().Ok);
            Ensure(runtime.ExecuteAsync(new SetLinkCommand(new LinkId(4), tinyA, tinyB, 1,
                new LinkTransportParameters(1, 1, 3, 1))).GetAwaiter().GetResult().Ok);
            var tinySnapshot = runtime.Topology;
            var tinyRoute = resolver.ResolveAsync(tinySnapshot, tinyA, tinyB, new RouteOptions(),
                CancellationToken.None).AsTask().GetAwaiter().GetResult();
            var tiny = new DiscreteEventTransport(maxActiveDeliveries: 8, maxPayloadBytes: 64);
            Ensure(tiny.Submit(new TransportEnvelope(new RequestId(2), tinyA, tinyB, 8,
                new byte[3], 100), tinyRoute, 0, tinySnapshot).Accepted);
            var refused = tiny.Submit(new TransportEnvelope(new RequestId(3), tinyA, tinyB, 8,
                new byte[1], 100), tinyRoute, 0, tinySnapshot);
            Ensure(!refused.Accepted && refused.Status == TransportDeliveryStatus.QueueFull);
            Ensure(tiny.Advance(10, tinySnapshot).Any(item =>
                item.CorrelationId == new RequestId(2) && item.Status == TransportDeliveryStatus.Delivered));
        }
        finally
        {
            runtime.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }

    private static async Task CheckVerticalRequestResponseAsync()
    {
        await using var scheduler = Scheduler();
        await using var runtime = new AuthoritativeNetworkRuntime(Options(), scheduler);
        await runtime.StartAsync();
        var setup = await SetupBasicNetworkAsync(runtime);
        await Command(runtime, new BeginSessionCommand(new RoundEpoch(7)));
        var requestId = new RequestId(100);
        var submit = await Command(runtime, new SubmitServiceRequestCommand(
            requestId, setup.A, 1, setup.ServiceId, null, null, "get",
            Encoding.UTF8.GetBytes("{\"sample\":42}"), Ttl: 8, TimeoutTicks: 80));
        Ensure(submit.Value is RequestSnapshot { State: NetworkRequestState.AwaitingRoute });
        await WaitUntilAsync(() => runtime.CaptureMetrics().Transport.ActiveDeliveries > 0);
        Ensure(runtime.CaptureMetrics().TopologyVersion.Value > 1);
        await Command(runtime, new AdvanceClockCommand(10));
        var events = new List<NetworkEvent>();
        await PumpUntilAsync(runtime, events, list =>
            list.Any(item => item.Kind == NetworkEventKind.HandlerInvoke && item.RequestId == requestId));
        var invoke = events.Single(item => item.Kind == NetworkEventKind.HandlerInvoke);
        Ensure(invoke.Node == setup.B && invoke.Endpoint == "get" &&
            Encoding.UTF8.GetString(invoke.Payload.Span) == "{\"sample\":42}" &&
            invoke.State == NetworkRequestState.AwaitingHandler);

        var response = await Command(runtime, new HandlerResponseCommand(requestId, setup.B, 1,
            true, null, Encoding.UTF8.GetBytes("{\"ok\":true}")));
        Ensure(response.Value is RequestSnapshot { State: NetworkRequestState.Returning });
        await WaitUntilAsync(() => runtime.CaptureMetrics().Transport.ActiveDeliveries > 0);
        await Command(runtime, new AdvanceClockCommand(30));
        await PumpUntilAsync(runtime, events, list =>
            list.Any(item => item.Kind == NetworkEventKind.RequestCompleted && item.RequestId == requestId));
        var completed = events.Single(item =>
            item.Kind == NetworkEventKind.RequestCompleted && item.RequestId == requestId);
        Ensure(completed.State == NetworkRequestState.Completed &&
            completed.Failure == NetworkFailureCode.None &&
            completed.HandlerOutcome == HandlerOutcome.Applied &&
            Encoding.UTF8.GetString(completed.Payload.Span) == "{\"ok\":true}");
        Ensure(events.Select(item => item.Sequence).SequenceEqual(
            events.Select(item => item.Sequence).OrderBy(value => value)));
        var reconciled = await runtime.ReconcileAsync();
        Ensure(reconciled.Any(item => item.Id == requestId &&
            item.State == NetworkRequestState.Completed));

        var duplicate = await Command(runtime, new SubmitServiceRequestCommand(
            requestId, setup.A, 1, setup.ServiceId, null, null, "get",
            Encoding.UTF8.GetBytes("{\"sample\":42}"), Ttl: 8, TimeoutTicks: 80));
        Ensure(duplicate.Value is MutationResult { Status: "duplicate" });
        var conflict = await runtime.ExecuteAsync(new SubmitServiceRequestCommand(
            requestId, setup.A, 1, setup.ServiceId, null, null, "get",
            Encoding.UTF8.GetBytes("{\"sample\":99}"), Ttl: 8, TimeoutTicks: 80));
        Ensure(!conflict.Ok && conflict.Error == "idempotency_conflict");
    }

    private static async Task CheckNegativePathsAsync()
    {
        await using var scheduler = Scheduler();
        await using var runtime = new AuthoritativeNetworkRuntime(Options(), scheduler);
        await runtime.StartAsync();
        var setup = await SetupBasicNetworkAsync(runtime);

        // No route.
        await Command(runtime, new RegisterNodeCommand(NetworkNodeDescriptor.Create(new NodeId(99), 1)));
        await Command(runtime, new RegisterServiceCommand(ServiceDescriptor.Create(
            new ServiceId(99), new NodeId(99), "isolated", "1", ["get"], 1)));
        var noRouteId = new RequestId(200);
        await Command(runtime, new SubmitServiceRequestCommand(noRouteId, setup.A, 1,
            new ServiceId(99), null, null, "get", "x"u8.ToArray(), 8, 40));
        var events = new List<NetworkEvent>();
        await PumpUntilAsync(runtime, events, list => list.Any(item =>
            item.Kind == NetworkEventKind.RequestCompleted && item.RequestId == noRouteId));
        Ensure(events.Any(item => item.RequestId == noRouteId &&
            item.State == NetworkRequestState.Failed && item.Failure == NetworkFailureCode.NoRoute));

        // Link replacement while a packet is in transit.
        var changedId = new RequestId(201);
        await Command(runtime, new SubmitServiceRequestCommand(changedId, setup.A, 1,
            setup.ServiceId, null, null, "get", "z"u8.ToArray(), 8, 200));
        await WaitUntilAsync(() => runtime.CaptureMetrics().Transport.ActiveDeliveries > 0);
        await Command(runtime, new SetLinkCommand(new LinkId(1), setup.A, setup.B, 1,
            new LinkTransportParameters(2, 64, 4096, 2)));
        await Command(runtime, new AdvanceClockCommand(100));
        await PumpUntilAsync(runtime, events, list => list.Any(item =>
            item.Kind == NetworkEventKind.RequestCompleted && item.RequestId == changedId));
        Ensure(events.Any(item => item.RequestId == changedId &&
            item.State == NetworkRequestState.Failed && item.Failure == NetworkFailureCode.LinkChanged));

        // Handler timeout and reverse route loss preserve the handler outcome.
        await Command(runtime, new SetLinkCommand(new LinkId(1), setup.A, setup.B, 1,
            new LinkTransportParameters(1, 64, 4096, 3)));
        var timeoutId = new RequestId(202);
        await Command(runtime, new SubmitServiceRequestCommand(timeoutId, setup.A, 1,
            setup.ServiceId, null, null, "get", "{}"u8.ToArray(), 8, 50));
        await WaitUntilAsync(() => runtime.CaptureMetrics().Transport.ActiveDeliveries > 0);
        await Command(runtime, new AdvanceClockCommand(110));
        await PumpUntilAsync(runtime, events, list => list.Any(item =>
            item.Kind == NetworkEventKind.HandlerInvoke && item.RequestId == timeoutId));
        await Command(runtime, new AdvanceClockCommand(180));
        await PumpUntilAsync(runtime, events, list => list.Any(item =>
            item.Kind == NetworkEventKind.RequestCompleted && item.RequestId == timeoutId));
        Ensure(events.Any(item => item.RequestId == timeoutId &&
            item.State == NetworkRequestState.TimedOut &&
            item.Failure == NetworkFailureCode.HandlerTimeout));

        var lostReplyId = new RequestId(203);
        await Command(runtime, new SubmitServiceRequestCommand(lostReplyId, setup.A, 1,
            setup.ServiceId, null, null, "get", "{}"u8.ToArray(), 8, 200));
        await WaitUntilAsync(() => runtime.CaptureMetrics().Transport.ActiveDeliveries > 0);
        await Command(runtime, new AdvanceClockCommand(200));
        await PumpUntilAsync(runtime, events, list => list.Any(item =>
            item.Kind == NetworkEventKind.HandlerInvoke && item.RequestId == lostReplyId));
        await Command(runtime, new RemoveLinkCommand(new LinkId(2), 1));
        var lostResponse = await Command(runtime, new HandlerResponseCommand(lostReplyId,
            setup.B, 1, true, null, "{\"effect\":\"applied\"}"u8.ToArray()));
        Ensure(lostResponse.Value is RequestSnapshot { State: NetworkRequestState.Returning });
        await PumpUntilAsync(runtime, events, list => list.Any(item =>
            item.Kind == NetworkEventKind.RequestCompleted && item.RequestId == lostReplyId));
        var lost = events.Single(item =>
            item.Kind == NetworkEventKind.RequestCompleted && item.RequestId == lostReplyId);
        Ensure(lost.State == NetworkRequestState.Failed &&
            lost.Failure == NetworkFailureCode.NoRoute &&
            lost.HandlerOutcome == HandlerOutcome.Applied);

        // Cancellation before handler presentation is explicit and terminal.
        await Command(runtime, new SetLinkCommand(new LinkId(2), setup.B, setup.A, 1,
            new LinkTransportParameters(20, 64, 4096, 2)));
        var cancelId = new RequestId(204);
        await Command(runtime, new SubmitServiceRequestCommand(cancelId, setup.A, 1,
            setup.ServiceId, null, null, "get", "{}"u8.ToArray(), 8, 200));
        await WaitUntilAsync(() => runtime.CaptureMetrics().Transport.ActiveDeliveries > 0);
        var cancel = await Command(runtime, new CancelRequestCommand(cancelId, "operator"));
        Ensure(cancel.Value is RequestSnapshot { State: NetworkRequestState.Cancelled,
            Failure: NetworkFailureCode.Cancelled });
        await PumpUntilAsync(runtime, events, list => list.Any(item =>
            item.Kind == NetworkEventKind.RequestCompleted && item.RequestId == cancelId));
        Ensure(events.Any(item => item.RequestId == cancelId &&
            item.State == NetworkRequestState.Cancelled));

        // Service replacement fences an in-flight request before presentation.
        await Command(runtime, new SetLinkCommand(new LinkId(2), setup.B, setup.A, 1,
            new LinkTransportParameters(1, 64, 4096, 3)));
        var fencedId = new RequestId(205);
        await Command(runtime, new SubmitServiceRequestCommand(fencedId, setup.A, 1,
            setup.ServiceId, null, null, "get", "{}"u8.ToArray(), 8, 200));
        await WaitUntilAsync(() => runtime.CaptureMetrics().Transport.ActiveDeliveries > 0);
        await Command(runtime, new UpdateServiceCommand(setup.ServiceId, setup.B, 1,
            "smoke.service", "2", ["get"], 2));
        await PumpUntilAsync(runtime, events, list => list.Any(item =>
            item.Kind == NetworkEventKind.RequestCompleted && item.RequestId == fencedId));
        Ensure(events.Any(item => item.RequestId == fencedId &&
            item.State == NetworkRequestState.Failed &&
            item.Failure == NetworkFailureCode.ServiceNotFound));
    }

    private static async Task CheckSenderAndReceiverBackpressureAsync()
    {
        await using var scheduler = Scheduler();
        await using var runtime = new AuthoritativeNetworkRuntime(Options(), scheduler);
        await runtime.StartAsync();
        var a = new NodeId(1);
        var b = new NodeId(2);
        await Command(runtime, new RegisterNodeCommand(NetworkNodeDescriptor.Create(a, 1)));
        await Command(runtime, new RegisterNodeCommand(NetworkNodeDescriptor.Create(b, 1)));
        await Command(runtime, new SetLinkCommand(new LinkId(1), a, b, 1,
            new LinkTransportParameters(0, 1, 16, 1)));
        var service = ServiceDescriptor.Create(new ServiceId(1), b, "tiny", "1", ["get"], 1);
        await Command(runtime, new RegisterServiceCommand(service));
        var receipts = new List<TaskCompletionSource<bool>>();
        for (var i = 0; i < 3; i++)
        {
            var accepted = await runtime.ExecuteAsync(new SubmitServiceRequestCommand(
                new RequestId((ulong)(300 + i)), a, 1, service.Id, null, null, "get",
                new byte[16], 8, 100));
            Ensure(accepted.Ok);
        }
        var events = new List<NetworkEvent>();
        await PumpUntilAsync(runtime, events, list => list.Count(item =>
            item.Kind == NetworkEventKind.RequestCompleted &&
            item.Failure == NetworkFailureCode.TransportQueueFull) >= 2);
        Ensure(events.Count(item => item.Kind == NetworkEventKind.RequestCompleted &&
            item.Failure == NetworkFailureCode.TransportQueueFull) == 2);
        await Command(runtime, new AdvanceClockCommand(30));
        await PumpUntilAsync(runtime, events, list => list.Any(item =>
            item.Kind == NetworkEventKind.HandlerInvoke));

        // Bounded scheduler queue: the third route request is explicitly refused while workers are busy.
        var gate = new BlockingResolver();
        await using var blockedScheduler = new PriorityWorkScheduler(new WorkSchedulerOptions(
            Workers: 1, QueueCapacity: 1, BudgetMillisecondsPer100Ms: 0));
        await using var blockedRuntime = new AuthoritativeNetworkRuntime(Options(), blockedScheduler, gate);
        await blockedRuntime.StartAsync();
        await Command(blockedRuntime, new RegisterNodeCommand(NetworkNodeDescriptor.Create(a, 1)));
        await Command(blockedRuntime, new RegisterNodeCommand(NetworkNodeDescriptor.Create(b, 1)));
        await Command(blockedRuntime, new SetLinkCommand(new LinkId(1), a, b, 1,
            new LinkTransportParameters(1, 32, 4096, 1)));
        await Command(blockedRuntime, new RegisterServiceCommand(
            ServiceDescriptor.Create(new ServiceId(1), b, "blocked", "1", ["get"], 1)));
        for (var i = 0; i < 3; i++)
            await Command(blockedRuntime, new SubmitServiceRequestCommand(
                new RequestId((ulong)(400 + i)), a, 1, new ServiceId(1), null, null, "get",
                "{}"u8.ToArray(), 8, 100));
        var blockedEvents = new List<NetworkEvent>();
        await PumpUntilAsync(blockedRuntime, blockedEvents, list => list.Any(item =>
            item.Kind == NetworkEventKind.RequestCompleted &&
            item.RequestId == new RequestId(402) &&
            item.Failure == NetworkFailureCode.RouteQueueFull));
        gate.Release();
    }

    private static async Task CheckStaleRouteProposalAsync()
    {
        var gate = new BlockingResolver();
        await using var scheduler = Scheduler();
        await using var runtime = new AuthoritativeNetworkRuntime(Options(), scheduler, gate);
        await runtime.StartAsync();
        var setup = await SetupBasicNetworkAsync(runtime);
        var id = new RequestId(500);
        await Command(runtime, new SubmitServiceRequestCommand(id, setup.A, 1,
            setup.ServiceId, null, null, "get", "{}"u8.ToArray(), 8, 100));
        await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await Command(runtime, new SetLinkCommand(new LinkId(1), setup.A, setup.B, 1,
            new LinkTransportParameters(1, 32, 4096, 2)));
        gate.Release();
        var events = new List<NetworkEvent>();
        await PumpUntilAsync(runtime, events, list => list.Any(item =>
            item.Kind == NetworkEventKind.RequestCompleted && item.RequestId == id));
        Ensure(events.Any(item => item.RequestId == id &&
            item.State == NetworkRequestState.Failed &&
            item.Failure == NetworkFailureCode.LinkChanged));
    }

    private static async Task CheckSnapshotAndSessionBoundariesAsync()
    {
        await using var scheduler = Scheduler();
        await using var runtime = new AuthoritativeNetworkRuntime(Options(), scheduler);
        await runtime.StartAsync();
        var setup = await SetupBasicNetworkAsync(runtime);
        var beforeVersion = runtime.Topology.Version;
        var invalid = await runtime.ExecuteAsync(new ReplaceNetworkSnapshotCommand(
            new NetworkSnapshotData(
                [NetworkNodeDescriptor.Create(setup.A, 1)],
                [new NetworkSnapshotLink(new LinkId(1), setup.A, setup.B, 1,
                    new LinkTransportParameters(1, 32, 1024, 1))],
                [])));
        Ensure(!invalid.Ok && invalid.Error == "invalid_request");
        Ensure(runtime.Topology.Version == beforeVersion && runtime.Nodes.Count == 2);

        var replacement = new NetworkSnapshotData(
            [NetworkNodeDescriptor.Create(new NodeId(7), 3),
             NetworkNodeDescriptor.Create(new NodeId(8), 3)],
            [new NetworkSnapshotLink(new LinkId(10), new NodeId(7), new NodeId(8), 2,
                new LinkTransportParameters(1, 32, 1024, 1))],
            [new NetworkSnapshotService(ServiceDescriptor.Create(new ServiceId(10),
                new NodeId(8), "replacement", "1", ["run"], 4), 3)]);
        var replaced = await Command(runtime, new ReplaceNetworkSnapshotCommand(replacement));
        Ensure(replaced.Ok && runtime.Nodes.Count == 2 &&
            runtime.Services.ContainsKey(new ServiceId(10)) &&
            runtime.Topology.Version.Value > beforeVersion.Value);

        // A Host process lifetime has a new epoch; a reconnect abandons pending work explicitly.
        await Command(runtime, new SetLinkCommand(new LinkId(11), new NodeId(7), new NodeId(8), 1,
            new LinkTransportParameters(1, 32, 1024, 1)));
        await Command(runtime, new SetLinkCommand(new LinkId(12), new NodeId(8), new NodeId(7), 1,
            new LinkTransportParameters(1, 32, 1024, 1)));
        var pending = new RequestId(600);
        await Command(runtime, new SubmitServiceRequestCommand(pending, new NodeId(7), 3,
            new ServiceId(10), null, null, "run", "{}"u8.ToArray(), 8, 100));
        await WaitUntilAsync(() => runtime.CaptureMetrics().Transport.ActiveDeliveries > 0);
        await Command(runtime, new AdvanceClockCommand(10));
        var events = new List<NetworkEvent>();
        await PumpUntilAsync(runtime, events, list => list.Any(item =>
            item.Kind == NetworkEventKind.HandlerInvoke && item.RequestId == pending));
        await Command(runtime, new BeginSessionCommand(new RoundEpoch(8), AbandonPending: true));
        var reconciled = await runtime.ReconcileAsync();
        Ensure(reconciled.Any(item => item.Id == pending &&
            item.State == NetworkRequestState.Failed &&
            item.Failure == NetworkFailureCode.UncertainOutcome));
        Ensure(runtime.RoundEpoch == new RoundEpoch(8));
        await using var otherScheduler = new PriorityWorkScheduler(new WorkSchedulerOptions(
            Workers: 1, QueueCapacity: 4, BudgetMillisecondsPer100Ms: 0));
        await using var other = new AuthoritativeNetworkRuntime(Options(), otherScheduler);
        Ensure(other.HostEpoch != runtime.HostEpoch);
    }

    private sealed record Basics(NodeId A, NodeId B, ServiceId ServiceId);

    private static async Task<Basics> SetupBasicNetworkAsync(AuthoritativeNetworkRuntime runtime)
    {
        var a = new NodeId(1);
        var b = new NodeId(2);
        await Command(runtime, new RegisterNodeCommand(NetworkNodeDescriptor.Create(a, 1)));
        await Command(runtime, new RegisterNodeCommand(NetworkNodeDescriptor.Create(b, 1)));
        await Command(runtime, new SetLinkCommand(new LinkId(1), a, b, 1,
            new LinkTransportParameters(1, 64, 4096, 1)));
        await Command(runtime, new SetLinkCommand(new LinkId(2), b, a, 1,
            new LinkTransportParameters(1, 64, 4096, 1)));
        var service = ServiceDescriptor.Create(new ServiceId(1), b, "smoke.service", "1.0",
            ["get"], 1);
        await Command(runtime, new RegisterServiceCommand(service));
        return new(a, b, service.Id);
    }

    private static NetworkAuthorityOptions Options() => new(
        CommandQueueCapacity: 128, MaxRouteInFlight: 16, MaxPendingRequests: 64,
        MaxTerminalRequestHistory: 128, MaxEvents: 256, MaxEventBytes: 1_048_576,
        MaxPayloadBytes: 65_536, TerminalRetentionTicks: 10_000);

    private static PriorityWorkScheduler Scheduler() => new(new WorkSchedulerOptions(
        Workers: 2, QueueCapacity: 64, BudgetMillisecondsPer100Ms: 0));

    private static async Task<NetworkCommandReceipt> Command(
        AuthoritativeNetworkRuntime runtime, NetworkCommand command)
    {
        var receipt = await runtime.ExecuteAsync(command).AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        Ensure(receipt.Ok, $"Command {command.GetType().Name} failed: {receipt.Error}");
        return receipt;
    }

    private static async Task PumpUntilAsync(AuthoritativeNetworkRuntime runtime,
        List<NetworkEvent> sink, Func<List<NetworkEvent>, bool> done, int timeoutMs = 5000)
    {
        var watch = Stopwatch.StartNew();
        while (watch.ElapsedMilliseconds < timeoutMs)
        {
            var batch = await runtime.DrainEventsAsync(128, 1 << 20);
            if (batch.Length > 0)
                sink.AddRange(batch);
            if (done(sink))
                return;
            using var wait = new CancellationTokenSource(20);
            try { await runtime.WaitForEventsAsync(wait.Token).AsTask(); }
            catch (OperationCanceledException) { }
        }
        throw new TimeoutException($"Timed out waiting for network events ({sink.Count} observed).");
    }

    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 5000)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            if (watch.ElapsedMilliseconds >= timeoutMs)
                throw new TimeoutException("Timed out waiting for runtime state.");
            await Task.Delay(5);
        }
    }

    private sealed class BlockingResolver : IRouteResolver
    {
        private readonly ManualResetEventSlim _gate = new(false);
        private int _entered;
        public TaskCompletionSource Entered { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async ValueTask<RouteResolution> ResolveAsync(ITopologySnapshot snapshot,
            NodeId source, NodeId destination, RouteOptions options,
            CancellationToken cancellationToken)
        {
            if (Interlocked.Exchange(ref _entered, 1) == 0)
            {
                Entered.TrySetResult();
                await Task.Run(() => _gate.Wait(cancellationToken), cancellationToken)
                    .ConfigureAwait(false);
            }
            return DijkstraRouteResolver.Resolve(snapshot, source, destination,
                options.MaxExplored, cancellationToken);
        }

        public void Release() => _gate.Set();
    }

    private static void Ensure(bool condition, string? message = null)
    {
        if (!condition)
            throw new InvalidOperationException(message ?? "Neutral architecture check failed.");
    }
}
