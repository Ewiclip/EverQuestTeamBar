namespace TeamBar;

internal static class SpellColumnLayout
{
    private static readonly string[] Badges = ["WAR", "CLR", "PAL", "RNG", "SHD", "DRU", "MNK", "BRD", "ROG", "SHM", "NEC", "WIZ", "MAG", "ENC", "BST", "BER"];
    internal static string ClassBadge(string? name)
    {
        int index = Array.FindIndex(Identity.Classes, c => c.Equals(name, StringComparison.OrdinalIgnoreCase));
        return index < 0 ? "—" : Badges[index];
    }
    internal static string Key(SpellOverlayDefinition definition) => string.IsNullOrWhiteSpace(definition.ColumnGroup)
        ? "bar:" + definition.Id : "group:" + definition.ColumnGroup.Trim().ToUpperInvariant();
    internal static SpellOverlayDefinition[] Members(IEnumerable<SpellOverlayDefinition> definitions, SpellOverlayDefinition member) =>
        definitions.Where(d => Key(d) == Key(member)).OrderBy(d => d.ColumnOrder).ThenBy(d => d.Id, StringComparer.Ordinal).ToArray();
}
