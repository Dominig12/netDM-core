using NetDM.Core;
using NetDM.Services;
using NetRun.Core;

namespace NetDM.Host.Transport;

internal sealed partial class NetRunHostService
{
    private sealed record DeviceBinding(EndpointKey Endpoint, NodeId Node, Guid Stream, HostId Host,
        HostGeneration Generation);

    private readonly Dictionary<string, DeviceBinding> _devices = new(StringComparer.Ordinal);
    private Guid _inspectedDeviceStream;
    private long _inspectedDeviceDirectory;
    private WiringReport? _inspectedWiring;

    public HostResult RegisterDevice(HostDefinition definition, EndpointKey endpoint)
    {
        lock (_gate)
        {
            var transport = _game.CaptureSession();
            var stream = transport.Packets.ReceiptStreamId;
            if (!ServiceRuntime.IsValidEndpointId(endpoint.Id) || endpoint.Id.Length > 57 ||
                definition.Network?.Node is not { } node || transport.Services.AttachedNode(endpoint) != node ||
                definition.Services is not { } services ||
                !services.Instances.All(pair =>
                    transport.Services.DiscoverableProvider(endpoint, pair.Value) is { } provider &&
                    provider.Provider == endpoint && provider.ServiceType == pair.Key))
                return new HostResult(HostStatus.InvalidRequest, null);

            if (_devices.TryGetValue(endpoint.Id, out var previous))
            {
                if (previous.Endpoint == endpoint && previous.Node == node && previous.Stream == stream &&
                    _runtime.Hosts.Get(previous.Host) is not null)
                    return _runtime.Hosts.MergeServices(previous.Host, previous.Generation, services);
                RemoveDevice(previous);
            }
            var registered = _runtime.RegisterHost(definition with { Name = $"device.{endpoint.Id}" });
            if (registered.Succeeded && registered.Host is { } host)
            {
                var binding = new DeviceBinding(endpoint, node, stream, host.Id, host.Generation);
                _devices[endpoint.Id] = binding;
                SyncDevicePower(binding, _game.Wiring);
            }
            return registered;
        }
    }

    private void RefreshDeviceHosts()
    {
        if (_devices.Count == 0)
            return;
        var transport = _game.CaptureSession();
        var stream = transport.Packets.ReceiptStreamId;
        if (_game.CapturePowerState(transport) is not { Wiring: var wiring })
            return;
        var revision = transport.Services.DirectoryRevision;
        if (_inspectedDeviceStream == stream && _inspectedDeviceDirectory == revision &&
            ReferenceEquals(_inspectedWiring, wiring))
            return;
        _inspectedDeviceStream = stream;
        _inspectedDeviceDirectory = revision;
        _inspectedWiring = wiring;
        foreach (var device in _devices.Values)
        {
            if (device.Stream != stream || transport.Services.AttachedNode(device.Endpoint) != device.Node)
                RemoveDevice(device);
            else
                SyncDevicePower(device, wiring);
        }
    }

    private void RemoveDevice(DeviceBinding device)
    {
        _devices.Remove(device.Endpoint.Id);
        _runtime.DestroyHost(device.Host, device.Generation);
        _programs.CancelHost(device.Host);
    }

    private void SyncDevicePower(DeviceBinding device, WiringReport wiring)
    {
        var powered = !wiring.Inactive.TryGetValue(device.Node, out var state) || state.Powered;
        var operational = wiring.CanExecute(device.Node);
        _runtime.SetHostLifecycle(device.Host, device.Generation, powered, operational);
    }
}
