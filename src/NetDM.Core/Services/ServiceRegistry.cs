using System.Collections.Immutable;
using System.Text;

namespace NetDM.Core;

public sealed record ServiceDescriptor(
    ServiceId Id,
    NodeId Owner,
    string Name,
    string Version,
    IReadOnlySet<string> Endpoints,
    ulong Generation)
{
    public static ServiceDescriptor Create(ServiceId id, NodeId owner, string name, string version,
        IEnumerable<string> endpoints, ulong generation) =>
        new(id, owner, name, version,
            endpoints.ToImmutableHashSet(StringComparer.Ordinal), generation);

    public bool SemanticallyEquals(ServiceDescriptor other) =>
        Id == other.Id && Owner == other.Owner && Name == other.Name &&
        Version == other.Version && Generation == other.Generation &&
        Endpoints.SetEquals(other.Endpoints);
}

public enum ServiceRegistryStatus : byte
{
    Ok, Duplicate, InvalidRequest, UnknownOwner, UnknownService,
    StaleGeneration, Conflict, LimitExceeded
}

/// <summary>
/// Neutral service descriptor registry. It never stores handlers and never proves reachability.
/// Mutations belong to the authoritative writer; snapshots are read-only.
/// </summary>
public sealed class ServiceRegistry
{
    public const int MaxServices = 65_536;
    public const int MaxServicesPerOwner = 64;
    public const int MaxEndpointsPerService = 64;
    private readonly Dictionary<ServiceId, ServiceDescriptor> _byId = new();
    private readonly Dictionary<(NodeId Owner, string Name), ServiceId> _byOwnerName = new();
    private readonly Dictionary<string, HashSet<ServiceId>> _byName = new(StringComparer.Ordinal);
    private readonly Dictionary<NodeId, ulong> _ownerGenerations = new();
    private readonly Dictionary<ServiceId, ulong> _maxGeneration = new();
    private readonly Dictionary<NodeId, HashSet<ServiceId>> _byOwner = new();
    private ImmutableDictionary<ServiceId, ServiceDescriptor> _snapshot =
        ImmutableDictionary<ServiceId, ServiceDescriptor>.Empty;

    public IReadOnlyDictionary<ServiceId, ServiceDescriptor> Snapshot => Volatile.Read(ref _snapshot);
    public int Count => Snapshot.Count;

    public void OnNodeRegistered(NodeId owner, ulong generation)
    {
        if (_ownerGenerations.TryGetValue(owner, out var prior) && prior != generation)
            RemoveOwnerServices(owner);
        _ownerGenerations[owner] = generation;
    }

    public int OnNodeRemoved(NodeId owner)
    {
        _ownerGenerations.Remove(owner);
        return RemoveOwnerServices(owner);
    }

    public ServiceRegistryStatus Register(ServiceDescriptor descriptor, out ServiceDescriptor? stored)
    {
        stored = null;
        if (!ValidateDescriptor(descriptor) || !_ownerGenerations.ContainsKey(descriptor.Owner))
            return _ownerGenerations.ContainsKey(descriptor.Owner)
                ? ServiceRegistryStatus.InvalidRequest : ServiceRegistryStatus.UnknownOwner;
        if (_byId.TryGetValue(descriptor.Id, out var existing))
        {
            if (existing.SemanticallyEquals(descriptor))
            {
                stored = existing;
                return ServiceRegistryStatus.Duplicate;
            }
            return descriptor.Generation <= (_maxGeneration.TryGetValue(descriptor.Id, out var maximum)
                ? maximum : existing.Generation)
                ? ServiceRegistryStatus.StaleGeneration : ServiceRegistryStatus.Conflict;
        }
        if (_byId.Count >= MaxServices)
            return ServiceRegistryStatus.LimitExceeded;
        if (_maxGeneration.TryGetValue(descriptor.Id, out var retired) &&
            descriptor.Generation <= retired)
            return ServiceRegistryStatus.StaleGeneration;
        if (_byOwner.TryGetValue(descriptor.Owner, out var owned) &&
            owned.Count >= MaxServicesPerOwner)
            return ServiceRegistryStatus.LimitExceeded;
        var normalized = Normalize(descriptor);
        Add(normalized);
        stored = normalized;
        return ServiceRegistryStatus.Ok;
    }

    public ServiceRegistryStatus Update(ServiceId id, NodeId owner, ulong expectedGeneration,
        string name, string version, IEnumerable<string> endpoints, ulong newGeneration,
        out ServiceDescriptor? stored)
    {
        stored = null;
        if (!_byId.TryGetValue(id, out var existing))
            return ServiceRegistryStatus.UnknownService;
        if (existing.Owner != owner)
            return ServiceRegistryStatus.Conflict;
        if (existing.Generation != expectedGeneration)
            return ServiceRegistryStatus.StaleGeneration;
        var candidate = ServiceDescriptor.Create(id, owner, name, version, endpoints, newGeneration);
        if (!ValidateDescriptor(candidate))
            return ServiceRegistryStatus.InvalidRequest;
        if (_maxGeneration.TryGetValue(id, out var maximum) && candidate.Generation <= maximum)
            return ServiceRegistryStatus.StaleGeneration;
        RemoveIndexes(existing);
        var normalized = Normalize(candidate);
        Add(normalized);
        stored = normalized;
        return ServiceRegistryStatus.Ok;
    }

    public ServiceRegistryStatus Remove(ServiceId id, NodeId owner, ulong expectedGeneration,
        out ServiceDescriptor? removed)
    {
        removed = null;
        if (!_byId.TryGetValue(id, out var existing))
            return ServiceRegistryStatus.UnknownService;
        if (existing.Owner != owner)
            return ServiceRegistryStatus.Conflict;
        if (existing.Generation != expectedGeneration)
            return ServiceRegistryStatus.StaleGeneration;
        RemoveIndexes(existing);
        removed = existing;
        return ServiceRegistryStatus.Ok;
    }

    public bool TryGet(ServiceId id, out ServiceDescriptor descriptor) =>
        Snapshot.TryGetValue(id, out descriptor!);

    public ServiceDescriptor[] FindByName(string name)
    {
        if (!_byName.TryGetValue(name, out var ids) || ids.Count == 0)
            return [];
        return ids.Select(id => Snapshot[id]).OrderBy(item => item.Id.Value).ToArray();
    }

    public bool TryFind(NodeId owner, string name, out ServiceDescriptor descriptor)
    {
        if (_byOwnerName.TryGetValue((owner, name), out var id) &&
            Snapshot.TryGetValue(id, out descriptor!))
            return true;
        descriptor = null!;
        return false;
    }

    public ulong NextGeneration(ServiceId id) =>
        _maxGeneration.TryGetValue(id, out var generation) ? generation + 1 : 1;

    public bool TryGetOwnerGeneration(NodeId owner, out ulong generation) =>
        _ownerGenerations.TryGetValue(owner, out generation);

    public ServiceDescriptor? FindByEndpoint(ServiceId id, NodeId owner, string endpoint)
    {
        if (!Snapshot.TryGetValue(id, out var descriptor))
            return null;
        return descriptor.Owner == owner && descriptor.Endpoints.Contains(endpoint)
            ? descriptor : null;
    }

    private int RemoveOwnerServices(NodeId owner)
    {
        if (!_byOwner.Remove(owner, out var ids))
            return 0;
        var removed = 0;
        foreach (var id in ids.ToArray())
        {
            if (!_byId.TryGetValue(id, out var descriptor))
                continue;
            RemoveIndexes(descriptor);
            removed++;
        }
        return removed;
    }

    private void Add(ServiceDescriptor descriptor)
    {
        _byId[descriptor.Id] = descriptor;
        _byOwnerName[(descriptor.Owner, descriptor.Name)] = descriptor.Id;
        if (!_byName.TryGetValue(descriptor.Name, out var ids))
        {
            ids = [];
            _byName[descriptor.Name] = ids;
        }
        ids.Add(descriptor.Id);
        if (!_byOwner.TryGetValue(descriptor.Owner, out var owned))
        {
            owned = [];
            _byOwner[descriptor.Owner] = owned;
        }
        owned.Add(descriptor.Id);
        var previousMax = _maxGeneration.TryGetValue(descriptor.Id, out var value) ? value : 0;
        _maxGeneration[descriptor.Id] = Math.Max(previousMax, descriptor.Generation);
        PublishSnapshot();
    }

    private void RemoveIndexes(ServiceDescriptor descriptor)
    {
        _byId.Remove(descriptor.Id);
        _byOwnerName.Remove((descriptor.Owner, descriptor.Name));
        if (_byName.TryGetValue(descriptor.Name, out var ids))
        {
            ids.Remove(descriptor.Id);
            if (ids.Count == 0)
                _byName.Remove(descriptor.Name);
        }
        if (_byOwner.TryGetValue(descriptor.Owner, out var owned))
        {
            owned.Remove(descriptor.Id);
            if (owned.Count == 0)
                _byOwner.Remove(descriptor.Owner);
        }
        var previousMax = _maxGeneration.TryGetValue(descriptor.Id, out var value) ? value : 0;
        _maxGeneration[descriptor.Id] = Math.Max(previousMax, descriptor.Generation);
        PublishSnapshot();
    }

    private static ServiceDescriptor Normalize(ServiceDescriptor descriptor) =>
        ServiceDescriptor.Create(descriptor.Id, descriptor.Owner, descriptor.Name,
            descriptor.Version, descriptor.Endpoints, descriptor.Generation);

    private void PublishSnapshot() =>
        Volatile.Write(ref _snapshot, _byId.ToImmutableDictionary());

    private static bool ValidateDescriptor(ServiceDescriptor descriptor) =>
        descriptor.Id.Value != 0 && descriptor.Owner.Value != 0 &&
        descriptor.Generation != 0 && IsValidText(descriptor.Name) &&
        IsValidText(descriptor.Version) &&
        descriptor.Endpoints.Count is > 0 and <= MaxEndpointsPerService &&
        descriptor.Endpoints.All(IsValidText);

    private static bool IsValidText(string? text) =>
        !string.IsNullOrWhiteSpace(text) && text.Length <= 128 &&
        !text.Any(char.IsControl);
}
