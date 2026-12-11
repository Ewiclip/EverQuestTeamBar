using System.Text;

internal static class CollectionDepotDecoderTests
{
    internal static object Run()
    {
        var checks = new List<string>();
        void Test(string name, Action action) { action(); checks.Add(name); }
        void Check(bool valid) { if (!valid) throw new InvalidOperationException("Collection Depot assertion failed."); }
        void Reject(Action action)
        { try { action(); } catch (InvalidDataException) { return; } throw new InvalidOperationException("Invalid depot capture was accepted."); }
        Test("Full map yields quantities for every row without reading the filtered list", () =>
        {
            var f = new Fixture(); var result = f.Capture();
            Check(result.Complete && result.IsOpen && result.ReportedItemCount == 2
                && result.Items.SequenceEqual(new[] { new CollectionDepotEntry(1001, "Fixture collectible one", 44), new CollectionDepotEntry(1002, "Fixture collectible two", 9) }));
        });
        Test("Closed, absent and loading windows cannot export cached rows", () =>
        {
            foreach (int state in new[] { 0, 1, 2, 3 })
            {
                var f = new Fixture();
                if (state == 0) f.M.U64(Fixture.Image + f.Layout.WindowRoot, 0);
                if (state == 1) f.M.Write(Fixture.Window + f.Layout.Visible, [0]);
                if (state == 2) f.M.Write(Fixture.Loading + f.Layout.Visible, [1]);
                if (state == 3) f.M.Write(SurfaceDecoderTests.Fixture.Pc + f.Layout.Loaded, [0]);
                var result = f.Capture((a,n) => a == Fixture.Window + f.Layout.Map || a == Fixture.Rows
                    ? throw new InvalidOperationException("Read cached depot rows") : f.M.Read(a,n));
                Check(!result.Complete && result.Items.Length == 0 && result.IsOpen == (state >= 2));
            }
        });
        Test("A loaded empty depot is complete only with empty head and tail", () =>
        {
            var f = new Fixture(); f.M.U64(Fixture.Window + f.Layout.Map + 8, 0);
            Reject(() => f.Capture());
            f.M.U64(Fixture.Window + f.Layout.Map + 16, 0); f.M.U64(Fixture.Window + f.Layout.Map + 24, 0);
            Check(f.Capture().Complete && f.Capture().Items.Length == 0);
        });
        foreach (var (name, change) in new (string, Action<Fixture>)[]
        {
            ("wrong window type", f => f.M.U64(Fixture.Window, Fixture.Image)),
            ("wrong map type", f => f.M.U64(Fixture.Window + f.Layout.Map, Fixture.Image)),
            ("wrong item type", f => f.M.U64(Fixture.Item, Fixture.Image)),
            ("missing row", f => f.M.U64(Fixture.Rows + 32, 0)),
            ("cycle", f => f.M.U64(Fixture.Rows + 32, Fixture.Rows)),
            ("wrong tail", f => f.M.U64(Fixture.Window + f.Layout.Map + 24, Fixture.Rows)),
            ("wrong previous link", f => f.M.U64(Fixture.Rows + 48 + 40, 0)),
            ("wrong node key", f => f.M.I32(Fixture.Rows, 999)),
            ("wrong definition identity", f => f.M.I32(Fixture.Definition + 0xb8, 999)),
            ("zero quantity", f => f.M.I32(Fixture.Item + f.Layout.Quantity, 0)),
            ("negative quantity", f => f.M.I32(Fixture.Item + f.Layout.Quantity, -1)),
            ("count above capacity", f => f.M.U64(Fixture.Window + f.Layout.Map + 8, 11)),
            ("invalid loading flag", f => f.M.Write(Fixture.Loading + f.Layout.Visible, [2])),
            ("invalid loaded flag", f => f.M.Write(SurfaceDecoderTests.Fixture.Pc + f.Layout.Loaded, [2])),
            ("wrong character identity", f => f.M.Write(SurfaceDecoderTests.Fixture.Pc + Identity.LiveLayout.PcName, Encoding.ASCII.GetBytes("Different\0")))
        }) Test(name + " rejects the entire capture", () => { var f = new Fixture(); change(f); Reject(() => f.Capture()); });
        Test("Changing quantities between reads reject", () =>
        {
            var f = new Fixture(); int reads = 0;
            Reject(() => f.Capture((a,n) => a == Fixture.Item + f.Layout.Quantity && ++reads == 2 ? BitConverter.GetBytes(45) : f.M.Read(a,n)));
        });
        Test("Changing inventory between otherwise valid full snapshots rejects", () =>
        {
            var f = new Fixture(); int reads = 0;
            Reject(() => f.Capture((a,n) =>
            {
                if (a == Fixture.Window + f.Layout.Map && ++reads == 3) f.M.I32(Fixture.Item + f.Layout.Quantity, 45);
                return f.M.Read(a,n);
            }));
        });
        Test("Closing during capture rejects", () =>
        {
            var f = new Fixture(); int reads = 0;
            Reject(() => f.Capture((a,n) => a == Fixture.Window + f.Layout.Visible && ++reads == 2 ? [0] : f.M.Read(a,n)));
        });
        Test("Partial row reads reject", () => { var f = new Fixture(); Reject(() => f.Capture((a,n) => a == Fixture.Rows ? [0] : f.M.Read(a,n))); });
        return new { passed = checks.Count, checks };
    }
    internal static object RunResolver(string executable)
    {
        var checks = new List<string>();
        void Check(bool ok, string name) { if (!ok) throw new InvalidOperationException(name); checks.Add(name); }
        void Reject(Action action, string name)
        { bool failed = false; try { action(); } catch (InvalidDataException) { failed = true; } Check(failed, name); }
        var image = IdentityResolver.FileLayout(executable);
        var resolved = CollectionDepotLayoutResolver.Resolve(image);
        Check(resolved.Layout.Item == ItemMemoryLayout.December && resolved.Layout.WindowRoot == 0xe1b510
            && resolved.Layout.Loaded == 0x2534 && resolved.Layout.Quantity == 0x10 && resolved.Layout.Map == 0x338,
            "Reviewed current-build evidence recovers the independently observed depot structure");
        int Raw(uint rva) { var s = image.Sections.Single(s => rva >= s.Rva && rva - s.Rva < s.RawSize); return s.Raw + (int)(rva - s.Rva); }
        foreach (var d in CollectionDepotLayoutResolver.Patterns)
        {
            var evidence = resolved.Surface.Evidence.Single(e => e.Id == d.Id);
            byte[] bytes = (byte[])image.Image.Clone(); bytes[Raw(evidence.Rva)] ^= 0xff;
            Reject(() => CollectionDepotLayoutResolver.Resolve(image with { Image = bytes }), d.Id + " cannot be missing");
        }
        byte[] unrelated = (byte[])image.Image.Clone(); unrelated[0x40] ^= 1;
        Check(CollectionDepotLayoutResolver.Resolve(IdentityResolver.Resolve(unrelated)).Layout == resolved.Layout,
            "An unrelated fingerprint change does not remove validated depot support");
        var selected = resolved.Surface.Evidence.Single(e => e.Id == "depot-quantity-display");
        byte[] changed = (byte[])image.Image.Clone();
        var quantity = CollectionDepotLayoutResolver.Patterns.Single(d => d.Id == selected.Id).Fields["Quantity"];
        changed[Raw(selected.Rva) + quantity[0]] = 0x14;
        Reject(() => CollectionDepotLayoutResolver.Resolve(image with { Image = changed }),
            "Quantity display and update instructions must agree");
        var update = resolved.Surface.Evidence.Single(e => e.Id == "depot-insert-schema");
        var updateQuantity = CollectionDepotLayoutResolver.Patterns.Single(d => d.Id == update.Id).Fields["Quantity"];
        changed[Raw(update.Rva) + updateQuantity[0]] = 0x14;
        Check(CollectionDepotLayoutResolver.Resolve(image with { Image = changed }).Layout.Quantity == 0x14,
            "Coherently relocated quantity fields derive from both instructions");
        return new { passed = checks.Count, checks };
    }
    private sealed class Fixture
    {
        internal const ulong Image = SurfaceDecoderTests.Fixture.Image, Window = 0x40000000, Loading = 0x41000000,
            Rows = 0x42000000, Item = 0x43000000, Definition = 0x44000000;
        internal readonly SurfaceDecoderTests.Fixture M = new();
        internal readonly CollectionDepotMemoryLayout Layout = new(0xd00000, 0x800000, 0x24c, 0x2f8,
            0x2534, 0x2530, 0x338, 0x800100, 0x10, ItemMemoryLayout.December);
        internal Fixture()
        {
            M.Add(Image + Layout.WindowRoot, new byte[8]); M.U64(Image + Layout.WindowRoot, Window);
            M.Add(Window, new byte[0x400]); M.U64(Window, Image + Layout.WindowVtable); M.Write(Window + Layout.Visible, [1]);
            M.Add(Loading, new byte[0x300]); M.U64(Window + Layout.LoadingWindow, Loading);
            M.Write(SurfaceDecoderTests.Fixture.Pc + Layout.Loaded, [1]); M.I32(SurfaceDecoderTests.Fixture.Pc + Layout.Capacity, 10);
            M.U64(Window + Layout.Map, Image + Layout.MapVtable); M.U64(Window + Layout.Map + 8, 2);
            M.U64(Window + Layout.Map + 16, Rows); M.U64(Window + Layout.Map + 24, Rows + 48); M.Add(Rows, new byte[96]);
            for (int i = 0; i < 2; i++)
            {
                ulong row = Rows + (ulong)i * 48, item = Item + (ulong)i * 0x1000, definition = Definition + (ulong)i * 0x1000;
                M.I32(row, 1001+i); M.U64(row+8,item); M.U64(row+32,i==0 ? Rows+48 : 0); M.U64(row+40,i==0 ? 0 : Rows);
                M.Add(item,new byte[0x130]); M.Add(definition,new byte[0xc0]);
                M.U64(item,Image+Layout.Item.Vtable!.Value); M.U64(item+Layout.Item.Definition,definition);
                M.I32(item+Layout.Item.InstanceId,1001+i); M.I32(definition+0xb8,1001+i); M.I32(item+Layout.Quantity,i==0 ? 44 : 9);
                M.Write(definition,Encoding.ASCII.GetBytes((i==0 ? "Fixture collectible one" : "Fixture collectible two")+'\0'));
            }
        }
        internal CollectionDepotState Capture(Func<ulong,int,byte[]>? read=null) => CollectionDepotDecoder.ReadStable(read ?? M.Read,Image,Identity.LiveLayout,Layout);
    }
}
