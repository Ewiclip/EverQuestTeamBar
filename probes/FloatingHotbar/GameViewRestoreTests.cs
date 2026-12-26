using System.Reflection;
using System.Runtime.InteropServices;

namespace TeamBar;

internal static partial class GameViewRuntimeTests
{
    // SetWindowRgn notifies the owning HWND. Model a renderer that rebuilds its
    // frame when our temporary crop is removed during End/rollback.
    private sealed class RestoreCropJump(Rectangle destination) : NativeWindow
    {
        internal bool Armed;
        internal int Jumps;
        protected override void WndProc(ref Message message)
        {
            base.WndProc(ref message);
            if (!Armed || Jumps != 0 || message.Msg != 0x0047 || WindowShape(Handle).Kind != 0) return;
            Jumps++;
            if (!Native.SetWindowPos(Handle, 0, destination.X, destination.Y, destination.Width, destination.Height, 0x0214))
                throw new InvalidOperationException("The fixture could not reproduce crop-removal geometry drift.");
        }
    }

    private static object[] RestoreEntries(GameViewPlacements placements)
    {
        var entries = (System.Collections.IEnumerable)typeof(GameViewPlacements)
            .GetField("entries", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(placements)!;
        return entries.Cast<object>().ToArray();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RestoreFixtureRect
    {
        internal int Left, Top, Right, Bottom;
        internal readonly Rectangle Bounds => Rectangle.FromLTRB(Left, Top, Right, Bottom);
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct RestoreFixturePlacement
    { internal uint Length, Flags, Show; internal Point Min, Max; internal RestoreFixtureRect Normal; }
    [DllImport("user32.dll", EntryPoint = "GetWindowPlacement")]
    private static extern bool ReadRestoreFixturePlacement(nint window, ref RestoreFixturePlacement placement);
    [DllImport("user32.dll", EntryPoint = "SetWindowPlacement")]
    private static extern bool SetRestoreFixturePlacement(nint window, ref RestoreFixturePlacement placement);

    private static RestoreFixturePlacement RestoreFixtureState(nint window)
    {
        var state = new RestoreFixturePlacement { Length = (uint)Marshal.SizeOf<RestoreFixturePlacement>() };
        if (!ReadRestoreFixturePlacement(window, ref state)) throw new InvalidOperationException("Could not read the fixture's window mode.");
        return state;
    }

    internal static void RunRestoreTests(string output)
    {
        var checks = new List<string>();
        void Check(bool value, string message)
        { if (!value) throw new InvalidOperationException(message); checks.Add(message); }
        var area = PreferredArea(Screen.PrimaryScreen ?? throw new InvalidOperationException("A display is required."));
        foreach (bool hideTitleBars in new[] { true, false })
        {
            using var game = new Source(Color.DarkSlateBlue, new(area.Left + 20, area.Top + 20), framed: true);
            game.Open();
            var original = game.Bounds;
            var originalClient = game.ClientSize;
            var originalPlacement = WindowLayouts.Capture("Fixture", game.Handle);
            var target = new Rectangle(area.Left + 50, area.Top + 50, 430, 270);
            var placements = new GameViewPlacements(false);
            var jump = new RestoreCropJump(new(area.Left + 65, area.Top + 65, 510, 310));
            jump.AssignHandle(game.Handle);
            try
            {
                placements.PrepareSources([(game.Handle, Environment.ProcessId)], ["Fixture"], [target], hideTitleBars: hideTitleBars);
                var entry = RestoreEntries(placements).Single();
                bool ownsCrop = entry.GetType().GetProperty("SlotClip")!.GetValue(entry) is not null;
                Check(!hideTitleBars || ownsCrop && WindowShape(game.Handle).Kind == 2,
                    $"Hidden title {hideTitleBars}: hiding the title owns a temporary crop; a visible frame may fit without one.");
                jump.Armed = ownsCrop;
                placements.Restore();
                Check(jump.Jumps == (ownsCrop ? 1 : 0),
                    $"Hidden title {hideTitleBars}: only removing an owned crop triggers the fixture's native resize.");
                Check(game.Bounds == original && game.ClientSize == originalClient &&
                    WindowLayouts.Capture("Fixture", game.Handle) == originalPlacement && !IsZoomed(game.Handle),
                    $"Hidden title {hideTitleBars}: cleanup-induced movement restores the original frame, client resolution and mode. " +
                    $"Actual {game.Bounds}/{game.ClientSize}; original {original}/{originalClient}.");
                Check(RestoreEntries(placements).Length == 0 && WindowShape(game.Handle).Kind == 0,
                    "Only a verified restoration removes its recovery entry and temporary crop.");
            }
            finally { jump.Armed = false; placements.Restore(); jump.ReleaseHandle(); }
        }

        using (var moved = new Source(Color.DarkCyan, new(area.Left + 30, area.Top + 30), framed: true))
        {
            moved.Open();
            var placements = new GameViewPlacements(false);
            try
            {
                placements.PrepareSources([(moved.Handle, Environment.ProcessId)], ["Moved fixture"],
                    [new Rectangle(area.Left + 45, area.Top + 45, 430, 270)], hideTitleBars: true);
                moved.Location = new(moved.Left + 17, moved.Top + 13);
                var userFrame = moved.Bounds;
                var userClient = moved.ClientSize;
                placements.Restore();
                Check(moved.Bounds == userFrame && moved.ClientSize == userClient && RestoreEntries(placements).Length == 0,
                    "A genuine move made before cleanup retains the user's new frame and client resolution.");
            }
            finally { placements.Restore(); }
        }

        using (var stubborn = new Source(Color.Maroon, new(area.Left + 40, area.Top + 40), framed: true))
        {
            stubborn.Open();
            var original = stubborn.Bounds;
            var originalClient = stubborn.ClientSize;
            var placements = new GameViewPlacements(false);
            try
            {
                placements.PrepareSources([(stubborn.Handle, Environment.ProcessId)], ["Refusing fixture"],
                    [new Rectangle(area.Left + 60, area.Top + 60, 430, 270)], hideTitleBars: true);
                stubborn.RefuseResize = true;
                Exception? failure = null;
                try { placements.Restore(); } catch (InvalidOperationException error) { failure = error; }
                var pending = RestoreEntries(placements);
                Check(failure is not null && stubborn.ClientSize != originalClient && pending.Length == 1,
                    "A silent refusal to restore the original resolution fails visibly and retains its recovery entry.");
                Check((bool)pending[0].GetType().GetProperty("Positioning")!.GetValue(pending[0])!,
                    "An incomplete restoration still owns its intermediate frame for a later recovery attempt.");
                Check(failure!.Message.Contains("restore", StringComparison.OrdinalIgnoreCase) && failure.InnerException is not null,
                    "Restoration failure keeps its specific cause available for diagnostics.");
                stubborn.RefuseResize = false;
                placements.Restore();
                Check(stubborn.Bounds == original && stubborn.ClientSize == originalClient && !IsZoomed(stubborn.Handle)
                    && RestoreEntries(placements).Length == 0,
                    "Retrying a pending restoration returns the original resolution and then clears recovery ownership.");
            }
            finally { stubborn.RefuseResize = false; placements.Restore(); }
        }
        foreach (var (originalMaximized, minimizeDuringLayout, legacyState) in new[]
            { (true, false, false), (false, true, false), (true, true, false), (false, true, true), (true, true, true) })
        {
            using var game = new Source(Color.DarkGreen, new(area.Left + 30, area.Top + 30), framed: true);
            game.Open();
            if (originalMaximized) game.WindowState = FormWindowState.Maximized;
            var originalFrame = game.Bounds;
            var originalClient = game.ClientSize;
            var originalState = RestoreFixtureState(game.Handle);
            var placements = new GameViewPlacements(false);
            try
            {
                Check(IsZoomed(game.Handle) == originalMaximized,
                    $"The mode fixture begins with its requested maximized state ({originalMaximized}).");
                placements.PrepareSources([(game.Handle, Environment.ProcessId)], ["Mode fixture"],
                    [new Rectangle(area.Left + 55, area.Top + 55, 430, 270)], hideTitleBars: true);
                if (legacyState)
                {
                    var legacyEntry = RestoreEntries(placements).Single();
                    legacyEntry.GetType().GetProperty("State")!.SetValue(legacyEntry, null);
                }
                if (minimizeDuringLayout) game.WindowState = FormWindowState.Minimized;
                placements.Restore();
                var restored = RestoreFixtureState(game.Handle);
                Check(RestoreEntries(placements).Length == 0 && restored.Normal.Bounds == originalState.Normal.Bounds,
                    $"Original maximized {originalMaximized}, minimized during layout {minimizeDuringLayout}, legacy state {legacyState}: verified restoration keeps the original normal rectangle.");
                if (minimizeDuringLayout)
                {
                    Check(GameViewWindows.Minimized(game.Handle) && ((restored.Flags & 2) != 0) == originalMaximized,
                        "A minimized game stays minimized and retains the correct restore-to-maximized choice.");
                    SendMessageW(game.Handle, SystemCommand, RestoreCommand, 0);
                }
                Check(!GameViewWindows.Minimized(game.Handle) && IsZoomed(game.Handle) == originalMaximized &&
                    game.Bounds == originalFrame && game.ClientSize == originalClient,
                    $"Original maximized {originalMaximized}, minimized during layout {minimizeDuringLayout}, legacy state {legacyState}: the restored native frame, client and desktop mode match the original.");
            }
            finally { placements.Restore(); }
        }
        TestOffscreenRecovery(Check, area);
        TestCrossMonitorRestore(Check);
        CollectorFormat.WriteNew(output, new { passed = true, checks, gameInputSent = false, processMemoryRead = false });
    }

    private static void TestOffscreenRecovery(Action<bool, string> check, Rectangle area)
    {
        foreach (var (minimizeDuringLayout, oversized) in new[] { (false, false), (true, false), (false, true), (true, true) })
        {
            using var game = new Source(Color.DarkSlateGray, new(area.Left + 30, area.Top + 30), framed: true, showInactive: true);
            game.Open();
            var offscreen = new Point(Screen.AllScreens.Max(s => s.Bounds.Right) + 70, area.Top + 50);
            var offscreenWork = Screen.FromPoint(offscreen).WorkingArea;
            var size = oversized ? new Size(offscreenWork.Width + 16, offscreenWork.Height + 16) : game.Size;
            check(Native.SetWindowPos(game.Handle, 0, offscreen.X, offscreen.Y, size.Width, size.Height, 0x0614),
                "The fixture can place its own normal window completely outside the desktop.");
            var original = game.Bounds;
            var client = game.ClientSize;
            check(!Screen.AllScreens.Any(s => s.Bounds.IntersectsWith(original)),
                "The captured recovery fixture has no overlap with any connected monitor.");
            var display = Screen.FromRectangle(original);
            check(!oversized || original.Width > display.WorkingArea.Width,
                "The oversized fixture exceeds the nearest work area's width, as a previously maximized EQ frame can.");
            var expected = new Rectangle(WindowLayouts.Clamp(original.Location, original.Size, [display.WorkingArea]), original.Size);
            bool toolWindow = (GetWindowLongPtrW(game.Handle, -20).ToInt64() & 0x80) != 0;
            var offset = toolWindow ? Point.Empty : new Point(display.WorkingArea.Left - display.Bounds.Left,
                display.WorkingArea.Top - display.Bounds.Top);
            var expectedNormal = expected;
            expectedNormal.Offset(-offset.X, -offset.Y);
            var placements = new GameViewPlacements(false);
            try
            {
                placements.PrepareSources([(game.Handle, Environment.ProcessId)], ["Offscreen fixture"],
                    [new Rectangle(area.Left + 45, area.Top + 45, 430, 270)], hideTitleBars: true);
                if (oversized && !minimizeDuringLayout)
                {
                    game.RefuseResize = true;
                    Exception? failure = null;
                    try { placements.Restore(); } catch (InvalidOperationException error) { failure = error; }
                    game.RefuseResize = false;
                    var pending = RestoreEntries(placements);
                    check(failure is not null && pending.Length == 1 &&
                        (Rectangle)pending[0].GetType().GetProperty("Original")!.GetValue(pending[0])! == expected,
                        "A refused offscreen restoration keeps its recovery entry with the reachable target for retry.");
                }
                if (minimizeDuringLayout) game.WindowState = FormWindowState.Minimized;
                placements.Restore();
                check(RestoreEntries(placements).Length == 0 && GameViewWindows.Minimized(game.Handle) == minimizeDuringLayout &&
                    RestoreFixtureState(game.Handle).Normal.Bounds == expectedNormal,
                    $"Offscreen recovery (minimized {minimizeDuringLayout}, oversized {oversized}) verifies its reachable workspace placement and preserves window mode.");
                if (minimizeDuringLayout) SendMessageW(game.Handle, SystemCommand, RestoreCommand, 0);
                check(game.Bounds == expected && game.ClientSize == client && !IsZoomed(game.Handle),
                    $"Offscreen recovery preserves frame/client dimensions at its nearest reachable work-area location: expected {expected}/{client}, actual {game.Bounds}/{game.ClientSize}.");
            }
            finally { game.RefuseResize = false; placements.Restore(); }
        }
    }

    private static void TestCrossMonitorRestore(Action<bool, string> check)
    {
        var displays = Screen.AllScreens;
        if (displays.Length < 2) return;
        var originalDisplay = displays.First(s => !s.Primary);
        var layoutDisplay = displays.First(s => s.DeviceName != originalDisplay.DeviceName);
        foreach (var (distinctNormalDisplay, minimizeDuringLayout) in new[] { (false, false), (true, false), (false, true), (true, true) })
        {
            var area = originalDisplay.WorkingArea;
            using var game = new Source(Color.DarkOliveGreen, new(area.Left + 30, area.Top + 30), framed: true, showInactive: true);
            game.Open();
            game.WindowState = FormWindowState.Maximized;
            var original = game.Bounds;
            var originalClient = game.ClientSize;
            var state = RestoreFixtureState(game.Handle);
            if (distinctNormalDisplay)
            {
                var other = layoutDisplay.WorkingArea;
                int dx = other.Left - area.Left, dy = other.Top - area.Top;
                state.Normal.Left += dx; state.Normal.Right += dx;
                state.Normal.Top += dy; state.Normal.Bottom += dy;
                check(SetRestoreFixturePlacement(game.Handle, ref state), "The fixture records a normal rectangle on a different display from its maximized frame.");
                check(game.Bounds == original && IsZoomed(game.Handle), "Changing the stored normal rectangle leaves the fixture's current maximized display intact.");
                state = RestoreFixtureState(game.Handle);
            }
            // Some desktops discard ptMaxPosition on a minimized HWND. Measure
            // Windows' own restore on a second, unmanaged window with the same
            // split placements. Never unminimize a real game to force a monitor.
            var nativeFrame = original;
            var nativeClient = originalClient;
            if (distinctNormalDisplay && minimizeDuringLayout)
            {
                using var control = new Source(Color.DarkOliveGreen, new(area.Left + 30, area.Top + 30), framed: true, showInactive: true);
                control.Open();
                control.WindowState = FormWindowState.Maximized;
                var baseline = state;
                check(SetRestoreFixturePlacement(control.Handle, ref baseline) && control.Bounds == original &&
                    RestoreFixtureState(control.Handle).Normal.Bounds == state.Normal.Bounds,
                    "The native restore comparison starts with the same split normal and maximized placement.");
                control.WindowState = FormWindowState.Minimized;
                SendMessageW(control.Handle, SystemCommand, RestoreCommand, 0);
                check(IsZoomed(control.Handle), "Windows restores the comparison window to maximized mode.");
                nativeFrame = control.Bounds;
                nativeClient = control.ClientSize;
            }
            var placements = new GameViewPlacements(false);
            try
            {
                var target = new Rectangle(layoutDisplay.WorkingArea.Left + 40, layoutDisplay.WorkingArea.Top + 40, 430, 270);
                placements.PrepareSources([(game.Handle, Environment.ProcessId)], ["Cross-display fixture"], [target], hideTitleBars: true);
                check(Screen.FromHandle(game.Handle).DeviceName == layoutDisplay.DeviceName && !IsZoomed(game.Handle),
                    "The layout moves and restores the fixture on a different display before recovery.");
                if (minimizeDuringLayout) game.WindowState = FormWindowState.Minimized;
                placements.Restore();
                var restored = RestoreFixtureState(game.Handle);
                if (minimizeDuringLayout)
                {
                    check(GameViewWindows.Minimized(game.Handle) && (restored.Flags & 2) != 0,
                        "Cross-display recovery leaves the minimized fixture minimized with its restore-to-maximized flag.");
                    SendMessageW(game.Handle, SystemCommand, RestoreCommand, 0);
                }
                bool nativeRestore = restored.Max == new Point(-1, -1) && game.Bounds == nativeFrame && game.ClientSize == nativeClient;
                check(IsZoomed(game.Handle) && (game.Bounds == original && game.ClientSize == originalClient || nativeRestore) &&
                    restored.Normal.Bounds == state.Normal.Bounds && RestoreEntries(placements).Length == 0,
                    $"Cross-display recovery (separate normal display {distinctNormalDisplay}, minimized {minimizeDuringLayout}) preserves the normal rectangle and restores the original or native maximum: expected {original}/{originalClient}, native {nativeFrame}/{nativeClient}, actual {game.Bounds}/{game.ClientSize}; saved max {state.Max}, restored max {restored.Max}, normal {restored.Normal.Bounds}.");
            }
            finally { placements.Restore(); }
        }
    }
}
