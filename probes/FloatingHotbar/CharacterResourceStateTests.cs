namespace TeamBar;

internal static class CharacterResourceStateTests
{
    internal static void Run(Action<bool, string> check)
    {
        var (definition, original) = SpellOverlayTests.Fixture();
        var capture = original with { CharacterResources = new(42, 67, 81), TargetHealthPercent = 13 };
        var state = SpellOverlayRules.Evaluate(definition, capture);
        bool Resources(SpellOverlayState value, double? hp, double? mana, double? endurance) =>
            value.CharacterHealthPercent == hp && value.CharacterManaPercent == mana && value.CharacterEndurancePercent == endurance;
        check(Resources(state, 42, 67, 81) && state.TargetHealthPercent == 13,
            "The character nameplate receives its own resources independently of target HP.");
        check(Resources(SpellOverlayRules.Evaluate(definition, capture with { Target = null, Buffs = null }), 42, 67, 81),
            "Clearing the selected target leaves verified character resources available.");
        check(Resources(SpellOverlayRules.Evaluate(definition, capture with { Buffs = null, BuffsError = "Fixture unavailable" }), 42, 67, 81),
            "Unavailable target spell effects do not remove independently verified character resources.");
        foreach (var unavailable in new[] { null, capture with { CharacterName = "Another character" }, capture with { CharacterResources = null } })
            check(Resources(SpellOverlayRules.Evaluate(definition, unavailable), null, null, null),
                "Missing or mismatched captures cannot reuse an earlier character's resource fills.");
        check(Resources(SpellOverlayRules.Evaluate(definition with { PersonaClass = "Berserker" },
                capture with { CharacterClass = "Shaman" }), null, null, null),
            "A changed persona cannot populate the earlier persona's nameplate resources.");
        check(Resources(SpellOverlayRules.Evaluate(definition, capture, "Disconnected"), null, null, null),
            "A failed character poll clears old resource fills immediately.");
        check(SpellOverlayRules.Evaluate(definition with { PersonaClass = "Shaman" }, null).CharacterClass is null,
            "A saved class badge does not claim a live class reading while the character is unavailable.");
        check(Resources(SpellOverlayRules.Evaluate(definition, capture with { CharacterResources = new(0, 100, 0) }), 0, 100, 0),
            "Empty resources and full mana retain their actual percentage values.");
        check(Resources(SpellOverlayRules.Evaluate(definition, capture with { CharacterResources = new(double.NaN, double.PositiveInfinity, -1) }), null, null, null)
                && Resources(SpellOverlayRules.Evaluate(definition, capture with { CharacterResources = new(101, double.NegativeInfinity, 99) }), null, null, 99),
            "Invalid percentages remain unavailable without masking other valid resources.");
        var resourcesUnavailable = SpellOverlayRules.Evaluate(definition, capture with { CharacterResources = null });
        check(resourcesUnavailable.Rows.SequenceEqual(state.Rows) && resourcesUnavailable.TargetHealthPercent == 13,
            "An unsupported resource reading preserves target health and spell-button state.");
    }
}
