using W = System.Windows;
using C = System.Windows.Controls;

namespace TeamBar;

public partial class SetupWindow
{
    private sealed record RepairCard(DiagnosticRow Row, DisplayReport? Report, string? Error)
    {
        public string Name => Row.Name;
        public string Current => Report?.Current.Label ?? "Unavailable";
        public string Scale => Report?.Current.Scaling ?? "";
        public string Overrides => Report?.Overrides ?? "";
        public string Saved => Report?.Saved is { } saved
            ? $"Saved   ·   {saved.Label}   ·   {saved.Scaling}" : "No saved resolution for this session";
        public bool CanRefresh => Report != null;
        public bool CanSave => Report is { SizeBlock: null };
        public bool CanReset => CanSave && !Report!.Current.Maximized;
        public bool CanRestore => Report is { RestoreBlock: null };
        public string? Warning => Error ?? Report?.SizeBlock ??
            (Report?.Saved != null ? Report.RestoreBlock : null) ??
            (Report?.Current.Maximized == true ? "Choose Restore Down on the EQ window to reset it." : null);
        public bool HasWarning => Warning != null;
    }

    private Func<DetectedClient, DisplayAction, bool, DisplayReport> displayOperation = DisplayRepair.Run;
    private int repairRevision;
    private bool repairing;
    private TeamBarApplication? repairHost;

    private void RepairDisplayVisibility_Changed(object sender, W.DependencyPropertyChangedEventArgs e)
    {
        if (repairHost != null) repairHost.GameViewChanged -= RepairLayoutChanged;
        repairHost = null;
        if (RepairDisplayView.IsVisible && initialized && !review)
        {
            repairHost = TeamBarApplication.Current;
            if (repairHost != null) repairHost.GameViewChanged += RepairLayoutChanged;
        }
        RefreshDisplayReports();
    }

    private void RepairLayoutChanged(object? sender, EventArgs e) => RefreshDisplayReports();
    private void CheckDisplayScale_Click(object sender, W.RoutedEventArgs e) => RefreshDisplayReports();

    private static bool DisplayFailure(Exception e) => e is InvalidOperationException or IOException or
        InvalidDataException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or
        ArgumentException or NotSupportedException or System.Security.SecurityException;

    private async void RefreshDisplayReports(string? feedback = null)
    {
        int revision = ++repairRevision;
        if (!initialized || closed || !RepairDisplayView.IsVisible || repairing) return;
        var rows = diagnosticRows;
        RepairClients.ItemsSource = null;
        RepairClients.IsEnabled = CheckDisplayScale.IsEnabled = false;
        if (review || rows.Length == 0)
        {
            RepairStatus.Text = review ? "Display repair is unavailable in a design review." :
                "No EQ windows detected. Enter the world or assign a character to a window.";
            return;
        }

        RepairStatus.Text = feedback ?? "Checking window sizes and DPI settings…";
        bool active = repairHost?.ActiveGameViewSession != null;
        var cards = await Task.Run(() => rows.Select(row =>
        {
            try { return new RepairCard(row, displayOperation(row.Client, DisplayAction.Inspect, active), null); }
            catch (Exception error) when (DisplayFailure(error)) { return new RepairCard(row, null, error.Message); }
        }).ToArray());
        if (revision != repairRevision || closed || rows != diagnosticRows || !RepairDisplayView.IsVisible) return;
        RepairClients.ItemsSource = cards;
        RepairClients.IsEnabled = CheckDisplayScale.IsEnabled = true;
        RepairStatus.Text = feedback ?? $"Checked {cards.Count(c => c.CanRefresh)} of {rows.Length} windows at {DateTime.Now:T}";
    }

    private async void RepairDisplay_Click(object sender, W.RoutedEventArgs e)
    {
        if (review || closed || closingApplication || repairing || diagnosticSending || !RepairDisplayView.IsVisible ||
            sender is not C.Button { DataContext: RepairCard card, Tag: string tag, IsEnabled: true } ||
            !Enum.TryParse<DisplayAction>(tag, out var action) || !diagnosticRows.Contains(card.Row) ||
            !RepairClients.Items.Contains(card)) return;
        var host = repairHost;
        bool resize = action is DisplayAction.Reset or DisplayAction.Restore;
        if (host?.RepairingDisplay == true || EqUiInputPause.Active || refreshingMemory)
        {
            RepairStatus.Text = "Wait for the current operation to finish, then try again.";
            return;
        }
        var row = card.Row;
        bool active = host?.ActiveGameViewSession != null;
        repairing = true;
        if (resize && host != null) host.RepairingDisplay = true;
        CheckDisplayScale.IsEnabled = RepairClients.IsEnabled = false;
        RepairStatus.Text = $"Working on {row.Name}…";
        string message;
        try
        {
            var report = await Task.Run(() => displayOperation(row.Client, action, active));
            message = report.Result;
        }
        catch (Exception error) when (DisplayFailure(error)) { message = error.Message; }
        finally
        {
            if (resize && host != null) host.RepairingDisplay = false;
            repairing = false;
        }
        RefreshDisplayReports(diagnosticRows.Contains(row) ? $"{row.Name}  ·  {message}" : null);
    }
}
