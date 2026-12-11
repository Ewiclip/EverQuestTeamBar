using System.Text;

internal static class BazaarDecoderTests
{
    internal static object Run()
    {
        var checks = new List<string>();
        void Check(bool valid) { if (!valid) throw new InvalidOperationException("Bazaar reader assertion failed."); }
        void Test(string name, Action action) { action(); checks.Add(name); }
        void Reject(Action action)
        { try { action(); } catch (InvalidDataException) { return; } throw new InvalidOperationException("Invalid Bazaar reading was accepted."); }
        Test("Display order and duplicate item listings retain separate quantities and copper prices", () =>
        {
            var result = new Fixture().Capture();
            Check(result.IsOpen && result.Complete && result.ReportedResultCount == 2
                && result.Items.Select(i => i.ListingIndex).SequenceEqual([1, 0])
                && result.Items.All(i => i.ItemId == 1001)
                && result.Items[1] == new BazaarEntry(0, 1001, "Fixture collectible", 9, 1_900_000, "Fixturetrader"));
        });
        Test("Unsigned native prices preserve values above signed int range", () =>
        {
            var f = new Fixture(); f.M.Write(Fixture.Window + f.Layout.Records + (ulong)f.Layout.Price, BitConverter.GetBytes(uint.MaxValue));
            Check(f.Capture().Items[1].PriceCopper == uint.MaxValue);
        });
        Test("Closed, absent and pending searches do not read retained results", () =>
        {
            foreach (int state in new[] { 0, 1, 2 })
            {
                var f = new Fixture();
                if (state == 0) f.M.U64(Fixture.Image + f.Layout.WindowRoot, 0);
                if (state == 1) f.M.Write(Fixture.Window + f.Layout.Visible, [0]);
                if (state == 2) f.M.Write(Fixture.Window + f.Layout.Ready, [0]);
                var result = f.Capture((a,n) => a == Fixture.Window + f.Layout.List
                    ? throw new InvalidOperationException("Read retained search results") : f.M.Read(a,n));
                Check(!result.Complete && result.Items.Length == 0 && result.IsOpen == (state == 2));
            }
        });
        Test("A finished empty search is a complete loaded result set", () =>
        { var f = new Fixture(); f.M.I32(Fixture.List + f.Layout.Count, 0); f.M.U64(Fixture.List + f.Layout.ListRows, 0); Check(f.Capture().Complete && f.Capture().Items.Length == 0); });
        foreach (var (name, change) in new (string, Action<Fixture>)[]
        {
            ("wrong window type", f => f.M.U64(Fixture.Window, Fixture.Image)),
            ("wrong list type", f => f.M.U64(Fixture.List, Fixture.Image)),
            ("invalid readiness", f => f.M.Write(Fixture.Window + f.Layout.Ready, [2])),
            ("negative count", f => f.M.I32(Fixture.List + f.Layout.Count, -1)),
            ("count above reviewed cap", f => f.M.I32(Fixture.List + f.Layout.Count, 201)),
            ("null result array", f => f.M.U64(Fixture.List + f.Layout.ListRows, 0)),
            ("unaligned result array", f => f.M.U64(Fixture.List + f.Layout.ListRows, Fixture.Rows + 1)),
            ("out of range listing", f => f.M.U64(Fixture.Rows + f.Layout.ListData, 200)),
            ("duplicate listing slot", f => f.M.U64(Fixture.Rows + f.Layout.ListData, 0)),
            ("zero item id", f => f.M.I32(Fixture.Window + f.Layout.Records + (ulong)f.Layout.ItemId, 0)),
            ("zero quantity", f => f.M.I32(Fixture.Window + f.Layout.Records + (ulong)f.Layout.Quantity, 0)),
            ("negative quantity", f => f.M.I32(Fixture.Window + f.Layout.Records + (ulong)f.Layout.Quantity, -1)),
            ("zero price", f => f.M.I32(Fixture.Window + f.Layout.Records + (ulong)f.Layout.Price, 0)),
            ("unterminated item name", f => f.M.Write(Fixture.Window + f.Layout.Records + (ulong)f.Layout.Name, Enumerable.Repeat((byte)'x', 64).ToArray())),
            ("name control character", f => f.M.Write(Fixture.Window + f.Layout.Records + (ulong)f.Layout.Name, [1])),
            ("changed persona identity", f => f.M.I32(SurfaceDecoderTests.Fixture.Profile + Identity.LiveLayout.ProfileClass, 16))
        }) Test(name + " rejects", () => { var f = new Fixture(); change(f); Reject(() => f.Capture()); });
        Test("A new search during collection rejects", () =>
        { var f = new Fixture(); int reads=0; Reject(() => f.Capture((a,n) => a == Fixture.Window + f.Layout.QueryStamp && ++reads == 2 ? BitConverter.GetBytes(99) : f.M.Read(a,n))); });
        Test("A new search between otherwise equal snapshots rejects", () =>
        {
            var f = new Fixture(); int reads=0;
            Reject(() => f.Capture((a,n) => { if(a == Fixture.Window + f.Layout.QueryStamp && ++reads == 3) f.M.I32(a,99); return f.M.Read(a,n); }));
        });
        Test("Sorting during collection rejects", () =>
        { var f = new Fixture(); int reads=0; Reject(() => f.Capture((a,n) => a == Fixture.Rows + f.Layout.ListData && ++reads == 2 ? BitConverter.GetBytes(0UL) : f.M.Read(a,n))); });
        Test("Closing during collection rejects", () =>
        { var f = new Fixture(); int reads=0; Reject(() => f.Capture((a,n) => a == Fixture.Window + f.Layout.Visible && ++reads == 2 ? [0] : f.M.Read(a,n))); });
        Test("Changing row quantities or partial rows reject", () =>
        {
            var f = new Fixture(); int reads=0;
            Reject(() => f.Capture((a,n) => { var b=f.M.Read(a,n); if(a == Fixture.Window+f.Layout.Records && ++reads==2) b[f.Layout.Quantity]++; return b; }));
            Reject(() => f.Capture((a,n) => a == Fixture.Window+f.Layout.Records ? [0] : f.M.Read(a,n)));
        });
        return new { passed=checks.Count,checks };
    }
    internal static object RunResolver(string executable)
    {
        var checks = new List<string>();
        void Check(bool value,string name){if(!value)throw new InvalidOperationException(name);checks.Add(name);}
        void Reject(Action action,string name){bool rejected=false;try{action();}catch(InvalidDataException){rejected=true;}Check(rejected,name);}
        var image=IdentityResolver.FileLayout(executable); var resolved=BazaarLayoutResolver.Resolve(image);
        Check(resolved.Layout.WindowRoot==0xe1b1e0 && resolved.Layout.WindowVtable==0x9f9118
            && resolved.Layout.ListVtable==0xb06960 && resolved.Layout.RecordStride==0xbc && resolved.Layout.Price==0x8c,
            "Reviewed current executable independently recovers the live-observed Bazaar schema");
        int Raw(uint rva){var s=image.Sections.Single(s=>rva>=s.Rva&&rva-s.Rva<s.RawSize);return s.Raw+(int)(rva-s.Rva);}
        foreach(var d in BazaarLayoutResolver.Patterns)
        {
            var e=resolved.Surface.Evidence.Single(e=>e.Id==d.Id);var bytes=(byte[])image.Image.Clone();bytes[Raw(e.Rva)]^=0xff;
            Reject(()=>BazaarLayoutResolver.Resolve(image with{Image=bytes}),d.Id+" evidence cannot be missing");
        }
        byte[] unrelated=(byte[])image.Image.Clone();unrelated[0x40]^=1;
        Check(BazaarLayoutResolver.Resolve(IdentityResolver.Resolve(unrelated)).Layout==resolved.Layout,
            "Unrelated executable fingerprint changes retain independently validated Bazaar support");
        var fields=resolved.Surface.Fields;byte[] changed=(byte[])image.Image.Clone();
        BitConverter.GetBytes(CollectionLayoutResolver.PreferredBase(image)+(ulong)fields["ListClear"]+16)
            .CopyTo(changed,Raw(fields["ListVtable"]+fields["ClearSlot"]));
        Reject(()=>BazaarLayoutResolver.Resolve(image with{Image=changed}),"List metadata must point to the reviewed clear implementation");
        var price=resolved.Surface.Evidence.Single(e=>e.Id=="bazaar-price-columns");changed=(byte[])image.Image.Clone();
        changed[Raw(price.Rva)+0x23]^=1;
        Reject(()=>BazaarLayoutResolver.Resolve(image with{Image=changed}),"Unreviewed price denomination conversion rejects");
        const ulong relocatedBase=0x180000000;
        ulong preferredBase=CollectionLayoutResolver.PreferredBase(image);
        byte[] Loaded(ulong address,int count)
        {
            if(address<relocatedBase||address-relocatedBase>uint.MaxValue)throw new InvalidDataException("Fixture address is outside its loaded image.");
            uint rva=(uint)(address-relocatedBase);byte[] data=image.FileBytes(rva,count);
            foreach(var (table,entries) in resolved.Surface.Tables)
                for(int i=0;i<entries;i++)
                {
                    uint slot=table+(uint)(i*8);
                    if(slot<rva||(ulong)slot+8>(ulong)rva+(uint)count)continue;
                    ulong original=BitConverter.ToUInt64(image.FileBytes(slot,8));
                    BitConverter.GetBytes(relocatedBase+original-preferredBase).CopyTo(data,(int)(slot-rva));
                }
            return data;
        }
        resolved.VerifyLoaded(Loaded,relocatedBase);
        Check(true,"Loaded evidence and all vtable slots validate after ASLR relocation");
        Reject(()=>resolved.VerifyLoaded((a,n)=>
        {
            byte[] value=Loaded(a,n);
            if(a==relocatedBase+price.Rva)value[0]^=1;
            return value;
        },relocatedBase),"Changed running Bazaar instructions cannot reuse cached file evidence");
        Reject(()=>resolved.VerifyLoaded((a,n)=>
        {
            byte[] value=Loaded(a,n);
            if(a==relocatedBase+fields["ListVtable"]+fields["ClearSlot"])value[0]^=1;
            return value;
        },relocatedBase),"Changed running list-clear metadata rejects after ASLR relocation");
        Reject(()=>resolved.VerifyLoaded((a,n)=>image.FileBytes((uint)(a-relocatedBase),n),relocatedBase),
            "Unrelocated file pointers cannot stand in for actual loaded list metadata");
        Reject(()=>resolved.VerifyLoaded((a,n)=>a==relocatedBase+price.Rva?[0]:Loaded(a,n),relocatedBase),
            "Truncated running-code observations reject");
        return new {passed=checks.Count,checks};
    }
    private sealed class Fixture
    {
        internal const ulong Image=SurfaceDecoderTests.Fixture.Image,Window=0x40000000,List=0x41000000,Rows=0x42000000;
        internal readonly SurfaceDecoderTests.Fixture M=new();
        internal readonly BazaarMemoryLayout Layout=new(0xd10000,0x800000,0x24c,0x2f8,0x2ec,0x9600,0x800100,
            0x270,0x278,0x138,0x18,0x308,0xbc,200,0x40,0,0x98,0x9c,0x8c);
        internal Fixture()
        {
            M.Add(Image+Layout.WindowRoot,new byte[8]);M.U64(Image+Layout.WindowRoot,Window);
            M.Add(Window,new byte[0x9740]);M.U64(Window,Image+Layout.WindowVtable);M.Write(Window+Layout.Visible,[1]);M.Write(Window+Layout.Ready,[1]);
            M.I32(Window+Layout.QueryStamp,42);M.U64(Window+Layout.List,List);M.Add(List,new byte[0x400]);M.U64(List,Image+Layout.ListVtable);
            M.I32(List+Layout.Count,2);M.U64(List+Layout.ListRows,Rows);M.Add(Rows,new byte[Layout.ListStride*2]);
            for(int i=0;i<2;i++)
            {
                M.U64(Rows+(ulong)(i*Layout.ListStride)+Layout.ListData,(ulong)(1-i));
                ulong at=Window+Layout.Records+(ulong)(i*Layout.RecordStride);
                M.Write(at,Encoding.ASCII.GetBytes((i==0?"Fixturetrader":"Othertrader")+'\0'));
                M.Write(at+(ulong)Layout.Name,Encoding.ASCII.GetBytes("Fixture collectible\0"));M.I32(at+(ulong)Layout.ItemId,1001);
                M.I32(at+(ulong)Layout.Quantity,i==0?9:3);M.I32(at+(ulong)Layout.Price,i==0?1_900_000:2_000_000);
            }
        }
        internal BazaarState Capture(Func<ulong,int,byte[]>? read=null)=>BazaarDecoder.ReadStable(read??M.Read,Image,Identity.LiveLayout,Layout);
    }
}
