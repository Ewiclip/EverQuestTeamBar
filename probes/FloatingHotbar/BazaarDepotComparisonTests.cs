using System.Globalization;

namespace TeamBar;

internal static class BazaarDepotComparisonTests
{
    internal static void Run(string output)
    {
        var checks = new List<string>();
        void Check(bool value, string name)
        { if (!value) throw new InvalidOperationException(name); checks.Add(name); }
        var now = new DateTimeOffset(2026, 12, 3, 18, 0, 0, TimeSpan.Zero);
        string build = new('a', 64);
        var bazaar = new BazaarCapture(now, "Live", build, "Fixture", "Cleric", true, true, 4,
            [new(0, 1001, "A collectible", 9, 1_900_000, "First trader"),
             new(1, 1001, "A collectible", 3, 1_800_000, "Second trader"),
             new(2, 1002, "A collectible", 2, 700_000, "Third trader"),
             new(3, 1003, "Missing collectible", 1, 1001)]);
        var depot = new CollectionDepotCapture(now, "Live", build, "Fixture", "Cleric", true, true, 2,
            [new(1001, "A collectible", 44), new(1002, "Same item ID with a different display name", 6)]);
        var result = BazaarDepotComparison.Compare(bazaar, depot, now);
        Check(result.BazaarAvailable && result.DepotAvailable && result.Rows.Length == 4,
            "Fresh complete readings from the same character produce one comparison per listing.");
        Check(result.Rows.Select(row => row.ListingIndex).SequenceEqual([0, 1, 2, 3])
            && result.Rows[0].PriceCopper > result.Rows[1].PriceCopper,
            "Comparison preserves the game's result order rather than silently sorting or combining sellers.");
        Check(result.Rows[0].DepotQuantity == 44 && result.Rows[1].DepotQuantity == 44
            && result.Rows[0].Quantity == 9 && result.Rows[1].Quantity == 3
            && result.Rows[0].Key != result.Rows[1].Key,
            "Two sellers of the same item retain their separate offered quantities while sharing the exact depot count.");
        Check(result.Rows[2].DepotQuantity == 6 && result.Rows[3].DepotQuantity == 0,
            "Stock joins only by item ID: equal names cannot merge different items and a missing ID becomes zero.");
        Check(result.Rows.OrderBy(row => row.PriceCopper).First().ListingIndex == 3
            && result.Rows.OrderBy(row => row.DepotQuantity).First().ListingIndex == 3,
            "Price and owned quantities remain numeric for grid sorting.");
        Check(BazaarDepotComparison.TryStockThreshold(" 30 ", out int? threshold) && threshold == 30
            && BazaarDepotComparison.FilterByDepotStock(result.Rows, threshold).Select(row => row.ListingIndex).SequenceEqual([2, 3]),
            "A stock target of thirty hides all sellers of sufficiently stocked items, without using the seller's quantity.");
        var boundaryRows = result.Rows.Select((row, index) => row with { DepotQuantity = index switch { 0 => 29, 1 => 30, 2 => 31, _ => null } }).ToArray();
        Check(BazaarDepotComparison.FilterByDepotStock(boundaryRows, 30).Select(row => row.ListingIndex).SequenceEqual([0, 3]),
            "The stock threshold is inclusive: twenty-nine stays visible, thirty and thirty-one hide, and unknown stock stays visible.");
        Check(BazaarDepotComparison.TryStockThreshold("  ", out threshold) && threshold is null
            && ReferenceEquals(BazaarDepotComparison.FilterByDepotStock(result.Rows, threshold), result.Rows),
            "Clearing the threshold disables filtering without altering the comparison rows.");
        Check(BazaarDepotComparison.TryStockThreshold(int.MaxValue.ToString(CultureInfo.InvariantCulture), out threshold)
            && threshold == int.MaxValue, "The largest supported depot quantity can be used as a threshold.");
        foreach (string invalid in new[] { "0", "-1", "+30", "1.5", "30,000", "collectibles", "2147483648" })
            Check(!BazaarDepotComparison.TryStockThreshold(invalid, out threshold) && threshold is null,
                $"Invalid threshold '{invalid}' cannot leave an old filter active or hide listings.");
        Check(BazaarDepotComparison.FormatPrice(1_900_000, CultureInfo.InvariantCulture) == "1,900 pp"
            && BazaarDepotComparison.FormatPrice(1001, CultureInfo.InvariantCulture) == "1.001 pp"
            && BazaarDepotComparison.FormatPrice(1, CultureInfo.InvariantCulture) == "0.001 pp"
            && BazaarDepotComparison.FormatPrice(0, CultureInfo.InvariantCulture) == "0 pp",
            "Price display preserves copper precision and expresses the verified amount in platinum.");
        Check(BazaarDepotComparison.FormatPrice(long.MaxValue, CultureInfo.InvariantCulture) == "9,223,372,036,854,775.807 pp",
            "Large prices are formatted exactly without floating-point rounding or integer overflow.");
        Check(BazaarDepotComparison.FormatPrice(1234567, CultureInfo.GetCultureInfo("de-DE")) == "1.234,567 pp",
            "Price separators follow the selected culture without changing numeric sorting.");

        void Unknown(CollectionDepotCapture? capture, string name, string? error = null)
        {
            var compared = BazaarDepotComparison.Compare(bazaar, capture, now, depotError: error);
            Check(compared.BazaarAvailable && !compared.DepotAvailable && compared.Rows.Length == bazaar.Items.Length
                && compared.Rows.All(row => row.DepotQuantity is null && row.DepotQuantityDisplay == "—")
                && !string.IsNullOrWhiteSpace(compared.Message), name);
        }
        Unknown(null, "No depot reading keeps all listing stock unknown, not zero.");
        Unknown(depot with { IsOpen = false }, "A closed depot cannot supply old stock counts.");
        Unknown(depot with { Complete = false }, "A loading depot cannot supply partial stock counts.");
        Unknown(depot with { ObservedAtUtc = now.AddSeconds(-15).AddTicks(-1) }, "Depot stock expires immediately beyond its fifteen-second freshness window.");
        Unknown(depot with { ObservedAtUtc = now.AddSeconds(2).AddTicks(1) }, "A depot timestamp beyond the clock tolerance cannot certify stock.");
        Unknown(depot with { CharacterName = "Another" }, "A different character's depot cannot be compared with these listings.");
        Unknown(depot with { CharacterClass = "Warrior" }, "A different persona reading cannot supply stock for an older identity.");
        Unknown(depot with { ClientChannel = "Beta" }, "A different client channel cannot supply depot stock.");
        Unknown(depot with { BuildSha256 = new('b', 64) }, "A different client build cannot supply depot stock.");
        Unknown(depot, "A failed depot refresh invalidates previously complete stock immediately.", "Synthetic failure");
        Unknown(depot with { ReportedItemCount = 3 }, "An inconsistent complete count is treated as unknown stock.");
        Unknown(depot with { Items = [depot.Items[0], depot.Items[0]] }, "Duplicate depot IDs cannot silently overwrite or sum owned stock.");
        Unknown(depot with { Items = [depot.Items[0] with { Quantity = 0 }, depot.Items[1]] }, "An invalid zero-count depot entry cannot certify any stock.");
        Unknown(depot with { Items = [depot.Items[0] with { Quantity = -1 }, depot.Items[1]] }, "Negative depot quantities are rejected.");
        Unknown(depot with { BuildSha256 = "" }, "Missing build context cannot certify stock even when character names agree.");
        var empty = BazaarDepotComparison.Compare(bazaar, depot with { ReportedItemCount = 0, Items = [] }, now);
        Check(empty.DepotAvailable && empty.Rows.All(row => row.DepotQuantity == 0),
            "A fresh complete empty depot legitimately reports zero for every listed item.");
        Check(BazaarDepotComparison.Compare(bazaar, depot with { ObservedAtUtc = now.AddSeconds(-15) }, now).DepotAvailable
            && BazaarDepotComparison.Compare(bazaar, depot with { ObservedAtUtc = now.AddSeconds(2) }, now).DepotAvailable,
            "Freshness and clock-tolerance boundaries agree with the existing depot reading policy.");
        Check(BazaarDepotComparison.Compare(bazaar, depot with { BuildSha256 = build.ToUpperInvariant() }, now).DepotAvailable,
            "Hexadecimal hash letter casing does not create a different executable identity.");

        void Hidden(BazaarCapture? capture, string name, string? error = null, bool active = true)
        {
            var compared = BazaarDepotComparison.Compare(capture, depot, now, bazaarError: error, readingsActive: active);
            Check(!compared.BazaarAvailable && !compared.DepotAvailable && compared.Rows.Length == 0
                && !string.IsNullOrWhiteSpace(compared.Message), name);
        }
        Hidden(null, "Missing Bazaar readings cannot leave a previous search visible as current.");
        Hidden(bazaar with { IsOpen = false }, "Closing Bazaar clears the previous search comparison.");
        Hidden(bazaar with { Complete = false }, "A pending or partial search has no current comparison rows.");
        Hidden(bazaar with { ObservedAtUtc = now.AddSeconds(-16) }, "Stale search results are not presented as current offers.");
        Hidden(bazaar with { ObservedAtUtc = now.AddSeconds(3) }, "Future-dated search results are not presented as current offers.");
        Hidden(bazaar, "A Bazaar refresh failure clears stale offers even if the depot remains fresh.", "Synthetic failure");
        Hidden(bazaar, "Pausing or disabling current readings removes comparisons immediately.", active: false);
        Hidden(bazaar with { ReportedResultCount = 5 }, "A reported search count must agree with the complete listing set.");
        Hidden(bazaar with { Items = [bazaar.Items[0], bazaar.Items[0], bazaar.Items[2], bazaar.Items[3]] },
            "Duplicate listing indices cannot be mistaken for distinct trader offers.");
        Hidden(bazaar with { Items = [bazaar.Items[0] with { PriceCopper = -1 }, .. bazaar.Items[1..]] },
            "A negative listing price invalidates the reading instead of becoming a cheap offer.");
        Hidden(bazaar with { Items = [bazaar.Items[0] with { ItemId = 0 }, .. bazaar.Items[1..]] },
            "An unidentified listing cannot be matched by its display name.");
        var noMatches = BazaarDepotComparison.Compare(bazaar with { ReportedResultCount = 0, Items = [] }, depot, now);
        Check(noMatches.BazaarAvailable && noMatches.DepotAvailable && noMatches.Rows.Length == 0,
            "A verified completed search with no matches remains distinct from unavailable data.");
        CollectorFormat.WriteNew(output, new { passed = true, checks, gameInputSent = false, processMemoryRead = false });
    }
}
