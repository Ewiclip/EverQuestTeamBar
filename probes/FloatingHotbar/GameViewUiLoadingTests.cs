namespace TeamBar;

internal static partial class GameViewRuntimeTests
{
    internal static void RunUiLoading(string output)
    {
        var checks = new List<string>();
        void Check(bool ok, string message) { if (!ok) throw new InvalidOperationException(message); checks.Add(message); }
        var screen = Screen.PrimaryScreen ?? throw new InvalidOperationException("A display is required for the UI-load fixture.");
        var area = PreferredArea(screen);
        using var master = new Source(Color.DarkBlue, area.Location, framed: true, passive: true, showInactive: true);
        using var source = new Source(Color.DarkCyan, area.Location, framed: true, passive: true, showInactive: true);
        master.Open("UI load master fixture"); source.Open("UI load preview fixture");
        Rectangle[] slots = [new(area.Left, area.Top, 420, 300), new(area.Left + 420, area.Top, 240, 160)];
        var layout = new GameViewLayout("UI loading fixture", GameViewKind.MainStrip, screen.DeviceName, true,
            ["Master", "Preview"]) { MatchMasterResolution = true, AddSwapButton = true };
        using var session = GameViewSession.StartForTest(layout, slots, [master.Handle, source.Handle],
            controlFilter: _ => false, taskbars: () => []);
        session.PauseLayoutMonitorForTest();
        var tile = Control.FromHandle(session.SurfaceHandles[1]) as GameViewTile
            ?? throw new InvalidOperationException("A preview is required for the UI loading fixture.");
        var sources = session.SourceHandles;
        var geometry = sources.Select(GameViewPlacements.Bounds).ToArray();
        var swap = session.CaptureSwapButtonClickForTest(1);
        using (var outer = session.SuspendAutomaticPromotion())
        {
            var inner = session.SuspendAutomaticPromotion();
            Check(session.AutomaticPromotionSuspended, "A UI load can hold nested promotion suspensions.");
            Check(!session.QueueForegroundActivationForTest(source.Handle),
                "A foreground notification cannot enqueue a promotion during the UI load.");
            Check(!session.PromoteOnClick(tile), "An explicit preview promotion is refused during a UI load.");
            swap();
            session.CheckWindowsForTest();
            Check(session.IsActive && session.SourceHandles.SequenceEqual(sources) &&
                sources.Select(GameViewPlacements.Bounds).SequenceEqual(geometry),
                "Swap controls and layout monitoring preserve every seat and native size while loading UI.");
            inner.Dispose(); inner.Dispose();
            Check(session.AutomaticPromotionSuspended, "Repeated disposal of an inner lease cannot resume promotion before the outer load finishes.");
        }
        Check(!session.AutomaticPromotionSuspended && session.IsActive,
            "The final lease releases promotion normally without ending or reconfiguring the layout.");
        Check(session.QueueForegroundActivationForTest(source.Handle),
            "Foreground notifications resume after the final load lease is released.");
        using (session.SuspendAutomaticPromotion())
        {
            Check(!session.QueueForegroundActivationForTest(source.Handle),
                "Acquiring a new load lease also cancels a foreground callback queued before it.");
            // Move only the owned fixture. Monitoring must still detect real geometry
            // changes instead of suspending all health checks around a command.
            var moved = geometry[0] with { X = geometry[0].X + 15 };
            Native.SetWindowPos(master.Handle, 0, moved.X, moved.Y, moved.Width, moved.Height, 0x0214);
            session.CheckWindowsForTest();
            Check(!session.IsActive && session.EndReason?.Contains("moved or resized", StringComparison.Ordinal) == true,
                "Real native geometry changes are still detected while UI-triggered promotion is suspended.");
        }
        bool rejected = false;
        try { session.SuspendAutomaticPromotion(); }
        catch (ObjectDisposedException) { rejected = true; }
        Check(rejected, "An ended layout cannot acquire a new UI-loading lease.");
        Check(master.Input.Count == 0 && source.Input.Count == 0,
            "The fixture sends no mouse or keyboard actions to either source window.");
        CollectorFormat.WriteNew(output, new { passed = true, checks, gameInputSent = false,
            scope = "Owned fixture windows only; no game windows were inspected or controlled." });
    }
}
