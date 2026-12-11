using System.Runtime.CompilerServices;
using System.Text.Json;

// The depot is discovered independently from targets, inventory and other UI
// readers. Unknown or ambiguous instruction shapes never fall back to offsets.
internal static class CollectionDepotLayoutResolver
{
    internal sealed record Resolved(CollectionLayoutResolver.Surface Surface, CollectionDepotMemoryLayout Layout)
    {
        internal IdentityResolver.Resolved Image => Surface.Image;
        internal void VerifyLoaded(Func<ulong, int, byte[]> read, ulong image) => Surface.VerifyLoaded(read, image);
    }
    private sealed record Result(Resolved? Value, string? Error);
    private static readonly ConditionalWeakTable<IdentityResolver.Resolved, Result> Cache = new();
    private static readonly object Sync = new();
    internal static readonly CollectionLayoutResolver.Definition[] Patterns = Load();
    private static CollectionLayoutResolver.Definition[] Load()
    {
        using var stream = typeof(CollectionDepotLayoutResolver).Assembly.GetManifestResourceStream("TeamBar.CollectionDepotPatterns.json")
            ?? throw new InvalidDataException("Collection Depot reader definitions are missing.");
        return JsonSerializer.Deserialize<CollectionLayoutResolver.Definition[]>(stream)
            ?? throw new InvalidDataException("Invalid Collection Depot reader definitions.");
    }
    internal static Resolved FileLayout(string path) => ForImage(IdentityResolver.FileLayout(path));
    internal static Resolved ForImage(IdentityResolver.Resolved image)
    {
        lock (Sync)
        {
            if (!Cache.TryGetValue(image, out var result))
            {
                try { result = new(Resolve(image), null); }
                catch (InvalidDataException e) { result = new(null, e.Message); }
                Cache.Add(image, result);
            }
            return result.Value ?? throw new InvalidDataException(result.Error);
        }
    }
    internal static Resolved Resolve(IdentityResolver.Resolved image)
    {
        var fields = new Dictionary<string, uint> { ["PcRoot"] = image.Fields["PcRoot"] };
        var evidence = new List<IdentityResolver.Evidence>();
        foreach (var definition in CollectionLayoutResolver.Patterns.Groups["item"]
            .Concat(CollectionLayoutResolver.Patterns.Groups["window"]).Concat(Patterns))
        {
            var hit = CollectionLayoutResolver.Match(image, definition, fields, "CollectionDepotWnd");
            foreach (var field in hit.Fields) fields[field.Key] = field.Value;
            evidence.Add(hit.Evidence);
        }
        fields["ItemVtable"] = CollectionLayoutResolver.FindItemVtable(image, fields["Getter"]);
        foreach (var rule in CollectionLayoutResolver.Patterns.Equal.Where(r => r.Group is "item" or "window"))
            if ((ulong)fields[rule.Left] + rule.Add != fields[rule.Right])
                throw new InvalidDataException("Collection Depot item/window evidence disagrees.");
        CollectionLayoutResolver.Validate(image, "item", fields);
        CollectionLayoutResolver.Validate(image, "window", fields);
        if (fields["Root"] != fields["RootAgain"]
            || fields["Count"] != fields["Map"] + 8 || fields["Head"] != fields["Map"] + 16
            || fields["Buckets"] != fields["Map"] + 32 || fields["BucketCount"] != fields["Map"] + 40
            || !CollectionLayoutResolver.NamedWindow(image, fields["LoadingName"], "CD_ScreenHideList")
            || !CollectionLayoutResolver.NamedWindow(image, fields["CountFormat"], "%d / %d"))
            throw new InvalidDataException("Collection Depot layout evidence disagrees.");
        void Bounds(uint size, params (string Key, uint Length)[] members)
        {
            if (size is < 0x40 or > 0x10000) throw new InvalidDataException("Collection Depot allocation is outside bounds.");
            var sorted = members.Select(m => (Offset: fields[m.Key], m.Length)).OrderBy(m => m.Offset).ToArray();
            for (int i = 0; i < sorted.Length; i++)
                if (sorted[i].Offset < 8 || (ulong)sorted[i].Offset + sorted[i].Length > size
                    || i > 0 && (ulong)sorted[i - 1].Offset + sorted[i - 1].Length > sorted[i].Offset)
                    throw new InvalidDataException("Collection Depot members overlap or exceed their allocation.");
        }
        Bounds(fields["WindowSize"], ("Map", 48), ("LoadingWindow", 8), ("Visible", 1));
        Bounds(0x10000, ("InstanceId", 4), ("Definition", 8), ("PreferredDefinition", 8), ("Quantity", 4));
        Bounds(0x10000, ("Loaded", 1), ("Capacity", 4));
        if ((fields["Map"] & 7) != 0 || (fields["LoadingWindow"] & 7) != 0 || (fields["Capacity"] & 3) != 0)
            throw new InvalidDataException("Collection Depot members are unaligned.");
        var surface = new CollectionLayoutResolver.Surface(image, fields, evidence.ToArray(),
            [(fields["WindowVtable"], 1), (fields["MapVtable"], 1), (fields["ItemVtable"], 6)]);
        return new(surface, new(fields["Root"], fields["WindowVtable"], fields["Visible"], fields["LoadingWindow"],
            fields["Loaded"], fields["Capacity"], fields["Map"], fields["MapVtable"], fields["Quantity"], surface.Item));
    }
}
