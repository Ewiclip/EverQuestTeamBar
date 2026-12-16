using System.Runtime.InteropServices;

namespace TeamBar;

internal static partial class GameViewRuntimeTests
{
    private static void SeedExistingCropFallback(GameViewSession session, nint game, int originalPolicy)
    {
        // Reproduce an active layout whose earlier repair already owns a DWM
        // fallback. This is synthetic journal state, not a replacement for any
        // geometry, region or policy operation being tested below.
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var placements = typeof(GameViewSession).GetField("placements", flags)!.GetValue(session)!;
        var entries = (System.Collections.IEnumerable)placements.GetType().GetField("entries", flags)!.GetValue(placements)!;
        var entry = entries.Cast<object>().Single(e => (long)e.GetType().GetProperty("Window")!.GetValue(e)! == game.ToInt64());
        var clip = entry.GetType().GetProperty("SlotClip")!.GetValue(entry)!;
        clip.GetType().GetProperty("PreviousFramePolicy")!.SetValue(clip, originalPolicy);
        int disabled = 1;
        Marshal.ThrowExceptionForHR(CropFixtureSetFramePolicy(game, 2, ref disabled, sizeof(int)));
        GameViewWindows.FlushComposition();
    }

    [DllImport("dwmapi.dll", EntryPoint = "DwmSetWindowAttribute")]
    private static extern int CropFixtureSetFramePolicy(nint window, int attribute, ref int value, int bytes);

    private static int? CropFixtureFramePolicy(nint window)
    {
        // Some Windows versions expose the explicit policy as write-only.
        return DwmGetWindowAttribute(window, 2, out int policy, sizeof(int)) == 0 ? policy : null;
    }

    private static void TestRepeatedRestoredCropLoss(Action<bool, string> check)
    {
        var screen = Screen.PrimaryScreen ?? throw new InvalidOperationException("A display is required for the crop test.");
        var area = PreferredArea(screen);
        const string gameClass = "_EverQuestwndclass";
        nint module = Native.GetModuleHandleW(null);
        RegisterFixtureClass(gameClass, module);
        try
        {
            foreach (bool hideTitleBars in new[] { true, false })
            foreach (var scenario in new[] { "repeated", "fallback", "moved", "foreign region" })
            {
                nint game = CreateWindowExW(0x80, gameClass, "Restored crop fixture", 0x10CF0000,
                    area.Left + 40, area.Top + 40, 340, 240, 0, 0, module, 0);
                if (game == 0) throw new System.ComponentModel.Win32Exception(System.Runtime.InteropServices.Marshal.GetLastWin32Error());
                using var neighbor = new Source(Color.DarkCyan, area.Location, framed: true);
                neighbor.Open();
                var original = GameViewPlacements.Bounds(game);
                var originalClient = GameViewPlacements.ClientBounds(game, Environment.ProcessId);
                var originalShape = WindowShape(game);
                var originalVisibleFrame = VisibleFrame(game);
                var originalStyle = GetWindowLongPtrW(game, -16);
                var originalExtendedStyle = GetWindowLongPtrW(game, -20);
                bool originalRendering = ThemedFrame(game);
                int? originalPolicy = CropFixtureFramePolicy(game);
                var layout = new GameViewLayout("Repeated crop", GameViewKind.Rows, screen.DeviceName, false, ["Neighbor", "Game"])
                    { MatchMasterResolution = false, HideTitleBars = hideTitleBars };
                Rectangle[] slots = hideTitleBars
                    ? [new(area.Left, area.Top, 320, 160), new(area.Left, area.Top + 160, 320, 180)]
                    : [new(area.Left, area.Top, 320, 180), new(area.Left + 320, area.Top, 320, 180)];
                GameViewSession? session = null;
                var trace = new NativeGameSizeTrace();
                try
                {
                    session = GameViewSession.StartForTest(layout, slots, [neighbor.Handle, game]);
                    var placed = GameViewPlacements.Bounds(game);
                    var shape = WindowShape(game);
                    var expectedClient = GameViewPlacements.ClientBounds(game, Environment.ProcessId);
                    trace.AssignHandle(game);
                    check(!IsZoomed(game) && shape.Kind == 2 && VisibleFrame(game) == slots[1] &&
                        (hideTitleBars ? expectedClient == slots[1] : slots[1].Contains(expectedClient)),
                        $"The normal EQ-class fixture begins with its native picture in its fixed slot (hidden title: {hideTitleBars}): " +
                        $"frame {GameViewPlacements.Bounds(game)}, visible {VisibleFrame(game)}, client {expectedClient}, shape {shape}, slot {slots[1]}.");
                    if (scenario is "repeated" or "fallback")
                    {
                        if (scenario == "fallback") SeedExistingCropFallback(session, game, originalPolicy ?? 0);
                        for (int loss = 1; loss <= 6; loss++)
                        {
                            if (SetWindowRgn(game, 0, true) == 0)
                                throw new InvalidOperationException("Could not remove the fixture crop.");
                            GameViewWindows.FlushComposition();
                            bool suppressFrame = hideTitleBars || scenario == "fallback";
                            check(ThemedFrame(game) == (suppressFrame ? false : originalRendering),
                                $"With the region removed, DWM retains the hidden-client policy or the requested fallback: " +
                                $"scenario {scenario}, loss {loss}, hidden {hideTitleBars}, rendering {ThemedFrame(game)}, original {originalRendering}.");
                            check(GameViewPlacements.Bounds(game) == placed &&
                                GameViewPlacements.ClientBounds(game, Environment.ProcessId) == expectedClient,
                                $"Crop loss {loss} leaves the native frame and every game pixel unchanged.");
                            PumpUntil(() => !session.IsActive || WindowShape(game) == shape,
                                $"The layout monitor did not repair crop loss {loss}.");
                            check(session.IsActive && WindowShape(game) == shape &&
                                GameViewPlacements.Bounds(game) == placed &&
                                GameViewPlacements.ClientBounds(game, Environment.ProcessId) == expectedClient &&
                                session.TryGetVisibleClientRect(game, out var anchor) && anchor == expectedClient,
                                $"Independent crop loss {loss} recovers without ending the layout or shifting its anchor. {session.EndReason}");
                            check(originalPolicy is null || CropFixtureFramePolicy(game) == (suppressFrame ? 1 : originalPolicy),
                                "Each recovery preserves the original visible-title policy or the journaled frame suppression.");
                        }
                        check(trace.MaximizeCommands == 0 && trace.RestoreCommands == 0 &&
                            trace.Sizes.All(sample => sample.Size == expectedClient.Size),
                            "Repeated crop recovery never cycles the renderer or changes the game resolution.");
                        session.Dispose();
                        var restoredShape = WindowShape(game);
                        // Re-enabling DWM may install its normal whole-frame region.
                        // It is not the smaller layout crop and must paint identically.
                        bool restoredDefaultShape = restoredShape == originalShape ||
                            ((hideTitleBars || scenario == "fallback") && originalShape.Kind == 0 &&
                                restoredShape == (2, new Rectangle(Point.Empty, original.Size)));
                        check(GameViewPlacements.Bounds(game) == original &&
                            GameViewPlacements.ClientBounds(game, Environment.ProcessId) == originalClient &&
                            restoredDefaultShape && VisibleFrame(game) == originalVisibleFrame && ThemedFrame(game) == originalRendering &&
                            !IsZoomed(game) && GetWindowLongPtrW(game, -16) == originalStyle && GetWindowLongPtrW(game, -20) == originalExtendedStyle &&
                            CropFixtureFramePolicy(game) == originalPolicy,
                            $"Ending the recovered layout restores the original frame, client, region and frame-rendering policy: " +
                            $"scenario {scenario}, hidden {hideTitleBars}, frame {GameViewPlacements.Bounds(game)} expected {original}, " +
                            $"client {GameViewPlacements.ClientBounds(game, Environment.ProcessId)} expected {originalClient}, " +
                            $"shape {WindowShape(game)} expected {originalShape}, rendering {ThemedFrame(game)} expected {originalRendering}, " +
                            $"policy {CropFixtureFramePolicy(game)} expected {originalPolicy}, end reason {session.EndReason}.");
                    }
                    else
                    {
                        if (scenario == "moved")
                        {
                            if (SetWindowRgn(game, 0, true) == 0) throw new InvalidOperationException("Could not remove the fixture crop.");
                            if (!Native.SetWindowPos(game, 0, placed.Left + 5, placed.Top, 0, 0, 0x0215))
                                throw new InvalidOperationException("Could not move the fixture.");
                        }
                        else if (SetWindowRgn(game, CreateRectRgn(12, 12, 75, 75), true) == 0)
                            throw new InvalidOperationException("Could not create the fixture's foreign region.");
                        var changedFrame = GameViewPlacements.Bounds(game);
                        var changedShape = WindowShape(game);
                        PumpUntil(() => !session.IsActive, "An unrelated frame or region change must still end the layout.");
                        check(!session.IsActive && (scenario == "foreign region" || ThemedFrame(game) == originalRendering) &&
                            CropFixtureFramePolicy(game) == originalPolicy &&
                            (scenario == "moved" ? GameViewPlacements.Bounds(game) == changedFrame : WindowShape(game) == changedShape),
                            $"A {scenario} is rejected without overwriting the external change or leaving a frame-policy override. " +
                            $"Hidden={hideTitleBars}, active={session.IsActive}, themed={ThemedFrame(game)} expected={originalRendering}, " +
                            $"policy={CropFixtureFramePolicy(game)?.ToString() ?? "unreadable"} original={originalPolicy?.ToString() ?? "unreadable"}, " +
                            $"frame={GameViewPlacements.Bounds(game)} changed={changedFrame}, " +
                            $"shape={WindowShape(game)} changed={changedShape}; end reason={session.EndReason}.");
                        if (scenario == "foreign region")
                        {
                            // USEWINDOWSTYLE legitimately leaves DWM nonclient
                            // rendering off for a custom region. First verify
                            // the external shape survived cleanup unchanged,
                            // then remove only this owned fixture's region to
                            // prove a disabled-policy override was not retained.
                            if (SetWindowRgn(game, 0, true) == 0)
                                throw new InvalidOperationException("Could not remove the owned fixture's foreign region after verifying preservation.");
                            GameViewWindows.FlushComposition();
                            check(ThemedFrame(game) == originalRendering && CropFixtureFramePolicy(game) == originalPolicy,
                                "Removing the verified fixture-only foreign region exposes the original restored DWM policy. " +
                                $"Hidden={hideTitleBars}, themed={ThemedFrame(game)} expected={originalRendering}, " +
                                $"policy={CropFixtureFramePolicy(game)?.ToString() ?? "unreadable"} original={originalPolicy?.ToString() ?? "unreadable"}.");
                        }
                    }
                }
                finally
                {
                    try { session?.Dispose(); }
                    finally { trace.ReleaseHandle(); DestroyWindow(game); }
                }
            }
        }
        finally { UnregisterClassW(gameClass, module); }
    }
}
