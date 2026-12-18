namespace TeamBar;

internal static class SpellOverlayLetterRankTests
{
    private static SpellOverlayCatalog Catalog(IEnumerable<LocalSpellRecord> records)
    {
        var byId = records.ToDictionary(s => s.Id);
        return new(new(byId.ToDictionary(p => p.Key, p => p.Value.Name), "fixture", null, byId));
    }
    private static LocalSpellRecord Spell(int id, string name, int group, int rank, int target = 5, int duration = 3, int[]? applies = null) =>
        new(id, name, duration, target, 56, group, rank, true, (applies ?? []).Select((child, i) => new LocalSpellEffect(i + 1, 374, 100, child, 100, 0)).ToArray());

    internal static void Run(Action<bool, string> check)
    {
        var (sample, capture) = SpellOverlayTests.Fixture();
        // Shaped like Obliterator's Pact: each Rk. casts its own lettered trigger, and the self buff carries rank metadata.
        LocalSpellRecord[] pact = [Spell(800, "Fixture Pact", 80, 1, duration: 0, applies: [810]), Spell(801, "Fixture Pact Rk. II", 80, 5, duration: 0, applies: [811]),
            Spell(802, "Fixture Pact Rk. III", 80, 10, duration: 0, applies: [812])];
        LocalSpellRecord[] triggers = [Spell(810, "Fixture Pact Trigger Azia", 0, 0), Spell(811, "Fixture Pact Trigger Beza", 0, 0), Spell(812, "Fixture Pact Trigger Caza", 0, 0)];
        LocalSpellRecord[] effects = [Spell(820, "Fixture Pact Effect Azia", 82, 1, 6), Spell(821, "Fixture Pact Effect Beza", 82, 5, 6), Spell(822, "Fixture Pact Effect Caza", 82, 10, 6)];
        var catalog = Catalog([.. pact, .. triggers, .. effects]);
        foreach (var family in new[] { triggers, effects })
            foreach (var spell in family)
                check(catalog.MatchingSpellIds(spell.Id).SequenceEqual(family.Select(s => s.Id)),
                    "Azia, Beza and Caza form one family in rank order when installed evidence confirms it: " + spell.Name);
        check(catalog.MatchingSpellIds(800).SequenceEqual([800, 801, 802]) && !catalog.SameRankFamily(800, 810) && !catalog.SameRankFamily(810, 820),
            "lettered ranks never join their parent or a sibling effect");
        TargetCapture Seen(int id) => capture with { Buffs = capture.Buffs! with { Effects = [new(0, id, "Untrusted observed display name", capture.CharacterName, 18000, 56)] } };
        var watch = new SpellWatch(810, "Pact trigger", ClickKey: "Alt+1");
        var row = SpellOverlayRules.Evaluate(sample with { Spells = [watch] }, Seen(812), catalog: catalog).Rows.Single();
        check(row is { State: "Active", RemainingMilliseconds: 18000 } && ReferenceEquals(row.Rule, watch),
            "a watched Azia trigger counts a Caza trigger from a higher rank on the target");

        LocalSpellRecord[][] unconfirmed =
        [
            [Spell(830, "Flames Azia", 83, 2), Spell(831, "Flames Beza", 83, 2), Spell(832, "Flames Caza", 83, 2)],
            [Spell(833, "Darkness Azia", 0, 0), Spell(834, "Darkness Beza", 0, 0)],
            [Spell(835, "Wrong Rank Azia", 0, 0), Spell(836, "Wrong Rank Beza", 0, 0),
                Spell(837, "Wrong Rk", 84, 1, duration: 0, applies: [836]), Spell(838, "Wrong Rk Rk. II", 84, 5, duration: 0, applies: [835])],
            [Spell(839, "Chance Azia", 0, 0), Spell(840, "Chance Beza", 0, 0),
                Spell(841, "Chance Rk", 85, 1, duration: 0, applies: [839]) with { Effects = [new(1, 374, 50, 839, 100, 0)] },
                Spell(842, "Chance Rk Rk. II", 85, 5, duration: 0, applies: [840])],
            [Spell(843, "Split Azia", 0, 0), Spell(844, "Split Beza", 0, 0),
                Spell(845, "Split One", 86, 1, duration: 0, applies: [843]), Spell(846, "Split Two Rk. II", 87, 5, duration: 0, applies: [844])],
            [Spell(847, "Shared Azia", 0, 0), Spell(848, "Shared Beza", 0, 0), Spell(849, "Shared Rk", 88, 1, duration: 0, applies: [847]),
                Spell(850, "Shared Rk Rk. II", 88, 5, duration: 0, applies: [848]), Spell(851, "Other Rk Rk. II", 89, 5, duration: 0, applies: [848])],
            [Spell(852, "Scope Azia", 90, 1), Spell(853, "Scope Beza", 90, 5, 6)],
        ];
        foreach (var records in unconfirmed)
        {
            var test = Catalog([.. records, .. pact, .. triggers]);
            check(test.MatchingSpellIds(records[0].Id).SequenceEqual([records[0].Id]) && test.MatchingSpellIds(records[1].Id).SequenceEqual([records[1].Id]),
                "letters without matching rank metadata or one guaranteed same-family parent per rank stay separate spells: " + records[0].Name);
        }
        var mixed = Catalog([Spell(860, "Mixed Ward", 91, 1), Spell(861, "Mixed Ward Rk. II", 91, 5), Spell(862, "Mixed Ward Beza", 91, 5), Spell(863, "Beza Ward", 91, 5)]);
        check(mixed.MatchingSpellIds(860).SequenceEqual([860, 861]) && mixed.MatchingSpellIds(862).SequenceEqual([862]) && mixed.MatchingSpellIds(863).SequenceEqual([863]),
            "Rk. and lettered names never mix, and a letter only counts as a final rank word");
    }
}
