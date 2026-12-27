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
        public string Awareness => Report == null ? "" : $"DPI awareness   ·   {Report.Current.Awareness}";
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

    private sealed record DpiCard(string Folder, string Characters, DpiPlan? Plan, bool Restart, string? Error)
    {
        public string Title => Characters.Length > 0 ? Characters : "Saved DPI backup";
        public string Game => Plan?.Game.Summary ?? "";
        public string Launcher => Plan?.Launcher?.Summary ?? (Plan == null ? "" : "LaunchPad.exe   ·   Not included");
        public string Status => Error ?? Plan?.Status ?? "";
        public bool HasStatus => Status.Length > 0;
        public bool CanRepair => Characters.Length > 0 && Plan?.CanRepair == true;
        public bool CanRestore => Plan?.CanRestore == true;
        public bool ShowRestore => Plan?.Backup != null;
        public bool RestartRequired => Restart;
    }

    private DpiRepair dpiRepair = new(new WindowsDpiStore());
    private readonly Dictionary<string, long> dpiChanged = new(StringComparer.OrdinalIgnoreCase);
    private Func<string, bool>? confirmDpiChange { get; set; }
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

    private DpiCard[] InspectInstallations(RepairCard[] cards)
    {
        var groups = cards.Where(c => c.Report != null).ToLookup(c => c.Report!.Folder, StringComparer.OrdinalIgnoreCase);
        var result = new List<DpiCard>();
        string[] backups;
        try { backups = dpiRepair.BackupFolders(); }
        catch (Exception e) when (DpiRepair.Recoverable(e))
        {
            return [new("", "DPI settings", null, false, "Unable to check backups. " + e.Message)];
        }
        foreach (string folder in backups.Concat(groups.Select(g => g.Key)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var clients = groups[folder].ToArray();
            string names = string.Join(", ", clients.Select(c => c.Name));
            try
            {
                var plan = dpiRepair.Inspect(folder);
                long changed = Math.Max(plan.Backup?.CreatedUtc ?? 0, dpiChanged.GetValueOrDefault(folder));
                result.Add(new(folder, names, plan, clients.Any(c => c.Row.Client.StartedUtcTicks < changed), null));
            }
            catch (Exception e) when (DpiRepair.Recoverable(e)) { result.Add(new(folder, names, null, false, e.Message)); }
        }
        return result.ToArray();
    }

    private async void RefreshDisplayReports(string? feedback = null)
    {
        int revision = ++repairRevision;
        if (!initialized || closed || !RepairDisplayView.IsVisible || repairing) return;
        var rows = diagnosticRows;
        RepairClients.ItemsSource = DpiInstallations.ItemsSource = null;
        DpiMismatch.Visibility = W.Visibility.Collapsed;
        DpiInstallations.IsEnabled = RepairClients.IsEnabled = CheckDisplayScale.IsEnabled = false;
        if (review)
        {
            RepairStatus.Text = "Display repair is unavailable in a design review.";
            return;
        }

        RepairStatus.Text = feedback ?? "Checking window sizes and DPI settings…";
        bool active = repairHost?.ActiveGameViewSession != null;
        var cards = await Task.Run(() => rows.Select(row =>
        {
            try { return new RepairCard(row, displayOperation(row.Client, DisplayAction.Inspect, active), null); }
            catch (Exception error) when (DpiRepair.Recoverable(error)) { return new RepairCard(row, null, error.Message); }
        }).ToArray());
        if (revision != repairRevision || closed || rows != diagnosticRows || !RepairDisplayView.IsVisible) return;
        var folders = await Task.Run(() => InspectInstallations(cards));
        if (revision != repairRevision || closed || rows != diagnosticRows || !RepairDisplayView.IsVisible) return;
        RepairClients.ItemsSource = cards;
        DpiInstallations.ItemsSource = folders;
        var modes = cards.Where(c => c.Report != null && c.Report.Current.Awareness != "Unknown")
            .GroupBy(c => c.Report!.Current.Awareness).ToArray();
        if (modes.Length > 1)
        {
            DpiMismatch.Text = "Different DPI awareness modes can affect UI size even at the same reported DPI.\n" +
                string.Join("   ·   ", modes.Select(g => $"{g.Key}: {string.Join(", ", g.Select(c => c.Name))}"));
            DpiMismatch.Visibility = W.Visibility.Visible;
        }
        DpiInstallations.IsEnabled = RepairClients.IsEnabled = CheckDisplayScale.IsEnabled = true;
        RepairStatus.Text = feedback ?? (rows.Length == 0 ? "No EQ windows detected. Saved DPI settings can still be restored." :
            $"Checked {cards.Count(c => c.CanRefresh)} of {rows.Length} windows at {DateTime.Now:T}");
    }

    private async void DpiChange_Click(object sender, W.RoutedEventArgs e)
    {
        if (review || closed || closingApplication || repairing || !RepairDisplayView.IsVisible ||
            sender is not C.Button { DataContext: DpiCard card, Tag: string tag, IsEnabled: true } ||
            card.Plan is not { } plan || !DpiInstallations.Items.Contains(card) ||
            tag is not ("RepairDpi" or "RestoreDpi")) return;
        bool restore = tag == "RestoreDpi";
        if (restore ? !card.CanRestore : !card.CanRepair) return;
        int revision = repairRevision;
        string prompt = (restore ? "Restore the original compatibility settings" :
            "Back up current settings and let Windows scale the UI (System)") +
            $" for this Windows user?\n\n{card.Folder}\n{string.Join(" and ", plan.Files.Select(f => Path.GetFileName(f.File)))}\n\n" +
            "This affects every character using this folder. " +
            (restore ? "" : "Text may look softer. You can undo this in Repair Display. ") +
            "Restart EQ and LaunchPad afterward. Team Bar won’t close them.";
        bool confirmed = confirmDpiChange?.Invoke(prompt) ?? W.MessageBox.Show(this, prompt,
            restore ? "Restore original settings" : "Repair DPI settings", W.MessageBoxButton.YesNo,
            W.MessageBoxImage.Question, W.MessageBoxResult.No) == W.MessageBoxResult.Yes;
        if (!confirmed || revision != repairRevision || closed || closingApplication || repairing ||
            !DpiInstallations.Items.Contains(card) || !RepairDisplayView.IsVisible) return;
        repairing = true;
        DpiInstallations.IsEnabled = CheckDisplayScale.IsEnabled = RepairClients.IsEnabled = false;
        string message;
        try
        {
            await Task.Run(() => dpiRepair.Apply(plan, restore));
            dpiChanged[card.Folder] = DateTime.UtcNow.Ticks;
            message = (restore ? "Original settings restored." : "Windows scaling selected.") +
                " Restart EQ and LaunchPad for this folder, then check DPI scaling again.";
        }
        catch (Exception error) when (DpiRepair.Recoverable(error)) { message = error.Message; }
        finally { repairing = false; }
        RefreshDisplayReports(message);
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
        DpiInstallations.IsEnabled = CheckDisplayScale.IsEnabled = RepairClients.IsEnabled = false;
        RepairStatus.Text = $"Working on {row.Name}…";
        string message;
        try
        {
            var report = await Task.Run(() => displayOperation(row.Client, action, active));
            message = report.Result;
        }
        catch (Exception error) when (DpiRepair.Recoverable(error)) { message = error.Message; }
        finally
        {
            if (resize && host != null) host.RepairingDisplay = false;
            repairing = false;
        }
        RefreshDisplayReports(diagnosticRows.Contains(row) ? $"{row.Name}  ·  {message}" : null);
    }
}
