internal sealed record CollectionDepotEntry(int ItemId, string Name, int Quantity);
internal sealed record CollectionDepotCapture(DateTimeOffset ObservedAtUtc, string ClientChannel, string BuildSha256,
    string CharacterName, string CharacterClass, bool IsOpen, bool Complete, int ReportedItemCount,
    CollectionDepotEntry[] Items, string? ServerName = null);
internal sealed record CollectionDepotMemoryLayout(ulong WindowRoot, ulong WindowVtable, ulong Visible,
    ulong LoadingWindow, ulong Loaded, ulong Capacity, ulong Map, ulong MapVtable, ulong Quantity, ItemMemoryLayout Item);
internal sealed record CollectionDepotState(CharacterIdentity Character, bool IsOpen, bool Complete,
    int ReportedItemCount, CollectionDepotEntry[] Items);

internal static class CollectionDepotDecoder
{
    // This is the complete loaded depot map, not the filtered/visible list. Node
    // links and item-reference positions are covered by insert/clear signatures.
    internal const int MaxItems = 20_000;
    internal const string Decoder = "live-collection-depot-1";
    internal static CollectionDepotCapture Capture(int pid, long? expectedStartedUtcTicks = null, CollectorBuild? build = null)
    {
        build ??= CollectorBuild.ForClient(CollectorIdentity.Read(pid));
        build.Require(CollectorCapability.CollectionDepot);
        using var session = new IdentityResolver.Session(pid, expectedStartedUtcTicks);
        if (session.Resolved.Hash != build.BuildSha256) throw new InvalidDataException("Collection Depot build changed.");
        var resolved = CollectionDepotLayoutResolver.ForImage(session.Resolved);
        resolved.VerifyLoaded(session.Memory.Read, session.Memory.Base);
        var state = ReadStable(session.Memory.Read, session.Memory.Base, session.Layout, resolved.Layout);
        resolved.VerifyLoaded(session.Memory.Read, session.Memory.Base);
        session.Verify();
        return new(DateTimeOffset.UtcNow, "Live", build.BuildSha256, state.Character.Name, state.Character.Class,
            state.IsOpen, state.Complete, state.ReportedItemCount, state.Items);
    }
    private sealed record StableState(CollectionDepotState State, Identity.Snapshot Identity, ulong Window,
        ulong LoadingWindow, string MapHash, string RowsHash);
    internal static CollectionDepotState ReadStable(Func<ulong, int, byte[]> read, ulong image,
        IdentityLayout identity, CollectionDepotMemoryLayout layout) =>
        ObservedSurfaceReader.Stable(() => Decode(read, image, identity, layout)).State;
    private static StableState Decode(Func<ulong, int, byte[]> read, ulong image,
        IdentityLayout identityLayout, CollectionDepotMemoryLayout layout)
    {
        var r = new ObservedSurfaceReader(read, image, 16 * 1024 * 1024);
        var identity = Identity.Decode(r.Read, image, identityLayout);
        ulong window = r.U64(image + layout.WindowRoot);
        byte Bool(ulong address)
        {
            byte value = r.Read(address, 1)[0];
            return value <= 1 ? value : throw new InvalidDataException("Invalid Collection Depot state flag.");
        }
        void SameIdentity()
        {
            if (Identity.Decode(r.Read, image, identityLayout) != identity)
                throw new InvalidDataException("Character changed during Collection Depot reading.");
        }
        StableState Incomplete(bool open, ulong loading = 0)
        {
            SameIdentity();
            if (r.U64(image + layout.WindowRoot) != window)
                throw new InvalidDataException("Collection Depot window changed.");
            return new(new(identity.Character, open, false, 0, []), identity, window, loading, "", "");
        }
        if (window == 0) return Incomplete(false);
        if (r.Root(layout.WindowRoot, layout.WindowVtable) != window) throw new InvalidDataException("Collection Depot window changed.");
        if (Bool(window + layout.Visible) == 0) return Incomplete(false);
        ulong loadingWindow = ObservedSurfaceReader.Pointer(r.U64(window + layout.LoadingWindow));
        byte loadingVisible = Bool(loadingWindow + layout.Visible), loaded = Bool(identity.Pc + layout.Loaded);
        if (loadingVisible != 0 || loaded == 0) return Incomplete(true, loadingWindow);
        int capacity = r.I32(identity.Pc + layout.Capacity);
        if (capacity is < 1 or > MaxItems) throw new InvalidDataException("Collection Depot capacity is unsupported.");
        byte[] header = r.Read(window + layout.Map, 48);
        ulong count = BitConverter.ToUInt64(header, 8), head = BitConverter.ToUInt64(header, 16), tail = BitConverter.ToUInt64(header, 24);
        if (BitConverter.ToUInt64(header) != image + layout.MapVtable || count > (ulong)capacity
            || (count == 0 && (head != 0 || tail != 0)))
            throw new InvalidDataException("Collection Depot contents are incomplete or unsupported.");
        var items = new List<CollectionDepotEntry>();
        var visited = new HashSet<ulong>(); var itemIds = new HashSet<int>();
        var references = new List<string>(); ulong previous = 0, node = head;
        while (node != 0)
        {
            node = ObservedSurfaceReader.Pointer(node);
            if (!visited.Add(node) || (ulong)items.Count >= count) throw new InvalidDataException("Collection Depot list contains a cycle or excess rows.");
            byte[] row = r.Read(node, 48);
            ulong itemPointer = ObservedSurfaceReader.Pointer(BitConverter.ToUInt64(row, 8));
            if (BitConverter.ToUInt64(row, 40) != previous) throw new InvalidDataException("Collection Depot list links disagree.");
            var item = r.ItemIdentity(itemPointer, layout.Item);
            int quantity = r.I32(itemPointer + layout.Quantity);
            if (BitConverter.ToInt32(row) != item.ItemId || !itemIds.Add(item.ItemId) || quantity < 1
                || r.I32(itemPointer + layout.Quantity) != quantity || r.ItemIdentity(itemPointer, layout.Item) != item)
                throw new InvalidDataException("Collection Depot item identity or quantity changed.");
            r.Unchanged(node, row);
            items.Add(new(item.ItemId, item.Name, quantity));
            references.Add($"{node:x}:{itemPointer:x}:{item.Definition:x}:{Convert.ToHexString(row)}");
            previous = node; node = BitConverter.ToUInt64(row, 32);
        }
        if ((ulong)items.Count != count || previous != tail) throw new InvalidDataException("Collection Depot list is incomplete.");
        r.Unchanged(window + layout.Map, header);
        if (Bool(window + layout.Visible) != 1 || Bool(loadingWindow + layout.Visible) != 0
            || Bool(identity.Pc + layout.Loaded) != 1 || r.I32(identity.Pc + layout.Capacity) != capacity
            || r.U64(window + layout.LoadingWindow) != loadingWindow || r.Root(layout.WindowRoot, layout.WindowVtable) != window)
            throw new InvalidDataException("Collection Depot changed while reading. Wait for loading to finish.");
        SameIdentity();
        return new(new(identity.Character, true, true, checked((int)count), items.OrderBy(i => i.ItemId).ToArray()),
            identity, window, loadingWindow, Convert.ToHexString(header), CollectorFormat.Hash(references));
    }
}
