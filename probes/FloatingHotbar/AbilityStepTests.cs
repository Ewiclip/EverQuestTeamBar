using TeamBar;

internal static class AbilityStepTests
{
    internal static void Run(Action<bool,string> check, Action<Action,string> reject)
    {
        var spell = new AbilityEntry(SpellTargetKind.Cooldown, 100, "Sample slow");
        var aa = new AbilityEntry(SpellTargetKind.AlternateAbility, 103, "Sample AA", new(103, "Sample disease"));
        var item = new AbilityEntry(SpellTargetKind.Item, 105, "Chestguard", new(101, "Dot"));
        var list = new AbilityStep(AbilityMode.FirstReady, [spell, aa, item]);
        var saved = AbilityStep.Parse(list.Key)!;
        check(saved.Entries.SequenceEqual(list.Entries) && saved.Key == list.Key, "Mixed priorities retain IDs, types, effects and order.");
        reject(() => _ = (list with { Entries = [spell, spell] }).Key, "Duplicate priority entries are rejected.");
        reject(() => _ = (list with { Mode = AbilityMode.Single }).Key, "A single step cannot hold multiple actions.");
        reject(() => _ = (list with { Mode = AbilityMode.FirstMissing, Entries = [item with { Effect = null }] }).Key,
            "An item needs an explicit effect for missing checks.");
        reject(() => AbilityStep.Parse(AbilityStep.Prefix + "{}"), "Malformed ability steps cannot dispatch.");
        var records = new LocalSpellRecord[]
        {
            new(100, spell.Name, 20, 5, 1, 10, 1, true, []),
            new(101, "Dot", 10, 5, 2, 11, 1, true, []),
            new(103, "Sample disease", 10, 5, 3, 13, 1, true, []),
            new(104, "Unknown caster", 10, 5, 4, 14, 1, true, []),
            new(106, "Twin", 0, 5, 5, 16, 1, true, [new(0,470,100,10,100,0), new(1,470,100,13,100,0)])
        };
        var names = new SpellNames(records.ToDictionary(r => r.Id, r => r.Name), null, null, records.ToDictionary(r => r.Id));
        var raw = SpellOverlayTests.Fixture().Capture;
        var npc = raw.Target! with { IsPlayerPet = false };
        var target = raw with { Target = npc, Buffs = raw.Buffs! with { Target = npc } };
        var slow = new AbilityAction(100, spell.Name, 1, "Alt+1", "gem", 0);
        var ability = new AbilityAction(103, aa.Name, 0, "Ctrl+A", "key", 0);
        var chest = new AbilityAction(105, item.Name, -1, null, "unbound", 0) { CanUseCommand = true };
        var snapshot = new AbilitySnapshot([slow, ability, chest]);
        AbilityPick Pick(AbilityStep step, AbilitySnapshot? data = null) => AbilityPriority.Evaluate(step, data ?? snapshot, names, target);
        check(Pick(saved).Key == "Alt+1", "First ready ignores active target effects.");
        check(Pick(saved, new([slow with { Seconds = 5 }, ability, chest])).Key == "Ctrl+A", "A cooling gem yields to the AA.");
        check(Pick(saved, new([slow with { Seconds = null }, ability with { Seconds = 3 }, chest])).Command ==
            new TypeTextStep("/useitem \"Chestguard\"", true), "Unknown timers are skipped and a verified unbound item uses its command.");
        var manual = new AbilityStep(AbilityMode.Single, [item with { ManualKey = "F8" }]);
        check(Pick(manual) is { Key: "F8", Command: null }, "Manual key overrides command fallback.");
        check(Pick(saved, new([slow with { Seconds = 15 }, ability with { Seconds = 3 }])) is { Seconds: 3, Action: null },
            "Wait for the shortest known reuse if nothing is ready.");
        var missing = list with { Mode = AbilityMode.FirstMissing };
        check(Pick(missing).Action == ability, "My casts skips my active slow and ignores another caster's disease.");
        var press = new TeamButton("press", "Team attack",
            [new(new() { Audience = TeamAudience.AllCharacters }, "1"),
             new(new(CharacterId: "oak"), "2"), new(new(PersonaId: "oak-shaman"), missing.Key),
             new(new(PersonaId: "oak-shaman"), "9")]);
        var roster = new TeamDefinition(1, [new("oak", "Oak"), new("ash", "Ash")],
            [new("oak-shaman", "oak", "Shaman"), new("oak-bard", "oak", "Bard")], [press]);
        var route = Routing.Resolve(roster, "press", [new("oak-shaman",101,1001)]);
        check(route.Length == 2 && Pick(route[0].Ability!).Key == "Ctrl+A" && route[1].Key == "9",
            "The active persona uses its priority list and remaining steps independently of the shared key.");
        var paused = press with { DisabledCharacterIds = ["oak"] };
        check(Routing.Resolve(roster with { Buttons = [paused] }, "press",
            [new("oak-shaman",101,1001)]).Length == 0 && Routing.Resolve(roster, "press", [new("oak-bard",101,1001)]).Single().Key == "2",
            "Excluded characters cannot fall back to the shared rule. Enabling restores defaults and overrides.");
        var any = missing with { Caster = SpellCasterKind.Anyone };
        check(Pick(any).Action == chest, "Anyone counts the other caster and moves to the absent item effect.");
        check(Pick(any with { RefreshSeconds = 60 }).Action == ability, "Early refresh starts at the configured threshold.");
        check(Pick(any with { Entries = [spell, aa] }) is { Action: null, Status: "Complete · 1:00" }, "Complete shows the next expiration.");
        check(AbilityPriority.Evaluate(missing, snapshot, names, raw).Action == null &&
            AbilityPriority.Evaluate(missing, snapshot, names, target with { Buffs = null }).Action == null,
            "Unverified ownership and missing observations are never treated as missing effects.");
        check(Pick(any with { Caster = SpellCasterKind.Mine, Entries = [item with { Effect = new(104, "Unknown caster") }] }).Action == null,
            "Unknown caster cannot trigger a recast.");
        var twin = any with { Entries = [new(SpellTargetKind.Cooldown, 106, "Twin")] };
        var gems = new AbilitySnapshot([new(106, "Twin", 2, "Alt+2", "gem 2", 0)]);
        check(Pick(twin, gems).Action == null && Pick(twin with { Caster = SpellCasterKind.Mine }, gems).Key == "Alt+2",
            "A triggered pair requires both effects from eligible casters.");
        check(AbilityPriority.Evaluate(missing, snapshot, names, target, a => a == ability).Action == chest,
            "A recently sent effect yields to the next missing candidate.");
        var tap = new RoutedTap(1, "test", "Test", saved.Summary, 0) { Ability = saved, PauseAfterMilliseconds = 300 };
        var other = new RoutedTap(2, "other", "Other", "1", 2);
        var plan = new ScheduledTapSequence([tap, other]);
        var text = chest.Command!;
        plan.ExpandAbility(tap, new(saved, text, new(new(1, 1, 1, 0, new("Test", 10, 130)), text), chest.Identity, target.Zone, npc.SpawnId));
        check(plan.TakeReady(0) is [{ Key: "/", Generated: not null }, { Key: "1" }], "Command expansion preserves another recipient's key.");
        plan.Acknowledge(1);
        check(plan.Due(2).Single().TextIndex == 2, "A generated command advances only after acknowledgement.");
    }
}

internal sealed partial class FloatingWorkspace
{
    internal void AbilitySequenceSelfTest()
    {
        using var scope = GameDataAccess.FixtureScope(true);
        Start(); EditionWait(() => Ready);
        var rule = live.Team.Buttons[0].Rules[0];
        var step = new AbilityStep(AbilityMode.FirstReady, [new(SpellTargetKind.Cooldown, 200, "Test")]);
        var team = live.Team with { Buttons = [new("mixed", "Mixed", [rule, rule with { Key = step.Key }, rule with { Key = "F2" }])] };
        Routing.Validate(team, live.Clients);
        var route = Routing.Resolve(team, "mixed", live.Clients);
        var delivered = new List<string>();
        bool cooling = false;
        SequenceAbilityFixture = (client, received) =>
        {
            var target = SpellOverlayTests.Fixture().Capture with { ProcessId = client.ProcessId, ProcessStartedUtcTicks = client.StartedUtcTicks,
                CharacterName = client.Character.Name, CharacterClass = client.Character.Class };
            return new(cooling ? AbilityPick.Unavailable("Cooling") :
                new(new(200, "Test", 3, "Alt+3", "gem", 0), "Test", received.Summary, 0), target);
        };
        CheckButtonInput = (_, tap) => { delivered.Add(tap.Key); return null; };
        busy = true; BeginTapSequence(route); EditionWait(() => !busy);
        StandaloneTests.Check(!Failed && delivered.SequenceEqual(["1", "Alt+3", "F2"]), "The sender resolves an ability between two recorded keys.");
        cooling = true;
        delivered.Clear();
        busy = true; BeginTapSequence(route); EditionWait(() => !busy);
        StandaloneTests.Check(!Failed && delivered.SequenceEqual(["1"]), "A blocked ability stops dependent keys without disconnecting.");
    }
}
