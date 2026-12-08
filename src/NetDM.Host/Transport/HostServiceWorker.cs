using System.Diagnostics;
using System.Text.Json;
using NetDM.Services;
using NetRun.Content;
using NetRun.Observability;

namespace NetDM.Host.Transport;

/// <summary>Answers routed Host service commands and ticks the content that backs them.</summary>
public sealed class HostServiceWorker(GameNetworkService game, GameplayContent content, StageTimer programWrites,
    string programDirectory, IEnumerable<IHostServiceExtension> hostServices, ILogger<HostServiceWorker> log)
    : BackgroundService
{
    private readonly IReadOnlyDictionary<string, IHostServiceExtension> _handlers =
        hostServices.ToDictionary(extension => extension.ServiceType, StringComparer.Ordinal);
    // Shell programs and network space share a single writer across command and tick passes.
    private readonly object _gate = new();
    private readonly DiagnosticsContent.Watch _links = DiagnosticsContent.Watch.Links();
    private readonly DiagnosticsContent.Watch _directory = content.Query.DirectoryWatch();
    private readonly StageTimer _commandsTimer = new(), _linksTimer = new(), _directoryTimer = new(), _programsTimer = new();
    private long _commands, _answered, _lateAnswers;
    private int _resetBackground;

    public void OpenRound(Guid round) => content.ShellPrograms.Bind(programDirectory, round);

    internal (bool Ok, string? Error, object? Result) ControlNetworkLife(JsonElement payload)
    {
        lock (_gate)
            return content.NetworkSpace.Control(game, payload);
    }

    public void ResetBackgroundTimers() => Interlocked.Exchange(ref _resetBackground, 1);

    public (object Background, long Commands, long Answered, long LateAnswers) Status()
    {
        lock (_gate)
        {
            return (new
            {
                commands = _commandsTimer.Snapshot(),
                linkWatch = WatchStatus(_links, _linksTimer),
                directoryWatch = WatchStatus(_directory, _directoryTimer),
                programs = new
                {
                    count = content.ShellPrograms.Count, passes = content.ShellPrograms.Passes,
                    evaluations = content.ShellPrograms.Evaluations, unchanged = content.ShellPrograms.Unchanged,
                    fired = content.ShellPrograms.Fired, phases = content.ShellPrograms.PhasesRun,
                    timing = _programsTimer.Snapshot(), writes = programWrites.Snapshot()
                }
            }, _commands, _answered, _lateAnswers);
        }
    }

    private static object WatchStatus(DiagnosticsContent.Watch watch, StageTimer timer) => new
    {
        watched = watch.LastWatched, publications = watch.Publications, reads = watch.Reads,
        skipped = watch.Skipped, timing = timer.Snapshot()
    };

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(RunAsync(ServeCommands, stoppingToken), RunAsync(TickPrograms, stoppingToken));

    private async Task RunAsync(Action pass, CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(20));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                lock (_gate)
                {
                    TakeReset();
                    pass();
                }
            }
            catch (Exception exception)
            {
                log.LogError(exception, "Host service worker failed in {Pass}.", pass.Method.Name);
            }
        }
    }

    private void ServeCommands()
    {
        var started = Stopwatch.GetTimestamp();
        _commandsTimer.Record(started, AnswerCommands());
        started = Stopwatch.GetTimestamp();
        _links.Publish(game);
        _linksTimer.Record(started, _links.Due && _links.LastWatched > 0);
        started = Stopwatch.GetTimestamp();
        _directory.Publish(game);
        _directoryTimer.Record(started, _directory.Due && _directory.LastWatched > 0);
    }

    private void TickPrograms()
    {
        var started = Stopwatch.GetTimestamp();
        content.ShellPrograms.Tick(game);
        content.NetworkSpace.Tick(game);
        _programsTimer.Record(started, content.ShellPrograms.Due && content.ShellPrograms.Count > 0);
    }

    private void TakeReset()
    {
        if (Interlocked.Exchange(ref _resetBackground, 0) == 0)
            return;
        foreach (var stage in new[] { _commandsTimer, _linksTimer, _directoryTimer, _programsTimer, programWrites })
            stage.Reset();
        content.ShellPrograms.ResetCounters();
    }

    private bool AnswerCommands()
    {
        var session = game.CaptureSession();
        var services = session.Services;
        var commands = services.TakeHostCommands(64);
        if (commands.Length == 0)
            return false;
        foreach (var command in commands)
        {
            if (!ReferenceEquals(session, game.CaptureSession()))
                break;
            _commands++;
            if (!_handlers.TryGetValue(command.ServiceType, out var handler))
            {
                services.Acknowledge(command.DeliveryId, false, "host_service_unhandled");
                _lateAnswers++;
                continue;
            }
            try
            {
                var result = handler.Answer(game, session, command, out var onAccepted);
                var (status, _) = services.Acknowledge(command.DeliveryId, true, null, result);
                if (status == ServiceStatus.Ok && ReferenceEquals(session, game.CaptureSession()))
                {
                    onAccepted?.Invoke();
                    _answered++;
                }
                else
                    _lateAnswers++;
            }
            catch (Exception exception)
            {
                // A handler may already have applied an effect. An outstanding ACK expires as Unknown.
                log.LogError(exception, "Host service {ServiceType}/{Command} failed on delivery {DeliveryId}.",
                    command.ServiceType, command.Command, command.DeliveryId);
            }
        }
        game.DrainSubmissions();
        return true;
    }
}
