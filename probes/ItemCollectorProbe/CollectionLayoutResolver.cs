using System.Runtime.CompilerServices;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Text.Json;

// Resolve reviewed instruction shapes, never scan process memory for plausible data.
// A new executable hash alone neither enables nor disables a collection surface.
internal static class CollectionLayoutResolver
{
    internal sealed record Definition(string Id, string Pattern, Dictionary<string, int[]> Fields, string? Owner = null);
    internal sealed record Equality(string Group, string Left, string Right, uint Add);
    internal sealed record Manifest(Dictionary<string, Definition[]> Groups, Equality[] Equal);
    internal static readonly Manifest Patterns = Load();
    private static Manifest Load()
    {
        using var stream = typeof(CollectionLayoutResolver).Assembly.GetManifestResourceStream("TeamBar.CollectionPatterns.json")
            ?? throw new InvalidDataException("Collection reader definitions are missing.");
        return JsonSerializer.Deserialize<Manifest>(stream) ?? throw new InvalidDataException("Invalid collection reader definitions.");
    }
    internal sealed record Surface(IdentityResolver.Resolved Image, Dictionary<string, uint> Fields,
        IdentityResolver.Evidence[] Evidence, (uint Rva, int Entries)[] Tables)
    {
        internal ItemDefinitionLayout Definition => Evidence.Any(e => e.Id == "item-definition-schema")
            ? ItemDefinitionLayout.Live with { ReadExtended = true }
            : throw new InvalidDataException("Extended item details require the complete definition schema.");
        internal ItemMemoryLayout Item => new(Fields["InstanceId"], Fields["Definition"], Fields["PreferredDefinition"], Fields["ItemVtable"], true);
        internal InspectionMemoryLayout Inspection => new(Fields["ManagerRoot"], Fields["ManagerVtable"], Fields["WindowVtable"], Fields["WindowIndex"], Fields["ItemReference"]);
        internal InventoryMemoryLayout Inventory => new(Fields["ProfileContainer"], Fields["ChildContainer"], Item);
        internal LiveRecipeMemoryLayout Recipe => new(Fields["Root"], Fields["WindowVtable"], Fields["Results"], Fields["Count"],
            Fields["Container"], Fields["ContainerLocation"], Fields["Selected"], Fields["Visible"], Item);
        internal MerchantMemoryLayout Merchant => new(Fields["Root"], Fields["WindowVtable"], Fields["ActiveNpcRoot"],
            Fields["PageVtable"], Fields["ArrayVtable"], Fields["Pages"], Fields["Visible"], Fields["StockQuantity"], Item);
        internal AdvancedLootMemoryLayout Loot => new(Fields["Root"], Fields["WindowVtable"], Fields["Lists"], Fields["ListVtable"], Fields["SourceVtable"]);
        internal void VerifyLoaded(Func<ulong, int, byte[]> read, ulong imageBase)
        {
            Image.VerifyLoaded(read, imageBase);
            foreach (var e in Evidence)
                if (!read(imageBase + e.Rva, e.Bytes.Length).AsSpan().SequenceEqual(e.Bytes))
                    throw new InvalidDataException($"Loaded collection code changed ({e.Id}). Nothing was accepted.");
            ulong preferred = PreferredBase(Image);
            foreach (var (rva, entries) in Tables)
            {
                byte[] disk = Image.FileBytes(rva, entries * 8), loaded = read(imageBase + rva, entries * 8);
                if (loaded.Length != disk.Length) throw new InvalidDataException("Incomplete collection metadata.");
                for (int i = 0; i < disk.Length; i += 8)
                    if (BitConverter.ToUInt64(loaded, i) != imageBase + BitConverter.ToUInt64(disk, i) - preferred)
                        throw new InvalidDataException("Loaded collection object metadata differs from the executable.");
            }
        }
    }
    internal sealed record Resolved(IdentityResolver.Resolved Image, Dictionary<CollectorCapability, Surface> Surfaces,
        Dictionary<CollectorCapability, string> Errors)
    {
        internal CollectorCapability Capabilities => Surfaces.Keys.Aggregate(CollectorCapability.None, (a, b) => a | b);
        internal Surface Require(CollectorCapability capability) => Surfaces.TryGetValue(capability, out var surface) ? surface
            : throw new InvalidDataException(Errors.GetValueOrDefault(capability, "Collection layout is unavailable."));
    }
    private sealed record Group(Dictionary<string, uint> Fields, IdentityResolver.Evidence[] Evidence);
    private static readonly object Sync = new();
    private static readonly ConditionalWeakTable<IdentityResolver.Resolved, Resolved> Cache = new();
    internal static Resolved ForImage(IdentityResolver.Resolved image)
    {
        lock (Sync)
        {
            if (Cache.TryGetValue(image, out var found)) return found;
            var result = Resolve(image); Cache.Add(image, result); return result;
        }
    }
    internal static Resolved Resolve(IdentityResolver.Resolved image)
    {
        var surfaces = new Dictionary<CollectorCapability, Surface>();
        var errors = new Dictionary<CollectorCapability, string>();
        var groups = new Dictionary<string, Group>();
        var failures = new Dictionary<string, string>();
        Group ResolveGroup(string name)
        {
            if (groups.TryGetValue(name, out var prior)) return prior;
            if (failures.TryGetValue(name, out var failure)) throw new InvalidDataException(failure);
            try
            {
                var fields = new Dictionary<string, uint>();
                var evidence = new List<IdentityResolver.Evidence>();
                void Depend(string dependency)
                {
                    var resolved = ResolveGroup(dependency);
                    foreach (var field in resolved.Fields) fields.Add(field.Key, field.Value);
                    evidence.AddRange(resolved.Evidence);
                }
                if (name is "inventory" or "inspection" or "recipe" or "merchant") Depend("item");
                if (name is "recipe" or "merchant") Depend("window");
                if (name == "inventory")
                {
                    fields["ProfileHelper"] = image.Fields["ProfileHelper"];
                    fields["ChildGetter"] = Function(image, fields["ItemVtable"]);
                    if (Function(image, fields["ItemVtable"] + 8) != fields["ChildGetter"])
                        throw new InvalidDataException("Item container getters disagree.");
                }
                foreach (var definition in Patterns.Groups[name])
                {
                    var hit = Match(image, definition, fields, WindowName(name));
                    evidence.Add(hit.Evidence);
                    foreach (var field in hit.Fields) fields[field.Key] = field.Value;
                }
                foreach (var rule in Patterns.Equal.Where(r => r.Group == name))
                    if ((ulong)fields[rule.Left] + rule.Add != fields[rule.Right])
                        throw new InvalidDataException($"Collection evidence disagrees ({rule.Left}, {rule.Right}).");
                if (name == "item") fields["ItemVtable"] = FindItemVtable(image, fields["Getter"]);
                Validate(image, name, fields);
                return groups[name] = new(fields, evidence.DistinctBy(e => e.Id).ToArray());
            }
            catch (InvalidDataException e) { failures[name] = e.Message; throw; }
        }
        foreach (var (name, capability) in new[] { ("inventory", CollectorCapability.Inventory), ("inspection", CollectorCapability.Inspection),
            ("recipe", CollectorCapability.Recipes), ("merchant", CollectorCapability.Merchants), ("loot", CollectorCapability.AdvancedLoot) })
        {
            try
            {
                var group = ResolveGroup(name);
                var tables = group.Fields.Where(f => f.Key.EndsWith("Vtable", StringComparison.Ordinal))
                    .Select(f => (f.Value, f.Key == "ItemVtable" ? 6 : 1)).ToArray();
                surfaces[capability] = new(image, group.Fields, group.Evidence, tables);
            }
            catch (InvalidDataException e) { errors[capability] = $"{capability} discovery is inconclusive: {e.Message}"; }
        }
        return new(image, surfaces, errors);
    }
    internal static (IdentityResolver.Evidence Evidence, Dictionary<string, uint> Fields) Match(
        IdentityResolver.Resolved image, Definition definition, Dictionary<string, uint> known, string? windowName)
    {
        byte?[] pattern = definition.Pattern.Split(' ').Select(s => s == "??" ? (byte?)null : Convert.ToByte(s, 16)).ToArray();
        var hits = new List<(IdentityResolver.Evidence, Dictionary<string, uint>)>();
        foreach (var section in image.Sections.Where(s => s.Code && s.Readable && !s.Writable))
        {
            int end = section.Raw + section.RawSize - pattern.Length;
            for (int at = section.Raw; at <= end; at++)
            {
                int next = image.Image.AsSpan(at, end - at + 1).IndexOf(pattern[0]!.Value);
                if (next < 0) break; at += next;
                bool match = true;
                for (int i = 1; i < pattern.Length && match; i++)
                    if (pattern[i] is byte b && image.Image[at + i] != b) match = false;
                if (!match) continue;
                uint rva = section.Rva + (uint)(at - section.Raw);
                if (definition.Owner is not null && !InFunction(image, known[definition.Owner], rva, pattern.Length)) continue;
                var fields = new Dictionary<string, uint>();
                foreach (var (key, operand) in definition.Fields)
                {
                    int offset = operand[0], width = operand[1], relative = operand[2];
                    long value = offset < 0 ? rva : relative != 0 ? (long)rva + relative + BitConverter.ToInt32(image.Image, at + offset)
                        : width == 1 ? (long)(sbyte)image.Image[at + offset] : BitConverter.ToUInt32(image.Image, at + offset);
                    if (value is < 0 or > uint.MaxValue || known.TryGetValue(key, out var expected) && value != expected)
                    { match = false; break; }
                    fields[key] = (uint)value;
                }
                if (!match) continue;
                // Similar constructors/managers occur throughout the UI. Their
                // string and virtual factory establish which object owns the code.
                if (fields.TryGetValue("WindowName", out var name) && windowName is not null && !NamedWindow(image, name, windowName)) continue;
                if (fields.TryGetValue("ManagerVtable", out var manager) && known.TryGetValue("ManagerCreate", out var create))
                {
                    try { if (Function(image, manager) != create) continue; }
                    catch (InvalidDataException) { continue; }
                }
                hits.Add((new(definition.Id, rva, image.Image.AsSpan(at, pattern.Length).ToArray()), fields));
                if (hits.Count > 1) break;
            }
            if (hits.Count > 1) break;
        }
        if (hits.Count != 1) throw new InvalidDataException($"{definition.Id}: {hits.Count} matching instruction sequences ({string.Join(", ", hits.Select(h => h.Item1.Rva.ToString("x")))}).");
        return hits[0];
    }
    internal static ulong PreferredBase(IdentityResolver.Resolved image) => BitConverter.ToUInt64(image.Image, BitConverter.ToInt32(image.Image, 0x3c) + 48);
    internal static bool InFunction(IdentityResolver.Resolved image, uint owner, uint rva, int length)
    {
        using var pe = new PEReader(new MemoryStream(image.Image, writable: false));
        var directory = pe.PEHeaders.PEHeader!.ExceptionTableDirectory;
        if (directory.Size is < 12 or > 4 * 1024 * 1024 || directory.Size % 12 != 0) return false;
        byte[] table = image.FileBytes((uint)directory.RelativeVirtualAddress, directory.Size);
        for (int i = 0; i < table.Length; i += 12)
            if (BitConverter.ToUInt32(table, i) == owner)
                return rva >= owner && (ulong)rva + (uint)length <= BitConverter.ToUInt32(table, i + 4);
        return false;
    }
    private static string? WindowName(string name) => name switch
    { "inspection" => "ItemDisplayWindow", "merchant" => "MerchantWnd", "recipe" => "TradeskillWnd", "loot" => "AdvancedLootWnd", _ => null };
    internal static bool NamedWindow(IdentityResolver.Resolved image, uint rva, string name) =>
        image.Contains(rva, (uint)name.Length + 1, s => s.Readable && !s.Writable && !s.Code)
        && Encoding.ASCII.GetString(image.FileBytes(rva, name.Length + 1)) == name + "\0";
    internal static uint Function(IdentityResolver.Resolved image, uint slot)
    {
        ulong value = BitConverter.ToUInt64(image.FileBytes(slot, 8)), preferred = PreferredBase(image);
        if (value < preferred || value - preferred > uint.MaxValue || !image.Contains((uint)(value - preferred), 1, s => s.Code && s.Readable && !s.Writable))
            throw new InvalidDataException("Collection vtable entry is not executable code.");
        return (uint)(value - preferred);
    }
    internal static uint FindItemVtable(IdentityResolver.Resolved image, uint getter)
    {
        ulong target = PreferredBase(image) + getter; var hits = new List<uint>();
        foreach (var section in image.Sections.Where(s => s.Readable && !s.Writable && !s.Code))
            for (int at = section.Raw + 40; at + 8 <= section.Raw + section.RawSize; at += 8)
                if (BitConverter.ToUInt64(image.Image, at) == target)
                {
                    uint table = section.Rva + (uint)(at - section.Raw) - 40;
                    bool valid = true;
                    try { for (uint i = 0; i < 6; i++) _ = Function(image, table + i * 8); }
                    catch (InvalidDataException) { valid = false; }
                    if (valid) hits.Add(table);
                }
        if (hits.Count != 1) throw new InvalidDataException("Item definition getter does not identify one vtable.");
        return hits[0];
    }
    internal static void Validate(IdentityResolver.Resolved image, string name, Dictionary<string, uint> f)
    {
        foreach (var (key, value) in f)
        {
            if (key.EndsWith("Root", StringComparison.Ordinal) || key == "Root")
            {
                if ((value & 7) != 0 || !image.Contains(value, 8, s => s.Readable && s.Writable && !s.Code))
                    throw new InvalidDataException("Collection root is outside writable image data.");
            }
            if (key.EndsWith("Vtable", StringComparison.Ordinal))
            {
                if ((value & 7) != 0 || !image.Contains(value, key == "ItemVtable" ? 48u : 8u, s => s.Readable && !s.Writable && !s.Code))
                    throw new InvalidDataException("Collection metadata is outside read-only image data.");
                _ = Function(image, value);
            }
        }
        void Bounds(uint size, params (string Key, uint Length)[] members)
        {
            if (size is < 0x40 or > 0x10000) throw new InvalidDataException("Collection allocation is outside bounds.");
            var sorted = members.Select(m => (Offset: f[m.Key], m.Length)).OrderBy(m => m.Offset).ToArray();
            for (int i = 0; i < sorted.Length; i++)
                if (sorted[i].Offset < 8 || (ulong)sorted[i].Offset + sorted[i].Length > size
                    || i > 0 && (ulong)sorted[i - 1].Offset + sorted[i - 1].Length > sorted[i].Offset)
                    throw new InvalidDataException("Collection members overlap or exceed their allocation.");
        }
        if (name == "item") Bounds(0x10000, ("InstanceId", 4), ("Definition", 8), ("PreferredDefinition", 8));
        if (name == "inventory")
        {
            Bounds(0x10000, ("InstanceId", 4), ("Definition", 8), ("PreferredDefinition", 8), ("ChildContainer", 0x28));
            if (f["ProfileContainer"] is < 8 or > 0x10000 || (f["ProfileContainer"] & 7) != 0 || (f["ChildContainer"] & 7) != 0)
                throw new InvalidDataException("Inventory container is outside bounds or unaligned.");
        }
        if (name == "window" && f["Visible"] is < 8 or > 0x10000) throw new InvalidDataException("Window visibility is outside bounds.");
        string? windowName = WindowName(name);
        if (windowName is not null)
        {
            if (!NamedWindow(image, f["WindowName"], windowName))
                throw new InvalidDataException("Collection constructor has the wrong window name.");
        }
        switch (name)
        {
            case "inspection": Bounds(f["WindowSize"], ("WindowIndex", 4), ("ItemReference", 16)); break;
            case "recipe": Bounds(f["WindowSize"], ("Visible", 1), ("Results", 800), ("Count", 4), ("Container", 16), ("ContainerLocation", 10), ("Selected", 8)); break;
            case "merchant":
                Bounds(f["WindowSize"], ("Visible", 1), ("Pages", 24));
                Bounds(0x10000, ("InstanceId", 4), ("Definition", 8), ("PreferredDefinition", 8), ("StockQuantity", 4)); break;
            case "loot": Bounds(f["WindowSize"], ("Lists", 16)); break;
        }
    }
}
