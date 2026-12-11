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

    private void AcceptBazaar(BazaarCapture capture)
    { bazaarCapture = capture; UpdateBazaar(); }

    private void BazaarStockFilter_Changed(object sender, System.Windows.Controls.TextChangedEventArgs e) => UpdateBazaar();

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
        var next = BazaarDepotComparison.FilterByDepotStock(bazaarComparison.Rows, threshold);
        int hidden = bazaarComparison.Rows.Length - next.Length;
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
        BazaarState.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty,
            bazaarComparison.DepotAvailable ? "Success" : "Muted");
        Counts.Text = bazaarComparison.BazaarAvailable ? (threshold is not null
            ? $"{bazaarRows.Length:N0} of {bazaarComparison.Rows.Length:N0} bazaar listings · {hidden:N0} hidden by depot stock"
            : $"{bazaarRows.Length:N0} bazaar listings")
            + (bazaarComparison.DepotAvailable ? " · Current depot stock matched" : " · Depot stock unavailable")
            : "Waiting for bazaar results…";
        BazaarEmpty.Text = bazaarComparison.BazaarAvailable && bazaarRows.Length == 0
            ? hidden > 0 ? $"All {hidden:N0} listings have at least {threshold:N0} in your depot. Raise or clear the stock filter to show them."
                : "No bazaar listings match the current search. Search again in EverQuest." : BazaarState.Text;
        BazaarEmpty.Visibility = bazaarRows.Length == 0 ? W.Visibility.Visible : W.Visibility.Collapsed;
    }
}
