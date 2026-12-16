using System.Runtime.InteropServices;

namespace TeamBar;

internal static partial class GameViewRuntimeTests
{
    private static void TestMaximizedCroppedCaption(Action<bool, string> check, List<string> unsupported)
    {
        var screen = Screen.AllScreens.OrderByDescending(s => s.Bounds.Bottom).First();
        const string gameClass = "_EverQuestwndclass";
        nint module = Native.GetModuleHandleW(null);
        RegisterFixtureClass(gameClass, module);
        try
        {
            foreach (bool retainNativeMaximum in new[] { false, true })
            {
                nint game = CreateWindowExW(0x80, gameClass, "Maximized caption fixture", 0x14CF0000,
                    screen.Bounds.Left + 80, screen.Bounds.Top + 80, 480, 320, 0, 0, module, 0);
                if (game == 0) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                Native.SetWindowPos(game, 0, 0, 0, 0, 0, 0x0057);
                var trace = new PromotionTrace();
                trace.AssignHandle(game);
                var placements = new GameViewPlacements(false);
                try
                {
                    SetCroppedCaptionPolicy(game, 0);
                    SendMessageW(game, SystemCommand, MaximizeCommand, 0);
                    GameViewWindows.FlushComposition();
                    var originalFrame = GameViewPlacements.Bounds(game);
                    var originalClient = GameViewPlacements.ClientBounds(game, Environment.ProcessId);
                    var style = GetWindowLongPtrW(game, -16);
                    var extendedStyle = GetWindowLongPtrW(game, -20);
                    check(IsZoomed(game) && ThemedFrame(game), "The maximized fixture begins with its native HUD and DWM caption.");
                    if (retainNativeMaximum) trace.OnlyMaximizedFrame = originalFrame;
                    Rectangle Place() => placements.PrepareSources([(game, Environment.ProcessId)], ["Fixture"], [screen.Bounds],
                        game, hideTitleBars: true, preserveWholeMasterHud: true).Single();
                    var client = Place();
                    var frame = GameViewPlacements.Bounds(game);
                    var crop = WindowShape(game);
                    var appliedEntry = RestoreEntries(placements).Single();
                    var ownedClip = appliedEntry.GetType().GetProperty("SlotClip")!.GetValue(appliedEntry)!;
                    var originalPolicy = (int?)ownedClip.GetType().GetProperty("PreviousFramePolicy")!.GetValue(ownedClip);
                    int maximizes = trace.Maxima.Count;
                    check(IsZoomed(game) && !ThemedFrame(game) && placements.CaptionCoverForTest(game) == 0 &&
                        originalPolicy == 0 &&
                        (retainNativeMaximum ? client == originalClient : client == screen.Bounds) &&
                        crop == (2, new Rectangle(client.Left - frame.Left, client.Top - frame.Top, client.Width, client.Height)),
                        $"Native maximum retained {retainNativeMaximum}: the valid client-only crop suppresses DWM's caption while keeping the maximized HUD.");
                    check(GetWindowLongPtrW(game, -16) == style && GetWindowLongPtrW(game, -20) == extendedStyle,
                        "Maximized caption suppression keeps the original native styles.");
                    Place();
                    check(GameViewPlacements.Bounds(game) == frame && GameViewPlacements.ClientBounds(game, Environment.ProcessId) == client &&
                        trace.Maxima.Count == maximizes && !ThemedFrame(game),
                        "Reapplying the maximized crop leaves mode, geometry and rendering size alone.");
                    SetCroppedCaptionPolicy(game, 2); // Model a game explicitly re-enabling DWM NCR.
                    var region = CreateRectRgn(crop.Box.Left, crop.Box.Top, crop.Box.Right, crop.Box.Bottom);
                    if (SetWindowRgn(game, region, false) == 0) { DeleteObject(region); throw new InvalidOperationException("Could not retain the maximized fixture crop."); }
                    GameViewWindows.FlushComposition();
                    check(WindowShape(game) == crop && IsZoomed(game) && GameViewPlacements.Bounds(game) == frame &&
                        GameViewPlacements.ClientBounds(game, Environment.ProcessId) == client,
                        "The maximized reset fixture retains the exact client region, mode and geometry.");
                    bool resetSupported = ThemedFrame(game);
                    if (!resetSupported)
                    {
                        unsupported.Add($"Maximized retained-region NCR re-enablement (native maximum retained {retainNativeMaximum}): " +
                            "Windows kept nonclient rendering disabled while this fixture's client crop existed, even with DWMNCRP_ENABLED. " +
                            "The live EQ reset cannot be reproduced by this native fixture.");
                        SetCroppedCaptionPolicy(game, 1); // Restore the fixture's active suppression before continuing.
                    }
                    placements.VerifySlotClip(game, Environment.ProcessId, "Fixture");
                    check(!ThemedFrame(game) && IsZoomed(game) && GameViewPlacements.Bounds(game) == frame &&
                        GameViewPlacements.ClientBounds(game, Environment.ProcessId) == client && WindowShape(game) == crop &&
                        trace.Maxima.Count == maximizes && placements.CaptionCoverForTest(game) == 0,
                        resetSupported ? "Repairing the maximized caption changes only the DWM policy, without resizing, restoring or covering game pixels."
                            : "Continuing with supported maximized suppression preserves mode, geometry, crop and renderer state.");
                    trace.OnlyMaximizedFrame = null;
                    placements.Restore();
                    check(ThemedFrame(game) && IsZoomed(game) && GameViewPlacements.Bounds(game) == originalFrame &&
                        GameViewPlacements.ClientBounds(game, Environment.ProcessId) == originalClient && RestoreEntries(placements).Length == 0,
                        "Ending the maximized layout restores original native rendering, mode, geometry and policy ownership.");
                }
                finally
                {
                    trace.OnlyMaximizedFrame = null;
                    try { placements.Restore(); }
                    finally { trace.ReleaseHandle(); DestroyWindow(game); }
                }
            }
        }
        finally { UnregisterClassW(gameClass, module); }
    }
}
