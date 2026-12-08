// Wire contracts for research. Keep schema definitions near their service domain.

namespace NetDM.Services;

public sealed partial class SchemaRegistry
{
    private static void RegisterResearch(SchemaRegistry registry)
    {
        // DM owns the techweb and checks a console quote before the purchase.
        registry.Register(new SchemaDefinition("research.request", 1, 0,
        [
            new SchemaField("node", SchemaFieldType.Text, true, MaxLength: 64),
            new SchemaField("quote", SchemaFieldType.Integer, true, 0, 1_000_000_000),
            new SchemaField("revision", SchemaFieldType.Integer, false, 0)
        ], new Dictionary<string, IReadOnlyList<string>> { ["full"] = ["node", "quote", "revision"] }, MaxPayloadBytes: 256));
        registry.Register(new SchemaDefinition("research.result", 1, 0,
        [
            new SchemaField("outcome", SchemaFieldType.Enum, true, Values: ResearchOutcomes),
            new SchemaField("node", SchemaFieldType.Text, true, MaxLength: 64),
            new SchemaField("revision", SchemaFieldType.Integer, true, 0),
            new SchemaField("price", SchemaFieldType.Integer, true, 0),
            new SchemaField("available", SchemaFieldType.Integer, true, 0)
        ], new Dictionary<string, IReadOnlyList<string>> { ["full"] = ["outcome", "node", "revision", "price", "available"] },
            MaxPayloadBytes: 256));
        registry.Register(new SchemaDefinition("research.status_request", 1, 0,
            [new SchemaField("reason", SchemaFieldType.Enum, false, Values: ["open", "refresh"])],
            new Dictionary<string, IReadOnlyList<string>> { ["full"] = ["reason"] }, MaxPayloadBytes: 64));
        registry.Register(new SchemaDefinition("research.status", 1, 0,
        [
            new SchemaField("state", SchemaFieldType.Enum, true, Values: ["online", "destroyed", "catalog_unavailable"]),
            new SchemaField("revision", SchemaFieldType.Integer, true, 0),
            new SchemaField("available", SchemaFieldType.Integer, true, 0),
            new SchemaField("unlocked", SchemaFieldType.Integer, true, 0),
            new SchemaField("catalog", SchemaFieldType.Text, true, MaxLength: 16)
        ], new Dictionary<string, IReadOnlyList<string>> { ["full"] = ["state", "revision", "available", "unlocked", "catalog"] },
            MaxPayloadBytes: 256));
        registry.RegisterCommand("research.server", "research", "research.request", 1, "research.result", 1);
        registry.RegisterCommand("research.server", "status", "research.status_request", 1, "research.status", 1);
        registry.Register(new SchemaDefinition("research.view_request", 1, 0,
            [new SchemaField("cursor", SchemaFieldType.Integer, true, 0, 100_000)],
            new Dictionary<string, IReadOnlyList<string>> { ["full"] = ["cursor"] }, MaxPayloadBytes: 64));
        registry.Register(new SchemaDefinition("research.view_page", 1, 0,
        [
            new SchemaField("cursor", SchemaFieldType.Integer, true, 0),
            new SchemaField("next", SchemaFieldType.Integer, true, 0),
            new SchemaField("points", SchemaFieldType.Text, true, MaxLength: 1024),
            new SchemaField("income", SchemaFieldType.Text, true, MaxLength: 1024),
            new SchemaField("organization", SchemaFieldType.Text, true, MaxLength: 128),
            new SchemaField("nodes", SchemaFieldType.Text, true, MaxLength: 4096),
            new SchemaField("designs", SchemaFieldType.Text, true, MaxLength: 4096)
        ], new Dictionary<string, IReadOnlyList<string>>
        {
            ["full"] = ["cursor", "next", "points", "income", "organization", "nodes", "designs"]
        }, MaxPayloadBytes: 8192));
        registry.RegisterCommand("research.server", "view", "research.view_request", 1, "research.view_page", 1, transient: true);

        // The DM server works with the physical disk inserted in the requesting console.
        registry.Register(new SchemaDefinition("research.disk_request", 1, 0,
            [
                new SchemaField("disk", SchemaFieldType.Text, true, MaxLength: 64),
                new SchemaField("designSlot", SchemaFieldType.Integer, false, 0)
            ],
            new Dictionary<string, IReadOnlyList<string>> { ["full"] = ["disk", "designSlot"] }, MaxPayloadBytes: 128));
        registry.Register(new SchemaDefinition("research.disk_state", 1, 0,
        [
            new SchemaField("disk", SchemaFieldType.Text, true, MaxLength: 64),
            new SchemaField("state", SchemaFieldType.Enum, true, Values: ["written", "restored", "unchanged", "refused"]),
            new SchemaField("nodes", SchemaFieldType.Integer, true, 0),
            new SchemaField("reason", SchemaFieldType.Text, false, MaxLength: 64)
        ], new Dictionary<string, IReadOnlyList<string>> { ["full"] = ["disk", "state", "nodes", "reason"] }, MaxPayloadBytes: 256));
        registry.RegisterCommand("research.server", "backup", "research.disk_request", 1, "research.disk_state", 1);
        registry.RegisterCommand("research.server", "restore", "research.disk_request", 1, "research.disk_state", 1);

    }
}
