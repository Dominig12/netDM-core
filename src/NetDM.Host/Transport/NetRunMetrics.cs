using System.Diagnostics;

namespace NetDM.Host.Transport;

/// <summary>
/// Bounded latency windows for the NETRUN tick and for the IPC calls that share its gate. Recording is
/// cheap enough to stay always-on; the endpoint exposes p50/p95/p99 so a live profile can be compared
/// without attaching a profiler. Every window keeps at most <see cref="Window.Samples"/> values.
/// </summary>
internal sealed class NetRunMetrics
{
    private readonly Window _tickTotal = new();
    private readonly Window _tickGateWait = new();
    private readonly Window _tickHold = new();
    private readonly Window _tickDomain = new();
    private readonly Window _tickPrograms = new();
    private readonly Window _routeSearch = new();
    private readonly Window _ipcTotal = new();
    private long _ticks, _faults, _ipcCalls, _ipcErrors, _routeCalls;

    public void Tick(long gateWaitMicros, long holdMicros, long domainMicros, long programsMicros)
    {
        Interlocked.Increment(ref _ticks);
        _tickTotal.Add(gateWaitMicros + holdMicros);
        _tickGateWait.Add(gateWaitMicros);
        _tickHold.Add(holdMicros);
        _tickDomain.Add(domainMicros);
        _tickPrograms.Add(programsMicros);
    }

    public void Fault() => Interlocked.Increment(ref _faults);

    public void Route(long micros)
    {
        Interlocked.Increment(ref _routeCalls);
        _routeSearch.Add(micros);
    }

    public void Ipc(bool ok, long micros)
    {
        Interlocked.Increment(ref _ipcCalls);
        if (!ok)
            Interlocked.Increment(ref _ipcErrors);
        _ipcTotal.Add(micros);
    }

    public object Snapshot() => new
    {
        ticks = Interlocked.Read(ref _ticks),
        faults = Interlocked.Read(ref _faults),
        routeCalls = Interlocked.Read(ref _routeCalls),
        ipcCalls = Interlocked.Read(ref _ipcCalls),
        ipcErrors = Interlocked.Read(ref _ipcErrors),
        tickTotal = _tickTotal.Summary(),
        tickGateWait = _tickGateWait.Summary(),
        tickHold = _tickHold.Summary(),
        tickDomain = _tickDomain.Summary(),
        tickPrograms = _tickPrograms.Summary(),
        routeSearch = _routeSearch.Summary(),
        ipcTotal = _ipcTotal.Summary()
    };

    private sealed class Window
    {
        public const int Samples = 4_096;
        private readonly long[] _values = new long[Samples];
        private readonly object _sync = new();
        private int _count, _next;

        public void Add(long micros)
        {
            lock (_sync)
            {
                _values[_next] = micros;
                _next = (_next + 1) % Samples;
                if (_count < Samples)
                    _count++;
            }
        }

        public object Summary()
        {
            long[] copy;
            lock (_sync)
            {
                copy = new long[_count];
                Array.Copy(_values, copy, _count);
            }
            if (copy.Length == 0)
                return new { count = 0, p50 = 0L, p95 = 0L, p99 = 0L, max = 0L };
            Array.Sort(copy);
            return new
            {
                count = copy.Length,
                p50 = Percentile(copy, 50),
                p95 = Percentile(copy, 95),
                p99 = Percentile(copy, 99),
                max = copy[^1]
            };
        }

        private static long Percentile(long[] sorted, int percentile)
        {
            var rank = (int)Math.Ceiling(percentile / 100.0 * sorted.Length) - 1;
            return sorted[Math.Clamp(rank, 0, sorted.Length - 1)];
        }
    }

    public static long ElapsedMicros(long started) =>
        (long)Stopwatch.GetElapsedTime(started).TotalMicroseconds;

    public static long ElapsedMicros(long started, long ended) =>
        (long)Stopwatch.GetElapsedTime(started, ended).TotalMicroseconds;
}
