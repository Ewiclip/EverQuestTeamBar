using System.Runtime.InteropServices;

namespace TeamBar;

internal static partial class GameViewRuntimeTests
{
    // EQ can accept the fitted client size and then reassert its native maximum
    // in response to the region change used to hide the caption. Model that
    // distinct transition, including a region that survives the changed frame.
    private sealed class MaximizedCropTrace(Rectangle slot, bool retainRegion) : NativeWindow
    {
        internal bool Armed;
        internal int CropResets;
        internal int RestoreCommands;
        internal Rectangle? AcceptedClient;
        internal Rectangle ResetFrame;
        internal readonly List<string> Positions = [];
        private bool resetting;

        protected override void WndProc(ref Message message)
        {
            if (message.Msg == SystemCommand && (message.WParam.ToInt64() & 0xFFF0) == RestoreCommand)
                RestoreCommands++;
            base.WndProc(ref message);
            if (Armed && message.Msg == 0x0047)
            {
                var p = Marshal.PtrToStructure<WindowPos>(message.LParam);
                Positions.Add($"{p.X},{p.Y},{p.Width},{p.Height} flags={p.Flags:X} actual={GameViewPlacements.Bounds(Handle)} client={GameViewPlacements.ClientBounds(Handle, Environment.ProcessId)}");
            }
            if (message.Msg != 0x0047 || !Armed || resetting || CropResets != 0 || !IsZoomed(Handle)) return;
            var frame = GameViewPlacements.Bounds(Handle);
            var crop = slot;
            crop.Offset(-frame.Left, -frame.Top);
            if (GameViewPlacements.ClientBounds(Handle, Environment.ProcessId) != slot || WindowShape(Handle) != (2, crop)) return;
            AcceptedClient = slot;
            CropResets++;
            resetting = true;
            try
            {
                if (!retainRegion) SetWindowRgn(Handle, 0, true);
                Native.SetWindowPos(Handle, 0, ResetFrame.Left, ResetFrame.Top, ResetFrame.Width, ResetFrame.Height, 0x0614);
            }
            finally { resetting = false; }
        }
    }

    private static void TestMaximizedCropGeometry(Action<bool, string> check)
    {
        var masterScreen = Screen.AllScreens.OrderByDescending(s => s.Bounds.Bottom).First();
        var secondaryScreen = Screen.AllScreens.FirstOrDefault(s => s.DeviceName != masterScreen.DeviceName) ?? masterScreen;
        var masterSlot = masterScreen.WorkingArea;
        var secondaryArea = secondaryScreen.WorkingArea;
        int secondaryHeight = secondaryScreen.DeviceName == masterScreen.DeviceName ? secondaryArea.Height / 2 : secondaryArea.Height;
        Rectangle[] slots = [masterSlot,
            new(secondaryArea.Left, secondaryArea.Top, secondaryArea.Width / 2, secondaryHeight),
            new(secondaryArea.Left + secondaryArea.Width / 2, secondaryArea.Top, secondaryArea.Width / 2, secondaryHeight)];
        const string gameClass = "_EverQuestwndclass";
        nint module = Native.GetModuleHandleW(null);
        RegisterFixtureClass(gameClass, module);
        try
        {
            foreach (var (retainRegion, unexpectedOffset) in new[] { (true, 0), (false, 0), (true, 5) })
            {
                // The tool-window fixture permits fitted maximized geometry.
                // Its reset footprint is measured from the active title-visible
                // work-area layout below, before the setting changes.
                nint game = CreateWindowExW(0x80, gameClass, "Maximized crop fixture", 0x10CF0000,
                    masterSlot.Left + 80, masterSlot.Top + 80, 480, 320, 0, 0, module, 0);
                if (game == 0) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                using var second = new Source(Color.DarkCyan, slots[1].Location, framed: true);
                using var third = new Source(Color.Maroon, slots[2].Location, framed: true);
                second.Open();
                third.Open();
                var original = GameViewPlacements.Bounds(game);
                var originalStyles = GetWindowLongPtrW(game, -16);
                var originalShape = WindowShape(game);
                var placements = new GameViewPlacements(false);
                MaximizedCropTrace? trace = null;
                try
                {
                    trace = new(masterSlot, retainRegion);
                    trace.AssignHandle(game);
                    var sources = new[] { (game, Environment.ProcessId), (second.Handle, Environment.ProcessId), (third.Handle, Environment.ProcessId) };
                    Rectangle[] Place(bool hidden) => placements.PrepareSources(sources, ["Master", "Second", "Third"], slots,
                        game, hideTitleBars: hidden, preserveWholeMasterHud: true);
                    Place(false);
                    check(IsZoomed(game) && placements.MatchesActiveSlot(game, masterSlot),
                        "The three-seat layout initially fits the whole-work-area master with its title visible.");
                    var nativeFrame = GameViewPlacements.Bounds(game);
                    var nativeClient = GameViewPlacements.ClientBounds(game, Environment.ProcessId);
                    trace.ResetFrame = nativeFrame with { X = nativeFrame.X + unexpectedOffset };
                    trace.Armed = true;
                    int restores = trace.RestoreCommands;
                    if (unexpectedOffset != 0)
                    {
                        bool rejected = false;
                        try { Place(true); }
                        catch (InvalidOperationException error) when (error is not LayoutRollbackException) { rejected = true; }
                        check(rejected && trace.CropResets == 1 && placements.CaptionCoverForTest(game) == 0 &&
                            placements.MatchesActiveSlot(game, masterSlot) && IsZoomed(game),
                            "A crop-induced move away from the measured native maximum is rejected and rolls back without a caption cover.");
                        continue;
                    }
                    Rectangle[] fitted;
                    try { fitted = Place(true); }
                    catch (Exception error)
                    {
                        throw new InvalidOperationException($"Hidden-title maximized crop failed after {trace.CropResets} crop-induced reset(s), " +
                            $"accepted client {trace.AcceptedClient}, target {masterSlot}, retained region {retainRegion}: {error.Message}", error);
                    }
                    nint cover = placements.CaptionCoverForTest(game);
                    check(trace.CropResets == 1 && trace.AcceptedClient == masterSlot && IsZoomed(game) && fitted[0] == nativeClient &&
                        GameViewPlacements.ClientBounds(game, Environment.ProcessId) == nativeClient && trace.RestoreCommands == restores &&
                        placements.RestoredProfileFallbacks.Length == 0 && placements.MatchesActiveSlot(game, masterSlot),
                        $"A crop-induced native maximize preserves the master HUD without a restored-size fallback (region retained: {retainRegion}). " +
                        $"Resets {trace.CropResets}, accepted {trace.AcceptedClient}, slot {masterSlot}, zoomed {IsZoomed(game)}, " +
                        $"fitted {fitted[0]}, native {nativeClient}, actual {GameViewPlacements.ClientBounds(game, Environment.ProcessId)}, " +
                        $"restores {trace.RestoreCommands - restores}, fallbacks {placements.RestoredProfileFallbacks.Length}, " +
                        $"matches {placements.MatchesActiveSlot(game, masterSlot)}, frame {GameViewPlacements.Bounds(game)}, region {WindowShape(game)}. " +
                        string.Join("; ", trace.Positions));
                    check(cover != 0 && IsWindow(cover) && GameViewPlacements.Bounds(cover).Bottom == nativeClient.Top &&
                        WindowShape(game) == originalShape && fitted[1] == slots[1] && fitted[2] == slots[2],
                        "The owned caption cover ends at the first game pixel and both secondary clients still fit their slots.");
                    Place(true);
                    check(trace.CropResets == 1 && placements.CaptionCoverForTest(game) == cover && trace.RestoreCommands == restores,
                        "Reapplying the hidden-title layout retains the same cover without a second crop reset or restore.");
                    Place(false);
                    check(placements.CaptionCoverForTest(game) == 0 && !IsWindow(cover) && IsZoomed(game),
                        "Showing title bars removes the temporary cover while keeping the maximized HUD.");
                }
                finally
                {
                    if (trace is not null) trace.Armed = false;
                    try
                    {
                        placements.Restore();
                        check(!IsZoomed(game) && GameViewPlacements.Bounds(game) == original &&
                            GetWindowLongPtrW(game, -16) == originalStyles && WindowShape(game) == originalShape,
                            "Ending the three-seat fixture restores the original native bounds, style, mode and window shape.");
                    }
                    finally
                    {
                        trace?.ReleaseHandle();
                        DestroyWindow(game);
                    }
                }
            }
        }
        finally { UnregisterClassW(gameClass, module); }
    }
}
