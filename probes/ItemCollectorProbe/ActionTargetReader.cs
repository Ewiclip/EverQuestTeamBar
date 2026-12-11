using System.Runtime.CompilerServices;

internal sealed record ActionTargetMemoryLayout(ulong SpawnManagerRoot, ulong MasterId);

// Read-only ownership checks for button actions and NPC collection. The
// signatures describe two independent owner lookups and the game's ID-table
// schema. They are resolved in each running installation, never at fixed RVAs.
// Reviewed against the 2026-11-12 client: owner-chain RVA 0x329360 and
// owner/pet cross-check RVA 0x31189c agree on MasterID; the ID lookup at
// 0x31e120 establishes the table/node layout. The current eqlib PlayerClient
// declarations corroborate the member meanings; these addresses are evidence,
// not runtime constants. No native game function is invoked.
internal static class ActionTargetReader
{
    internal sealed record Resolved(ActionTargetMemoryLayout Layout, IdentityResolver.Evidence[] Evidence)
    {
        internal void VerifyLoaded(Func<ulong, int, byte[]> read, ulong image)
        {
            foreach (var item in Evidence)
                if (!read(image + item.Rva, item.Bytes.Length).AsSpan().SequenceEqual(item.Bytes))
                    throw new InvalidDataException("The running client differs from the pet ownership reader.");
        }
    }
    internal sealed record Definition(string Id, string Pattern);
    internal static readonly Definition[] Definitions =
    [
        new("owner-chain", "48 8b 0d ?? ?? ?? ?? 8b 93 ?? ?? ?? ?? 48 8b 01 ff 50 10 48 85 c0 74 28 8b 88 ?? ?? ?? ?? 3b 8b ?? ?? ?? ?? 74 1a 48 8b d8 8b f9 8b 05 ?? ?? ?? ?? ff c0 89 05 ?? ?? ?? ?? 83 f8 06 7c c2 eb 06"),
        new("owner-pet", "48 8b 0d ?? ?? ?? ?? 8b 97 ?? ?? ?? ?? 48 8b 01 ff 50 10 48 85 c0 74 28 8b 8f ?? ?? ?? ?? 39 88 ?? ?? ?? ?? 74 0e 38 9f ?? ?? ?? ?? 8b 1d ?? ?? ?? ?? 74 06 8b 1d ?? ?? ?? ?? 8b b0 ?? ?? ?? ??"),
        // Fixed operands below describe the validated table: manager+0x28,
        // buckets+0, count+8, node key+0, spawn+8 and next+0x10.
        new("spawn-id-table", "48 83 ec 28 45 33 c9 44 8b d2 85 d2 0f 84 94 00 00 00 48 8b 49 28 33 d2 41 8b c2 48 89 5c 24 20 f7 71 08 48 8b 09 48 8b 1c d1 48 85 db 74 0f 90 44 39 13 74 16 48 8b 5b 10 48 85 db 75 f2 48 8b 5c 24 20 49 8b c1 48 83 c4 28 c3 48 83 c3 08 74 ed 4d 85 c9 75 e8 48 8b 0b 48 8b 01 ff 90 88 00 00 00 4c 8b c8 48 85 c0 75 2a")
    ];
    // Cache immutable file-layout failures as well as successes. An unsupported
    // client must not rescan its executable on every collection poll. Loaded
    // instructions and live target/owner data are still verified for each read.
    private static readonly ConditionalWeakTable<IdentityResolver.Resolved, Lazy<Resolved>> Cache = new();
    internal static Resolved For(TargetLayoutResolver.Resolved target)
    {
        uint spawnId = target.Fields["SpawnId"];
        return Cache.GetValue(target.Image, image => new(() => Resolve(image, spawnId))).Value;
    }
    internal static Resolved Resolve(IdentityResolver.Resolved image, uint spawnId)
    {
        var evidence = new List<IdentityResolver.Evidence>();
        foreach (var definition in Definitions)
        {
            byte?[] pattern = definition.Pattern.Split(' ').Select(s => s == "??" ? (byte?)null : Convert.ToByte(s, 16)).ToArray();
            var hits = new List<IdentityResolver.Evidence>();
            foreach (var section in image.Sections.Where(s => s.Readable && s.Code && !s.Writable))
            {
                int end = section.Raw + section.RawSize - pattern.Length;
                for (int at = section.Raw; at <= end; at++)
                {
                    int next = image.Image.AsSpan(at, end - at + 1).IndexOf(pattern[0]!.Value);
                    if (next < 0) break; at += next;
                    if (!pattern.Select((value, i) => value is null || image.Image[at + i] == value).All(match => match)) continue;
                    hits.Add(new(definition.Id, section.Rva + (uint)(at - section.Raw), image.Image.AsSpan(at, pattern.Length).ToArray()));
                    if (hits.Count > 1) break;
                }
                if (hits.Count > 1) break;
            }
            if (hits.Count != 1) throw new InvalidDataException($"Pet ownership reader resolution is inconclusive ({definition.Id}: {hits.Count} matches).");
            evidence.Add(hits[0]);
        }
        uint Member(IdentityResolver.Evidence e, int at) => BitConverter.ToUInt32(e.Bytes, at);
        ulong Root(IdentityResolver.Evidence e) => checked((ulong)((long)e.Rva + 7 + BitConverter.ToInt32(e.Bytes, 3)));
        var chain = evidence[0]; var pet = evidence[1];
        ulong root = Root(chain), master = Member(chain, 9);
        if (Root(pet) != root || Member(pet, 9) != master || Member(chain, 26) != Member(chain, 32)
            || Member(chain, 26) != Member(pet, 26) || master is < 0x138 or > 0x10000 || (master & 3) != 0
            || root > uint.MaxValue || (root & 7) != 0 || !image.Contains((uint)root, 8, s => s.Readable && s.Writable && !s.Code))
            throw new InvalidDataException("Independent pet ownership references disagree or exceed their bounds.");
        // The shared target resolver independently derives the spawn ID member.
        if (spawnId != Member(chain, 26))
            throw new InvalidDataException("Pet ownership and target spawn identities disagree.");
        return new(new(root, master), evidence.ToArray());
    }
    internal static bool? IsPlayerPet(Func<ulong, int, byte[]> read, ulong image, TargetMemoryLayout target,
        ActionTargetMemoryLayout ownership, ulong local, ulong selected)
    {
        var r = new ObservedSurfaceReader(read, image, 256 * 1024);
        var observations = new List<(ulong Address, byte[] Bytes)>();
        byte[] Remember(ulong address, int count)
        { byte[] bytes = r.Read(address, count); observations.Add((address, bytes)); return bytes; }
        ulong U64(ulong address) => BitConverter.ToUInt64(Remember(address, 8));
        uint U32(ulong address) => BitConverter.ToUInt32(Remember(address, 4));
        (uint Id, byte Type, uint Master) Spawn(ulong pointer)
        {
            ObservedSurfaceReader.Pointer(pointer);
            if (U64(pointer) != image + target.SpawnVtable) throw new InvalidDataException("Unsupported pet owner object.");
            uint id = U32(pointer + target.SpawnId);
            byte type = Remember(pointer + target.Identity.PlayerType, 1)[0];
            if (id == 0 || type is not (0 or 1)) throw new InvalidDataException("Pet owner is unavailable or no longer alive.");
            return (id, type, U32(pointer + ownership.MasterId));
        }
        bool? result;
        var first = Spawn(selected);
        if (first.Type != 1) result = false;
        else if (first.Master == 0) result = false;
        else
        {
            ulong manager = ObservedSurfaceReader.Pointer(U64(image + ownership.SpawnManagerRoot));
            ulong table = ObservedSurfaceReader.Pointer(U64(manager + 0x28));
            ulong buckets = ObservedSurfaceReader.Pointer(U64(table));
            uint count = U32(table + 8);
            if (count is < 1 or > 65536) throw new InvalidDataException("Pet owner lookup is unavailable.");
            ulong Lookup(uint id)
            {
                ulong node = U64(buckets + (id % count) * 8);
                var seen = new HashSet<ulong>(); ulong found = 0;
                while (node != 0)
                {
                    ObservedSurfaceReader.Pointer(node);
                    if (!seen.Add(node) || seen.Count > 128) throw new InvalidDataException("Pet owner lookup changed or exceeded its bounds.");
                    uint key = U32(node); ulong value = U64(node + 8), next = U64(node + 0x10);
                    if (key == id)
                    {
                        var spawn = Spawn(value);
                        if (spawn.Id != id || found != 0) throw new InvalidDataException("Pet owner lookup is ambiguous.");
                        found = value;
                    }
                    node = next;
                }
                return found;
            }
            var player = Spawn(local);
            if (player.Type != 0 || Lookup(player.Id) != local || Lookup(first.Id) != selected)
                throw new InvalidDataException("Pet owner lookup does not match the selected game session.");
            var ids = new HashSet<uint> { first.Id };
            uint master = first.Master; result = null;
            for (int depth = 0; depth < 6; depth++)
            {
                if (!ids.Add(master)) break;
                ulong owner = Lookup(master);
                if (owner == 0) break;
                var spawn = Spawn(owner);
                if (spawn.Type == 0) { result = true; break; }
                if (spawn.Master == 0) { result = false; break; }
                master = spawn.Master;
            }
        }
        foreach (var (address, bytes) in observations) r.Unchanged(address, bytes);
        return result;
    }
}
