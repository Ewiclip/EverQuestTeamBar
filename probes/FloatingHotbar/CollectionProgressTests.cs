namespace TeamBar;

internal static class CollectionProgressTests
{
    internal static string[] Fixture =>
    [
        "General: Advancement",
        "C\t5 Alternate Advancement Points",
        "C\t\tSpend 5 Alternate Advancement Points",
        "Housing: Collections",
        "I\tFigurine Collector's Chest",
        "I\t\tCollect a Reaper Plushie.",
        "Shattering of Ro: Collections",
        "C\tOld Trinkets",
        "C\t\tShared Curio",
        "Favors of Fortune: Collections",
        "I\tLovely Baubles",
        "I\t\tTainted Love",
        "C\t\tBroken Hearts",
        "I\tTainted Love",
        "I\t\tDead Rose\t0/1",
        "I\t\tPoisoned Chocolate\t0/1",
        "C\t\tShared Curio",
        "C\tBroken Hearts",
        "C\t\tDear John Letter",
        "I\t\t(Optional) Golden Dew\t0/1",
        "L\tSealed Away",
        "L\t\tLocked Relic",
        "Favors of Fortune: Hunter",
        "I\tAmaranth Hunter",
        "I\t\tA Hunted Name",
    ];

    internal static void Run(string output)
    {
        var checks = new List<string>();
        void Check(bool value, string name)
        { if (!value) throw new InvalidOperationException(name); checks.Add(name); }
        var written = new DateTime(2026, 12, 18, 18, 11, 31, DateTimeKind.Utc);
        var progress = CollectionProgressReader.Parse("Fixture_server-Achievements.txt", written, Fixture);
        Check(progress.Expansions.SequenceEqual(["Housing", "Shattering of Ro", "Favors of Fortune"]),
            "Only Collections categories are read, in the export's own order.");
        Check(progress.Find("Dead Rose") is [{ Expansion: "Favors of Fortune", Collection: "Tainted Love", Collected: false }]
            && progress.Find("Dear John Letter") is [{ Collected: true }] && progress.Find(" dead rose ").Length == 1,
            "Collection parts keep their collection, expansion and status, ignoring progress counts, spacing and case.");
        Check(progress.Find("Golden Dew") is [{ Collected: false }] && progress.Find("Locked Relic") is [{ Collected: false }],
            "Optional and locked parts are items that are still missing.");
        Check(progress.Find("Tainted Love").Length == 0 && progress.Find("Broken Hearts").Length == 0
            && progress.Find("Spend 5 Alternate Advancement Points").Length == 0 && progress.Find("A Hunted Name").Length == 0,
            "Meta-collection parts and achievements outside Collections never count as items.");
        Check(progress.Find("Shared Curio").Length == 2 && progress.Find("Shared Curio").All(item => item.Collected),
            "An item used by more than one collection keeps every collection it belongs to.");
        Check(CollectionProgressReader.Display(null) == "" && CollectionProgressReader.Display([]) == "—"
            && CollectionProgressReader.Display(progress.Find("Dead Rose")) == "Missing · Tainted Love"
            && CollectionProgressReader.Display(progress.Find("Shared Curio")) == "Collected",
            "The Collection column distinguishes no export, non-collection items, missing items and collected items.");
        var rows = new[] { "Dead Rose", "Dear John Letter", "Plain Sword", "Collect a Reaper Plushie." }
            .Select((name, index) => new BazaarDepotRow(index, 100 + index, name, 1, 1_000, "Trader", null, progress.Find(name))).ToArray();
        Check(CollectionProgressReader.FilterMissing(rows, progress, true, null).Select(row => row.Name).SequenceEqual(["Dead Rose", "Collect a Reaper Plushie."])
            && CollectionProgressReader.FilterMissing(rows, progress, true, "Favors of Fortune").Select(row => row.Name).SequenceEqual(["Dead Rose"]),
            "Missing filters keep only uncollected items, optionally for one expansion.");
        Check(CollectionProgressReader.FilterMissing(rows, null, true, "Favors of Fortune").Length == rows.Length
            && CollectionProgressReader.FilterMissing(rows, progress, false, null).Length == rows.Length,
            "Without an export, or with All listings, nothing is hidden.");
        foreach (var bad in new[] { new[] { "General: Advancement" }, new[] { "Favors of Fortune: Collections", "X\tUnknown status" } })
        {
            bool rejected = false;
            try { CollectionProgressReader.Parse("bad", written, bad); } catch (InvalidDataException) { rejected = true; }
            Check(rejected, "An export without collections or with an unknown status is rejected instead of hiding listings.");
        }
        string folder = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(output))!, "collection-progress-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            string older = Path.Combine(folder, "Fixture_oldserver-Achievements.txt"), newer = Path.Combine(folder, "Fixture_server-Achievements.txt");
            File.WriteAllLines(older, Fixture); File.WriteAllLines(newer, Fixture);
            File.WriteAllLines(Path.Combine(folder, "Fixtures_server-Achievements.txt"), Fixture);
            File.SetLastWriteTimeUtc(older, written.AddDays(-1)); File.SetLastWriteTimeUtc(newer, written);
            File.SetLastWriteTimeUtc(Path.Combine(folder, "Fixtures_server-Achievements.txt"), written.AddDays(1));
            Check(CollectionProgressReader.Find(folder, "Fixture") == newer && CollectionProgressReader.Find(folder, "Nobody") is null
                && CollectionProgressReader.Find(Path.Combine(folder, "missing"), "Fixture") is null,
                "The newest export for exactly this character is chosen, never a character whose name only starts the same.");
            Check(CollectionProgressReader.Load(newer) is { WrittenUtc: var loaded } loadedProgress && loaded == written
                && loadedProgress.Find("Dead Rose").Length == 1, "Loading records the export's write time for refresh checks.");
        }
        finally { Directory.Delete(folder, true); }
        CollectorFormat.WriteNew(output, new { passed = true, checks, gameInputSent = false, processMemoryRead = false });
    }
}
