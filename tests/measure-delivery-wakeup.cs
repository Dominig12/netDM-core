#:project ../src/NetDM.Host/NetDM.Host.csproj
#:property PublishAot=false

using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using NetDM.Core;
using NetDM.Host.Transport;

const int sampleCount = 12;
const int workers = 2;
const int totalBudgetMs = 65;
const int deliveryBudgetMs = 25;
const int minimumWindowMarginMs = 5;
var requireSameWindow = args is ["--expect-within-window"];
var checkWaits = args is ["--check-waits"];
if (args.Length != 0 && !requireSameWindow && !checkWaits)
{
    Console.Error.WriteLine("Usage: dotnet run --file tests/measure-delivery-wakeup.cs -c Release -- [--expect-within-window|--check-waits]");
    return 2;
}

var source = new NodeId(1);
var destination = new NodeId(2);
var topology = new[]
{
    new TopologyChange(TopologyOperation.AddNode, source),
    new TopologyChange(TopologyOperation.AddNode, destination),
    new TopologyChange(TopologyOperation.Connect, source, destination),
};
var timeout = TimeSpan.FromSeconds(2);
var windowMs = WorkBudgetWindow.WindowMicroseconds / 1_000;
if (checkWaits)
{
    await CheckWaitsAsync();
    Write(new { profile = "budget-waits", passed = true });
    return 0;
}

var completed = 0;
var missedWindow = 0;

Write(new
{
    workers, totalBudgetMs, deliveryBudgetMs, windowMs,
    nodes = 2, links = 1, trafficClass = "interactive",
    hostSha256 = Sha256(typeof(GameNetworkService)),
    coreSha256 = Sha256(typeof(PriorityWorkScheduler)),
});

// Warm the same transport path and record a control with idle, unthrottled workers.
await using (var scheduler = NewScheduler())
await using (var game = await StartGameAsync(scheduler))
{
    var offered = Stopwatch.GetTimestamp();
    var result = await DeliverAsync(game, "idle-control", offered);
    Write(new { profile = "idle", result.routeAndSubmitMs, result.receiptMs, result.receipt.SuccessfulHops });
}

for (var attempt = 1; attempt <= sampleCount * 2 && completed < sampleCount; attempt++)
{
    await using var scheduler = NewScheduler();
    await using var game = await StartGameAsync(scheduler);
    // The first admission opens a fresh window. Spend the background share with one
    // job so the soft budget cannot be overspent by two concurrent background jobs.
    var windowLowerBound = Stopwatch.GetTimestamp();
    var seed = Schedule(scheduler, () =>
    {
        var start = Stopwatch.GetTimestamp();
        Thread.Sleep(44);
        return start;
    });
    var seedStartedAt = await seed.WaitAsync(timeout);
    if (!SpinWait.SpinUntil(() => scheduler.Capture() is { Completed: 1, WorkP95Us: > 0 }, timeout))
        throw new TimeoutException("The scheduler did not charge the seed job.");

    var spentMs = scheduler.Capture().WorkP95Us / 1_000;
    var seedQueueMs = Stopwatch.GetElapsedTime(windowLowerBound, seedStartedAt).TotalMilliseconds;
    if (spentMs < totalBudgetMs - deliveryBudgetMs || spentMs >= totalBudgetMs ||
        Stopwatch.GetElapsedTime(windowLowerBound).TotalMilliseconds > windowMs - 30)
    {
        Write(new { attempt, skipped = "seed outside the measurement budget", spentMs, seedQueueMs });
        continue;
    }

    var background = Enumerable.Range(0, workers)
        .Select(_ => Schedule(scheduler, Stopwatch.GetTimestamp)).ToArray();
    var budgetWaitObserved = SpinWait.SpinUntil(() => scheduler.Capture().BudgetWaitsBackground >= workers,
        TimeSpan.FromMilliseconds(20));
    var before = scheduler.Capture();
    var offeredAt = Stopwatch.GetTimestamp();
    var offeredAtWindowMs = Stopwatch.GetElapsedTime(windowLowerBound, offeredAt).TotalMilliseconds;
    if (!budgetWaitObserved || before.Running != 0 || before.BackgroundQueued != workers ||
        offeredAtWindowMs > windowMs - 25)
    {
        Write(new { attempt, skipped = "could not offer with all workers in budget wait", spentMs, seedQueueMs, before });
        continue;
    }

    var delivery = await DeliverAsync(game, $"budget-wait-{attempt}", offeredAt);
    var firstBackgroundMs = (await Task.WhenAll(background).WaitAsync(timeout))
        .Min(start => Stopwatch.GetElapsedTime(windowLowerBound, start).TotalMilliseconds);
    AssertSettled(scheduler, workers + 2);

    var submittedAtWindowMs = offeredAtWindowMs + delivery.routeAndSubmitMs;
    // Enqueue precedes budget admission. A submission before this conservative deadline
    // cannot belong to the next budget window, even if the first worker started late.
    var usedReserve = submittedAtWindowMs < windowMs - minimumWindowMarginMs &&
                      submittedAtWindowMs < firstBackgroundMs;
    completed++;
    if (!usedReserve)
        missedWindow++;
    Write(new
    {
        attempt, spentMs, seedQueueMs, before.BudgetWaitsBackground, before.BackgroundQueued,
        offeredAtWindowMs, submittedAtWindowMs, firstBackgroundMs, usedReserve,
        delivery.routeAndSubmitMs, delivery.receiptMs, delivery.receipt.SuccessfulHops,
        deliveredInSubmitTick = delivery.receipt.CreatedTick == delivery.receipt.CompletedTick,
    });
}

Write(new { offered = completed, admitted = completed, delivered = completed, missedWindow });
return completed < sampleCount || (requireSameWindow && missedWindow > 0) ? 1 : 0;

PriorityWorkScheduler NewScheduler() => new(new WorkSchedulerOptions(
    Workers: workers, QueueCapacity: 16, BudgetMillisecondsPer100Ms: totalBudgetMs,
    DeliveryBudgetMillisecondsPer100Ms: deliveryBudgetMs));

async Task<GameNetworkService> StartGameAsync(PriorityWorkScheduler scheduler)
{
    var game = new GameNetworkService(scheduler);
    if (game.ApplyTopology(topology).Applied != topology.Length)
        throw new InvalidOperationException("The cable route was not published.");
    await game.StartAsync(CancellationToken.None);
    return game;
}

Task<T> Schedule<T>(PriorityWorkScheduler scheduler, Func<T> work,
    WorkPriority priority = WorkPriority.Background, CancellationToken cancellation = default)
{
    if (!scheduler.TrySchedule(_ => work(), priority, cancellation, out var task))
        throw new InvalidOperationException($"The {priority} job was not admitted.");
    return task!;
}

void AssertSettled(PriorityWorkScheduler scheduler, int accepted, int cancelled = 0)
{
    if (!SpinWait.SpinUntil(() =>
        {
            var counters = scheduler.Capture();
            return counters is { Queued: 0, Running: 0, Rejected: 0, Failed: 0 } &&
                counters.Accepted == accepted && counters.Cancelled == cancelled &&
                counters.Completed == accepted - cancelled;
        }, timeout))
        throw new InvalidOperationException("The schedule did not settle with one terminal state per admission.");
}

async Task<(long BeforeSeed, long SeedStart, long SeedEnd, Task<long>[] Backlog)> ParkWorkersAsync(
    PriorityWorkScheduler scheduler, bool exhaustTotal, CancellationToken cancellation = default)
{
    var beforeSeed = Stopwatch.GetTimestamp();
    var seed = await Schedule(scheduler, () =>
    {
        var started = Stopwatch.GetTimestamp();
        // The long job charges a fresh window and exhausts all of it.
        Thread.Sleep(exhaustTotal ? 125 : 44);
        return (Start: started, End: Stopwatch.GetTimestamp());
    }).WaitAsync(timeout);
    if (!SpinWait.SpinUntil(() => scheduler.Capture() is { Completed: 1, WorkP95Us: > 0 }, timeout))
        throw new TimeoutException("The scheduler did not charge the seed job.");

    var spentMs = scheduler.Capture().WorkP95Us / 1_000;
    if (exhaustTotal ? spentMs < totalBudgetMs : spentMs is < totalBudgetMs - deliveryBudgetMs or >= totalBudgetMs)
        throw new InvalidOperationException($"Seed job used {spentMs} ms outside the expected budget range.");

    var backlog = new[]
    {
        Schedule(scheduler, Stopwatch.GetTimestamp, cancellation: cancellation),
        Schedule(scheduler, Stopwatch.GetTimestamp),
    };
    if (!SpinWait.SpinUntil(() => scheduler.Capture().BudgetWaitsBackground >= workers, 20) ||
        scheduler.Capture() is not { Running: 0, BackgroundQueued: workers })
        throw new InvalidOperationException("Both workers must wait with their jobs still queued.");
    return (beforeSeed, seed.Start, seed.End, backlog);
}

async Task CheckWaitsAsync()
{
    // Offer delivery on each side of the same window's boundary. Bound the true
    // start between enqueue and the first action so both sides are distinguishable.
    foreach (var beforeBoundary in new[] { true, false })
    {
        var samples = 0;
        for (var attempt = 1; attempt <= 8 && samples < 4; attempt++)
        {
            await using var scheduler = NewScheduler();
            var parked = await ParkWorkersAsync(scheduler, exhaustTotal: false);
            var reference = beforeBoundary ? parked.BeforeSeed : parked.SeedStart;
            var target = windowMs + (beforeBoundary ? -4 : 2);
            while (Stopwatch.GetElapsedTime(reference).TotalMilliseconds < target)
                Thread.SpinWait(64);
            var offeredMs = Stopwatch.GetElapsedTime(reference).TotalMilliseconds;
            var delivery = Schedule(scheduler, Stopwatch.GetTimestamp, WorkPriority.Critical);
            var enqueuedMs = Stopwatch.GetElapsedTime(reference).TotalMilliseconds;
            await Task.WhenAll(parked.Backlog.Append(delivery)).WaitAsync(timeout);
            AssertSettled(scheduler, workers + 2);
            var inRange = beforeBoundary ? enqueuedMs < windowMs : enqueuedMs <= windowMs + 10;
            if (inRange)
                samples++;
            Write(new { profile = "window-boundary", beforeBoundary, offeredMs, enqueuedMs, inRange, attempt });
        }
        if (samples < 4)
            throw new InvalidOperationException($"Only {samples} offers near the window boundary (beforeBoundary={beforeBoundary}).");
    }

    using var cancellation = new CancellationTokenSource();
    await using (var scheduler = NewScheduler())
    {
        var parked = await ParkWorkersAsync(scheduler, exhaustTotal: true, cancellation: cancellation.Token);
        cancellation.Cancel();
        var delivery = Schedule(scheduler, Stopwatch.GetTimestamp, WorkPriority.Interactive);
        var started = await delivery.WaitAsync(timeout);
        var startedMs = Stopwatch.GetElapsedTime(parked.SeedEnd, started).TotalMilliseconds;
        if (startedMs < windowMs - minimumWindowMarginMs)
            throw new InvalidOperationException("Delivery exceeded the shared budget before rollover.");
        await parked.Backlog[1].WaitAsync(timeout);
        try { await parked.Backlog[0].WaitAsync(timeout); }
        catch (OperationCanceledException) when (parked.Backlog[0].IsCanceled) { }
        AssertSettled(scheduler, workers + 2, cancelled: 1);
        Write(new { profile = "total-exhausted", startedMs, cancelled = 1 });
    }

    await using (var scheduler = NewScheduler())
    {
        _ = await ParkWorkersAsync(scheduler, exhaustTotal: false);
        await scheduler.DisposeAsync().AsTask().WaitAsync(timeout);
        AssertSettled(scheduler, workers + 1, cancelled: workers);
        Write(new { profile = "shutdown", cancelled = workers });
    }
}

async Task<(double routeAndSubmitMs, double receiptMs, PacketDeliveryReceipt receipt)> DeliverAsync(
    GameNetworkService game, string requestId, long offeredAt)
{
    using var deadline = new CancellationTokenSource(timeout);
    var submission = await game.SendAsync(requestId, source.Value, destination.Value, 32,
        PacketTrafficClass.Interactive, null, deadline.Token);
    var submittedAt = Stopwatch.GetTimestamp();
    if (!submission.Accepted)
        throw new InvalidOperationException($"Packet rejected: {submission.Rejection}");

    while (true)
    {
        var receipt = game.RecentPackets(1).SingleOrDefault();
        if (receipt is not null)
        {
            if (receipt.PacketId != submission.PacketId || receipt.RequestId != requestId ||
                receipt.Status != PacketCompletionStatus.Delivered || receipt.SuccessfulHops != 1)
                throw new InvalidOperationException($"Unexpected receipt: {receipt}");
            return (Stopwatch.GetElapsedTime(offeredAt, submittedAt).TotalMilliseconds,
                Stopwatch.GetElapsedTime(offeredAt).TotalMilliseconds, receipt);
        }
        await Task.Delay(1, deadline.Token);
    }
}

static string Sha256(Type owner) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(owner.Assembly.Location)));

static void Write<T>(T entry) => Console.WriteLine(JsonSerializer.Serialize(entry));
