using System.Diagnostics;
using System.IO.Pipes;
using System.Net.Sockets;
using NetDM.Core;
using NetDM.Core.Contracts;

namespace NetDM.Host.Transport;

/// <summary>
/// Framed IPC v2 listener. It owns bounded connection admission and session liveness;
/// all protocol state lives in <see cref="HostV2Connection"/> and the authoritative runtime.
/// </summary>
public sealed class PipeHostedService(
    IConfiguration configuration,
    ILogger<PipeHostedService> log,
    AuthoritativeNetworkRuntime authority,
    HostV2IdAllocator v2Ids) : BackgroundService
{
    private const int MaxConnections = IpcV2Contract.MaxConnections;
    private const int PipeBufferBytes = IpcV2Contract.PipeBufferBytes;

    private readonly SemaphoreSlim _connectionSlots = new(MaxConnections, MaxConnections);
    private readonly SemaphoreSlim _ownerGate = new(1, 1);
    private readonly TimeSpan _heartbeatFreshness = TimeSpan.FromSeconds(
        Math.Clamp(configuration.GetValue("NetDM:HeartbeatFreshnessSeconds", 30), 1, 600));

    private volatile bool _ipcReady;
    private long _activeSessions;
    private long _lastActivityTicks;

    public bool IpcReady => _ipcReady;

    public sealed record NetworkReadiness(
        bool Ready,
        bool IpcReady,
        bool WorkersReady,
        bool HeartbeatFresh,
        string Phase,
        long ActiveSessions,
        double LastActivityAgeMilliseconds);

    public NetworkReadiness NetworkStatus()
    {
        var active = Interlocked.Read(ref _activeSessions);
        var last = Interlocked.Read(ref _lastActivityTicks);
        var age = active > 0 && last != 0 ? Stopwatch.GetElapsedTime(last) : TimeSpan.MaxValue;
        var ipc = _ipcReady;
        var workers = authority.IsRunning;
        var heartbeat = active > 0 && age <= _heartbeatFreshness;
        return new NetworkReadiness(
            Ready: ipc && workers && active > 0 && heartbeat,
            IpcReady: ipc,
            WorkersReady: workers,
            HeartbeatFresh: heartbeat,
            Phase: active > 0 ? (heartbeat ? "active" : "stale") : "disconnected",
            ActiveSessions: active,
            LastActivityAgeMilliseconds: heartbeat ? age.TotalMilliseconds : -1);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var pipeName = Environment.GetEnvironmentVariable("NETDM_PIPE_NAME") ?? "netdm-core";
        if (pipeName.Length is < 1 or > 80 || pipeName.Any(c =>
            !(char.IsAsciiLetterOrDigit(c) || c is '-' or '_')))
            throw new InvalidOperationException("Invalid NETDM_PIPE_NAME.");

        using var unix = !OperatingSystem.IsWindows() ? ListenUnix() : null;
        var listener = unix?.Listener;
        _ipcReady = listener is not null;
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        var clients = new List<Task>(MaxConnections);
        try
        {
            while (!lifetime.IsCancellationRequested)
            {
                await _connectionSlots.WaitAsync(lifetime.Token).ConfigureAwait(false);
                try
                {
                    Stream stream = listener is not null
                        ? new NetworkStream(await listener.AcceptAsync(lifetime.Token).ConfigureAwait(false),
                            ownsSocket: true)
                        : await AcceptPipeAsync(pipeName, lifetime.Token).ConfigureAwait(false);
                    clients.RemoveAll(task => task.IsCompleted);
                    clients.Add(RunClientAsync(stream, lifetime.Token));
                }
                catch (OperationCanceledException) when (lifetime.IsCancellationRequested)
                {
                    _connectionSlots.Release();
                    break;
                }
                catch
                {
                    _connectionSlots.Release();
                    throw;
                }
            }
        }
        finally
        {
            _ipcReady = false;
            lifetime.Cancel();
            await Task.WhenAll(clients).ConfigureAwait(false);
        }
    }

    private static UnixSocketListener ListenUnix()
    {
        if (!OperatingSystem.IsLinux())
            throw new PlatformNotSupportedException("Framed IPC supports Windows and Linux.");
        var path = Environment.GetEnvironmentVariable("NETDM_SOCKET_PATH") ?? "/run/netdm/core.sock";
        if (!Path.IsPathFullyQualified(path))
            throw new InvalidOperationException("NETDM_SOCKET_PATH must be absolute.");
        var directory = Path.GetDirectoryName(path)!;
        const UnixFileMode other =
            UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;
        if ((File.GetUnixFileMode(directory) & other) != 0)
            throw new InvalidOperationException("IPC socket directory must be private to its owner/group.");
        return UnixSocketListener.Open(path, MaxConnections);
    }

    private async Task<Stream> AcceptPipeAsync(string name, CancellationToken cancellationToken)
    {
        var options = PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly;
        var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, MaxConnections,
            PipeTransmissionMode.Byte, options, PipeBufferBytes, PipeBufferBytes);
        try
        {
            _ipcReady = true;
            await pipe.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);
            return pipe;
        }
        catch
        {
            await pipe.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private async Task RunClientAsync(Stream stream, CancellationToken cancellationToken)
    {
        var sessionCounted = false;
        void Touch() => Interlocked.Exchange(ref _lastActivityTicks, Stopwatch.GetTimestamp());
        void OnSessionOpened()
        {
            if (sessionCounted)
                return;
            sessionCounted = true;
            Interlocked.Increment(ref _activeSessions);
            Touch();
        }

        try
        {
            await using (stream)
            {
                var wire = new IpcFrames(stream);
                byte[]? firstBody;
                using (var helloDeadline =
                    CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                {
                    helloDeadline.CancelAfter(TimeSpan.FromSeconds(5));
                    try
                    {
                        firstBody = await wire.ReadAsync(helloDeadline.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                    {
                        return;
                    }
                }
                if (firstBody is null)
                    return;
                await new HostV2Connection(authority, _ownerGate, log, v2Ids,
                    OnSessionOpened, Touch).ServeAsync(wire, firstBody, cancellationToken)
                    .ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
        catch (IOException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!cancellationToken.IsCancellationRequested)
                log.LogWarning(ex, "IPC v2 client disconnected");
        }
        finally
        {
            if (sessionCounted)
                Interlocked.Decrement(ref _activeSessions);
            _connectionSlots.Release();
        }
    }
}
