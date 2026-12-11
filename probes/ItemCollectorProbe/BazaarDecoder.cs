internal sealed record BazaarEntry(int ListingIndex, int ItemId, string Name, int Quantity, long PriceCopper,
    string? TraderName = null);
internal sealed record BazaarCapture(DateTimeOffset ObservedAtUtc, string ClientChannel, string BuildSha256,
    string CharacterName, string CharacterClass, bool IsOpen, bool Complete, int ReportedResultCount, BazaarEntry[] Items);
internal sealed record BazaarMemoryLayout(ulong WindowRoot, ulong WindowVtable, ulong Visible, ulong Ready, ulong QueryStamp,
    ulong List, ulong ListVtable, ulong Count, ulong ListRows, int ListStride, ulong ListData,
    ulong Records, int RecordStride, int MaximumResults, int Name, int Trader, int ItemId, int Quantity, int Price);
internal sealed record BazaarState(CharacterIdentity Character, bool IsOpen, bool Complete, int ReportedResultCount, BazaarEntry[] Items);

internal static class BazaarDecoder
{
    internal static BazaarCapture Capture(int pid, long? expectedStartedUtcTicks = null, CollectorBuild? build = null)
    {
        build ??= CollectorBuild.ForClient(CollectorIdentity.Read(pid));
        build.Require(CollectorCapability.Bazaar);
        using var session = new IdentityResolver.Session(pid, expectedStartedUtcTicks);
        if (session.Resolved.Hash != build.BuildSha256) throw new InvalidDataException("Bazaar client build changed.");
        var resolved = BazaarLayoutResolver.ForImage(session.Resolved);
        resolved.VerifyLoaded(session.Memory.Read, session.Memory.Base);
        var state = ReadStable(session.Memory.Read, session.Memory.Base, session.Layout, resolved.Layout);
        resolved.VerifyLoaded(session.Memory.Read, session.Memory.Base); session.Verify();
        return new(DateTimeOffset.UtcNow, "Live", build.BuildSha256, state.Character.Name, state.Character.Class,
            state.IsOpen, state.Complete, state.ReportedResultCount, state.Items);
    }
    private sealed record StableState(BazaarState State, Identity.Snapshot Identity, ulong Window, ulong List,
        ulong Rows, int QueryStamp, string RowHash);
    internal static BazaarState ReadStable(Func<ulong, int, byte[]> read, ulong image, IdentityLayout identity,
        BazaarMemoryLayout layout) => ObservedSurfaceReader.Stable(() => Decode(read, image, identity, layout)).State;
    private static StableState Decode(Func<ulong, int, byte[]> read, ulong image, IdentityLayout identityLayout, BazaarMemoryLayout layout)
    {
        var r = new ObservedSurfaceReader(read, image);
        var identity = Identity.Decode(r.Read, image, identityLayout);
        ulong window = r.U64(image + layout.WindowRoot);
        byte Flag(ulong a) => r.Read(a, 1)[0] is var value && value <= 1 ? value : throw new InvalidDataException("Unsupported Bazaar state flag.");
        void VerifyIdentity()
        {
            if (Identity.Decode(r.Read, image, identityLayout) != identity || r.U64(image + layout.WindowRoot) != window)
                throw new InvalidDataException("Bazaar character or window changed.");
        }
        StableState Incomplete(bool open)
        {
            VerifyIdentity();
            return new(new(identity.Character, open, false, 0, []), identity, window, 0, 0, 0, "");
        }
        if (window == 0) return Incomplete(false);
        if (r.Root(layout.WindowRoot, layout.WindowVtable) != window) throw new InvalidDataException("Bazaar window changed.");
        if (Flag(window + layout.Visible) == 0) return Incomplete(false);
        if (Flag(window + layout.Ready) == 0) return Incomplete(true);
        int queryStamp = r.I32(window + layout.QueryStamp);
        ulong list = ObservedSurfaceReader.Pointer(r.U64(window + layout.List));
        if (r.U64(list) != image + layout.ListVtable) throw new InvalidDataException("Unsupported Bazaar list type.");
        int count = r.I32(list + layout.Count);
        if (count < 0 || count > layout.MaximumResults) throw new InvalidDataException("Bazaar result count is unsupported.");
        ulong rows = r.U64(list + layout.ListRows);
        if (count > 0) rows = ObservedSurfaceReader.Pointer(rows);
        var entries = new List<BazaarEntry>(); var indices = new HashSet<int>(); var stableRows = new List<string>();
        for (int i = 0; i < count; i++)
        {
            ulong address = rows + (ulong)(i * layout.ListStride) + layout.ListData;
            ulong index = r.U64(address);
            if (index >= (ulong)layout.MaximumResults || !indices.Add((int)index))
                throw new InvalidDataException("Bazaar listing indices are invalid or duplicated.");
            ulong recordAddress = window + layout.Records + index * (ulong)layout.RecordStride;
            byte[] record = r.Read(recordAddress, layout.RecordStride);
            string name = ObservedSurfaceReader.Text(record, layout.Name, 64);
            string? trader = record[layout.Trader] == 0 ? null : ObservedSurfaceReader.Text(record, layout.Trader, 64);
            int id = BitConverter.ToInt32(record, layout.ItemId), quantity = BitConverter.ToInt32(record, layout.Quantity);
            long price = BitConverter.ToUInt32(record, layout.Price);
            if (id is < 1 or > 10_000_000 || quantity < 1 || price <= 0)
                throw new InvalidDataException("Bazaar listing identity, quantity or price is invalid.");
            r.Unchanged(recordAddress, record);
            if (r.U64(address) != index) throw new InvalidDataException("Bazaar results are being sorted or refreshed.");
            entries.Add(new((int)index, id, name, quantity, price, trader));
            stableRows.Add(Convert.ToHexString(record));
        }
        if (Flag(window + layout.Visible) != 1 || Flag(window + layout.Ready) != 1
            || r.I32(window + layout.QueryStamp) != queryStamp || r.U64(window + layout.List) != list || r.U64(list) != image + layout.ListVtable
            || r.I32(list + layout.Count) != count || r.U64(list + layout.ListRows) != rows)
            throw new InvalidDataException("Bazaar search changed while reading.");
        VerifyIdentity();
        return new(new(identity.Character, true, true, count, entries.ToArray()), identity, window, list, rows, queryStamp, CollectorFormat.Hash(stableRows));
    }
}
