using W = System.Windows;
using C = System.Windows.Controls;

namespace TeamBar;

public partial class SetupWindow
{
    private void TestDisplayRepair(string directory, Action<bool, string> check, Action<Func<bool>> wait)
    {
        var normal = new DisplaySize(new(1280, 720), false, 144, 96, new(1920, 1040));
        var small = normal with { Client = new(960, 540) };
        var saved = new DisplayCheckpoints();
        var first = DisplaySession.From(diagnosticRows[0].Client);
        saved.Remember(first, normal, manual: false);
        check(saved.Find(first) == normal && saved.Find(first with { Started = 5 }) == null &&
            saved.Find(first with { Window = 1 }) == null, "Pre-layout size follows only the exact EQ session.");
        saved.Remember(first, small, manual: true);
        saved.Remember(first, normal, manual: false);
        check(saved.Find(first) == small, "An explicit save survives later automatic captures.");
        check(DisplayRepair.DescribeFlags("~ HIGHDPIAWARE") == "Application" &&
            DisplayRepair.DescribeFlags("~ DPIUNAWARE GDIDPISCALING") == "System (Enhanced)" &&
            DisplayRepair.DescribeFlags("~ DPIUNAWARE") == "System" &&
            DisplayRepair.DescribeFlags("~ RUNASADMIN") == "none detected", "Read only recognized DPI override tokens.");
        check(new DisplayReport(normal, small with { MonitorDpi = 96 }, "", null, "").RestoreBlock != null,
            "A changed monitor scale blocks an incompatible restore.");

        var previous = displayOperation;
        var requests = new System.Collections.Concurrent.ConcurrentQueue<(int, DisplayAction)>();
        bool layout = false;
        try
        {
            displayOperation = (client, action, _) =>
            {
                if (action != DisplayAction.Inspect) requests.Enqueue((client.ProcessId, action));
                if (client.ProcessId == 4) throw new InvalidOperationException("Restore the EQ window to check again.");
                return new(client.ProcessId == 2 ? small : normal, client.ProcessId == 2 ? normal : null,
                    "DPI overrides   ·   EQ: Application   ·   LaunchPad: System",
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
            void Click(C.Button button)
            {
                button.RaiseEvent(new W.RoutedEventArgs(C.Primitives.ButtonBase.ClickEvent, button));
                wait(() => !repairing && CheckDisplayScale.IsEnabled);
                Settle();
            }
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
