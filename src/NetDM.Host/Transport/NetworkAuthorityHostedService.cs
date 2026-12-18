using NetDM.Core;

namespace NetDM.Host.Transport;

/// <summary>Starts and stops the single authoritative network writer with the Host lifetime.</summary>
public sealed class NetworkAuthorityHostedService(AuthoritativeNetworkRuntime runtime) : IHostedService, IAsyncDisposable
{
    public Task StartAsync(CancellationToken cancellationToken) => runtime.StartAsync(cancellationToken);
    public Task StopAsync(CancellationToken cancellationToken) => runtime.DisposeAsync().AsTask();
    public ValueTask DisposeAsync() => runtime.DisposeAsync();
}
