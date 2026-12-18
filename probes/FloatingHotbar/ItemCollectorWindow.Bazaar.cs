using System.ComponentModel;
using System.Windows.Data;
using W = System.Windows;

namespace TeamBar;

public partial class ItemCollectorWindow
{
    private BazaarCapture? bazaarCapture;
    private string? bazaarError;
    private BazaarDepotRow[] bazaarRows = [];
    private BazaarDepotComparisonResult? bazaarComparison;
    internal Func<DateTimeOffset> BazaarClock = () => DateTimeOffset.UtcNow;
    private CollectionProgress? collectionProgress;
    private string? collectionError, collectionCharacter;
    private DateTimeOffset nextCollectionSearch;
    private bool fillingCollectionChoices, collectionFailed;
    internal Func<DetectedClient, string?> CollectionExportPath = client =>
        CollectionProgressReader.Find(CollectorBuild.ForClient(client).InstallationPath, client.Character.Name);
    private sealed record CollectionChoice(string Label, bool Missing, string? Expansion) { public override string ToString() => Label; }

    private void AcceptBazaar(BazaarCapture capture)
    { bazaarCapture = capture; UpdateBazaar(); }

    private void BazaarStockFilter_Changed(object sender, System.Windows.Controls.TextChangedEventArgs e) => UpdateBazaar();
    private void BazaarCollectionFilter_Changed(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    { if (!fillingCollectionChoices) UpdateBazaar(); }

    private void RefreshCollections()
    {
        if (review || ClientChoice.SelectedItem is not DetectedClient client)
        { collectionProgress = null; collectionError = null; collectionCharacter = null; collectionFailed = false; FillCollectionChoices(); return; }
        var now = DateTimeOffset.UtcNow;
        if (collectionCharacter == client.Character.Name && now < nextCollectionSearch) return;
        collectionCharacter = client.Character.Name; nextCollectionSearch = now.AddSeconds(5);
        try
        {
            string? path = CollectionExportPath(client); collectionFailed = false;
            if (path is null)
            { collectionProgress = null; collectionError = $"No achievements export for {client.Character.Name}. Run /outputfile achievements in EverQuest to compare listings with their collections."; }
            else if (collectionProgress is not { } current || current.Path != path || current.WrittenUtc != File.GetLastWriteTimeUtc(path))
            { collectionProgress = CollectionProgressReader.Load(path); collectionError = null; }
        }
        catch (Exception error) { collectionProgress = null; collectionFailed = true; collectionError = "The achievements export could not be read. " + error.Message; }
        FillCollectionChoices();
    }

    private void FillCollectionChoices()
    {
        var choices = new List<CollectionChoice> { new("All listings", false, null), new("Items missing from any collection", true, null) };
        if (collectionProgress is { } progress)
            choices.AddRange(Enumerable.Reverse(progress.Expansions).Select(expansion => new CollectionChoice("Items missing from " + expansion, true, expansion)));
        // Keep a chosen expansion while its export is missing rather than silently showing everything.
        var current = BazaarCollectionFilter.SelectedItem as CollectionChoice;
        if (current is not null && choices.All(choice => choice.Label != current.Label)) choices.Add(current);
        if (current is not null && BazaarCollectionFilter.Items.Cast<CollectionChoice>().Select(choice => choice.Label)
            .SequenceEqual(choices.Select(choice => choice.Label))) return;
        string? selected = current?.Label;
        fillingCollectionChoices = true;
        try
        {
            BazaarCollectionFilter.ItemsSource = choices;
            BazaarCollectionFilter.SelectedItem = choices.FirstOrDefault(choice => choice.Label == selected) ?? choices[0];
        }
        finally { fillingCollectionChoices = false; }
    }

    private void ClearBazaarStockFilter_Click(object sender, W.RoutedEventArgs e)
    { BazaarStockThreshold.Clear(); BazaarStockThreshold.Focus(); }

    private void ResetBazaar()
    {
        bazaarCapture = null; bazaarError = null;
        bazaarRows = [];
        BazaarList.ItemsSource = bazaarRows;
        CollectionViewSource.GetDefaultView(bazaarRows).SortDescriptions.Clear();
        foreach (var column in BazaarList.Columns) column.SortDirection = null;
        UpdateBazaar();
    }

    private void UpdateBazaar()
    {
        if (!initialized || DataTabs.SelectedItem != BazaarTab) return;
        RefreshCollections();
        string? error = bazaarError;
        if (bazaarCapture is { } capture && (ClientChoice.SelectedItem is not DetectedClient selectedClient
            || selectedClient.Character.Name != capture.CharacterName || selectedClient.Character.Class != capture.CharacterClass
            || selectedClient.ClientChannel != capture.ClientChannel || selectedClient.BuildSha256 != capture.BuildSha256))
            error = "Refresh the selected character before comparing bazaar results.";
        bool active = !review && !closed && !paused && DataCollectionAccess.CanCollect;
        bazaarComparison = BazaarDepotComparison.Compare(bazaarCapture, depotCapture, BazaarClock(), error, depotError, active);
        bool validFilter = BazaarDepotComparison.TryStockThreshold(BazaarStockThreshold.Text, out int? threshold);
        BazaarStockFilterHint.Text = validFilter ? "Blank shows all listings. Unknown stock stays visible."
            : "Enter a whole number from 1 to 2,147,483,647, or clear the field. Showing all listings.";
        BazaarStockFilterHint.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, validFilter ? "Muted" : "Error");
        BazaarStockThreshold.SetResourceReference(System.Windows.Controls.Control.BorderBrushProperty, validFilter ? "Line" : "Error");
        var rows = collectionProgress is { } progress
            ? bazaarComparison.Rows.Select(row => row with { Collections = progress.Find(row.Name) }).ToArray() : bazaarComparison.Rows;
        var choice = BazaarCollectionFilter.SelectedItem as CollectionChoice;
        var stocked = BazaarDepotComparison.FilterByDepotStock(rows, threshold);
        var next = CollectionProgressReader.FilterMissing(stocked, collectionProgress, choice?.Missing == true, choice?.Expansion);
        int hidden = rows.Length - stocked.Length, uncollectedHidden = stocked.Length - next.Length;
        // Keep the listings tall: the export line only appears when it needs action.
        BazaarCollectionFilter.ToolTip = collectionProgress is { } shown
            ? $"Using {Path.GetFileName(shown.Path)} from {shown.WrittenUtc.ToLocalTime():g}. Run /outputfile achievements again after collecting items."
            : "Uses this character's newest /outputfile achievements export.";
        BazaarCollectionHint.Text = collectionError ?? "Run /outputfile achievements in EverQuest to compare listings with this character's collections.";
        BazaarCollectionHint.Visibility = collectionProgress is null ? W.Visibility.Visible : W.Visibility.Collapsed;
        BazaarCollectionHint.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty,
            collectionFailed ? "Error" : "Muted");
        if (!bazaarRows.SequenceEqual(next))
        {
            string? selected = (BazaarList.SelectedItem as BazaarDepotRow)?.Key;
            var sorting = CollectionViewSource.GetDefaultView(BazaarList.ItemsSource)?.SortDescriptions.ToArray() ?? [];
            bazaarRows = next;
            BazaarList.ItemsSource = bazaarRows;
            var view = CollectionViewSource.GetDefaultView(bazaarRows);
            using (view.DeferRefresh())
            {
                view.SortDescriptions.Clear();
                foreach (SortDescription sort in sorting) view.SortDescriptions.Add(sort);
            }
            BazaarList.SelectedItem = bazaarRows.FirstOrDefault(row => row.Key == selected);
        }
        BazaarState.Text = review ? "Saved previews cannot verify current bazaar listings or depot stock."
            : !DataCollectionAccess.CanCollect ? "Enable Data Collection to compare bazaar results with your depot."
            : paused ? "Resume reading to compare current bazaar listings and depot stock."
            : bazaarComparison.Message;
        if (threshold is not null && bazaarComparison.BazaarAvailable && !bazaarComparison.DepotAvailable)
            BazaarState.Text += " Stock filter will apply when depot quantities are verified; unknown stock stays visible.";
        if (choice?.Missing == true && collectionProgress is null && bazaarComparison.BazaarAvailable)
            BazaarState.Text += " Collection filter will apply when an achievements export is found; all listings stay visible.";
        BazaarState.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty,
            bazaarComparison.DepotAvailable ? "Success" : "Muted");
        bool collectionFilter = choice?.Missing == true && collectionProgress is not null;
        Counts.Text = bazaarComparison.BazaarAvailable ? (threshold is not null || collectionFilter
            ? $"{bazaarRows.Length:N0} of {bazaarComparison.Rows.Length:N0} bazaar listings"
                + (threshold is not null ? $" · {hidden:N0} hidden by depot stock" : "")
                + (collectionFilter ? $" · {uncollectedHidden:N0} hidden by collections" : "")
            : $"{bazaarRows.Length:N0} bazaar listings")
            + (bazaarComparison.DepotAvailable ? " · Current depot stock matched" : " · Depot stock unavailable")
            : "Waiting for bazaar results…";
        BazaarEmpty.Text = bazaarComparison.BazaarAvailable && bazaarRows.Length == 0
            ? hidden > 0 && uncollectedHidden == 0 ? $"All {hidden:N0} listings have at least {threshold:N0} in your depot. Raise or clear the stock filter to show them."
                : uncollectedHidden > 0 ? $"None of these listings are {char.ToLowerInvariant(choice!.Label[0])}{choice.Label[1..]}. Choose All listings to show them."
                : "No bazaar listings match the current search. Search again in EverQuest." : BazaarState.Text;
        BazaarEmpty.Visibility = bazaarRows.Length == 0 ? W.Visibility.Visible : W.Visibility.Collapsed;
    }
}
