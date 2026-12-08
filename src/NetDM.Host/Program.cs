#if NETDM_SCHEDULER_PROFILE
using System.Diagnostics;
using System.Net;
#endif
using NetDM.Core;
using NetDM.Host.Transport;
using NetDM.Services;
using NetRun.Content;
using NetRun.Core;
using NetRun.Observability;
using NetRun.Runtime;

var builder = WebApplication.CreateBuilder(args);

// Deliberately localhost-only; this development observability endpoint has no authentication.
var httpPort = builder.Configuration.GetValue("NetDM:HttpPort", 5087);
var readinessPort = builder.Configuration.GetValue<int?>("NetDM:ReadinessPort");
if (readinessPort is { } port)
{
    if (port is < 1 or > 65535 || port == httpPort)
        throw new ArgumentException("ReadinessPort must be distinct from HttpPort.");
    builder.WebHost.ConfigureKestrel(options =>
    {
        options.Listen(System.Net.IPAddress.Loopback, httpPort);
        options.ListenAnyIP(port);
    });
}
else
{
    builder.WebHost.UseUrls($"http://127.0.0.1:{httpPort}");
}
var deployment = builder.Configuration.GetValue("NetDM:Deployment", false);
#if NETDM_SCHEDULER_PROFILE
if (deployment || readinessPort.HasValue)
    throw new InvalidOperationException("The scheduler-profile build requires a local test launch.");
#endif
// Gameplay content is composed once: every content service is an instance with its own state. The
// composition root owns the configuration knobs and the telemetry sink, not the content itself.
var programWrites = new StageTimer();
// Preserve the existing location of Shell checkpoints on installations that used the shared state directory.
var shellStateDirectory = Path.GetFullPath(builder.Configuration["NetDM:ShellStateDirectory"] ??
    builder.Configuration.GetValue("NetDM:ResearchDirectory", "research")!);
var content = new GameplayContent(programWrites.Record);
content.ShellPrograms.StateBudget = Math.Clamp(
    builder.Configuration.GetValue("NetDM:ProgramStateBytes", ShellPrograms.MaxStateBytes), 256, 65_536);
builder.Services.AddSingleton(content);
builder.Services.AddSingleton<NetworkRuntime>();
builder.Services.AddSingleton(_ => new PriorityWorkScheduler(new WorkSchedulerOptions(
    Workers: Math.Clamp(Environment.ProcessorCount / 2, 1, 8),
    QueueCapacity: 256,
    BudgetMillisecondsPer100Ms: 65)));
// Modules are registered once at composition root, not in a central IPC switch.
builder.Services.AddSingleton<IHostIpcModule, NetworkLifeIpcModule>();
builder.Services.AddSingleton<IHostIpcModule, NetRunIpcModule>();
builder.Services.AddSingleton<HostIpcModuleRouter>();
// Each extension registers the commands it answers after routing to its provider.
builder.Services.AddSingleton<IHostServiceExtension>(provider => provider.GetRequiredService<GameplayContent>().Diagnostics);
builder.Services.AddSingleton<IHostServiceExtension>(provider => provider.GetRequiredService<GameplayContent>().Query);
builder.Services.AddSingleton<IHostServiceExtension>(provider => provider.GetRequiredService<GameplayContent>().Shell);
builder.Services.AddSingleton<IServiceContractModule, EquipmentStatusContracts>();
builder.Services.AddSingleton<IServiceContractModule, StationDeviceContracts>();
builder.Services.AddSingleton<GameNetworkService>();
builder.Services.AddHostedService(provider => provider.GetRequiredService<GameNetworkService>());
// NETRUN owns the digital state of the round and ticks on the same quantum clock as the transport.
// The domain runtime and the program scheduler share one clock but stay separate: the runtime has no
// knowledge of programs, and the service advances the scheduler after each domain tick.
builder.Services.AddSingleton<ISimulationClock>(provider =>
    new QuantumClock(provider.GetRequiredService<GameNetworkService>()));
builder.Services.AddSingleton<NetRunProjector>();
builder.Services.AddSingleton<NetRunHostService>();
builder.Services.AddHostedService(provider => provider.GetRequiredService<NetRunHostService>());
builder.Services.AddSingleton(provider => new HostServiceWorker(provider.GetRequiredService<GameNetworkService>(),
    content, programWrites, shellStateDirectory, provider.GetServices<IHostServiceExtension>(),
    provider.GetRequiredService<ILogger<HostServiceWorker>>()));
builder.Services.AddHostedService(provider => provider.GetRequiredService<HostServiceWorker>());
builder.Services.AddSingleton<PipeHostedService>();
builder.Services.AddHostedService(provider => provider.GetRequiredService<PipeHostedService>());

var app = builder.Build();
if (readinessPort.HasValue || deployment)
{
    app.Use(async (context, next) =>
    {
        var path = context.Request.Path;
        if (context.Connection.LocalPort == readinessPort &&
            (!HttpMethods.IsGet(context.Request.Method) ||
             (path != "/api/readiness/ipc" && path != "/api/readiness/game" && path != "/api/readiness/network")))
        {
            context.Response.StatusCode = 404;
            return;
        }
        await next(context);
    });
}

app.MapGet("/api/metrics", (NetworkRuntime runtime, PriorityWorkScheduler scheduler) =>
{
    var snapshot = runtime.Topology.Snapshot;
    return Results.Ok(new
    {
        at = DateTimeOffset.UtcNow,
        version = snapshot.Version,
        connectivityVersion = snapshot.ConnectivityVersion,
        nodeCount = snapshot.Nodes.Count,
        edgeCount = snapshot.Nodes.Values.Sum(n => n.Links.Count) / 2,
        runtime = runtime.Metrics.Capture(runtime.Cache.Count),
        scheduler = scheduler.Capture(),
        workingSetBytes = Environment.WorkingSet
    });
});


// The map API returns only graph cells intersecting the requested viewport.
// This keeps serialized payloads bounded even when the simulation is much larger.
app.MapGet("/api/map", (NetworkRuntime runtime,
    int? minX, int? minY, int? maxX, int? maxY, int? z, int? limit) =>
{
    var snapshot = runtime.Topology.Snapshot;
    var maxNodes = Math.Clamp(limit ?? 20_000, 1, 50_000);
    var left = minX ?? -100;
    var top = minY ?? -100;
    var right = maxX ?? 1000;
    var bottom = maxY ?? 1000;
    if (left > right || top > bottom)
        return Results.BadRequest(new { error = "Invalid viewport bounds." });

    var nodes = TopologyStore.QueryViewport(snapshot,
        left, top, right, bottom, z ?? 0, maxNodes);
    var ids = nodes.Select(node => node.Id).ToHashSet();
    var edges = nodes.SelectMany(node => node.Links.Values
        .Where(edge => node.Id.Value < edge.To.Value && ids.Contains(edge.To))
        .Select(edge => new { a = node.Id.ToString(), b = edge.To.ToString(), cost = edge.Cost }))
        .Take(maxNodes * 8)
        .ToArray();

    // The synthetic map belongs to the benchmark host (ADR-0008); this endpoint serves the game.
    object? mediumCells = null;
    return Results.Ok(new
    {
        version = snapshot.Version,
        mediumVersion = (long?)null,
        domainCells = mediumCells,
        totalNodes = snapshot.Nodes.Count,
        displayedNodes = nodes.Count,
        truncated = nodes.Count >= maxNodes,
        nodes = nodes.Select(node => new
        {
            id = node.Id.ToString(),
            x = node.Position!.Value.X,
            y = node.Position!.Value.Y,
            z = node.Position!.Value.Z,
            links = node.Links.Count,
            traffic = runtime.Traffic(node.Id)
        }).ToArray(),
        edges
    });
});

// BYOND gameplay positions and radio cells are never mixed with benchmarks.
app.MapGet("/api/game/summary", (GameNetworkService game) =>
    Results.Ok(game.TopologySummary()));

// Transport, tick runner and service counters of the live game runtime, for diagnostics.
app.MapGet("/api/game/status", (GameNetworkService game) => Results.Ok(game.Status()));
app.MapGet("/api/game/netrun-metrics", (NetRunHostService netrun) => Results.Ok(netrun.Metrics()));

app.MapGet("/api/host-services/status", (HostServiceWorker hostServices) =>
{
    var (background, commands, answered, lateAnswers) = hostServices.Status();
    return Results.Ok(new { background, commands, answered, lateAnswers });
});
// P10 load runs: background stage timings and program counters start over (loopback only, like the rest).
app.MapPost("/api/host-services/background/reset", (HostServiceWorker hostServices) =>
{
    hostServices.ResetBackgroundTimers();
    return Results.Accepted();
});

// outer=true also lists edges to nodes outside the viewport, such as an APC link to another level.
app.MapGet("/api/game/map", (GameNetworkService game,
    int? minX, int? minY, int? maxX, int? maxY, int? z, int? limit, bool? outer) =>
{
    var (streamId, snapshot) = game.CaptureTopology();
    var physical = snapshot.Physical;
    var left = minX ?? -100;
    var top = minY ?? -100;
    var right = maxX ?? 1000;
    var bottom = maxY ?? 1000;
    if (left > right || top > bottom)
        return Results.BadRequest(new { error = "Invalid viewport bounds." });
    var maxNodes = Math.Clamp(limit ?? 20_000, 1, 50_000);
    var layer = z ?? 1;
    var nodes = TopologyStore.QueryViewport(physical,
        left, top, right, bottom, layer, maxNodes);
    var ids = nodes.Select(node => node.Id).ToHashSet();
    var edges = nodes.SelectMany(node => node.Links.Values
        .Where(edge => outer == true ? node.Id.Value < edge.To.Value || !ids.Contains(edge.To) : node.Id.Value < edge.To.Value && ids.Contains(edge.To))
        .Select(edge => new { a = node.Id.ToString(), b = edge.To.ToString(), cost = edge.Cost }))
        .Take(maxNodes * 8).ToArray();
    return Results.Ok(new
    {
        source = "game",
        streamId,
        version = snapshot.Version,
        connectivityVersion = physical.ConnectivityVersion,
        domainCells = game.ViewCells(left, top, right, bottom, layer, snapshot),
        totalNodes = physical.Nodes.Count,
        displayedNodes = nodes.Count,
        truncated = nodes.Count >= maxNodes,
        nodes = nodes.Select(node =>
        {
            var hasRadio = snapshot.Devices.TryGetValue(node.Id, out var profile);
            return new
            {
                id = node.Id.ToString(),
                x = node.Position!.Value.X,
                y = node.Position!.Value.Y,
                z = node.Position!.Value.Z,
                links = node.Links.Count,
                traffic = 0,
                radioEnabled = hasRadio,
                radioRange = hasRadio ? profile.Range : 0,
                radioChannel = hasRadio ? profile.Channel : 0
            };
        }).ToArray(),
        edges
    });
});

app.MapGet("/api/scheduler", (PriorityWorkScheduler scheduler) =>
    Results.Ok(scheduler.Capture()));

#if NETDM_SCHEDULER_PROFILE
if (builder.Configuration.GetValue("NetDM:SchedulerProfile", false))
{
    // NET-027 uses one bounded background burst on the same scheduler as the live fixture.
    var loadStarted = 0;
    app.MapPost("/api/diagnostics/scheduler/background", (HttpContext context, PriorityWorkScheduler scheduler) =>
    {
        if (context.Connection.RemoteIpAddress is not { } peer || !IPAddress.IsLoopback(peer))
            return Results.NotFound();
        if (Interlocked.Exchange(ref loadStarted, 1) != 0)
            return Results.Conflict();

        const int jobs = 128;
        const int workMs = 2;
        var accepted = 0;
        for (var i = 0; i < jobs; i++)
        {
            if (!scheduler.TrySchedule(static token =>
                {
                    var started = Stopwatch.GetTimestamp();
                    while (Stopwatch.GetElapsedTime(started).TotalMilliseconds < workMs)
                    {
                        token.ThrowIfCancellationRequested();
                        Thread.SpinWait(128);
                    }
                    return 0;
                }, WorkPriority.Background, CancellationToken.None, out _))
                break;
            accepted++;
        }
        return Results.Ok(new { accepted, jobs, workMs, scheduler = scheduler.Capture() });
    });
}
#endif

// Report PID only over the localhost development observability endpoint.
app.MapGet("/api/health", () => Results.Ok(new
{
    status = "ok", protocol = 1, processId = Environment.ProcessId
}));

app.MapGet("/api/readiness/ipc", (PipeHostedService ipc) =>
{
    var ready = ipc.IpcReady;
    return Results.Json(new { ready }, statusCode: ready ? 200 : 503);
});
// Both readiness routes describe transport admission for the bound game world.
app.MapGet("/api/readiness/game", (PipeHostedService ipc) => Readiness(ipc));
app.MapGet("/api/readiness/network", (PipeHostedService ipc) => Readiness(ipc));

app.Run();

static IResult Readiness(PipeHostedService ipc)
{
    var network = ipc.NetworkStatus();
    return Results.Json(new
    {
        network.Ready, networkReady = network.Ready, network.IpcReady, network.WorkersReady, network.HeartbeatFresh,
        network.Phase, network.StreamId, network.LastFactSequence
    }, statusCode: network.Ready ? 200 : 503);
}
