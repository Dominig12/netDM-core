using NetRun.Core;

namespace NetDM.Host.Transport;

/// <summary>
/// NETRUN reads the same monotonic quantum clock as the transport, in milliseconds. The clock is built by
/// the composition root and shared by the domain and the program scheduler, so a program's wait and the
/// domain's expiry see exactly the same time.
/// </summary>
internal sealed class QuantumClock(GameNetworkService game) : ISimulationClock
{
    public long NowMilliseconds => game.CurrentTick * 100;
}
