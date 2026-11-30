#:project ../src/NetDM.Host/NetDM.Host.csproj
#:property PublishAot=false

// NET-019 / D-039 independent station-scale probe.
//
// The sibling measure-delivery-wakeup.cs uses a two-node link. This probe keeps the delivery
// target the same (one interactive packet while every worker waits for the background budget)
// against many cold background routes on a station-sized line. The interactive pair is adjacent
// so its receipt measures one hop after the scheduler admits the route.
//
// It is deliberately self-contained: the production Host, GameNetworkService and scheduler are
// used as-is; nothing is instrumented or replaced with a test double.

using System.Diagnostics;
using System.Text.Json;
using NetDM.Core;
using NetDM.Host.Transport;

const int sampleTarget = 12;
const int workers = 2;
const int totalBudgetMs = 65;
const int deliveryBudgetMs = 25;
const int nodeCount = 702;
const int deliverySource = nodeCount - 1;
const int deliveryDestination = nodeCount;
const int firstBackgroundTarget = 9;
const int backgroundTargetCount = deliverySource - firstBackgroundTarget;
const int backgroundOffers = 4096;
const int minimumWindowMarginMs = 5;
var requireWake = args is ["--expect-wake"];
if (args.Length != 0 && !requireWake)
{
    Console.Error.WriteLine("Usage: dotnet run --file tests/measure-station-budget.cs -c Release -- [--expect-wake]");
    return 2;
}

var topology = BuildTopology();
var timeout = TimeSpan.FromSeconds(3);
var windowMs = WorkBudgetWindow.WindowMicroseconds / 1_000;
var completed = 0;
var missedWindow = 0;

Write(new
{
    profile = "station-scale",
    workers, totalBudgetMs, deliveryBudgetMs, windowMs,
    nodes = nodeCount, links = topology.Length - nodeCount,
    deliverySource, deliveryDestination, backgroundOffers,
    hostSha256 = Sha256(typeof(GameNetworkService)),
    coreSha256 = Sha256(typeof(PriorityWorkScheduler)),
});

// A control on an idle scheduler: the same route without the background flood.
await using (var scheduler = NewScheduler())
await using (var game = await StartGameAsync(scheduler))
{
    var offered = Stopwatch.GetTimestamp();
    var control = await DeliverAsync(game, "idle-control", offered);
    Write(new { profile = "idle", control.routeAndSubmitMs, control.receiptMs,
        control.receipt.SuccessfulHops, firstHopTicks = control.receipt.CompletedTick - control.receipt.CreatedTick });
}

for (var attempt = 1; attempt <= sampleTarget * 3 && completed < sampleTarget; attempt++)
{
    await using var scheduler = NewScheduler();
    await using var game = await StartGameAsync(scheduler);

    // The first background job opens the window. The offer is a conservative lower bound.
    var windowLowerBound = Stopwatch.GetTimestamp();
    var background = new List<Task<PacketSubmissionResult>>(backgroundOffers);
    for (var i = 0; i < backgroundOffers; i++)
    {
        // Route pairs are unique, with separate origin and target ranges.
        var source = (ulong)(1 + i / backgroundTargetCount);
        var target = (ulong)(firstBackgroundTarget + i % backgroundTargetCount);
        background.Add(game.SendAsync($"station-bg-{attempt}-{i}", source, target,
            32, PacketTrafficClass.Background, null, CancellationToken.None));
    }

    var floodOfferedMs = Stopwatch.GetElapsedTime(windowLowerBound).TotalMilliseconds;
    const int offerMarginMs = 30;
    var latestOffer = TimeSpan.FromMilliseconds(windowMs - offerMarginMs);
    var before = scheduler.Capture();
    var timeToOffer = latestOffer - Stopwatch.GetElapsedTime(windowLowerBound);
    // With only background queued in the first window, no worker can have waited twice yet.
    var budgetWaitObserved = timeToOffer > TimeSpan.Zero && SpinWait.SpinUntil(() =>
    {
        before = scheduler.Capture();
        return before is { Running: 0, BudgetWaitsBackground: workers, BackgroundQueued: >= workers };
    }, timeToOffer);
    var interactiveOffered = Stopwatch.GetTimestamp();
    var offeredAtWindowMs = Stopwatch.GetElapsedTime(windowLowerBound, interactiveOffered).TotalMilliseconds;
    if (!budgetWaitObserved || offeredAtWindowMs >= latestOffer.TotalMilliseconds)
    {
        Write(new { attempt, skipped = "background lane was not parked before the delivery offer",
            floodOfferedMs, offeredAtWindowMs, before });
        await Task.WhenAll(background).WaitAsync(timeout);
        continue;
    }

    // Once offered under these conditions, rejection, a missing receipt or a broken balance fails the run.
    var delivery = await DeliverAsync(game, $"station-interactive-{attempt}", interactiveOffered);
    var submittedAtWindowMs = Stopwatch.GetElapsedTime(windowLowerBound, delivery.submittedAt).TotalMilliseconds;
    var usedReserve = submittedAtWindowMs < windowMs - minimumWindowMarginMs;
    var submissions = await Task.WhenAll(background).WaitAsync(timeout);
    var backgroundAccepted = submissions.Count(result => result.Accepted);
    var backgroundRejected = submissions.Length - backgroundAccepted;
    var settled = scheduler.Capture();
    if (!SpinWait.SpinUntil(() =>
    {
        settled = scheduler.Capture();
        return settled is { Queued: 0, Running: 0, Rejected: 0, Cancelled: 0, Failed: 0 } &&
            settled.Accepted == backgroundAccepted + 1 && settled.Completed == settled.Accepted;
    }, timeout))
        throw new InvalidOperationException($"Attempt {attempt}: scheduler accounting did not settle: {settled}.");

    completed++;
    if (!usedReserve) missedWindow++;
    Write(new
    {
        attempt, floodOfferedMs, offeredAtWindowMs, submittedAtWindowMs, delivery.routeAndSubmitMs, delivery.receiptMs,
        usedReserve, receipt = delivery.receipt.SuccessfulHops,
        firstHopTicks = delivery.receipt.CompletedTick - delivery.receipt.CreatedTick,
        backgroundAccepted, backgroundRejected,
        before.BudgetWaitsBackground, before.BudgetWaitsDelivery, before.BackgroundQueued,
        after = new
        {
            settled.Workers, settled.Running, settled.Queued, settled.Accepted, settled.Completed,
            settled.Cancelled, settled.Failed, settled.BudgetWaitsBackground, settled.BudgetWaitsDelivery,
        },
    });
}

Write(new { profile = "station-scale-summary", offered = completed, delivered = completed,
    missedWindow, requireWake, passed = completed >= sampleTarget && (!requireWake || missedWindow == 0) });
return completed < sampleTarget || (requireWake && missedWindow > 0) ? 1 : 0;

PriorityWorkScheduler NewScheduler() => new(new WorkSchedulerOptions(
    Workers: workers, QueueCapacity: 8192, BudgetMillisecondsPer100Ms: totalBudgetMs,
    DeliveryBudgetMillisecondsPer100Ms: deliveryBudgetMs));

async Task<GameNetworkService> StartGameAsync(PriorityWorkScheduler scheduler)
{
    var game = new GameNetworkService(scheduler);
    var applied = game.ApplyTopology(topology).Applied;
    if (applied != topology.Length)
        throw new InvalidOperationException($"The station topology applied {applied} of {topology.Length} facts.");
    await game.StartAsync(CancellationToken.None);
    return game;
}

async Task<(long submittedAt, double routeAndSubmitMs, double receiptMs, PacketDeliveryReceipt receipt)>
    DeliverAsync(GameNetworkService game, string requestId, long offered)
{
    using var deadline = new CancellationTokenSource(timeout);
    var result = await game.SendAsync(requestId, (ulong)deliverySource, (ulong)deliveryDestination, 32,
        PacketTrafficClass.Interactive, null, deadline.Token);
    if (!result.Accepted)
        throw new InvalidOperationException($"Packet {requestId} rejected: {result.Rejection}.");
    var submitted = Stopwatch.GetTimestamp();
    PacketDeliveryReceipt? receipt = null;
    while (receipt is null && !deadline.IsCancellationRequested)
    {
        receipt = game.RecentPackets(4096).FirstOrDefault(r => r.PacketId == result.PacketId);
        if (receipt is null)
            await Task.Delay(1);
    }
    if (receipt is not { Status: PacketCompletionStatus.Delivered, SuccessfulHops: 1 } ||
        receipt.RequestId != requestId)
        throw new InvalidOperationException($"Packet {requestId} did not report a successful one-hop delivery: {receipt}.");
    return (submitted, Stopwatch.GetElapsedTime(offered, submitted).TotalMilliseconds,
        Stopwatch.GetElapsedTime(offered).TotalMilliseconds, receipt);
}

TopologyChange[] BuildTopology()
{
    var changes = new List<TopologyChange>(2 * nodeCount - 1);
    // Nodes have no coordinates, so the route search uses a zero heuristic.
    for (ulong id = 1; id <= nodeCount; id++)
        changes.Add(new TopologyChange(TopologyOperation.AddNode, new NodeId(id)));
    for (ulong id = 1; id < nodeCount; id++)
        changes.Add(new TopologyChange(TopologyOperation.Connect, new NodeId(id), new NodeId(id + 1)));
    return changes.ToArray();
}

static string Sha256(Type owner) => Convert.ToHexString(
    System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(owner.Assembly.Location)));

static void Write<T>(T entry) => Console.WriteLine(JsonSerializer.Serialize(entry));
