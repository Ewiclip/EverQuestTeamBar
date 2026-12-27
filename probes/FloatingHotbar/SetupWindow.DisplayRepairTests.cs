using W = System.Windows;
using C = System.Windows.Controls;

namespace TeamBar;

public partial class SetupWindow
{
    private sealed class FixtureDpiStore : IDpiStore
    {
        public readonly Dictionary<string, string> User = new(), Machine = new(), Backups = new();
        public string? FailNext;
        public int Writes;
        public string[] BackupFolders() => Backups.Keys.ToArray();
        public string? Read(string path, bool machine = false, bool backup = false) =>
            (machine ? Machine : backup ? Backups : User).GetValueOrDefault(path);
        public void Write(string path, string? value, bool backup = false)
        {
            if (path == FailNext) { FailNext = null; throw new IOException("Fixture failure"); }
            if (!backup && Backups.Count != 1) throw new Exception("Missing backup before write");
            Writes++;
            var data = backup ? Backups : User;
            if (value == null) data.Remove(path); else data[path] = value;
        }
    }

    private static void TestDpiChanges(string folder, Action<bool, string> check)
    {
        string game = Path.Combine(folder, "eqgame.exe"), launcher = Path.Combine(folder, "LaunchPad.exe");
        File.WriteAllText(game, "");
        File.WriteAllText(Path.Combine(folder, "LaunchPad.ini"), "[Settings]\nid=eq\nappName=EverQuest\n");
        var data = new FixtureDpiStore();
        var service = new DpiRepair(data);
        bool Blocked(DpiPlan plan, bool restore = false)
        {
            try { service.Apply(plan, restore); return false; }
            catch (InvalidOperationException) { return true; }
        }
        var onlyGame = service.Inspect(folder);
        check(onlyGame.Launcher == null && data.Writes == 0, "Checking a launcher-free install is read-only.");
        File.WriteAllText(launcher, "");
        check(Blocked(onlyGame) && data.Writes == 0, "A new launcher invalidates an earlier confirmation.");
        data.Machine[game] = "~ HIGHDPIAWARE";
        check(Blocked(service.Inspect(folder)) && data.Writes == 0, "All-user DPI conflicts block repair.");
        data.Machine[game] = "~ WIN8RTM";
        const string flags = "~  RUNASADMIN HIGHDPIAWARE  DISABLEDXMAXIMIZEDWINDOWEDMODE";
        data.User[game] = flags;
        data.User[launcher] = "~ DPIUNAWARE GDIDPISCALING";
        var plan = service.Inspect(folder);
        data.FailNext = folder;
        try { service.Apply(plan, false); throw new Exception("Backup should fail"); } catch (IOException) { }
        check(data.Writes == 0 && data.User[game] == flags, "Backup failure leaves settings intact.");
        data.FailNext = launcher;
        check(Blocked(plan) && data.User[game] == flags && data.Backups.ContainsKey(folder),
            "Failure on LaunchPad rolls EQ back and keeps recovery data.");
        service.Apply(service.Inspect(folder), true);
        service.Apply(plan, false);
        check(data.User[game] == "~ RUNASADMIN DISABLEDXMAXIMIZEDWINDOWEDMODE DPIUNAWARE" &&
            data.User[launcher] == "~ DPIUNAWARE" && data.Machine[game] == "~ WIN8RTM" &&
            Blocked(plan), "Only DPI flags change. Reapplying cannot overwrite the original backup.");
        data.User[game] += " WIN7RTM";
        check(Blocked(service.Inspect(folder), true) && data.User[game].EndsWith("WIN7RTM"),
            "External edits prevent a stale restore.");
        data.User[game] = DpiEntry.WindowsScaling(flags);
        var restarted = new DpiRepair(data);
        data.FailNext = launcher;
        check(Blocked(restarted.Inspect(folder), true) && data.User[game] == DpiEntry.WindowsScaling(flags),
            "Interrupted restore keeps the repair and backup together.");
        restarted.Apply(restarted.Inspect(folder), true);
        check(data.User[game] == flags && data.User[launcher] == "~ DPIUNAWARE GDIDPISCALING" &&
            data.Backups.Count == 0, "Restore recovers the exact originals after a restart.");
        data.Backups[folder] = "broken";
        try { service.Inspect(folder); throw new Exception("Invalid backup accepted"); }
        catch (InvalidDataException) { check(data.User[game] == flags, "Invalid backups are never applied."); }
    }

    private void TestDisplayRepair(string directory, Action<bool, string> check, Action<Func<bool>> wait)
    {
        var folder = Directory.CreateDirectory(Path.Combine(directory, "DPI Test")).FullName;
        TestDpiChanges(folder, check);
        var normal = new DisplaySize(new(1280, 720), false, 96, 96, new(1920, 1040)) { Awareness = "Per-monitor aware" };
        var small = normal with { Client = new(960, 540), Awareness = "DPI unaware" };
        var saved = new DisplayCheckpoints();
        var first = DisplaySession.From(diagnosticRows[0].Client);
        saved.Remember(first, normal, manual: false);
        check(saved.Find(first) == normal && saved.Find(first with { Started = 5 }) == null &&
            saved.Find(first with { Window = 1 }) == null, "Pre-layout size follows only the exact EQ session.");
        saved.Remember(first, small, manual: true);
        saved.Remember(first, normal, manual: false);
        check(saved.Find(first) == small, "An explicit save survives later automatic captures.");
        check(DpiEntry.DescribeFlags("~ HIGHDPIAWARE") == "Application" &&
            DpiEntry.DescribeFlags("~ DPIUNAWARE GDIDPISCALING") == "System (Enhanced)" &&
            DpiEntry.DescribeFlags("~ DPIUNAWARE") == "System" &&
            DpiEntry.DescribeFlags("~ RUNASADMIN") == "none", "Read only recognized DPI override tokens.");
        check(new DisplayReport(normal, small with { MonitorDpi = 144 }, "", null, "").RestoreBlock != null,
            "A changed monitor scale blocks an incompatible restore.");

        var previous = displayOperation;
        var originalDpi = dpiRepair;
        var store = new FixtureDpiStore();
        var requests = new System.Collections.Concurrent.ConcurrentQueue<(int, DisplayAction)>();
        bool layout = false;
        try
        {
            dpiRepair = new DpiRepair(store);
            confirmDpiChange = _ => false;
            displayOperation = (client, action, _) =>
            {
                if (action != DisplayAction.Inspect) requests.Enqueue((client.ProcessId, action));
                if (client.ProcessId == 4) throw new InvalidOperationException("Restore the EQ window to check again.");
                return new(client.ProcessId == 2 ? small : normal, client.ProcessId == 2 ? normal : null,
                    folder,
                    layout ? "End the active screen layout before saving or changing window sizes." : null, "Done");
            };
            RepairDisplayTab.IsChecked = true;
            wait(() => CheckDisplayScale.IsEnabled && RepairClients.Items.Count == 3);
            Settle();
            C.Button[] Buttons(string tag) => SettingsDescendants(RepairClients).OfType<C.Button>()
                .Where(b => b.Tag as string == tag).ToArray();
            check(RepairDisplayView.IsVisible && !performanceTimer.IsEnabled && requests.IsEmpty &&
                Buttons("Restore").Select(b => b.IsEnabled).SequenceEqual([true, false, false]) &&
                Buttons("Refresh").Select(b => b.IsEnabled).SequenceEqual([true, true, false]),
                "Checking scaling never resizes and an unavailable client leaves other display repairs accessible.");
            RenderSettings(Path.Combine(directory, "repair-display.png"));
            check(DpiMismatch.IsVisible && DpiMismatch.Text.Contains("Alder") && DpiMismatch.Text.Contains("Fellwort") &&
                !DpiMismatch.Text.Contains("Runa") && DpiInstallations.Items.Count == 1 && store.Writes == 0,
                "Equal DPI values with differing awareness trigger a warning and one shared installation.");
            void Click(C.Button button)
            {
                button.RaiseEvent(new W.RoutedEventArgs(C.Primitives.ButtonBase.ClickEvent, button));
                wait(() => !repairing && CheckDisplayScale.IsEnabled);
                Settle();
            }
            C.Button DpiButton(string tag) => SettingsDescendants(DpiInstallations).OfType<C.Button>()
                .Single(b => b.Tag as string == tag);
            Click(DpiButton("RepairDpi"));
            check(store.Writes == 0, "Declining confirmation does not create a backup or change flags.");
            confirmDpiChange = prompt => prompt.Contains(folder) && prompt.Contains("LaunchPad.exe");
            Click(DpiButton("RepairDpi"));
            check(store.User.Count == 2 && store.Backups.Count == 1 &&
                DpiInstallations.Items[0] is DpiCard { RestartRequired: true, CanRestore: true },
                "Confirmed repair affects both executables and signals restart.");
            RepairDisplayView.ScrollToEnd(); Settle();
            RenderSettings(Path.Combine(directory, "dpi-repair.png"));
            check(InspectInstallations([]).Single().CanRestore, "Backups remain available without a running client.");
            Click(DpiButton("RestoreDpi"));
            check(store.User.Count == 0 && store.Backups.Count == 0 && requests.IsEmpty,
                "Restore removes previously absent overrides without touching running windows.");
            RepairDisplayView.ScrollToTop(); Settle();
            Click(Buttons("Reset")[1]);
            Click(Buttons("Save")[1]);
            Click(Buttons("Restore")[0]);
            layout = true;
            Click(CheckDisplayScale);
            check(Buttons("Reset").All(b => !b.IsEnabled) && Buttons("Restore").All(b => !b.IsEnabled) &&
                Buttons("Save").All(b => !b.IsEnabled), "Active layouts block size changes and saving.");
            Click(Buttons("Refresh")[0]);
            check(requests.SequenceEqual([(3, DisplayAction.Reset), (3, DisplayAction.Save),
                (2, DisplayAction.Restore), (2, DisplayAction.Refresh)]), "Each repair targets only the selected window.");
        }
        finally
        {
            InventoryTab.IsChecked = true;
            displayOperation = previous;
            dpiRepair = originalDpi;
            confirmDpiChange = null;
            dpiChanged.Clear();
        }

        using var window = new Form { Text = "Display repair fixture", StartPosition = FormStartPosition.Manual,
            Location = new(60, 70), ClientSize = new(520, 340) };
        window.Show();
        Settle();
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        var key = new DisplaySession(process.Id, process.StartTime.ToUniversalTime().Ticks, window.Handle);
        DisplayReport Run(DisplayAction action, bool layoutActive = false) =>
            GameViewPlacements.RepairDisplay(key, action, layoutActive, saved, "");
        var original = window.ClientSize;
        var originalFrame = window.Bounds;
        check(DisplaySize.ReadAwareness(window.Handle) != "Unknown" && DisplaySize.ReadAwareness(0) == "Unknown",
            "Windows reports awareness for a real fixture and no mode for an invalid handle.");
        Run(DisplayAction.Save);
        Run(DisplayAction.Refresh, true);
        check(window.Bounds == originalFrame, "Repaint leaves the frame unchanged.");
        window.ClientSize = new(460, 300);
        var resized = window.Bounds;
        bool denied = false;
        try { Run(DisplayAction.Restore, true); } catch (InvalidOperationException) { denied = true; }
        check(denied && window.Bounds == resized, "Layout protection is enforced independently of the buttons.");
        Run(DisplayAction.Reset);
        check(window.Bounds == resized && window.WindowState == FormWindowState.Normal, "Renderer reset returns to the same window bounds.");
        Run(DisplayAction.Restore);
        check(window.ClientSize == original && window.Bounds == originalFrame, "Saved resolution restores actual client pixels.");
        denied = false;
        try { GameViewPlacements.RepairDisplay(key with { Started = 1 }, DisplayAction.Reset, false, saved, ""); }
        catch (InvalidOperationException) { denied = true; }
        check(denied && window.Bounds == originalFrame, "A stale PID cannot resize the replacement.");
    }
}
