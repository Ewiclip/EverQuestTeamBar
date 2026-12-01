using TeamBar;

// Stable across saved-button placements; separate from team or watched-spell IDs.
internal static class RepeatActionKeys
{
    internal const int LongClickMilliseconds = 600;
    internal static string Saved(string id) => "saved:" + id;
    internal static string Team(string id) => "team:" + id;
    internal static string Spell(string overlay, int spell, SpellTargetKind target) => $"spell:{overlay}:{spell}:{(int)target}";
}
