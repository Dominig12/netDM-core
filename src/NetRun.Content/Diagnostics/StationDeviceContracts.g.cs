// GENERATED from contracts/station-devices.json by scripts/gen-station-devices.ps1. Do not edit.
using NetDM.Services;

namespace NetRun.Content;

/// <summary>Typed, transient, DM-handled reads declared by the station device catalog.</summary>
public sealed class StationDeviceContracts : IServiceContractModule
{
    public void Register(SchemaRegistry registry)
    {
        var request = "station.diagnose_request";
        registry.Register(new SchemaDefinition(request, 1, 0,
            [new SchemaField("reason", SchemaFieldType.Enum, false, Values: ["inspect"])],
            new Dictionary<string, IReadOnlyList<string>> { ["full"] = ["reason"] }, MaxPayloadBytes: 32));

        registry.Register(new SchemaDefinition("station.camera_state", 1, 0,
        [
            new SchemaField("sampledAt", SchemaFieldType.Integer, true, Min: 0),
            new SchemaField("online", SchemaFieldType.Boolean, true),
            new SchemaField("networkAvailable", SchemaFieldType.Boolean, true),
            new SchemaField("emp", SchemaFieldType.Boolean, true),
            new SchemaField("reason", SchemaFieldType.Enum, true, Values: ["ready", "offline", "no_power", "damaged", "emp", "denied"])
        ], new Dictionary<string, IReadOnlyList<string>> { ["full"] = ["sampledAt", "online", "networkAvailable", "emp", "reason"] },
            MaxPayloadBytes: 512));
        registry.RegisterCommand("camera.access", "diagnose", request, 1, "station.camera_state", 1, transient: true, shellReadableResult: true);

        registry.Register(new SchemaDefinition("station.messenger_state", 1, 0,
        [
            new SchemaField("sampledAt", SchemaFieldType.Integer, true, Min: 0),
            new SchemaField("running", SchemaFieldType.Boolean, true),
            new SchemaField("receiving", SchemaFieldType.Boolean, true),
            new SchemaField("hasProgram", SchemaFieldType.Boolean, true),
            new SchemaField("reason", SchemaFieldType.Enum, true, Values: ["ready", "offline", "no_program"])
        ], new Dictionary<string, IReadOnlyList<string>> { ["full"] = ["sampledAt", "running", "receiving", "hasProgram", "reason"] },
            MaxPayloadBytes: 512));
        registry.RegisterCommand("pda.messenger", "diagnose", request, 1, "station.messenger_state", 1, transient: true, shellReadableResult: true);

        registry.Register(new SchemaDefinition("station.radio_state", 1, 0,
        [
            new SchemaField("sampledAt", SchemaFieldType.Integer, true, Min: 0),
            new SchemaField("enabled", SchemaFieldType.Boolean, true),
            new SchemaField("allFrequencies", SchemaFieldType.Boolean, true),
            new SchemaField("frequency", SchemaFieldType.Integer, false, Min: 0),
            new SchemaField("reason", SchemaFieldType.Enum, true, Values: ["ready", "disabled", "no_power", "damaged", "deaf"])
        ], new Dictionary<string, IReadOnlyList<string>> { ["full"] = ["sampledAt", "enabled", "allFrequencies", "frequency", "reason"] },
            MaxPayloadBytes: 512));
        registry.RegisterCommand("radio.receiver", "diagnose", request, 1, "station.radio_state", 1, transient: true, shellReadableResult: true);

        registry.Register(new SchemaDefinition("station.atmos_sensor_state", 1, 0,
        [
            new SchemaField("sampledAt", SchemaFieldType.Integer, true, Min: 0),
            new SchemaField("hasSample", SchemaFieldType.Boolean, true),
            new SchemaField("pressureKPa", SchemaFieldType.Number, false, Min: 0, Max: 1000000),
            new SchemaField("temperatureK", SchemaFieldType.Number, false, Min: 0, Max: 1000000),
            new SchemaField("reason", SchemaFieldType.Enum, true, Values: ["ready", "no_sample", "no_power", "damaged"])
        ], new Dictionary<string, IReadOnlyList<string>> { ["full"] = ["sampledAt", "hasSample", "pressureKPa", "temperatureK", "reason"] },
            MaxPayloadBytes: 512));
        registry.RegisterCommand("atmos.telemetry", "diagnose", request, 1, "station.atmos_sensor_state", 1, transient: true, shellReadableResult: true);

        registry.Register(new SchemaDefinition("station.door_state", 1, 0,
        [
            new SchemaField("sampledAt", SchemaFieldType.Integer, true, Min: 0),
            new SchemaField("open", SchemaFieldType.Boolean, true),
            new SchemaField("bolted", SchemaFieldType.Boolean, true),
            new SchemaField("powered", SchemaFieldType.Boolean, true),
            new SchemaField("reason", SchemaFieldType.Enum, true, Values: ["ready", "no_power", "damaged", "maintenance", "emp"])
        ], new Dictionary<string, IReadOnlyList<string>> { ["full"] = ["sampledAt", "open", "bolted", "powered", "reason"] },
            MaxPayloadBytes: 512));
        registry.RegisterCommand("machine.door", "diagnose", request, 1, "station.door_state", 1, transient: true, shellReadableResult: true);

        registry.Register(new SchemaDefinition("station.research_state", 1, 0,
        [
            new SchemaField("sampledAt", SchemaFieldType.Integer, true, Min: 0),
            new SchemaField("working", SchemaFieldType.Boolean, true),
            new SchemaField("points", SchemaFieldType.Integer, true, Min: 0),
            new SchemaField("nodes", SchemaFieldType.Integer, true, Min: 0),
            new SchemaField("reason", SchemaFieldType.Enum, true, Values: ["ready", "no_power", "damaged", "maintenance", "no_web"])
        ], new Dictionary<string, IReadOnlyList<string>> { ["full"] = ["sampledAt", "working", "points", "nodes", "reason"] },
            MaxPayloadBytes: 512));
        registry.RegisterCommand("research.server", "diagnose", request, 1, "station.research_state", 1, transient: true, shellReadableResult: true);

        registry.Register(new SchemaDefinition("station.smes_state", 1, 0,
        [
            new SchemaField("sampledAt", SchemaFieldType.Integer, true, Min: 0),
            new SchemaField("chargePercent", SchemaFieldType.Number, true, Min: 0, Max: 100),
            new SchemaField("charging", SchemaFieldType.Boolean, true),
            new SchemaField("supplying", SchemaFieldType.Boolean, true),
            new SchemaField("reason", SchemaFieldType.Enum, true, Values: ["ready", "damaged", "maintenance", "emp", "no_terminal"])
        ], new Dictionary<string, IReadOnlyList<string>> { ["full"] = ["sampledAt", "chargePercent", "charging", "supplying", "reason"] },
            MaxPayloadBytes: 512));
        registry.RegisterCommand("station.smes", "diagnose", request, 1, "station.smes_state", 1, transient: true, shellReadableResult: true);

        registry.Register(new SchemaDefinition("station.gas_pump_state", 1, 0,
        [
            new SchemaField("sampledAt", SchemaFieldType.Integer, true, Min: 0),
            new SchemaField("enabled", SchemaFieldType.Boolean, true),
            new SchemaField("targetPressure", SchemaFieldType.Number, true, Min: 0),
            new SchemaField("operational", SchemaFieldType.Boolean, true),
            new SchemaField("reason", SchemaFieldType.Enum, true, Values: ["ready", "no_power", "damaged", "maintenance", "emp", "disabled"])
        ], new Dictionary<string, IReadOnlyList<string>> { ["full"] = ["sampledAt", "enabled", "targetPressure", "operational", "reason"] },
            MaxPayloadBytes: 512));
        registry.RegisterCommand("atmos.pump", "diagnose", request, 1, "station.gas_pump_state", 1, transient: true, shellReadableResult: true);

        registry.Register(new SchemaDefinition("station.power_state", 1, 0,
        [
            new SchemaField("sampledAt", SchemaFieldType.Integer, true, Min: 0),
            new SchemaField("operating", SchemaFieldType.Boolean, true),
            new SchemaField("charge", SchemaFieldType.Integer, true, Min: 0),
            new SchemaField("maxCharge", SchemaFieldType.Integer, true, Min: 0),
            new SchemaField("reason", SchemaFieldType.Enum, true, Values: ["ready", "offline", "maintenance", "no_cell"])
        ], new Dictionary<string, IReadOnlyList<string>> { ["full"] = ["sampledAt", "operating", "charge", "maxCharge", "reason"] },
            MaxPayloadBytes: 512));
        registry.RegisterCommand("station.power", "diagnose", request, 1, "station.power_state", 1, transient: true, shellReadableResult: true);

        registry.Register(new SchemaDefinition("atmos.pump.set_pump_power_request", 1, 0,
        [
            new SchemaField("enabled", SchemaFieldType.Boolean, true)
        ], new Dictionary<string, IReadOnlyList<string>> { ["full"] = ["enabled"] },
            MaxPayloadBytes: 256));
        registry.Register(new SchemaDefinition("atmos.pump.set_pump_power_state", 1, 0,
        [
            new SchemaField("enabled", SchemaFieldType.Boolean, true),
            new SchemaField("targetPressure", SchemaFieldType.Number, true, Min: 0)
        ], new Dictionary<string, IReadOnlyList<string>> { ["full"] = ["enabled", "targetPressure"] },
            MaxPayloadBytes: 512));
        registry.RegisterCommand("atmos.pump", "set_pump_power", "atmos.pump.set_pump_power_request", 1, "atmos.pump.set_pump_power_state", 1, transient: true, shellReadableResult: true);

        registry.Register(new SchemaDefinition("ntnet.relay.set_enabled_request", 1, 0,
        [
            new SchemaField("enabled", SchemaFieldType.Boolean, true)
        ], new Dictionary<string, IReadOnlyList<string>> { ["full"] = ["enabled"] },
            MaxPayloadBytes: 256));
        registry.Register(new SchemaDefinition("ntnet.relay.set_enabled_state", 1, 0,
        [
            new SchemaField("enabled", SchemaFieldType.Boolean, true),
            new SchemaField("operational", SchemaFieldType.Boolean, true)
        ], new Dictionary<string, IReadOnlyList<string>> { ["full"] = ["enabled", "operational"] },
            MaxPayloadBytes: 512));
        registry.RegisterCommand("ntnet.relay", "set_enabled", "ntnet.relay.set_enabled_request", 1, "ntnet.relay.set_enabled_state", 1, transient: true, shellReadableResult: true);

        registry.Register(new SchemaDefinition("ntnet.relay.restart_state", 1, 0,
        [
            new SchemaField("overloaded", SchemaFieldType.Boolean, true),
            new SchemaField("operational", SchemaFieldType.Boolean, true)
        ], new Dictionary<string, IReadOnlyList<string>> { ["full"] = ["overloaded", "operational"] },
            MaxPayloadBytes: 512));
        registry.RegisterCommand("ntnet.relay", "restart", "station.diagnose_request", 1, "ntnet.relay.restart_state", 1, transient: true, shellReadableResult: true);

        registry.Register(new SchemaDefinition("station.power.triage_state", 1, 0,
        [
            new SchemaField("operating", SchemaFieldType.Boolean, true),
            new SchemaField("charge", SchemaFieldType.Integer, true, Min: 0)
        ], new Dictionary<string, IReadOnlyList<string>> { ["full"] = ["operating", "charge"] },
            MaxPayloadBytes: 512));
        registry.RegisterCommand("station.power", "triage", "station.diagnose_request", 1, "station.power.triage_state", 1, transient: true, shellReadableResult: true);
    }
}
