#if NETDM_SCHEDULER_PROFILE
using System.Diagnostics;
using System.Net;
#endif
using NetDM.Core;
using NetDM.Core.Contracts;
using NetDM.Host.Transport;

var builder = WebApplication.CreateBuilder(args);

// Localhost-only diagnostic/observability surface. The IPC session is the only write path.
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

builder.Services.AddSingleton(_ => new PriorityWorkScheduler(new WorkSchedulerOptions(
    Workers: Math.Clamp(Environment.ProcessorCount / 2, 1, 8),
    QueueCapacity: 256,
    BudgetMillisecondsPer100Ms: 65)));
builder.Services.AddSingleton(provider =>
{
    var configuration = provider.GetRequiredService<IConfiguration>();
    var maxEvents = Math.Clamp(configuration.GetValue("NetDM:Authority:MaxEvents", 32_768), 2, 262_144);
    var maxPending = Math.Clamp(configuration.GetValue("NetDM:Authority:MaxPendingRequests", 8192), 1, 65_536);
    if (maxEvents < maxPending * 2)
        maxEvents = maxPending * 2;
    var options = new NetworkAuthorityOptions(
        CommandQueueCapacity: Math.Clamp(configuration.GetValue("NetDM:Authority:CommandQueueCapacity", 4096), 1, 65_536),
        MaxRouteInFlight: Math.Clamp(configuration.GetValue("NetDM:Authority:MaxRouteInFlight", 256), 1, 4096),
        MaxPendingRequests: maxPending,
        MaxTerminalRequestHistory: Math.Clamp(configuration.GetValue("NetDM:Authority:MaxTerminalRequestHistory", 16_384), 1, 262_144),
        MaxEvents: maxEvents,
        MaxEventBytes: Math.Clamp(configuration.GetValue("NetDM:Authority:MaxEventBytes", 16 * 1024 * 1024), 65_536, int.MaxValue),
        MaxPayloadBytes: Math.Clamp(configuration.GetValue("NetDM:Authority:MaxPayloadBytes",
            IpcV2Contract.MaxPayloadBytes), 1, IpcV2Contract.MaxPayloadBytes),
        TerminalRetentionTicks: Math.Clamp(configuration.GetValue("NetDM:Authority:TerminalRetentionTicks", 1200), 1, 10_000_000));
    return new AuthoritativeNetworkRuntime(options,
        provider.GetRequiredService<PriorityWorkScheduler>());
});
builder.Services.AddSingleton<NetworkAuthorityHostedService>();
builder.Services.AddHostedService(provider =>
    provider.GetRequiredService<NetworkAuthorityHostedService>());
builder.Services.AddSingleton<HostV2IdAllocator>();
builder.Services.AddSingleton<PipeHostedService>();
builder.Services.AddHostedService(provider =>
    provider.GetRequiredService<PipeHostedService>());

var app = builder.Build();
if (readinessPort.HasValue || deployment)
{
    app.Use(async (context, next) =>
    {
        var path = context.Request.Path;
        if (context.Connection.LocalPort == readinessPort &&
            (!HttpMethods.IsGet(context.Request.Method) ||
             (path != "/api/readiness/ipc" && path != "/api/readiness/network")))
        {
            context.Response.StatusCode = 404;
            return;
        }
        await next(context);
    });
}

app.MapGet("/api/health", (AuthoritativeNetworkRuntime authority) => Results.Ok(new
{
    status = "ok",
    protocol = IpcV2Contract.ProtocolMajor,
    protocolMinor = IpcV2Contract.ProtocolMinor,
    hostEpoch = authority.HostEpoch.ToString(),
    processId = Environment.ProcessId
}));

app.MapGet("/api/network/authority", (AuthoritativeNetworkRuntime authority) =>
    Results.Ok(authority.CaptureMetrics()));

app.MapGet("/api/metrics", (AuthoritativeNetworkRuntime authority,
    PriorityWorkScheduler scheduler) => Results.Ok(new
{
    at = DateTimeOffset.UtcNow,
    authority = authority.CaptureMetrics(),
    scheduler = scheduler.Capture(),
    workingSetBytes = Environment.WorkingSet
}));

app.MapGet("/api/scheduler", (PriorityWorkScheduler scheduler) =>
    Results.Ok(scheduler.Capture()));

#if NETDM_SCHEDULER_PROFILE
if (builder.Configuration.GetValue("NetDM:SchedulerProfile", false))
{
    var loadStarted = 0;
    app.MapPost("/api/diagnostics/scheduler/background",
        (HttpContext context, PriorityWorkScheduler scheduler) =>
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

app.MapGet("/api/readiness/ipc", (PipeHostedService ipc) =>
{
    var ready = ipc.IpcReady;
    return Results.Json(new
    {
        ready,
        activeSessions = ipc.NetworkStatus().ActiveSessions
    }, statusCode: ready ? 200 : 503);
});
app.MapGet("/api/readiness/network", (PipeHostedService ipc) => Readiness(ipc));

app.Run();

static IResult Readiness(PipeHostedService ipc)
{
    var network = ipc.NetworkStatus();
    return Results.Json(new
    {
        network.Ready,
        networkReady = network.Ready,
        network.IpcReady,
        network.WorkersReady,
        network.HeartbeatFresh,
        network.Phase,
        network.ActiveSessions,
        network.LastActivityAgeMilliseconds
    }, statusCode: network.Ready ? 200 : 503);
}
