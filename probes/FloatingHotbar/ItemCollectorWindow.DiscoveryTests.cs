using W = System.Windows;

namespace TeamBar;

public partial class ItemCollectorWindow
{
    private static void TestCollectorDiscoveryWarnings(ItemCollectorWindow window, Action<bool, string> check)
    {
        var live = new DetectedClient(1, 100, 11, 0, new("Fellwort", 16, 130));
        var other = live with { ProcessId = 80420, Window = 22, Character = new("Rowan", 4, 120) };
        var beta = live with { ProcessId = 80421, Window = 23, ClientChannel = "Beta", BuildSha256 = CollectorBuild.BetaBuildHash };
        Discovery Scan(params DetectedClient[] running) => CollectorIdentity.Discover(running.Select(c => c.ProcessId),
            pid => running.Single(c => c.ProcessId == pid));
        const string unavailable = "Client PID 80420 unavailable: This EQ build needs a detector update.";

        window.ApplyDiscovery(new([live], [unavailable]), null);
        check(window.ClientChoice.Items.Count == 1 && Equals(window.ClientChoice.SelectedItem, live)
            && window.DiscoveryWarning.Visibility == W.Visibility.Visible
            && window.DiscoveryWarningText.Text == unavailable,
            "one Live character can be selected while another requires a detector update");
        window.UpdateSummary();
        window.DataTabs.SelectedItem = window.RecipesTab;
        window.UpdateSummary();
        check(window.DiscoveryWarning.Visibility == W.Visibility.Visible && window.DiscoveryWarningText.Text == unavailable,
            "discovery warning survives successful-client summary updates and tab changes");

        int activeGeneration = window.generation;
        window.ApplyDiscovery(Scan(live, other, beta), live);
        check(window.DiscoveryWarning.Visibility == W.Visibility.Collapsed && window.DiscoveryWarningText.Text.Length == 0
            && window.ClientChoice.Items.Count == 2 && Equals(window.ClientChoice.SelectedItem, live) && window.generation == activeGeneration,
            "a newly connected character clears obsolete failures while preserving the selected client's collection history");
        window.ClientChoice.SelectedItem = other;
        window.ApplyDiscovery(Scan(live, other), other);
        check(Equals(window.ClientChoice.SelectedItem, other),
            "a Beta game closing preserves the selected Live character");
        activeGeneration = window.generation;
        window.ApplyDiscovery(Scan(other), other);
        check(window.ClientChoice.Items.Count == 1 && Equals(window.ClientChoice.SelectedItem, other) && window.generation == activeGeneration,
            "a different game closing preserves the selected character and the pending collection generation");

        window.ApplyDiscovery(new([], [unavailable]), other);
        check(window.ClientChoice.Items.Count == 0 && window.ClientChoice.SelectedItem is null
            && window.DiscoveryWarning.Visibility == W.Visibility.Visible
            && window.DiscoveryWarningText.Text.Contains("detector update"),
            "an unsupported-only scan shows its failure without manufacturing a selectable character");
        window.ApplyDiscovery(Scan(beta), null);
        check(window.ClientChoice.Items.Count == 0 && window.DiscoveryWarning.Visibility == W.Visibility.Collapsed
            && window.StatusText.Text.Contains("No supported clients"),
            "an open Beta client produces an empty roster with no warnings");
        window.DataTabs.SelectedItem = window.InventoryTab;
    }
}
