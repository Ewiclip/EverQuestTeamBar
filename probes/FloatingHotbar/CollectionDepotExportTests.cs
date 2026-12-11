using System.Text.Json;

namespace TeamBar;

internal static class CollectionDepotExportTests
{
    internal static void Run(string output)
    {
        var checks = new List<string>();
        void Check(bool value, string message)
        { if (!value) throw new InvalidOperationException(message); checks.Add(message); }
        var at = new DateTimeOffset(2026, 12, 3, 7, 15, 0, TimeSpan.Zero);
        var capture = new CollectionDepotCapture(at, "Live", Identity.BuildHash, "Fixture", "Cleric", true, true, 3,
            [new(702, "Farmer's tool", 44), new(701, "A \"quoted\" collectible", 1), new(703, "Collectible é", 99999)]);
        var document = CollectionDepotExport.Create(capture, at);
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(document, CollectorFormat.Json));
        Check(json.RootElement.EnumerateObject().Select(property => property.Name).SequenceEqual(
            ["format", "version", "capturedAtUtc", "characterName", "complete", "distinctItemCount", "items"]),
            "Depot export has only the versioned website stock contract; no server setup, paths, process IDs or account identifiers.");
        Check(document is { Format: CollectionDepotExport.Format, Version: 1, CharacterName: "Fixture", Complete: true, DistinctItemCount: 3 }
            && json.RootElement.GetProperty("capturedAtUtc").GetString() == "2026-12-03T07:15:00Z",
            "The document preserves the original UTC observation time and observing character.");
        Check(document.Items.Select(item => item.ItemId).SequenceEqual([701, 702, 703])
            && document.Items.Single(item => item.ItemId == 702).Quantity == 44
            && json.RootElement.GetProperty("items")[0].GetProperty("name").GetString() == "A \"quoted\" collectible",
            "Export keeps exact quantities, punctuation and Unicode while sorting unique item IDs.");
        Check(CollectionDepotExport.FileName(document) == "collection-depot-Fixture-20261203-071500.json",
            "The suggested filename uses a safe character name and the capture time.");
        void Reject(CollectionDepotCapture value, string message)
        {
            bool rejected = false;
            try { CollectionDepotExport.Create(value, at); } catch (InvalidDataException) { rejected = true; }
            Check(rejected, message);
        }
        Reject(capture with { IsOpen = false }, "A closed depot cannot export cached stock as a current complete depot.");
        Reject(capture with { Complete = false }, "An incomplete or loading list cannot produce a replacement snapshot.");
        Reject(capture with { ReportedItemCount = 4 }, "The full reported count must match exported distinct rows.");
        Reject(capture with { Items = [capture.Items[0], capture.Items[0], capture.Items[2]] }, "Duplicate item IDs cannot silently aggregate or overwrite stock.");
        Reject(capture with { Items = [capture.Items[0] with { Quantity = 0 }, capture.Items[1], capture.Items[2]] }, "Zero quantities are rejected rather than treated as complete-stock deletions.");
        Reject(capture with { Items = [capture.Items[0] with { ItemId = -1 }, capture.Items[1], capture.Items[2]] }, "Invalid item IDs are rejected.");
        Reject(capture with { Items = [capture.Items[0] with { Name = "line\nbreak" }, capture.Items[1], capture.Items[2]] }, "Item control characters are rejected.");
        Reject(capture with { Items = [capture.Items[0] with { Name = "item\u0085name" }, capture.Items[1], capture.Items[2]] }, "C1 item controls rejected by the website cannot enter an export.");
        Reject(capture with { CharacterName = "../account" }, "Character context cannot introduce filename paths.");
        Reject(capture with { ObservedAtUtc = at.ToOffset(TimeSpan.FromHours(1)) }, "The capture timestamp must explicitly use UTC.");
        Reject(capture with { ObservedAtUtc = at.AddMinutes(6) }, "A capture too far in the future cannot replace current stock.");
        var empty = CollectionDepotExport.Create(capture with { Items = [], ReportedItemCount = 0 }, at);
        Check(empty is { Complete: true, DistinctItemCount: 0, Items.Length: 0 },
            "A genuinely complete empty depot is represented explicitly for the website's separate clear confirmation.");
        string directory = Path.GetFullPath(output) + ".fixtures";
        Directory.CreateDirectory(directory);
        string fixture = Path.Combine(directory, CollectionDepotExport.FileName(document));
        CollectionDepotExport.WriteNew(fixture, document);
        using var written = JsonDocument.Parse(File.ReadAllBytes(fixture));
        Check(File.Exists(fixture) && written.RootElement.GetProperty("items").GetArrayLength() == 3,
            "The actual JSON writer emits the full stock fixture consumed by website compatibility tests.");
        bool overwriteBlocked = false;
        try { CollectionDepotExport.WriteNew(fixture, empty); } catch (IOException) { overwriteBlocked = true; }
        using var preserved = JsonDocument.Parse(File.ReadAllBytes(fixture));
        Check(overwriteBlocked && preserved.RootElement.GetProperty("items").GetArrayLength() == 3,
            "A failed overwrite leaves the previous export intact.");
        var precise = CollectionDepotExport.Create(capture with { ObservedAtUtc = at.AddTicks(1234567) }, at);
        using var preciseJson = JsonDocument.Parse(JsonSerializer.Serialize(precise, CollectorFormat.Json));
        Check(preciseJson.RootElement.GetProperty("capturedAtUtc").GetString() == "2026-12-03T07:15:00.123Z",
            "Submillisecond capture precision is normalized to the website's persisted UTC milliseconds.");
        var largeItems = Enumerable.Range(100000, 30000).Select(id => new CollectionDepotEntry(id, new string('x', 255), 1)).ToArray();
        var large = CollectionDepotExport.Create(capture with { Items = largeItems, ReportedItemCount = largeItems.Length }, at);
        int largeBytes = JsonSerializer.SerializeToUtf8Bytes(large, CollectorFormat.Json).Length;
        int rowBytes = largeBytes - JsonSerializer.SerializeToUtf8Bytes(large with { Items = large.Items[..^1], DistinctItemCount = large.Items.Length - 1 }, CollectorFormat.Json).Length;
        int fittingCount = large.Items.Length - (int)Math.Ceiling((largeBytes - CollectionDepotExport.MaximumBytes) / (double)rowBytes);
        var fitting = large with { Items = large.Items[..fittingCount], DistinctItemCount = fittingCount };
        string largePath = Path.Combine(directory, "near-import-byte-limit.json");
        CollectionDepotExport.WriteNew(largePath, fitting);
        Check(new FileInfo(largePath).Length <= CollectionDepotExport.MaximumBytes
            && CollectionDepotExport.MaximumBytes - new FileInfo(largePath).Length < rowBytes,
            "A complete valid snapshot just below the website's UTF-8 file-size limit remains exportable.");
        string rejectedPath = Path.Combine(directory, "over-import-byte-limit.json");
        bool tooLarge = false;
        try { CollectionDepotExport.WriteNew(rejectedPath, large with { Items = large.Items[..(fittingCount + 1)], DistinctItemCount = fittingCount + 1 }); }
        catch (InvalidDataException) { tooLarge = true; }
        Check(tooLarge && !File.Exists(rejectedPath) && !Directory.EnumerateFiles(directory, "*.tmp").Any(),
            "One additional row beyond the import byte limit is rejected before creating any partial file.");
        CollectorFormat.WriteNew(output, new { passed = true, checks, fixture, gameInputSent = false, processMemoryRead = false });
    }
}
