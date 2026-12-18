namespace TeamBar;

internal sealed record CollectionItem(string Expansion, string Collection, bool Collected);
internal sealed record CollectionProgress(string Path, DateTime WrittenUtc, string[] Expansions,
    IReadOnlyDictionary<string, CollectionItem[]> Items)
{
    internal CollectionItem[] Find(string name) => Items.TryGetValue(name.Trim(), out var found) ? found : [];
}

// /outputfile achievements writes "Expansion: Category" headers, then achievements
// and their parts indented by tabs and led by C, I or L. Only Collections are read.
internal static class CollectionProgressReader
{
    internal const string Suffix = "-Achievements.txt";

    internal static string? Find(string installation, string character) => Directory.Exists(installation)
        ? Directory.GetFiles(installation, character + "_*" + Suffix)
            .Where(path => Path.GetFileName(path).StartsWith(character + "_", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault()
        : null;

    internal static CollectionProgress Load(string path)
    {
        var written = File.GetLastWriteTimeUtc(path);
        var progress = Parse(path, written, File.ReadAllLines(path, System.Text.Encoding.Latin1));
        if (File.GetLastWriteTimeUtc(path) != written) throw new IOException("The achievements export changed while reading.");
        return progress;
    }

    internal static CollectionProgress Parse(string path, DateTime writtenUtc, IEnumerable<string> lines)
    {
        string? expansion = null, collection = null;
        var expansions = new List<string>(); var achievements = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var parts = new List<(string Name, CollectionItem Item)>();
        foreach (string line in lines)
        {
            int tab = line.IndexOf('\t');
            if (tab < 0)
            {
                int colon = line.LastIndexOf(": ", StringComparison.Ordinal); collection = null;
                expansion = colon > 0 && line[(colon + 2)..].Trim() == "Collections" ? line[..colon].Trim() : null;
                if (expansion is not null && !expansions.Contains(expansion)) expansions.Add(expansion);
                continue;
            }
            if (expansion is null) continue;
            if (line[..tab] is not ("C" or "I" or "L")) throw new InvalidDataException("The achievements export has an unsupported status.");
            bool part = line.Length > tab + 1 && line[tab + 1] == '\t';
            string text = line[(tab + (part ? 2 : 1))..]; int end = text.IndexOf('\t');
            string name = (end < 0 ? text : text[..end]).Trim();
            if (name.StartsWith("(Optional) ", StringComparison.Ordinal)) name = name[11..].Trim();
            if (name.Length == 0) continue;
            if (!part) { collection = name; achievements.Add(name); }
            else if (collection is not null) parts.Add((name, new(expansion, collection, line[0] == 'C')));
        }
        if (expansions.Count == 0) throw new InvalidDataException("The achievements export has no collections.");
        // Meta collections list other collections as parts. Those are never items.
        var items = parts.Where(part => !achievements.Contains(part.Name))
            .GroupBy(part => part.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.Select(part => part.Item).ToArray(), StringComparer.OrdinalIgnoreCase);
        return new(path, writtenUtc, expansions.ToArray(), items);
    }

    internal static string Display(CollectionItem[]? items) => items switch
    {
        null => "",
        [] => "—",
        _ when items.Where(item => !item.Collected).Select(item => item.Collection).Distinct().ToArray() is { Length: > 0 } missing
            => "Missing · " + string.Join(", ", missing),
        _ => "Collected",
    };

    // Unknown progress keeps every listing, so a missing export never hides a needed item.
    internal static BazaarDepotRow[] FilterMissing(BazaarDepotRow[] rows, CollectionProgress? progress, bool enabled, string? expansion) =>
        !enabled || progress is null ? rows
        : rows.Where(row => row.Collections?.Any(item => !item.Collected && (expansion is null || item.Expansion == expansion)) == true).ToArray();
}
