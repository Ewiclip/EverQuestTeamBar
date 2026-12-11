using System.Globalization;

// The client resolves lore-equipped group IDs with dbstr category 46. This
// optional text belongs to the same installation as the verified definition.
internal static class InstalledItemLoreGroups
{
    private static readonly object Sync = new();
    private static (string Path, long Length, DateTime Modified)? stamp;
    private static Dictionary<int, string> names = [];

    internal static IReadOnlyDictionary<int, string> Read(IEnumerable<ItemData> items, string path)
    {
        var ids = items.Select(item => item.CandidateDetails.Extended?.LoreEquippedGroup ?? 0)
            .Where(id => id > 0).ToHashSet();
        if (ids.Count == 0) return new Dictionary<int, string>();
        lock (Sync)
        {
            try
            {
                var file = new FileInfo(Path.GetFullPath(path));
                if (!file.Exists || file.Length > 128 * 1024 * 1024) return new Dictionary<int, string>();
                var current = (file.FullName, file.Length, file.LastWriteTimeUtc);
                if (stamp != current)
                {
                    var loaded = Parse(File.ReadLines(file.FullName));
                    var after = new FileInfo(file.FullName);
                    if (after.Length != file.Length || after.LastWriteTimeUtc != file.LastWriteTimeUtc)
                        throw new InvalidDataException("Item group text changed during reading.");
                    names = loaded; stamp = current;
                }
                return names.Where(pair => ids.Contains(pair.Key)).ToDictionary(pair => pair.Key, pair => pair.Value);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
            { stamp = null; names.Clear(); return new Dictionary<int, string>(); }
        }
    }

    internal static Dictionary<int, string> Parse(IEnumerable<string> lines)
    {
        var result = new Dictionary<int, string>(); var ambiguous = new HashSet<int>();
        int count = 0, characters = 0;
        foreach (string line in lines)
        {
            if (++count > 1_000_000 || line.Length > 65536) throw new InvalidDataException("Item group text exceeds its bounds.");
            var parts = line.Split('^');
            if (!(parts.Length == 4 || parts.Length == 5 && parts[4] == "") || parts[1] != "46"
                || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int id)
                || id is < 1 or > 10_000_000 || parts[2].Length is < 1 or > 200
                || parts[2].Any(c => c is < ' ' or > '~' or '<' or '>')) continue;
            if (result.TryGetValue(id, out string? previous)) { if (previous != parts[2]) ambiguous.Add(id); }
            else
            {
                result[id] = parts[2]; characters += parts[2].Length;
                if (characters > 16 * 1024 * 1024) throw new InvalidDataException("Item group text cache exceeds its bounds.");
            }
        }
        foreach (int id in ambiguous) result.Remove(id);
        return result;
    }

    internal static ItemData Enrich(ItemData item, IReadOnlyDictionary<int, string> groups) =>
        item.CandidateDetails.Extended is { } extended
            ? item with { CandidateDetails = item.CandidateDetails with { Extended = extended with
                { LoreEquippedGroupName = groups.GetValueOrDefault(extended.LoreEquippedGroup) } } }
            : item;
}
