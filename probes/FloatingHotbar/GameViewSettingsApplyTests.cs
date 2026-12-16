namespace TeamBar;

internal static partial class GameViewRuntimeTests
{
    internal static void RunSettingsApply(string output)
    {
        var checks = new List<string>();
        void Check(bool condition, string message)
        { if (!condition) throw new InvalidOperationException(message); checks.Add(message); }
        string directory = Path.GetFullPath(output) + ".fixtures";
        if (Directory.Exists(directory)) throw new IOException("Choose a fresh settings fixture path.");
        Directory.CreateDirectory(directory);
        using var trace = new GameViewTrace(directory, "Settings application fixture");
        var screen = Screen.PrimaryScreen ?? throw new InvalidOperationException("A display is required.");
        var area = PreferredArea(screen);
        using var game = new Source(Color.DarkCyan, area.Location, framed: true, passive: true, showInactive: true);
        game.Open("Settings application fixture");
        var original = game.Bounds;
        Rectangle[] slots = [new(area.Left + 20, area.Top + 40, 480, 300)];
        var layout = new GameViewLayout("Settings fixture", GameViewKind.EqualSplit, screen.DeviceName, false, ["Fixture"])
            { MatchMasterResolution = false };
        var changed = layout with { HideTitleBars = true };
        using (var session = GameViewSession.StartForTest(layout, slots, [game.Handle], trace: trace))
        {
            session.PauseLayoutMonitorForTest();
            var initialFrame = game.Bounds;
            var initialClient = game.ClientSize;
            var initialShape = WindowShape(game.Handle);
            nint foreground = Native.GetForegroundWindow();
            game.ResizeTrace = [];
            EnableWindow(game.Handle, false);
            try
            {
                session.ApplyForTest(layout, slots, [0], background: true);
                Check(session.WaitingForGameDialog && session.IsActive && session.LayoutForTest == layout &&
                    session.SourceHandles.SequenceEqual([game.Handle]) && game.Bounds == initialFrame &&
                    game.ClientSize == initialClient && game.ResizeTrace.Count == 0,
                    "An unchanged background roster refresh waits for the open dialog without losing its seat or changing the layout.");
                InvalidOperationException? rejected = null;
                try { session.ApplyForTest(changed, slots, [0], background: true); }
                catch (InvalidOperationException error) { rejected = error; }
                Check(rejected?.Message.Contains("Close the open EQ dialog", StringComparison.Ordinal) == true &&
                    session.LayoutForTest == layout && session.IsActive && session.SourceHandles.SequenceEqual([game.Handle]) &&
                    game.Bounds == initialFrame && game.ClientSize == initialClient && WindowShape(game.Handle) == initialShape &&
                    game.ResizeTrace.Count == 0 && Native.GetForegroundWindow() == foreground,
                    "A quiet settings edit is rejected with a close-dialog message, preserving the active settings, geometry and foreground window.");
                trace.Flush();
                var failed = ReadTraceRecords(Path.Combine(directory, "screen-layout-activity.json"))
                    .Last(record => TraceRecordText(record, "Kind") == "layout-apply-failed");
                Check(TraceRecordText(failed, "Reason").Contains("settings reconfigure", StringComparison.Ordinal) &&
                    TraceRecordText(failed, "Detail").Contains(rejected!.Message, StringComparison.Ordinal),
                    "The local trace distinguishes a rejected settings edit from a deferred roster refresh and records its actual error.");
            }
            finally { EnableWindow(game.Handle, true); }
            session.ApplyForTest(changed, slots, [game.Handle], background: true);
            session.PauseLayoutMonitorForTest();
            Check(session.LayoutForTest == changed && !session.WaitingForGameDialog &&
                GameViewPlacements.ClientBounds(game.Handle, Environment.ProcessId) == slots[0] &&
                Native.GetForegroundWindow() == foreground,
                "After the dialog closes, the same quiet settings edit applies its client geometry without taking focus.");

            var beforeFailure = game.Bounds;
            var changedSlots = new[] { slots[0] with { Width = slots[0].Width + 40, Height = slots[0].Height + 30 } };
            InvalidOperationException? placementFailure = null;
            game.RefuseResize = true;
            try { session.ApplyForTest(changed with { AvoidTaskbar = true }, changedSlots, [game.Handle], background: true); }
            catch (InvalidOperationException error) { placementFailure = error; }
            finally { game.RefuseResize = false; }
            session.PauseLayoutMonitorForTest();
            Check(placementFailure is not null && session.IsActive && session.LayoutForTest == changed && game.Bounds == beforeFailure &&
                GameViewPlacements.ClientBounds(game.Handle, Environment.ProcessId) == slots[0],
                "A refused window resize restores the previous native geometry and keeps the prior active settings.");
            trace.Flush();
            var rollback = ReadTraceRecords(Path.Combine(directory, "screen-layout-activity.json"))
                .Last(record => TraceRecordText(record, "Kind") == "layout-apply-failed");
            Check(TraceRecordText(rollback, "Detail").Contains(placementFailure!.Message, StringComparison.Ordinal) &&
                TraceRecordText(rollback, "Detail").Contains("previous layout retained; native geometry verified", StringComparison.Ordinal),
                "The rejected resize records its original failure and independently verified recovery geometry in the local trace.");
        }
        Check(game.Bounds == original && game.Input.Count == 0,
            "Ending the fixture restores the original frame and sends no mouse or keyboard input.");
        CollectorFormat.WriteNew(output, new { passed = true, checks, gameInputSent = false, processMemoryRead = false });
    }
}
