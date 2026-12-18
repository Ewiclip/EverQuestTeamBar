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
    private string? collectionError, selectedCollectionExport;
    private DateTimeOffset nextCollectionSearch; private int collectionMatches;
    private bool fillingCollectionChoices, collectionFailed;
    internal Func<DetectedClient, string[]> CollectionExports = client =>
        CollectionProgressReader.Find(CollectorBuild.ForClient(client).InstallationPath, client.Character.Name);
    private sealed record CollectionChoice(string Label, bool Missing, string? Expansion) { public override string ToString() => Label; }

    private void AcceptBazaar(BazaarCapture capture)
    { bazaarCapture = capture; UpdateBazaar(); }

    private void BazaarStockFilter_Changed(object sender, System.Windows.Controls.TextChangedEventArgs e) => UpdateBazaar();
    private void BazaarCollectionFilter_Changed(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    { if (!fillingCollectionChoices) UpdateBazaar(); }

    private void ResetCollections()
    { collectionProgress = null; collectionError = selectedCollectionExport = null; collectionFailed = false; nextCollectionSearch = default; collectionMatches = 0; }

    private void ChooseCollectionExport_Click(object sender, W.RoutedEventArgs e)
    {
        if (review || ClientChoice.SelectedItem is not DetectedClient client) return;
        string installation = CollectorBuild.ForClient(client).InstallationPath;
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "EverQuest achievements export (*" + CollectionProgressReader.Suffix + ")|*" + CollectionProgressReader.Suffix,
            CheckFileExists = true, InitialDirectory = installation };
        if (dialog.ShowDialog(DialogOwner) != true) return;
        if (!CollectionProgressReader.MatchesClientExport(dialog.FileName, installation, client.Character.Name))
        {
            collectionProgress = null; collectionFailed = true; nextCollectionSearch = DateTimeOffset.UtcNow.AddSeconds(5);
            collectionError = "Choose this character's achievements export from the selected game's EverQuest folder.";
        }
        else { selectedCollectionExport = dialog.FileName; nextCollectionSearch = default; }
        UpdateBazaar();
    }

    private void RefreshCollections()
    {
        if (review || ClientChoice.SelectedItem is not DetectedClient client) { ResetCollections(); FillCollectionChoices(); return; }
        var now = DateTimeOffset.UtcNow;
        if (now < nextCollectionSearch) return;
        nextCollectionSearch = now.AddSeconds(5);
        try
        {
            // Keep looking up every match after a choice, so a wrong pick can still be changed.
            string[] matches = CollectionExports(client); collectionMatches = matches.Length; collectionFailed = false;
            if (selectedCollectionExport is { } chosen && !matches.Contains(chosen, StringComparer.OrdinalIgnoreCase)) selectedCollectionExport = null;
            string[] exports = selectedCollectionExport is { } picked ? [picked] : matches;
            if (exports.Length != 1)
            {
                collectionProgress = null;
                collectionError = exports.Length > 1 ? $"More than one server's achievements export matches {client.Character.Name}. Choose this character's export; all listings stay visible."
                    : $"No achievements export for {client.Character.Name}. Run /outputfile achievements in EverQuest to compare listings with their collections.";
            }
            else if (collectionProgress is not { } current || current.Path != exports[0] || current.WrittenUtc != File.GetLastWriteTimeUtc(exports[0]))
            { collectionProgress = CollectionProgressReader.Load(exports[0]); collectionError = null; }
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
        bool missing = choice?.Missing == true, collectionFilter = CollectionProgressReader.Applies(collectionProgress, missing, choice?.Expansion);
        var next = CollectionProgressReader.FilterMissing(stocked, collectionProgress, missing, choice?.Expansion);
        int hidden = rows.Length - stocked.Length, uncollectedHidden = stocked.Length - next.Length;
        // Keep the listings tall: the export line only appears when it needs action.
        BazaarCollectionFilter.ToolTip = collectionProgress is { } shown
            ? $"Using {Path.GetFileName(shown.Path)} from {shown.WrittenUtc.ToLocalTime():g}. Run /outputfile achievements again after collecting items."
            : "Uses this character's /outputfile achievements export.";
        BazaarCollectionHint.Text = collectionError ?? (collectionProgress is { } listed && missing && !collectionFilter
            ? $"{Path.GetFileName(listed.Path)} has no {choice!.Expansion} collections, so all listings stay visible. Run /outputfile achievements again if it is out of date."
            : "Run /outputfile achievements in EverQuest to compare listings with this character's collections.");
        BazaarCollectionHint.Visibility = collectionProgress is null || missing && !collectionFilter ? W.Visibility.Visible : W.Visibility.Collapsed;
        BazaarChooseExport.Visibility = !review && collectionMatches > 1 ? W.Visibility.Visible : W.Visibility.Collapsed;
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
        if (missing && !collectionFilter && bazaarComparison.BazaarAvailable)
            BazaarState.Text += collectionProgress is null ? " Collection filter will apply when this character's achievements export is read; all listings stay visible."
                : $" Collection filter will apply when the achievements export lists {choice!.Expansion}; all listings stay visible.";
        BazaarState.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty,
            bazaarComparison.DepotAvailable ? "Success" : "Muted");
        Counts.Text = bazaarComparison.BazaarAvailable ? (threshold is not null || collectionFilter
            ? $"{bazaarRows.Length:N0} of {bazaarComparison.Rows.Length:N0} bazaar listings"
                + (threshold is not null ? $" · {hidden:N0} hidden by depot stock" : "")
                + (collectionFilter ? $" · {uncollectedHidden:N0} hidden by collections" : "")
            : $"{bazaarRows.Length:N0} bazaar listings")
            + (bazaarComparison.DepotAvailable ? " · Current depot stock matched" : " · Depot stock unavailable")
            : "Waiting for bazaar results…";
        BazaarEmpty.Text = bazaarComparison.BazaarAvailable && bazaarRows.Length == 0
            ? hidden > 0 && uncollectedHidden > 0 ? $"The depot stock and collection filters hide all {rows.Length:N0} listings. Clear the stock filter or choose All listings to show more."
                : hidden > 0 ? $"All {hidden:N0} listings have at least {threshold:N0} in your depot. Raise or clear the stock filter to show them."
                : uncollectedHidden > 0 ? $"None of these listings are {char.ToLowerInvariant(choice!.Label[0])}{choice.Label[1..]}. Choose All listings to show them."
                : "No bazaar listings match the current search. Search again in EverQuest." : BazaarState.Text;
        BazaarEmpty.Visibility = bazaarRows.Length == 0 ? W.Visibility.Visible : W.Visibility.Collapsed;
    }
}
