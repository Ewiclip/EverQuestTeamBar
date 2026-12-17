using System.Text.RegularExpressions;

namespace TeamBar;

internal static class EqKeyMap
{
    internal static IEnumerable<string> PersonaFiles(string folder, CharacterIdentity character)
    {
        string name = character.Name;
        string badge = SpellColumnLayout.ClassBadge(character.Class);
        return Directory.EnumerateFiles(folder, $"{name}_*_{badge}.ini")
            .Where(path => Regex.IsMatch(Path.GetFileName(path),
                $@"^{Regex.Escape(name)}_[a-zA-Z0-9]+_{badge}\.ini$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));
    }

    internal readonly record struct Entry(string Section, string Name, string Value);

    internal static IEnumerable<Entry> Entries(IEnumerable<string> lines)
    {
        string section = "";
        foreach (string line in lines)
        {
            string text = line.Trim();
            if (text.StartsWith('[')) { section = text.ToUpperInvariant(); continue; }
            int equals = text.IndexOf('=');
            if (equals > 0) yield return new(section, text[..equals].Trim().ToUpperInvariant(), text[(equals + 1)..].Trim());
        }
    }

    internal static (string Name, int Code)[] Effective(IEnumerable<string> settings, IEnumerable<Entry> persona)
    {
        static bool IsKey(Entry entry) => entry.Section == "[KEYMAPS]" &&
            entry.Name.StartsWith("KEYMAPPING_", StringComparison.Ordinal);

        // Each primary and alternate is overridden separately. Zero explicitly
        // clears a key. Keep duplicate entries within a file for conflict checks.
        var overrides = persona.Where(IsKey).ToArray();
        var replaced = overrides.Select(e => e.Name).ToHashSet(StringComparer.Ordinal);
        return overrides.Concat(Entries(settings).Where(e => IsKey(e) && !replaced.Contains(e.Name)))
            .Select(e => (e.Name, int.TryParse(e.Value, out int code) ? code : -1)).ToArray();
    }
}
