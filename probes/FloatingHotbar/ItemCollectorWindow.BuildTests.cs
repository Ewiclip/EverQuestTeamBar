namespace TeamBar;

public partial class ItemCollectorWindow
{
    private static void TestCollectorBuildSelection(ItemCollectorWindow window, Action<bool, string> check)
    {
        var live = new DetectedClient(1, 100, 11, 0, new("Fellwort", 16, 130));
        var beta = live with { ProcessId = 2, Window = 22, ClientChannel = "Beta", BuildSha256 = CollectorBuild.BetaBuildHash };
        var second = live with { ProcessId = 3, Window = 33, Character = new("Rowan", 4, 120) };
        window.ClientChoice.ItemsSource = new[] { live, second };
        window.ClientChoice.SelectedItem = live;
        var fixture = new RecipeSnapshot(1, DateTimeOffset.UtcNow, "Fellwort", Identity.BuildHash,
            "loaded-tradeskill-window-results", "Fixture container", 1, 30,
            [new(30, "Patchwork Boots", 26, 1, 1, 0, true, [new(0, 1, 10, "Fixture ingredient")])], "Synthetic fixture");
        window.AcceptRecipes(fixture);
        window.AcceptDepot(new CollectionDepotCapture(DateTimeOffset.UtcNow, "Live", Identity.BuildHash,
            "Fellwort", "Berserker", true, true, 1, [new(701, "Fixture collectible", 44)]));
        window.AcceptBazaar(new BazaarCapture(DateTimeOffset.UtcNow, "Live", Identity.BuildHash,
            "Fellwort", "Berserker", true, true, 1, [new(0, 701, "Fixture collectible", 3, 15000, "Fixture trader")]));
        window.ClientChoice.SelectedItem = second;
        check(window.recipeSnapshot is null && window.current is null && window.targetCapture is null && window.history.Inspections.Length == 0
            && window.depotCapture is null && window.DepotList.Items.Count == 0
            && window.bazaarCapture is null && window.BazaarList.Items.Count == 0,
            "switching Live clients clears prior snapshots and history");
        check(live.CollectorLabel.Contains("Live")
            && window.SourceState.Text.Contains("Live") && window.SourceState.Text.Contains(Identity.BuildHash[..12]),
            "collector selection and status distinguish channel and exact build");
        check(window.InventoryTab.IsEnabled && window.InspectedTab.IsEnabled && window.DropsTab.IsEnabled
            && !window.MerchantsTab.IsEnabled
            && !window.CollectionDepotTab.IsEnabled
            && !window.BazaarTab.IsEnabled
            && window.TargetTab.IsEnabled
            && window.CapabilityNotice.Text.Contains("will not be read")
            && window.RecipesTab.IsEnabled,
            "Live enables only validated surfaces and explains disabled tabs");
        int attempted = 0; bool rejected = false;
        try { ReadSupported(CollectorBuild.Beta, CollectorCapability.Inventory, () => ++attempted); }
        catch (InvalidDataException) { rejected = true; }
        check(rejected && attempted == 0, "the formerly supported Beta inventory cannot call the capture function");
        rejected = false;
        try { ReadSupported(CollectorBuild.Beta, CollectorCapability.Merchants, () => ++attempted); }
        catch (InvalidDataException) { rejected = true; }
        check(rejected && attempted == 0, "unsupported Beta merchants never call the Live capture function");
        rejected = false;
        try { ReadSupported(CollectorBuild.Live, CollectorCapability.CollectionDepot, () => ++attempted); }
        catch (InvalidDataException) { rejected = true; }
        check(rejected && attempted == 0, "a legacy build without verified depot evidence never calls the new capture function");
        rejected = false;
        try { ReadSupported(CollectorBuild.Live, CollectorCapability.Bazaar, () => ++attempted); }
        catch (InvalidDataException) { rejected = true; }
        check(rejected && attempted == 0, "a legacy build without verified bazaar evidence never calls the new capture function");
        rejected = false;
        try { RequireCaptureSource(live, "Beta", CollectorBuild.BetaBuildHash); }
        catch (InvalidDataException) { rejected = true; }
        check(rejected, "a Beta result cannot enter the Live session");
        rejected = false;
        try { RequireCaptureSource(beta, "Beta", CollectorBuild.BetaBuildHash); }
        catch (InvalidDataException) { rejected = true; }
        check(rejected, "a stale Beta selection cannot accept new Beta captures");
        RequireCaptureSource(live, "Live", Identity.BuildHash);
        window.ClientChoice.ItemsSource = null;
    }
}
