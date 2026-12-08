using System.Globalization;
using System.Text.Json;
using NetDM.Services.Research;

if (args.Length is < 3 or > 4 || !Guid.TryParse(args[1], out var round) || round == Guid.Empty)
{
    Console.Error.WriteLine("Usage: NetDM.ResearchExport <journal> <source-round-guid> <output.json> [domain-map.json]");
    return 2;
}

try
{
    var output = Path.GetFullPath(args[2]);
    var destination = Path.GetDirectoryName(output)!;
    var copy = Path.Combine(Path.GetTempPath(), $"netdm-research-{Guid.NewGuid():N}.journal");
    var staging = Path.Combine(destination, $".netdm-research-{Guid.NewGuid():N}.json");
    var madeCopy = false;
    var madeStaging = false;
    try
    {
        // The old host has to release the source completely. Replay and cancellation below may write
        // the copy, so neither ordinary recovery nor a migrated reservation can change the original.
        using var source = new FileStream(args[0], FileMode.Open, FileAccess.Read, FileShare.None);
        using (var snapshot = new FileStream(copy, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            madeCopy = true;
            source.CopyTo(snapshot);
        }

        using var ledger = ResearchLedger.Open(copy, round);
        if (ledger.RecoveredEntries == 0)
            throw new InvalidDataException("The source does not contain a complete research round.");
        var mappings = ReadMapping(args.Length == 4 ? args[3] : null, ledger.Storages());
        var refunded = 0;
        var lost = 0;
        foreach (var transfer in ledger.Transfers().Where(transfer => transfer.State == TransferState.Reserved))
        {
            var (status, settled) = ledger.CancelTransfer(transfer.Transfer);
            if (status != ResearchStatus.Ok || settled is not { State: TransferState.Cancelled or TransferState.Lost })
                throw new InvalidDataException($"Could not settle legacy transfer '{transfer.Transfer}': {status}.");
            if (settled.State == TransferState.Cancelled)
                refunded++;
            else
                lost++;
        }
        var totals = ledger.Totals();
        if (!totals.Balanced || totals.Escrow.Values.Any(amount => amount != 0))
            throw new InvalidDataException("The replayed research ledger does not balance.");

        var storages = ledger.Storages();
        var storageById = storages.ToDictionary(storage => storage.StorageId, StringComparer.Ordinal);
        var webs = new SortedDictionary<string, WebSnapshot>(StringComparer.Ordinal);
        var exportedPoints = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var group in storages.GroupBy(storage => mappings[storage.Domain], StringComparer.Ordinal))
        {
            var points = new SortedDictionary<string, long>(StringComparer.Ordinal);
            var nodes = new SortedSet<string>(StringComparer.Ordinal);
            var boosts = new SortedDictionary<string, SortedDictionary<string, long>>(StringComparer.Ordinal);
            foreach (var storage in group)
            {
                if (!storage.Destroyed)
                {
                    foreach (var (type, amount) in storage.AvailableMilli)
                    {
                        if (amount < 0)
                            throw new InvalidDataException($"Negative balance in storage '{storage.StorageId}' for '{type}'.");
                        points[type] = checked(points.GetValueOrDefault(type) + amount);
                        exportedPoints[type] = checked(exportedPoints.GetValueOrDefault(type) + amount);
                    }
                }
                nodes.UnionWith(storage.Unlocked);
                foreach (var (node, discounts) in ledger.MigrationBoosts(storage.StorageId))
                {
                    if (!boosts.TryGetValue(node, out var saved))
                        boosts[node] = saved = new SortedDictionary<string, long>(StringComparer.Ordinal);
                    foreach (var (type, amount) in discounts)
                        saved[type] = Math.Max(saved.GetValueOrDefault(type), amount);
                }
            }
            webs.Add(group.Key, new WebSnapshot(
                points.ToDictionary(pair => pair.Key, pair => pair.Value.ToString(CultureInfo.InvariantCulture), StringComparer.Ordinal),
                nodes.ToArray(), boosts));
        }
        if (totals.Available.Any(pair => exportedPoints.GetValueOrDefault(pair.Key) != pair.Value))
            throw new InvalidDataException("The exported balances differ from the ledger's available points.");

        var disks = new SortedDictionary<string, DiskSnapshot>(StringComparer.Ordinal);
        foreach (var disk in ledger.MigrationDisks())
        {
            var sourceDomain = mappings[storageById[disk.Source].Domain];
            disks.Add(disk.Disk, new DiskSnapshot(sourceDomain, disk.Version, disk.CatalogHash, disk.Unlocked, disk.Boosts));
        }
        var document = new MigrationSnapshot(1, round, webs, disks);
        using (var stream = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            madeStaging = true;
            JsonSerializer.Serialize(stream, document, new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                WriteIndented = true
            });
            stream.Flush(flushToDisk: true);
        }
        File.Move(staging, output, overwrite: false);
        madeStaging = false;
        Console.WriteLine($"Exported {webs.Count} research networks, {disks.Count} disk manifests, and {ledger.RecoveredEntries} recovered records.");
        Console.WriteLine($"Settled reserved transfers in the copy: {refunded} refunded, {lost} lost with their source.");
        var pendingEffects = ledger.EffectTotals().Pending;
        if (pendingEffects > 0)
            Console.Error.WriteLine($"{pendingEffects} legacy purchase effects are unsettled. Their unlocks and point debits are in the export; review the old journal for rewards.");
    }
    finally
    {
        if (madeStaging)
            File.Delete(staging);
        if (madeCopy)
            File.Delete(copy);
    }
    return 0;
}
catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or
    ArgumentException or InvalidOperationException or OverflowException or KeyNotFoundException)
{
    Console.Error.WriteLine(error.Message);
    return 1;
}

static Dictionary<string, string> ReadMapping(string? file, IReadOnlyList<ResearchStorageView> storages)
{
    var mapping = new Dictionary<string, string>(StringComparer.Ordinal) { ["station"] = "station" };
    if (file is not null)
    {
        using var stream = File.OpenRead(file);
        using var data = JsonDocument.Parse(stream);
        if (data.RootElement.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("The domain map must be an object from legacy domains to DM network keys.");
        foreach (var pair in data.RootElement.EnumerateObject())
        {
            if (pair.Value.ValueKind != JsonValueKind.String || !ResearchCatalog.IsValidId(pair.Name) ||
                !ResearchCatalog.IsValidId(pair.Value.GetString()))
                throw new InvalidDataException($"Invalid DM network key or legacy domain '{pair.Name}'.");
            if (!mapping.TryAdd(pair.Name, pair.Value.GetString()!))
                throw new InvalidDataException($"Duplicate or fixed legacy domain '{pair.Name}'.");
        }
    }
    if (mapping.Values.Distinct(StringComparer.Ordinal).Count() != mapping.Count)
        throw new InvalidDataException("Each legacy web must map to a distinct DM research network.");
    var missing = storages.Select(storage => storage.Domain).Distinct(StringComparer.Ordinal)
        .Where(domain => !mapping.ContainsKey(domain)).Order(StringComparer.Ordinal).ToArray();
    if (missing.Length != 0)
        throw new InvalidDataException($"Specify these legacy domains in domain-map.json: {string.Join(", ", missing)}.");
    return mapping;
}

sealed record WebSnapshot(IReadOnlyDictionary<string, string> PointsMilli, IReadOnlyList<string> Unlocked,
    IReadOnlyDictionary<string, SortedDictionary<string, long>> Boosts);
sealed record DiskSnapshot(string SourceDomain, long Version, string CatalogHash, IReadOnlyList<string> Unlocked,
    IReadOnlyDictionary<string, Dictionary<string, long>> Boosts);
sealed record MigrationSnapshot(int Version, Guid Round, IReadOnlyDictionary<string, WebSnapshot> Webs,
    IReadOnlyDictionary<string, DiskSnapshot> Disks);
