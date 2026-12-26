namespace TeamBar;

internal static class GameViewPictureProbeTests
{
    internal static void Run(string output)
    {
        var checks = new List<string>();
        void Check(bool passed, string name)
        { if (!passed) throw new InvalidOperationException(name); checks.Add(name); }
        void Expect(uint[] grid, GameViewPictureKind kind, string name)
        {
            var observation = GameViewPictureProbe.ClassifyGrid(grid);
            Check(observation.Kind == kind && observation.Samples == 16, name);
        }
        uint[] Grid(Func<int, int, bool> dark) => Enumerable.Range(0, 16)
            .Select(index => dark(index / 4, index % 4) ? 0x030303u : 0x008080u).ToArray();
        Expect(new uint[16], GameViewPictureKind.Dark, "A fully black grid remains Dark, not PartialDark.");
        Expect(Enumerable.Repeat(0xff030303u, 16).ToArray(), GameViewPictureKind.Dark,
            "Near-black channel values include three and ignore alpha.");
        Expect(Grid((_, _) => false), GameViewPictureKind.Content,
            "A colored grid remains Content without claiming a fresh frame.");
        foreach (uint color in new uint[] { 0x000004, 0x000400, 0x040000 })
            Expect(Enumerable.Repeat(color, 16).ToArray(), GameViewPictureKind.Content,
                $"Channel value four is content: {color:x6}.");
        Expect(Grid((_, column) => column < 2), GameViewPictureKind.PartialDark,
            "Two complete dark left columns with colored right columns are PartialDark.");
        Expect(Grid((_, column) => column >= 2), GameViewPictureKind.PartialDark,
            "The reproduced colored left half and black right half are PartialDark.");
        Expect(Grid((row, _) => row < 2), GameViewPictureKind.PartialDark,
            "Two complete dark top rows with colored lower rows are PartialDark.");
        Expect(Grid((row, _) => row >= 2), GameViewPictureKind.PartialDark,
            "Two complete dark lower rows with colored top rows are PartialDark.");
        Expect(Grid((row, column) => (row + column) % 2 == 0), GameViewPictureKind.Content,
            "Scattered dark samples do not become a partial-frame diagnostic.");
        Expect(Grid((row, column) => row == 0 || column == 0), GameViewPictureKind.Content,
            "A single dark edge row and column are insufficient for PartialDark.");
        Expect(Grid((row, column) => row == column), GameViewPictureKind.Content,
            "A dark diagonal remains ordinary mixed content.");
        var mostlyDark = new uint[16];
        mostlyDark[0] = 0x008080;
        Expect(mostlyDark, GameViewPictureKind.PartialDark,
            "A small colored patch opposite full dark halves is diagnostic, never proof of failure.");
        Check(GameViewPictureProbe.ClassifyGrid(mostlyDark, 0xfffe) is { Kind: GameViewPictureKind.Dark, Samples: 15 },
            "A colored overlay covering one sample cannot make a dark tile appear healthy.");
        Check(GameViewPictureProbe.ClassifyGrid(Grid((row, _) => row == 0), 0xfff0)
                is { Kind: GameViewPictureKind.Content, Samples: 12 },
            "A covered top row does not count as black or obscure the three visible rows.");
        Check(GameViewPictureProbe.ClassifyGrid(Grid((_, column) => column < 2), 0xaaaa)
                is { Kind: GameViewPictureKind.PartialDark, Samples: 8 },
            "An evenly distributed half-grid can identify a partial redraw using the original coordinates.");
        foreach (uint mask in new uint[] { 0, 0x00ff, 0xaaa8, 0xffcc })
            Check(GameViewPictureProbe.ClassifyGrid(new uint[16], mask) is { Kind: GameViewPictureKind.Unknown, Samples: 0 },
                $"Sparse or uneven coverage remains inconclusive ({mask:x4}).");
        Check(!GameViewPictureProbe.ReliableCoverage(0xfffe, tile: false) &&
            GameViewPictureProbe.ReliableCoverage(0xffff, tile: false),
            "Native games still require all sixteen samples to be unobstructed.");
        bool rejected = false;
        try { GameViewPictureProbe.ClassifyGrid(new uint[15]); }
        catch (ArgumentException) { rejected = true; }
        Check(rejected, "Classification requires the exact fixed sixteen-sample grid.");
        CollectorFormat.WriteNew(output, new { passed = true, checks, gameInputSent = false,
            processMemoryRead = false, desktopObserved = false,
            scope = "Synthetic four-by-four pixel grids only; no additional desktop capture or GPU reads." });
    }
}
