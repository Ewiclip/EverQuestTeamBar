using System.Runtime.InteropServices;

namespace TeamBar;

internal static partial class GameViewRuntimeTests
{
    internal static void RunNativeFrameRegions(string output)
    {
        var checks = new List<string>();
        void Check(bool ok, string message)
        { if (!ok) throw new InvalidOperationException(message); checks.Add(message); }
        var screen = Screen.AllScreens.OrderByDescending(s => s.Bounds.Bottom).First();
        const string gameClass = "_EverQuestwndclass";
        nint module = Native.GetModuleHandleW(null);
        RegisterFixtureClass(gameClass, module);
        try
        {
            foreach (var scenario in new[] { "monitor", "work area", "client cut", "arbitrary rectangle" })
            {
                // An ordinary HWND maximizes to the work area; a tool HWND
                // supplies the full-monitor native maximum for the other case.
                nint game = CreateWindowExW(scenario == "work area" ? 0u : 0x80u, gameClass, "Native frame region fixture", 0x14CF0000,
                    screen.Bounds.Left + 80, screen.Bounds.Top + 80, 480, 320, 0, 0, module, 0);
                if (game == 0) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                var placements = new GameViewPlacements(false);
                try
                {
                    Native.SetWindowPos(game, 0, 0, 0, 0, 0, 0x0057);
                    SendMessageW(game, SystemCommand, MaximizeCommand, 0);
                    GameViewWindows.FlushComposition();
                    if (scenario == "work area")
                    {
                        Check(IsZoomed(game) && screen.WorkingArea.Contains(GameViewPlacements.ClientBounds(game, Environment.ProcessId)),
                            "The work-area fixture establishes a maximized client entirely inside the work area before applying its region.");
                    }
                    var frame = GameViewPlacements.Bounds(game);
                    var client = GameViewPlacements.ClientBounds(game, Environment.ProcessId);
                    var style = GetWindowLongPtrW(game, -16);
                    var extendedStyle = GetWindowLongPtrW(game, -20);
                    var nativeVisible = Rectangle.Intersect(frame, scenario == "work area" ? screen.WorkingArea : screen.Bounds);
                    var cropped = nativeVisible;
                    if (scenario == "client cut") cropped.Width = client.Right - cropped.Left - 1;
                    if (scenario == "arbitrary rectangle") cropped.Y += 1;
                    cropped.Offset(-frame.Left, -frame.Top);
                    var region = CreateRectRgn(cropped.Left, cropped.Top, cropped.Right, cropped.Bottom);
                    if (SetWindowRgn(game, region, false) == 0)
                    { DeleteObject(region); throw new InvalidOperationException("Could not establish the fixture's native frame shape."); }
                    GameViewWindows.FlushComposition();
                    Check(IsZoomed(game) && WindowShape(game) == (2, cropped) &&
                        GameViewPlacements.Bounds(game) == frame && GameViewPlacements.ClientBounds(game, Environment.ProcessId) == client,
                        $"The {scenario} fixture has a measured native maximized frame and exact rectangular region.");
                    // This fixture supplies the measured native shape itself;
                    // do not resize while that deliberately fixed test region
                    // is present. The option matrix covers Windows-generated
                    // regions changing through real layout transitions.
                    var slot = nativeVisible;
                    // A neighboring surface makes the visible-title path trim
                    // native resize overhang, just as adjoining layout slots do.
                    Rectangle[] surfaces = [slot, new(slot.Left - 16, slot.Top, 16, slot.Height)];
                    if (scenario is "client cut" or "arbitrary rectangle")
                    {
                        bool rejected = false;
                        try
                        {
                            placements.PrepareSources([(game, Environment.ProcessId)], ["Fixture"], [slot], game,
                                surfaces, hideTitleBars: false, preserveWholeMasterHud: true);
                        }
                        catch (InvalidOperationException error) when (error is not LayoutRollbackException) { rejected = true; }
                        Check(rejected && RestoreEntries(placements).Length == 0 &&
                            WindowShape(game) == (2, cropped) && GameViewPlacements.Bounds(game) == frame &&
                            GameViewPlacements.ClientBounds(game, Environment.ProcessId) == client,
                            $"A {scenario} remains foreign and is rejected without changing its native shape or geometry.");
                        continue;
                    }
                    Rectangle result;
                    try
                    {
                        result = placements.PrepareSources([(game, Environment.ProcessId)], ["Fixture"], [slot], game,
                            surfaces, hideTitleBars: false, preserveWholeMasterHud: true).Single();
                    }
                    catch (Exception error)
                    {
                        throw new InvalidOperationException($"Native region scenario={scenario}; slot={slot}; " +
                            $"before frame={frame}, client={client}, region={cropped}; " +
                            $"after frame={GameViewPlacements.Bounds(game)}, client={GameViewPlacements.ClientBounds(game, Environment.ProcessId)}, " +
                            $"region={WindowShape(game)}, zoomed={IsZoomed(game)}, themed={ThemedFrame(game)}.", error);
                    }
                    Check(IsZoomed(game) && placements.MatchesActiveSlot(game, slot) && slot.Contains(result) &&
                        result.Top > slot.Top && placements.CaptionCoverForTest(game) == 0 &&
                        GetWindowLongPtrW(game, -16) == style && GetWindowLongPtrW(game, -20) == extendedStyle,
                        $"A default {scenario} inset region accepts the native maximized visible-title slot without an owned frame policy.");
                    placements.VerifySlotClip(game, Environment.ProcessId, "Fixture");
                    placements.Restore();
                    Check(IsZoomed(game) && GameViewPlacements.Bounds(game) == frame &&
                        GameViewPlacements.ClientBounds(game, Environment.ProcessId) == client &&
                        GetWindowLongPtrW(game, -16) == style && GetWindowLongPtrW(game, -20) == extendedStyle &&
                        RestoreEntries(placements).Length == 0,
                        $"Ending the {scenario} native-frame layout restores the captured maximum, client, styles and recovery state.");
                }
                finally
                {
                    try { placements.Restore(); }
                    finally { DestroyWindow(game); }
                }
            }
        }
        finally { UnregisterClassW(gameClass, module); }
        CollectorFormat.WriteNew(output, new { passed = true, checks, gameInputSent = false,
            scope = "Owned native fixtures only; exact Windows maximized default shapes versus foreign shapes." });
    }
}
