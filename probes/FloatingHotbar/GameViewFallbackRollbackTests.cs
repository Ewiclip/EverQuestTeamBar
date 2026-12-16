namespace TeamBar;

internal static partial class GameViewRuntimeTests
{
    private static void TestNativeFallbackRollback(Screen primary, Screen other, Rectangle[] slots, Action<bool, string> check)
    {
        var games = new List<nint>();
        var traces = new List<NativeFallbackTrace>();
        GameViewSession? session = null;
        nint module = Native.GetModuleHandleW(null);
        static string State(nint h) => $"frame={GameViewPlacements.Bounds(h)}, " +
            $"client={GameViewPlacements.ClientBounds(h, Environment.ProcessId)}, " +
            $"region={WindowShape(h)}, max={IsZoomed(h)}, themed={ThemedFrame(h)}, " +
            $"style=0x{GetWindowLongPtrW(h, -16):X}, extendedStyle=0x{GetWindowLongPtrW(h, -20):X}";
        try
        {
            for (int i = 0; i < 3; i++)
            {
                var origin = (i == 0 ? primary : other).WorkingArea.Location;
                nint game = CreateWindowExW(0, "_EverQuestwndclass", $"Fallback rollback fixture {i + 1}", 0x14CF0000,
                    origin.X + 80 + i * 22, origin.Y + 80 + i * 22, 480, 320, 0, 0, module, 0);
                if (game == 0) throw new System.ComponentModel.Win32Exception(System.Runtime.InteropServices.Marshal.GetLastWin32Error());
                games.Add(game);
                Native.SetWindowPos(game, 0, 0, 0, 0, 0, 0x0057);
                var trace = new NativeFallbackTrace(slots[0]);
                trace.AssignHandle(game);
                traces.Add(trace);
            }
            SendMessageW(games[0], SystemCommand, MaximizeCommand, 0);
            GameViewWindows.FlushComposition();
            var naturalFrame = GameViewPlacements.Bounds(games[0]);
            var naturalClient = GameViewPlacements.ClientBounds(games[0], Environment.ProcessId);
            SendMessageW(games[0], SystemCommand, RestoreCommand, 0);
            traces[0].RefusedMaximum = naturalFrame;
            var layout = new GameViewLayout("Fallback rollback", GameViewKind.EqualSplit, primary.DeviceName,
                true, ["Primary fixture", "Second fixture", "Third fixture"])
            { MasterSlot = 0, MatchMasterResolution = false, HideTitleBars = true };
            var handles = games.ToArray();
            var originalFrames = handles.Select(GameViewPlacements.Bounds).ToArray();
            var originalClients = handles.Select(h => GameViewPlacements.ClientBounds(h, Environment.ProcessId)).ToArray();
            session = GameViewSession.StartForTest(layout, slots, handles, controlFilter: _ => false, taskbars: () => []);
            session.PauseLayoutMonitorForTest();
            session.PictureProbeForTest = (_, _, _) => new(GameViewPictureKind.Content, 16, "Fixture geometry check; no pixels sampled.");
            using var suspended = session.SuspendAutomaticPromotion();
            var previousStates = handles.Select(State).ToArray();
            var previousSurfaces = session.SurfaceHandles;
            string? previousNotice = session.NativeMaximumNotice;
            check(previousNotice is not null && GameViewPlacements.ClientBounds(games[0], Environment.ProcessId) == naturalClient &&
                naturalClient != slots[0], "The rollback fixture starts with a verified smaller native primary and active fallback notice.");

            // The primary can now fit the full size, but a later source refuses
            // the title-setting change. Rollback must keep the old committed
            // footprint rather than silently adopting the newly possible size.
            traces[0].RefusedMaximum = null;
            traces[2].RefusedRestoredFrame = GameViewPlacements.Bounds(games[2]);
            var refusedSlots = slots.ToArray();
            var refusedSlot = slots[2];
            refusedSlots[2] = new Rectangle(refusedSlot.X, refusedSlot.Y, refusedSlot.Width + 100, refusedSlot.Height);
            InvalidOperationException? rejected = null;
            try { session.ApplyForTest(layout with { HideTitleBars = false }, refusedSlots, handles, background: true); }
            catch (InvalidOperationException error) when (error is not LayoutRollbackException) { rejected = error; }
            finally { traces[2].RefusedRestoredFrame = null; session.PauseLayoutMonitorForTest(); }
            bool Retained() => session.IsActive && session.LayoutForTest == layout && session.SourceHandles.SequenceEqual(handles) &&
                session.SurfaceHandles.SequenceEqual(previousSurfaces) && session.NativeMaximumNotice == previousNotice &&
                handles.Select(State).SequenceEqual(previousStates);
            check(rejected is not null && traces[2].RejectedPlacements > 0 && Retained(),
                "A failed changed request restores the exact committed fallback client, frame, region, policy, occupants and preview surfaces. " +
                $"Rejected={rejected?.Message ?? "none"}; before=[{string.Join("; ", previousStates)}]; " +
                $"after=[{string.Join("; ", handles.Select(State))}]; active={session.IsActive}, notice={session.NativeMaximumNotice}.");
            session.CheckWindowsForTest();
            check(Retained(), "The next layout-monitor check retains the same rollback geometry and fallback notice without another sizing request.");
            session.ApplyForTest(layout with { HideTitleBars = false }, slots, handles, background: true);
            session.PauseLayoutMonitorForTest();
            session.ApplyForTest(layout, slots, handles, background: true);
            session.PauseLayoutMonitorForTest();
            check(session.IsActive && GameViewPlacements.ClientBounds(games[0], Environment.ProcessId) == slots[0] &&
                session.NativeMaximumNotice is null && session.SourceHandles.SequenceEqual(handles),
                "A later successful settings transition can retire the restored fallback and fill the whole primary client.");

            // This time the committed layout has the exact full-size primary.
            // Arm a one-shot crop reset only after a later source rejects the
            // edit, so it occurs during rollback's final crop, not initial fit.
            traces[2].RefusedRestoredFrame = GameViewPlacements.Bounds(games[2]);
            traces[2].OnRestoredRefusal = () =>
            {
                traces[0].ResetAfterCrop = naturalFrame;
                traces[0].RetainResetCrop = false;
                traces[0].OnCropReset = () =>
                {
                    // Let the normal session shutdown restore every owned
                    // fixture after the expected rollback failure.
                    traces[2].RefusedRestoredFrame = null;
                    traces[2].OnRestoredRefusal = null;
                };
            };
            LayoutRollbackException? failedRecovery = null;
            try { session.ApplyForTest(layout with { HideTitleBars = false }, refusedSlots, handles, background: true); }
            catch (LayoutRollbackException error) { failedRecovery = error; }
            finally
            {
                traces[2].RefusedRestoredFrame = null;
                traces[2].OnRestoredRefusal = null;
                traces[0].ResetAfterCrop = null;
                traces[0].OnCropReset = null;
            }
            check(failedRecovery is not null && traces[0].CropResets == 1 && !session.IsActive &&
                session.NativeMaximumNotice is null && handles.Select(GameViewPlacements.Bounds).SequenceEqual(originalFrames) &&
                handles.Select(h => GameViewPlacements.ClientBounds(h, Environment.ProcessId)).SequenceEqual(originalClients),
                "A crop reset during recovery cannot silently replace a prior exact primary with a smaller fallback: recovery fails explicitly and session shutdown restores all original windows. " +
                $"Failure={failedRecovery?.Message ?? "none"}; resets={traces[0].CropResets}; active={session.IsActive}; " +
                $"after=[{string.Join("; ", handles.Select(State))}].");
            check(traces.All(trace => trace.InputMessages == 0), "The rollback regression sends no mouse or keyboard input.");
        }
        finally
        {
            foreach (var trace in traces)
            {
                trace.RefusedMaximum = null; trace.RefusedRestoredFrame = null;
                trace.ResetAfterCrop = null; trace.OnRestoredRefusal = null; trace.OnCropReset = null;
            }
            try { session?.Dispose(); }
            finally
            {
                foreach (var trace in traces) trace.ReleaseHandle();
                foreach (nint game in games) DestroyWindow(game);
            }
        }
    }
}
