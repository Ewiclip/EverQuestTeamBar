using System.Globalization;
using System.Text;
using System.Text.Json;

namespace TeamBar;

internal static class LootContributionTests
{
    internal static string[] Run(string directory)
    {
        Directory.CreateDirectory(directory);
        var checks = new List<string>();
        void Check(bool value, string message)
        { if (!value) throw new InvalidOperationException(message); checks.Add(message); }
        var now = DateTimeOffset.Now;
        var zone = new ObservedZone(123, "vortex", "The Vortex");
        var otherZone = new ObservedZone(124, "other", "Another Zone");
        var source = new ContributionSource("Loot fixture", "Live", "1", new string('a', 64), "synthetic-loot");
        var direct = new NpcDropObservation("PRIVATE_KEY", "shared", 345, null, "a treasure chest", 120780,
            "Riven Arcana Imbued Hide", 2, null, zone, null, "direct-loot-entry-source-record", now, now);
        var log = new LootLogDropObservation(direct.ItemName, direct.NpcName, zone, now);
        var shared = ContributionSources.Drops([direct, direct with { Quantity = 1, LastSeenUtc = now.AddSeconds(1) }], source);
        Check(shared.Length == 1 && shared[0].Kind == "drop" &&
            shared[0].Payload.GetProperty("itemId").GetInt32() == direct.ItemId &&
            shared[0].Payload.GetProperty("zone").GetProperty("id").GetInt32() == zone.Id &&
            shared[0].Payload.GetProperty("evidence").GetString() == "advanced-loot-entry-and-verified-zone" &&
            !shared[0].Payload.TryGetProperty("level", out _),
            "Direct chest loot keeps its item ID and verified zone without requiring corpse ID or level, and repeated polls deduplicate.");
        var matched = direct with { CorpseId = 999, Zone = zone, ObservationZone = otherZone, Level = 128,
            Evidence = "direct-loot-source-and-matched-corpse" };
        var matchedRecord = ContributionSources.Drops([matched], source).Single();
        using (var previousWire = JsonDocument.Parse("""
            {"name":"Riven Arcana Imbued Hide","itemId":120780,"zone":{"id":123,"shortName":"vortex","name":"The Vortex"},"npcName":"a treasure chest","level":128,"evidence":"matched-corpse"}
            """))
            Check(matchedRecord.Fingerprint == ContributionPayload.Fingerprint(previousWire.RootElement),
                "Matched corpse contributions retain their established payload and source zone even when observation zone differs.");
        Check(ContributionSources.Drops([direct with { ObservationZone = null }, direct with { Evidence = "unknown" },
            direct with { ItemId = 0 }, direct with { ItemId = 10_000_001 }], source).Length == 0,
            "Missing source zones, unrecognized evidence and invalid item IDs cannot produce direct contributions.");
        Check(ContributionSources.Drops([direct], source with { ClientChannel = "Beta" }).Length == 0 &&
            ContributionSources.DropsFromLog([log], source with { ClientChannel = "Beta" }).Length == 0,
            "Both direct and log drop contributions remain Live-only.");
        var logRecords = ContributionSources.DropsFromLog([log, log with { SeenAtUtc = now.AddSeconds(1) }], source);
        Check(logRecords.Length == 1 && logRecords[0].Kind == "drop" &&
            logRecords[0].Payload.EnumerateObject().Select(p => p.Name).Order().SequenceEqual(new[] { "evidence", "name", "npcName", "zone" }) &&
            logRecords[0].Payload.GetProperty("evidence").GetString() == "loot-log-line-and-verified-zone",
            "Log fallback shares only item name, NPC name, verified zone and evidence; it neither invents IDs nor repeats timestamps.");
        Check(ContributionSources.DropsFromLog([log with { ItemName = "" }, log with { NpcName = new string('x', 65) },
            log with { ItemName = "Bad\nName" }, log with { Zone = zone with { Id = 0 } }, log], source).Length == 1,
            "Invalid log observations are skipped independently without losing the valid observation in the same batch.");
        Check(ContributionSources.DropsFromLog([log], source, [direct]).Length == 0 &&
            ContributionSources.DropsFromLog([log with { ItemName = " riven arcana imbued hide ", NpcName = "A TREASURE CHEST" }], source, [direct]).Length == 0,
            "Usable direct loot suppresses its equivalent log fallback despite name casing or surrounding spaces.");
        Check(ContributionSources.DropsFromLog([log], source, [direct with { ObservationZone = otherZone }]).Length == 1 &&
            ContributionSources.DropsFromLog([log], source, [direct with { NpcName = "another chest" }]).Length == 1 &&
            ContributionSources.DropsFromLog([log], source, [direct with { ItemName = "Another Item" }]).Length == 1,
            "Direct loot in a different zone or with a different source or item cannot hide an unrelated log association.");
        Check(ContributionSources.DropsFromLog([log], source, [direct with { ItemId = 0 }, direct with { ObservationZone = null },
            direct with { Evidence = "unknown" }]).Length == 1,
            "An unusable direct observation does not suppress the log fallback.");
        Check(ContributionSources.DropsFromLog([log], source, [matched]).Length == 0,
            "Fallback matching uses a matched corpse's source zone rather than the character's later observation zone.");
        var queue = new ContributionQueue(Path.Combine(directory, "queue"), "https://example.test/api/contributions/v1/catalog", "fixture");
        queue.Enqueue(logRecords); queue.Enqueue(logRecords);
        Check(queue.Count == 1, "Repeated log-source associations deduplicate in the existing contribution queue.");
        var selections = new ContributionDataSelection(Items: false, Spells: false, Recipes: false, Drops: true);
        Check(selections.Includes(logRecords[0].Kind) && !new ContributionDataSelection().Includes(logRecords[0].Kind)
            && !selections.Includes("npc") && !selections.Includes("foraged"),
            "Log fallback uses the existing opt-in Drops selection without enabling unrelated source categories.");
        string wire = Encoding.UTF8.GetString(ContributionPayload.Batches([.. shared, .. logRecords]).Single().Body);
        foreach (string forbidden in new[] { "PRIVATE_", "corpseId", "spawnId", "quantity", "SeenAt", "LootId", "ProcessId", "eqlog_", "from a treasure chest .--" })
            Check(!wire.Contains(forbidden, StringComparison.OrdinalIgnoreCase), "Drop wire excludes local data and raw log content: " + forbidden);

        foreach (var (input, name) in new[] { ("a Rusty Token", "Rusty Token"), ("an Ancient Seal", "Ancient Seal"),
            ("the The Memory of a Hero", "The Memory of a Hero"), ("The Darkened Sea", "The Darkened Sea"),
            ("A Faded Letter", "A Faded Letter"), ("An Ancient Tome", "An Ancient Tome") })
            Check(GatheringLogReader.ParseLootDrop($"--You have looted {input} from a treasure chest .--") == (name, "a treasure chest"),
                "Loot parsing strips only a supplied lower-case article and preserves the catalog name: " + input);
        Check(GatheringLogReader.ParseLootDrop("--You have looted a Rabid Essence from Loken the Rabid's corpse.--") ==
            ("Rabid Essence", "Loken the Rabid"),
            "A named corpse loot message removes only its terminal corpse suffix and needs no extra space before punctuation.");
        Check(GatheringLogReader.ParseLootDrop("--You have looted a Riven Arcana Imbued Hide from a fire-etched chest .--") ==
            ("Riven Arcana Imbued Hide", "a fire-etched chest"),
            "Chest loot preserves the source's lower-case article and internal punctuation.");
        Check(GatheringLogReader.ParseLootDrop("--You have looted a Token from X's corpse guardian.--") ==
            ("Token", "X's corpse guardian"),
            "A source name containing corpse text internally is not shortened.");
        foreach (string message in new[] { "Someone tells you, '--You have looted a Fake Item from a chest .--'",
            "--Someone has looted a Fake Item from a chest .--", "--You have looted a Broken Item from a chest .-- suffix",
            "--You have looted a Bad\tItem from a chest .--", "--You have looted a Bad\ufffdItem from a chest .--",
            "--You have looted a Good Item from " + new string('x', 65) + " .--", new string('x', 513) })
            Check(GatheringLogReader.ParseLootDrop(message) is null, "Loot parsing rejects chat, malformed or out-of-bounds input.");

        string Line(string message, DateTimeOffset? at = null) =>
            $"[{(at ?? now).LocalDateTime.ToString("ddd MMM dd HH:mm:ss yyyy", CultureInfo.InvariantCulture)}] {message}\n";
        const string Loot = "--You have looted a Riven Arcana Imbued Hide from a treasure chest .--";
        string path = Path.Combine(directory, "eqlog_Fixture_server.txt");
        File.WriteAllText(path, Line(Loot));
        var reader = new GatheringLogReader();
        Check(reader.Poll(path, zone, now).Length == 0 && reader.LootDrops.Length == 0,
            "Opening a character log baselines existing loot instead of importing history.");
        File.AppendAllText(path, Line(Loot) + Line("You caught Fish Scales!") +
            Line("Someone tells you, '" + Loot + "'") + Line(Loot, now.AddHours(-1)) + Line(Loot, now.AddMinutes(1)));
        Check(reader.Poll(path, zone, now.AddSeconds(1)).Single().Name == "Fish Scales" &&
            reader.LootDrops is [{ ItemName: "Riven Arcana Imbued Hide", NpcName: "a treasure chest" }] &&
            reader.LootDrops[0].Zone == zone,
            "New loot and gathering share a stable verified zone while chat, stale and future log lines are ignored.");
        Check(reader.Poll(path, zone, now.AddSeconds(2)).Length == 0 && reader.LootDrops.Length == 0,
            "An empty next poll clears the previous loot result rather than submitting it again.");
        File.AppendAllText(path, Line(Loot).TrimEnd('\n'));
        reader.Poll(path, zone, now.AddSeconds(3));
        Check(reader.LootDrops.Length == 0, "An incomplete loot line waits for its newline.");
        File.AppendAllText(path, "\n"); reader.Poll(path, zone, now.AddSeconds(4));
        Check(reader.LootDrops.Length == 1, "A completed loot line is emitted once.");
        File.AppendAllText(path, Line("LOADING, PLEASE WAIT...") + Line(Loot));
        reader.Poll(path, zone, now.AddSeconds(5));
        Check(reader.LootDrops.Length == 0, "A loading marker prevents later loot in the same poll from receiving the old zone.");
        File.AppendAllText(path, Line("You have entered Another Zone.") + Line(Loot));
        reader.Poll(path, zone, now.AddSeconds(6));
        Check(reader.LootDrops.Length == 0, "A logged zone transition must match a fresh game reading before loot attribution resumes.");
        File.AppendAllText(path, Line(Loot)); reader.Poll(path, otherZone, now.AddSeconds(7));
        Check(reader.LootDrops.Length == 0, "The first poll that verifies a changed zone still discards its uncertain interval.");
        File.AppendAllText(path, Line(Loot)); reader.Poll(path, otherZone, now.AddSeconds(8));
        Check(reader.LootDrops.Single().Zone == otherZone, "New loot resumes after the changed memory zone has become stable.");
        File.WriteAllText(path, ""); reader.Poll(path, otherZone, now.AddSeconds(9));
        Check(reader.LootDrops.Length == 0, "Truncating a log clears pending loot and creates a new baseline.");
        File.AppendAllText(path, Line(Loot, now.AddMinutes(1))); reader.Poll(path, otherZone, now.AddMinutes(1));
        Check(reader.LootDrops.Length == 0, "A long reading pause does not import the loot accumulated while paused.");
        reader = new(); reader.Poll(path, zone, now);
        File.AppendAllText(path, Line(Loot).TrimEnd('\n')); reader.Poll(path, otherZone, now.AddSeconds(1));
        File.AppendAllText(path, "\n"); reader.Poll(path, otherZone, now.AddSeconds(2));
        Check(reader.LootDrops.Length == 0, "An unfinished loot line cannot cross a zone boundary when completed later.");
        return checks.ToArray();
    }
}
