using System.Text;

internal static class MerchantDecoderTests
{
    internal static object Run()
    {
        var passed = new List<string>();
        void Check(bool ok) { if (!ok) throw new InvalidOperationException("Merchant assertion failed."); }
        void Test(string name, Action run) { run(); passed.Add(name); }
        void Reject(Action run)
        { try { run(); } catch (InvalidDataException) { return; } throw new InvalidOperationException("Invalid merchant observation accepted."); }
        Test("December uses relocated stock, visibility and item fields", () =>
        {
            var layout = MerchantMemoryLayout.December;
            var f = new Fixture(layout);
            // Deliberately contradictory old fields must never influence this build.
            f.M.Write(Fixture.Window + MerchantDecoder.Visible, [0]);
            f.M.I32(Fixture.Item + 0x40, 99);
            f.M.I32(Fixture.Item + 0xc0, 999);
            f.M.U64(Fixture.Item + 0x58, 7);
            var result = f.Capture();
            Check(result.IsOpen && result.Items.Single().ItemId == 13006 && result.ExcludedLimitedStock == 2);
            f.M.I32(Fixture.Item + layout.StockQuantity, 1);
            Check(f.Capture().Items.Length == 0);
            f.M.I32(Fixture.Item + layout.StockQuantity, -2); Reject(() => f.Capture());
        });
        Test("December closed windows ignore cached rows and stale NPCs", () =>
        {
            var f = new Fixture(MerchantMemoryLayout.December);
            f.M.Write(Fixture.Window + f.Layout.Visible, [0]);
            f.M.U64(Fixture.Image + f.Layout.ActiveNpcRoot, 7);
            Check(!f.Capture((a, n) => a >= Fixture.Rows && a < Fixture.Rows + 0x100
                ? throw new InvalidOperationException("Read closed merchant rows") : f.M.Read(a, n)).IsOpen);
        });
        Test("December rejects old item types, mismatched identity and moving stock", () =>
        {
            var f = new Fixture(MerchantMemoryLayout.December);
            f.M.U64(Fixture.Item, Fixture.Image + ItemMemoryLayout.November.Vtable!.Value);
            Reject(() => f.Capture());
            f = new Fixture(MerchantMemoryLayout.December);
            f.M.I32(Fixture.Item + f.Layout.Item.InstanceId, 999); Reject(() => f.Capture());
            f = new Fixture(MerchantMemoryLayout.December); int reads = 0;
            Reject(() => f.Capture((a, n) => a == Fixture.Item + f.Layout.StockQuantity && ++reads == 2
                ? BitConverter.GetBytes(1) : f.M.Read(a, n)));
        });
        Test("only exact reviewed collection builds are admitted", () =>
        {
            MerchantDecoder.RequireBuild(AdvancedLootMemoryLayout.DecemberBuildHash);
            Check(AdvancedLootMemoryLayout.SupportsHash(AdvancedLootMemoryLayout.DecemberBuildHash));
            string unknown = new('f', 64);
            Reject(() => MerchantDecoder.RequireBuild(unknown));
            Reject(() => AdvancedLootMemoryLayout.ForHash(unknown));
            Check(!AdvancedLootMemoryLayout.SupportsHash(unknown));
        });
        Test("only explicit unlimited stock is collected", () =>
        {
            var f = new Fixture(); var result = f.Capture();
            Check(result.IsOpen && result.Items.Single() == new MerchantItem(13006, "Water Flask")
                && result.ExcludedLimitedStock == 2 && result.Merchant == new ObservedMerchant("Torm the Golden", 1));
            foreach (int finite in new[] { 0, 1, 7595, int.MaxValue })
            { f.M.I32(Fixture.Item + 0x40, finite); Check(f.Capture().Items.Length == 0); }
            f.M.I32(Fixture.Item + 0x40, -2); Reject(() => f.Capture());
        });
        Test("closed window does not inspect retained merchant rows", () =>
        {
            var f = new Fixture(); f.M.Write(Fixture.Window + MerchantDecoder.Visible, [0]);
            var result = f.Capture((a, n) => a >= Fixture.Rows && a < Fixture.Rows + 0x100
                ? throw new InvalidOperationException("Read cached rows while closed") : f.M.Read(a, n));
            Check(!result.IsOpen && result.Merchant is null && result.Items.Length == 0);
        });
        Test("empty list does not require or follow an item pointer", () =>
        { var f = new Fixture(); f.M.I32(Fixture.Page + 0x40, 0); f.M.U64(Fixture.Page + 0x38, 0); Check(f.Capture().Items.Length == 0); });
        Test("closed merchant never follows a stale interaction or selected target", () =>
        {
            var f = new Fixture(); f.M.Write(Fixture.Window + MerchantDecoder.Visible, [0]);
            f.M.U64(Fixture.Image + MerchantDecoder.ActiveNpcRoot, 0x12345678);
            f.M.U64(Fixture.Image + TargetDecoder.TargetRoot, 0x12345678);
            Check(!f.Capture().IsOpen);
            f.M.U64(Fixture.Image + MerchantDecoder.WindowRoot, 0);
            Check(!f.Capture().IsOpen);
        });
        Test("current target cannot relabel the merchant", () =>
        {
            var f = new Fixture(); f.M.U64(Fixture.Image + TargetDecoder.TargetRoot, SurfaceDecoderTests.Fixture.Player);
            Check(f.Capture().Merchant?.Name == "Torm the Golden");
        });
        Test("unknown and Beta builds stay disabled", () =>
        {
            Reject(() => MerchantDecoder.RequireBuild(CollectorBuild.BetaBuildHash));
            Reject(() => MerchantDecoder.RequireBuild(Identity.BuildHash));
            Check(!CollectorBuild.Beta.Supports(CollectorCapability.Merchants) && !CollectorBuild.Live.Supports(CollectorCapability.Merchants));
        });
        foreach (byte type in new byte[] { 0, 2, 99 })
            Test($"interaction type {type} cannot become a merchant", () =>
            { var f = new Fixture(); f.M.Write(SurfaceDecoderTests.Fixture.Target + 0x135, [type]); Reject(() => f.Capture()); });
        Test("missing active interaction rejects open merchant", () =>
        { var f = new Fixture(); f.M.U64(Fixture.Image + MerchantDecoder.ActiveNpcRoot, 0); Reject(() => f.Capture()); });
        foreach (var mutation in new (string Name, Action<Fixture> Change)[]
        {
            ("wrong window type", f => f.M.U64(Fixture.Window, Fixture.Image)),
            ("wrong page type", f => f.M.U64(Fixture.Page, Fixture.Image)),
            ("wrong page parent", f => f.M.U64(Fixture.Page + 8, Fixture.Page)),
            ("wrong array type", f => f.M.U64(Fixture.Page + 0x30, Fixture.Image)),
            ("too many pages", f => f.M.U64(Fixture.Window + MerchantDecoder.Pages + 8, 4)),
            ("too many entries", f => f.M.I32(Fixture.Page + 0x40, 201)),
            ("capacity smaller than count", f => f.M.I32(Fixture.Page + 0x44, 1)),
            ("oversized capacity", f => f.M.I32(Fixture.Page + 0x44, 2048)),
            ("null list row", f => f.M.U64(Fixture.Rows, 0)),
            ("unaligned list", f => f.M.U64(Fixture.Page + 0x38, Fixture.Rows + 1)),
            ("wrong item type", f => f.M.U64(Fixture.Item, Fixture.Image)),
            ("instance definition mismatch", f => f.M.I32(Fixture.Item + 0xc0, 999)),
            ("invalid visibility", f => f.M.Write(Fixture.Window + MerchantDecoder.Visible, [2]))
        }) Test(mutation.Name + " rejects", () => { var f = new Fixture(); mutation.Change(f); Reject(() => f.Capture()); });
        Test("stock changing during reading rejects", () =>
        {
            var f = new Fixture(); int reads = 0;
            Reject(() => f.Capture((a, n) => a == Fixture.Item + 0x40 && ++reads == 2 ? BitConverter.GetBytes(1) : f.M.Read(a, n)));
        });
        Test("closing merchant during collection rejects", () =>
        {
            var f = new Fixture(); int reads = 0;
            Reject(() => f.Capture((a, n) => a == Fixture.Window + MerchantDecoder.Visible && ++reads == 2 ? [0] : f.M.Read(a, n)));
        });
        Test("finite stock changing between otherwise stable snapshots rejects", () =>
        {
            var f = new Fixture(); int windows = 0;
            Reject(() => f.Capture((a, n) =>
            {
                if (a == Fixture.Image + MerchantDecoder.WindowRoot && ++windows == 4)
                    f.M.I32(Fixture.Item + 0x1000 + 0x40, 2);
                return f.M.Read(a, n);
            }));
        });
        Test("merchant identity changing between snapshots rejects", () =>
        {
            var f = new Fixture(); int windows = 0;
            Reject(() => f.Capture((a, n) =>
            {
                if (a == Fixture.Image + MerchantDecoder.WindowRoot && ++windows == 4)
                    f.M.Write(SurfaceDecoderTests.Fixture.Target + 0xf4, Encoding.ASCII.GetBytes("Different Merchant\0"));
                return f.M.Read(a, n);
            }));
        });
        Test("partial rows reject", () =>
        { var f = new Fixture(); Reject(() => f.Capture((a, n) => a == Fixture.Rows ? [0] : f.M.Read(a, n))); });
        Test("limited stock definitions never appear in capture", () =>
        {
            var result = new Fixture().Capture();
            string text = System.Text.Json.JsonSerializer.Serialize(result);
            Check(!text.Contains("Rusty Dagger") && !text.Contains("Fish Scales") && !text.Contains("7595"));
        });
        return new { passed = true, tests = passed, gameInputSent = false, processMemoryWritten = false };
    }

    private sealed class Fixture
    {
        internal const ulong Image = SurfaceDecoderTests.Fixture.Image, Window = 0x40000000,
            PageArray = 0x41000000, Page = 0x42000000, Rows = 0x43000000, Item = 0x44000000, Definition = 0x45000000;
        internal readonly SurfaceDecoderTests.Fixture M = new();
        internal readonly MerchantMemoryLayout Layout;
        internal Fixture(MerchantMemoryLayout? layout = null)
        {
            Layout = layout ?? MerchantMemoryLayout.November;
            M.Add(Image + Layout.WindowRoot, new byte[8]); M.U64(Image + Layout.WindowRoot, Window);
            M.Add(Image + Layout.ActiveNpcRoot, new byte[8]); M.U64(Image + Layout.ActiveNpcRoot, SurfaceDecoderTests.Fixture.Target);
            M.Add(Window, new byte[0xa08]); M.U64(Window, Image + Layout.WindowVtable); M.Write(Window + Layout.Visible, [1]);
            M.U64(Window + Layout.Pages, PageArray); M.U64(Window + Layout.Pages + 8, 3); M.U64(Window + Layout.Pages + 16, 3);
            M.Add(PageArray, new byte[48]); M.U64(PageArray, Page);
            M.Add(Page, new byte[0x160]); M.U64(Page, Image + Layout.PageVtable); M.U64(Page + 8, Window);
            M.I32(Page + 0x10, 200); M.U64(Page + 0x30, Image + Layout.ArrayVtable);
            M.U64(Page + 0x38, Rows); M.I32(Page + 0x40, 3); M.I32(Page + 0x44, 3); M.Add(Rows, new byte[0x48]);
            for (uint i = 0; i < 3; i++)
            {
                ulong item = Item + i * 0x1000, definition = Definition + i * 0x1000;
                M.Add(item, new byte[0x130]); M.Add(definition, new byte[0x640]); M.U64(Rows + i * 0x18, item);
                M.U64(item, Image + Layout.Item.Vtable!.Value); M.U64(item + Layout.Item.Definition, definition);
                M.I32(item + Layout.Item.InstanceId, 13006 + (int)i); M.I32(definition + 0xb8, 13006 + (int)i);
                M.Write(definition, Encoding.ASCII.GetBytes(new[] { "Water Flask\0", "Rusty Dagger\0", "Fish Scales\0" }[i]));
                M.I32(item + Layout.StockQuantity, new[] { -1, 1, 7595 }[i]);
            }
        }
        internal MerchantState Capture(Func<ulong, int, byte[]>? read = null) => MerchantDecoder.ReadStable(read ?? M.Read, Image, TargetMemoryLayout.Legacy, Layout);
    }
}
