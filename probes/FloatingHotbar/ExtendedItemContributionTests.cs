using System.Text.Json;

namespace TeamBar;

internal static class ExtendedItemContributionTests
{
    internal static void Run(string output)
    {
        if (File.Exists(output)) throw new IOException("Use a new extended-item-contribution output.");
        var checks = new List<string>();
        void Check(bool condition, string name)
        { if (!condition) throw new InvalidOperationException(name); checks.Add(name); }
        var source = new ContributionSource("Team Bar extended item fixture", "Live", "1", new string('a', 64), "live-item-display-effects-4");
        var basic = new CandidateDetails("Fixture casting augment", 5895, 2070527, 65535, 65535,
            130, 0, false, false, false, false, false, 0, 52, 476, 476, 476, 0, 0, 393216, 1);
        var extra = new ExtendedItemDetails(1, 0, 1842, 12, 12, 12, 12, 12, 12, 12, 14, 14, 20, 1001)
        { LoreEquippedGroupName = "Fixture casting augmentation group" };
        var item = new ItemData(173985, "Fixture casting augment", basic);
        var effects = new Dictionary<int, ItemSpellReference[]> { [item.ItemId] = [new("Focus", 75253, "Fixture casting focus")] };
        var old = ContributionPayload.Items([item], source).Single();
        var oldWithEffects = ContributionPayload.Items([item], source, effects: effects).Single();
        var enriched = ContributionPayload.Items([item with { CandidateDetails = basic with { Extended = extra } }], source, effects: effects).Single();
        var details = enriched.Payload.GetProperty("candidateDetails");
        var expected = new Dictionary<string, int>
        {
            ["weightTenths"] = 1, ["size"] = 0, ["tribute"] = 1842,
            ["heroicStrength"] = 12, ["heroicStamina"] = 12, ["heroicAgility"] = 12, ["heroicDexterity"] = 12,
            ["heroicIntelligence"] = 12, ["heroicWisdom"] = 12, ["heroicCharisma"] = 12,
            ["healAmount"] = 14, ["spellDamage"] = 14, ["clairvoyance"] = 20,
            ["loreEquippedGroup"] = 1001
        };
        Check(expected.All(pair => details.GetProperty(pair.Key).GetInt32() == pair.Value)
            && details.GetProperty("loreEquippedGroupName").GetString() == extra.LoreEquippedGroupName
            && !details.TryGetProperty("extended", out _) && !details.TryGetProperty("prestige", out _),
            "extended item fields use the explicit flat wire contract with exact values and units");
        Check(details.GetProperty("augmentationType").GetInt32() == 393216 && details.GetProperty("loreGroup").GetInt32() == 0
            && details.GetProperty("loreEquippedGroup").GetInt32() == 1001,
            "raw augmentation mask and ordinary lore group remain distinct from the lore-equipped group");
        Check(enriched.Payload.GetProperty("effects").GetArrayLength() == 1
            && enriched.Payload.GetProperty("effects")[0].GetProperty("kind").GetString() == "Focus",
            "extended stats preserve the intrinsic Focus reference without manufacturing a Proc slot");
        Check(enriched.Fingerprint != oldWithEffects.Fingerprint
            && ContributionPayload.RecordKey(enriched) != ContributionPayload.RecordKey(oldWithEffects),
            "a newly enriched observation has a new review fingerprint rather than being suppressed as its old basic definition");
        Check(!ContributionPayload.HasExtendedItemDetails(old)
            && expected.Keys.All(key => !old.Payload.GetProperty("candidateDetails").TryGetProperty(key, out _))
            && !old.Payload.GetProperty("candidateDetails").TryGetProperty("loreEquippedGroupName", out _),
            "legacy or unverified optional details remain absent instead of becoming fabricated zeros");

        var zero = new ExtendedItemDetails(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
        var zeroRecord = ContributionPayload.Items([item with { CandidateDetails = basic with { Extended = zero } }], source).Single();
        var zeroDetails = zeroRecord.Payload.GetProperty("candidateDetails");
        Check(expected.Keys.All(key => zeroDetails.GetProperty(key).GetInt32() == 0)
            && !zeroDetails.TryGetProperty("loreEquippedGroupName", out _),
            "verified numeric zeros survive serialization while an unavailable group name remains omitted");
        var legacy = ContributionPayload.LegacyItemDetails(enriched);
        Check(!ContributionPayload.HasExtendedItemDetails(legacy)
            && legacy.Fingerprint == oldWithEffects.Fingerprint
            && legacy.Payload.GetProperty("effects")[0].GetProperty("spellId").GetInt32() == 75253,
            "a receiver without extended details receives its original item fingerprint while retaining supported effects");
        Check(ContributionPayload.GenericV1(enriched).Fingerprint == old.Fingerprint
            && !ContributionPayload.GenericV1(enriched).Payload.TryGetProperty("effects", out _),
            "Generic API projection removes new stats and effects without changing its legacy queue identity");
        Check(ContributionPayload.LegacyItemDetails(legacy).Fingerprint == legacy.Fingerprint
            && ContributionPayload.GenericV1(ContributionPayload.GenericV1(enriched)).Fingerprint == old.Fingerprint,
            "receiver projections are idempotent");
        var statsOnly = ContributionPayload.Items([item with { CandidateDetails = basic with { Extended = extra } }], source).Single();
        Check(ContributionPayload.ForReceiver(enriched, false, false).Fingerprint == old.Fingerprint
            && ContributionPayload.ForReceiver(enriched, false, true).Fingerprint == oldWithEffects.Fingerprint
            && ContributionPayload.ForReceiver(enriched, true, false).Fingerprint == statsOnly.Fingerprint
            && ContributionPayload.ForReceiver(enriched, true, true).Fingerprint == enriched.Fingerprint,
            "all four receiver capability combinations preserve the exact matching stats and effects payload fingerprints");

        var invalid = new[]
        {
            extra with { WeightTenths = -1 }, extra with { WeightTenths = 1_000_001 },
            extra with { Size = -1 }, extra with { Size = 256 }, extra with { Tribute = -1 },
            extra with { HeroicStrength = -1_000_001 }, extra with { HeroicStamina = 1_000_001 },
            extra with { HeroicAgility = 1_000_001 }, extra with { HeroicDexterity = 1_000_001 },
            extra with { HeroicIntelligence = 1_000_001 }, extra with { HeroicWisdom = 1_000_001 },
            extra with { HeroicCharisma = 1_000_001 }, extra with { HealAmount = 1_000_001 },
            extra with { SpellDamage = -1_000_001 }, extra with { Clairvoyance = 1_000_001 },
            extra with { LoreEquippedGroup = -2 }, extra with { LoreEquippedGroup = 10_000_001 },
            extra with { LoreEquippedGroupName = "Control\nname" }, extra with { LoreEquippedGroupName = "\ud800" },
            extra with { LoreEquippedGroupName = new string('x', 256) }, extra with { LoreEquippedGroupName = " " }
        };
        var rejections = new List<ContributionRejection>();
        var rejectedRecords = ContributionPayload.Items(invalid.Select(value => item with { CandidateDetails = basic with { Extended = value } }), source, rejections.Add);
        Check(rejectedRecords.Length == 0 && rejections.Count == invalid.Length
            && rejections.All(rejection => rejection.Kind == "item" && rejection.EntityId == item.ItemId && rejection.Reason.Length > 0),
            "malformed extended numbers and group names are rejected with item-specific diagnostics");
        var unicode = ContributionPayload.Items([item with { CandidateDetails = basic with
            { Extended = extra with { LoreEquippedGroupName = "  Groupe Élan 雪  " } } }], source).Single();
        Check(unicode.Payload.GetProperty("candidateDetails").GetProperty("loreEquippedGroupName").GetString() == "Groupe Élan 雪",
            "valid Unicode group names survive normalized wire serialization");

        var distinct = extra with { HeroicStrength = 11, HeroicStamina = 12, HeroicAgility = 13, HeroicDexterity = 14,
            HeroicIntelligence = 15, HeroicWisdom = 16, HeroicCharisma = 17 };
        var mapped = ContributionPayload.Items([item with { CandidateDetails = basic with { Extended = distinct } }], source).Single()
            .Payload.GetProperty("candidateDetails");
        Check(mapped.GetProperty("heroicStrength").GetInt32() == 11 && mapped.GetProperty("heroicStamina").GetInt32() == 12
            && mapped.GetProperty("heroicAgility").GetInt32() == 13 && mapped.GetProperty("heroicDexterity").GetInt32() == 14
            && mapped.GetProperty("heroicIntelligence").GetInt32() == 15 && mapped.GetProperty("heroicWisdom").GetInt32() == 16
            && mapped.GetProperty("heroicCharisma").GetInt32() == 17,
            "different heroic values preserve their named stat assignments");

        string fixtureDirectory = Path.ChangeExtension(Path.GetFullPath(output), null) + ".fixtures";
        Directory.CreateDirectory(fixtureDirectory);
        string fixturePath = Path.Combine(fixtureDirectory, "fixture-batch.json");
        var batch = ContributionPayload.Batches([enriched]).Single();
        CollectorFormat.WriteNewBytes(fixturePath, batch.Body);
        using var written = JsonDocument.Parse(File.ReadAllBytes(fixturePath));
        Check(written.RootElement.GetProperty("schemaVersion").GetInt32() == 1
            && written.RootElement.GetProperty("items")[0].GetProperty("candidateDetails").GetProperty("weightTenths").GetInt32() == 1,
            "receiver fixture uses the actual production batch serializer");
        CollectorFormat.WriteNew(output, new { passed = true, checks, fixturePath, gameInputSent = false, processMemoryRead = false, uploadsSent = false });
    }
}
