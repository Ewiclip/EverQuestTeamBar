using System.IO.Compression;

namespace TeamBar;

// The atlas files remain in the application resource. No EQ folder or writable
// extraction directory is needed to render the built-in artwork.
internal static class BundledEqIcons
{
    private static readonly object Gate = new();
    private static readonly Lazy<ZipArchive?> Archive = new(() =>
    {
        var stream = typeof(BundledEqIcons).Assembly.GetManifestResourceStream("TeamBar.EqIcons.zip");
        return stream is null ? null : new ZipArchive(stream, ZipArchiveMode.Read);
    });
    private static readonly Lazy<Dictionary<string, ZipArchiveEntry>> Entries = new(() =>
        Archive.Value?.Entries.ToDictionary(entry => entry.FullName, StringComparer.OrdinalIgnoreCase) ?? []);

    internal static bool Contains(string name)
    {
        lock (Gate) return Entries.Value.ContainsKey(name);
    }

    internal static Stream? Open(string name)
    {
        lock (Gate)
        {
            if (!Entries.Value.TryGetValue(name, out var entry)) return null;
            if (entry.Length is < 1 or > 8 * 1024 * 1024)
                throw new InvalidDataException("Invalid bundled icon entry.");
            using var input = entry.Open();
            var bytes = new byte[checked((int)entry.Length)];
            input.ReadExactly(bytes);
            return new MemoryStream(bytes, writable: false);
        }
    }
}
