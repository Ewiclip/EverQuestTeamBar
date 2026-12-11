using System.Runtime.CompilerServices;
using System.Text.Json;

// Resolve only reviewed instructions from the selected installation. Search
// listings do not depend on inventory, target, merchant or item-instance layouts.
internal static class BazaarLayoutResolver
{
    internal sealed record Resolved(CollectionLayoutResolver.Surface Surface, BazaarMemoryLayout Layout)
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
        using var stream = typeof(BazaarLayoutResolver).Assembly.GetManifestResourceStream("TeamBar.BazaarPatterns.json")
            ?? throw new InvalidDataException("Bazaar reader definitions are missing.");
        return JsonSerializer.Deserialize<CollectionLayoutResolver.Definition[]>(stream)
            ?? throw new InvalidDataException("Invalid Bazaar reader definitions.");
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
        var fields = new Dictionary<string, uint>(); var evidence = new List<IdentityResolver.Evidence>();
        foreach (var definition in CollectionLayoutResolver.Patterns.Groups["window"].Concat(Patterns))
        {
            var hit = CollectionLayoutResolver.Match(image, definition, fields, "BazaarSearchWnd");
            foreach (var field in hit.Fields) fields[field.Key] = field.Value;
            evidence.Add(hit.Evidence);
            if (fields.TryGetValue("ArrayDelta", out uint delta))
            {
                ulong array = (ulong)fields["Count"] + delta;
                if (array > uint.MaxValue || fields.TryGetValue("ListRows", out uint existing) && existing != array)
                    throw new InvalidDataException("Bazaar list-array evidence disagrees.");
                fields["ListRows"] = (uint)array;
            }
        }
        foreach (var rule in CollectionLayoutResolver.Patterns.Equal.Where(r => r.Group == "window"))
            if ((ulong)fields[rule.Left] + rule.Add != fields[rule.Right])
                throw new InvalidDataException("Bazaar visibility evidence disagrees.");
        CollectionLayoutResolver.Validate(image, "window", fields);
        if (fields["Root"] != fields["RootAgain"] || fields["RecordStride"] != fields["RecordStrideAgain"]
            || !CollectionLayoutResolver.NamedWindow(image, fields["ListName"], "BZR_ItemList")
            || fields["StringInitBase"] != (ulong)fields["Records"] + 0xa8
            || fields["PriceAbsolute"] != (ulong)fields["Records"] + 0x8c
            || fields["NameAbsolute"] != (ulong)fields["Records"] + 0x40
            || fields["ItemIdAbsolute"] != (ulong)fields["PriceAbsolute"] + 12
            || fields["QuantityAbsolute"] != (ulong)fields["PriceAbsolute"] + 16)
            throw new InvalidDataException("Bazaar record schema disagrees with independent clear/copy instructions.");
        uint clearSlot = fields["ClearSlot"];
        if ((clearSlot & 7) != 0 || clearSlot > 0x1000
            || !image.Contains(fields["ListVtable"] + clearSlot, 8, s => s.Readable && !s.Writable && !s.Code)
            || CollectionLayoutResolver.Function(image, fields["ListVtable"] + clearSlot) != fields["ListClear"])
            throw new InvalidDataException("Bazaar list virtual method does not match the verified list implementation.");
        uint maximum = fields["MaximumResults"], stride = fields["RecordStride"], listStride = fields["ListStride"];
        if (maximum is < 1 or > 1000 || stride is < 0xa8 or > 0x1000 || listStride is < 32 or > 0x1000
            || (ulong)fields["ListData"] + 8 > listStride || fields["ListRows"] != (ulong)fields["Count"] + 8)
            throw new InvalidDataException("Bazaar result limits are unsupported.");
        void Bounds(uint size, params (uint Offset, ulong Length)[] members)
        {
            if (size is < 0x40 or > 0x10000) throw new InvalidDataException("Bazaar allocation is unsupported.");
            var sorted = members.OrderBy(m => m.Offset).ToArray();
            for (int i = 0; i < sorted.Length; i++)
                if (sorted[i].Offset < 8 || sorted[i].Offset + sorted[i].Length > size
                    || i > 0 && sorted[i - 1].Offset + sorted[i - 1].Length > sorted[i].Offset)
                    throw new InvalidDataException("Bazaar fields overlap or exceed their allocation.");
        }
        Bounds(fields["WindowSize"], (fields["Visible"], 1), (fields["Ready"], 1), (fields["QueryStamp"], 4),
            (fields["Records"], (ulong)maximum * stride), (fields["List"], 8));
        Bounds(0x10000, (fields["Count"], 4), (fields["ListRows"], 8));
        if ((fields["List"] & 7) != 0 || (fields["ListRows"] & 7) != 0 || (fields["Count"] & 3) != 0)
            throw new InvalidDataException("Bazaar fields are unaligned.");
        var surface = new CollectionLayoutResolver.Surface(image, fields, evidence.ToArray(),
            [(fields["WindowVtable"], 1), (fields["ListVtable"], 1), (fields["ListVtable"] + clearSlot, 1)]);
        return new(surface, new(fields["Root"], fields["WindowVtable"], fields["Visible"], fields["Ready"], fields["QueryStamp"],
            fields["List"], fields["ListVtable"], fields["Count"], fields["ListRows"], checked((int)listStride), fields["ListData"],
            fields["Records"], checked((int)stride), checked((int)maximum), checked((int)(fields["NameAbsolute"] - fields["Records"])),
            0, checked((int)(fields["ItemIdAbsolute"] - fields["Records"])), checked((int)(fields["QuantityAbsolute"] - fields["Records"])),
            checked((int)(fields["PriceAbsolute"] - fields["Records"]))));
    }
}
