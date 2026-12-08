using NetDM.Services;
using NetRun.Content;
using static NetRun.Tests.Harness;

namespace NetRun.Tests;

/// <summary>
/// The generated station device catalog must stay a valid, complete protocol: every declared
/// command resolves to a real request and result schema, and effect commands declare arguments
/// and a readable result. A broken generation is caught here, not in a live round.
/// </summary>
internal static class StationDeviceCatalogTests
{
    private static readonly string[] DiagnosticServices =
    [
        "camera.access", "pda.messenger", "radio.receiver", "atmos.telemetry",
        "machine.door", "research.server", "station.power", "station.smes", "atmos.pump"
    ];

    private static readonly string[] ControlCommands =
    [
        "ntnet.relay/set_enabled", "ntnet.relay/restart", "station.power/triage", "atmos.pump/set_pump_power"
    ];

    public static void Run()
    {
        Section("station device catalog");

        var registry = SchemaRegistry.CreateDefault([new StationDeviceContracts()]);
        var request = registry.Find("station.diagnose_request", 1);
        Check(request is not null, "diagnose request schema exists");
        Check(request!.Fields.Count == 1 && !request.Fields[0].Required,
            "the read has no mandatory argument");

        foreach (var service in DiagnosticServices)
        {
            var command = registry.FindCommand(service, "diagnose");
            Check(command is not null, $"{service}/diagnose is registered");
            if (command is null)
                continue;
            Check(ReferenceEquals(command.Arguments, request), $"{service}/diagnose uses the common request");
            Check(command.Result.Fields.Count >= 4, $"{service}/diagnose has a typed result");
            Check(command.Result.Fields.Any(field => field.Name == "sampledAt"), $"{service}/diagnose is a sample");
            Check(command.Result.Fields.Any(field => field.Name == "reason"), $"{service}/diagnose reports a reason");
            Check(command.Transient && command.ShellReadableResult, $"{service}/diagnose is a shell-readable read");
        }

        foreach (var name in ControlCommands)
        {
            var parts = name.Split('/');
            var command = registry.FindCommand(parts[0], parts[1]);
            Check(command is not null, $"{name} is registered");
            if (command is null)
                continue;
            Check(command.Result.Fields.Count > 0, $"{name} reports a typed result");
            Check(command.Transient && command.ShellReadableResult, $"{name} is observable in the shell");
        }

        var pump = registry.FindCommand(RemotePumpAction.ServiceType, RemotePumpAction.Command);
        Check(pump is { TrustedOnly: false, ShellReadableResult: true, Transient: true }, "Shell and NETRUN share the pump command");
        Check(registry.FindCommand(RemotePumpAction.ServiceType, "netrun_set_pump_power") is null,
            "the pump exposes one command for changing power");

        Check(registry.FindCommand("ntnet.relay", "set_enabled")!.Arguments
                .Fields.Any(field => field.Name == "enabled" && field.Required),
            "relay control requires an explicit target state");
    }
}
