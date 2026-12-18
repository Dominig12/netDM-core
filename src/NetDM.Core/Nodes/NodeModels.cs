using System.Collections.Immutable;

namespace NetDM.Core;

public readonly record struct NetworkPosition(int X, int Y, int Z = 0);

public sealed record NetworkInterfaceDescriptor(
    InterfaceId Id,
    string Medium,
    string? Attachment,
    NetworkPosition? Position,
    bool Enabled);

public sealed record NetworkNodeDescriptor(
    NodeId Id,
    ulong Generation,
    IReadOnlyList<NetworkInterfaceDescriptor> Interfaces,
    bool CanForward = true,
    string? Metadata = null)
{
    public static NetworkNodeDescriptor Create(NodeId id, ulong generation,
        IEnumerable<NetworkInterfaceDescriptor>? interfaces = null, bool canForward = true,
        string? metadata = null) =>
        new(id, generation, Array.AsReadOnly((interfaces ?? []).ToArray()), canForward, metadata);

    public bool SemanticallyEquals(NetworkNodeDescriptor other) =>
        Id == other.Id && Generation == other.Generation && CanForward == other.CanForward &&
        Metadata == other.Metadata && Interfaces.SequenceEqual(other.Interfaces);
}

public enum NodeRegistryStatus : byte
{
    Ok, Duplicate, InvalidRequest, StaleGeneration, UnknownNode, Conflict
}

/// <summary>
/// Node layer state. Mutations are performed by the authoritative writer only; readers receive
/// immutable snapshots through <see cref="Snapshot"/>.
/// </summary>
public sealed class NodeRegistry
{
    private ImmutableDictionary<NodeId, NetworkNodeDescriptor> _current =
        ImmutableDictionary<NodeId, NetworkNodeDescriptor>.Empty;
    private readonly Dictionary<NodeId, ulong> _maxGeneration = new();

    public IReadOnlyDictionary<NodeId, NetworkNodeDescriptor> Snapshot => Volatile.Read(ref _current);
    public int Count => Snapshot.Count;

    public NodeRegistryStatus Register(NetworkNodeDescriptor descriptor, out NetworkNodeDescriptor? stored)
    {
        stored = null;
        if (descriptor.Id.Value == 0 || descriptor.Generation == 0 ||
            !IsValidInterfaces(descriptor.Interfaces))
            return NodeRegistryStatus.InvalidRequest;
        var normalized = NetworkNodeDescriptor.Create(descriptor.Id, descriptor.Generation,
            descriptor.Interfaces, descriptor.CanForward, descriptor.Metadata);
        var current = Volatile.Read(ref _current);
        if (current.TryGetValue(normalized.Id, out var existing))
        {
            if (existing.SemanticallyEquals(normalized))
            {
                stored = existing;
                return NodeRegistryStatus.Duplicate;
            }
            return NodeRegistryStatus.Conflict;
        }
        if (_maxGeneration.TryGetValue(normalized.Id, out var retired) && normalized.Generation <= retired)
            return NodeRegistryStatus.StaleGeneration;
        Volatile.Write(ref _current, current.SetItem(normalized.Id, normalized));
        _maxGeneration[normalized.Id] = normalized.Generation;
        stored = normalized;
        return NodeRegistryStatus.Ok;
    }

    public NodeRegistryStatus UpdateMetadata(NodeId id, ulong generation,
        IReadOnlyList<NetworkInterfaceDescriptor>? interfaces, bool? canForward, string? metadata,
        out NetworkNodeDescriptor? stored)
    {
        stored = null;
        var current = Volatile.Read(ref _current);
        if (!current.TryGetValue(id, out var existing))
            return NodeRegistryStatus.UnknownNode;
        if (existing.Generation != generation)
            return NodeRegistryStatus.StaleGeneration;
        var replacement = NetworkNodeDescriptor.Create(id, generation,
            interfaces ?? existing.Interfaces, canForward ?? existing.CanForward,
            metadata ?? existing.Metadata);
        if (!IsValidInterfaces(replacement.Interfaces))
            return NodeRegistryStatus.InvalidRequest;
        if (existing.SemanticallyEquals(replacement))
        {
            stored = existing;
            return NodeRegistryStatus.Duplicate;
        }
        Volatile.Write(ref _current, current.SetItem(id, replacement));
        stored = replacement;
        return NodeRegistryStatus.Ok;
    }

    public NodeRegistryStatus Remove(NodeId id, ulong generation, out NetworkNodeDescriptor? removed)
    {
        removed = null;
        var current = Volatile.Read(ref _current);
        if (!current.TryGetValue(id, out var existing))
            return NodeRegistryStatus.UnknownNode;
        if (existing.Generation != generation)
            return NodeRegistryStatus.StaleGeneration;
        Volatile.Write(ref _current, current.Remove(id));
        removed = existing;
        return NodeRegistryStatus.Ok;
    }

    public bool TryGet(NodeId id, out NetworkNodeDescriptor descriptor) =>
        Snapshot.TryGetValue(id, out descriptor!);

    public void Clear()
    {
        Volatile.Write(ref _current, ImmutableDictionary<NodeId, NetworkNodeDescriptor>.Empty);
    }

    public static bool IsValidInterfaces(IReadOnlyList<NetworkInterfaceDescriptor> interfaces)
    {
        if (interfaces.Count > 64)
            return false;
        var ids = new HashSet<InterfaceId>();
        foreach (var item in interfaces)
        {
            if (item.Id.Value == 0 || string.IsNullOrWhiteSpace(item.Medium) ||
                item.Medium.Length > 64 || item.Attachment?.Length > 256 ||
                !ids.Add(item.Id))
                return false;
        }
        return true;
    }
}
