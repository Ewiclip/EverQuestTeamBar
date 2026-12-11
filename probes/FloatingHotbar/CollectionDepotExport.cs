using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TeamBar;

// A complete stock snapshot for an explicitly chosen depot on the receiving
// website. Observing character is context, never an inferred game-account ID.
internal sealed record CollectionDepotExportItem(int ItemId, string Name, int Quantity);
internal sealed record CollectionDepotExportDocument(string Format, int Version, DateTime CapturedAtUtc,
    string CharacterName, bool Complete, int DistinctItemCount, CollectionDepotExportItem[] Items);

internal static class CollectionDepotExport
{
    internal const string Format = "team-bar.collection-depot";
    internal const int Version = 1, MaximumItems = 50000;
    internal const int MaximumBytes = 8 * 1024 * 1024;
    internal static CollectionDepotExportDocument Create(CollectionDepotCapture capture, DateTimeOffset? now = null)
    {
        ArgumentNullException.ThrowIfNull(capture);
        if (!capture.IsOpen || !capture.Complete || capture.Items is null
            || capture.ReportedItemCount != capture.Items.Length || capture.Items.Length > MaximumItems)
            throw new InvalidDataException("The depot is not a verified complete snapshot. Open it and wait for every item to load.");
        string characterName = capture.CharacterName ?? "";
        if (!Regex.IsMatch(characterName, @"\A[a-z][a-z'-]{1,63}\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)
            || capture.ObservedAtUtc.Offset != TimeSpan.Zero || capture.ObservedAtUtc.Year < 2000
            || capture.ObservedAtUtc > (now ?? DateTimeOffset.UtcNow).AddMinutes(5))
            throw new InvalidDataException("The depot's character or capture time is invalid.");
        var ids = new HashSet<int>();
        var items = new CollectionDepotExportItem[capture.Items.Length];
        for (int i = 0; i < capture.Items.Length; i++)
        {
            var item = capture.Items[i];
            if (item is null || item.ItemId <= 0 || !ids.Add(item.ItemId) || item.Quantity <= 0
                || string.IsNullOrWhiteSpace(item.Name) || item.Name.Length > 255 || item.Name != item.Name.Trim()
                || item.Name.Any(character => character < ' ' || character is >= '\u007f' and <= '\u009f'))
                throw new InvalidDataException("The depot contains an invalid or duplicate item. No partial file was exported.");
            items[i] = new(item.ItemId, item.Name, item.Quantity);
        }
        var timestamp = new DateTime(capture.ObservedAtUtc.UtcTicks / TimeSpan.TicksPerMillisecond * TimeSpan.TicksPerMillisecond, DateTimeKind.Utc);
        return new(Format, Version, timestamp, characterName,
            true, items.Length, items.OrderBy(item => item.ItemId).ToArray());
    }
    internal static void WriteNew(string path, CollectionDepotExportDocument snapshot)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(snapshot, CollectorFormat.Json);
        if (bytes.Length > MaximumBytes)
            throw new InvalidDataException("This depot file exceeds the website's 8 MiB import limit. No partial file was exported.");
        CollectorFormat.WriteNewBytes(path, bytes);
    }
    internal static string FileName(CollectionDepotExportDocument snapshot) =>
        $"collection-depot-{snapshot.CharacterName}-{snapshot.CapturedAtUtc.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}.json";
}
