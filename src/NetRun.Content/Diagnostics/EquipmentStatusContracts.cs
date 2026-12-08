using NetDM.Services;

namespace NetRun.Content;

/// <summary>Read-only snapshots returned by the station machinery in DM.</summary>
public sealed class EquipmentStatusContracts : IServiceContractModule
{
    public void Register(SchemaRegistry registry)
    {
        const string request = "machine.status_request";
        registry.Register(new SchemaDefinition(request, 1, 0,
            [new SchemaField("reason", SchemaFieldType.Enum, false, Values: ["inspect"])],
            new Dictionary<string, IReadOnlyList<string>> { ["full"] = ["reason"] }, MaxPayloadBytes: 32));

        registry.Register(new SchemaDefinition("machine.fabricator_state", 1, 0,
        [
            new SchemaField("sampledAt", SchemaFieldType.Integer, true, Min: 0),
            new SchemaField("busy", SchemaFieldType.Boolean, true),
            new SchemaField("reason", SchemaFieldType.Enum, true, Values:
                ["ready", "busy", "no_power", "damaged", "maintenance", "emp",
                 "console_missing", "storage_unavailable", "materials_on_hold"])
        ], new Dictionary<string, IReadOnlyList<string>> { ["full"] = ["sampledAt", "busy", "reason"] },
            MaxPayloadBytes: 256));
        registry.RegisterCommand("machine.fabricator", "status", request, 1, "machine.fabricator_state", 1,
            transient: true, shellReadableResult: true);

        registry.Register(new SchemaDefinition("ntnet.relay_state", 1, 0,
        [
            new SchemaField("sampledAt", SchemaFieldType.Integer, true, Min: 0),
            new SchemaField("enabled", SchemaFieldType.Boolean, true),
            new SchemaField("operational", SchemaFieldType.Boolean, true),
            new SchemaField("overloaded", SchemaFieldType.Boolean, true),
            new SchemaField("networkAvailable", SchemaFieldType.Boolean, true),
            new SchemaField("reason", SchemaFieldType.Enum, true, Values:
                ["ready", "no_power", "damaged", "emp", "relay_disabled", "relay_overloaded"])
        ], new Dictionary<string, IReadOnlyList<string>>
            { ["full"] = ["sampledAt", "enabled", "operational", "overloaded", "networkAvailable", "reason"] },
            MaxPayloadBytes: 256));
        registry.RegisterCommand("ntnet.relay", "status", request, 1, "ntnet.relay_state", 1,
            transient: true, shellReadableResult: true);
    }
}
