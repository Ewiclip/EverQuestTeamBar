using System.Runtime.InteropServices;

namespace TeamBar;

internal static partial class GameViewRuntimeTests
{
    [DllImport("dwmapi.dll", EntryPoint = "DwmSetWindowAttribute")]
    private static extern int SetCroppedCaptionAttribute(nint window, int attribute, ref int value, int size);

    private static void SetCroppedCaptionPolicy(nint window, int value)
    {
        Marshal.ThrowExceptionForHR(SetCroppedCaptionAttribute(window, 2, ref value, sizeof(int)));
        GameViewWindows.FlushComposition();
    }

    internal static void RunCroppedCaption(string output)
    {
        var checks = new List<string>();
        var unsupportedCases = new List<string>();
        void Check(bool ok, string message)
        { if (!ok) throw new InvalidOperationException(message); checks.Add(message); }
        var screen = Screen.AllScreens.OrderByDescending(s => s.Bounds.Bottom).First();
        var slot = screen.Bounds;
        const string gameClass = "_EverQuestwndclass";
        nint module = Native.GetModuleHandleW(null);
        RegisterFixtureClass(gameClass, module);
        nint game = 0;
        try
        {
            game = CreateWindowExW(0x80, gameClass, "Cropped caption fixture", 0x14CF0000,
                slot.Left + 80, slot.Top + 80, 480, 320, 0, 0, module, 0);
            if (game == 0) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            Native.SetWindowPos(game, 0, 0, 0, 0, 0, 0x0057);
            SetCroppedCaptionPolicy(game, 0);
            Check(ThemedFrame(game), "The native fixture starts with DWM nonclient rendering enabled.");
            var original = GameViewPlacements.Bounds(game);
            var originalClient = GameViewPlacements.ClientBounds(game, Environment.ProcessId);
            var style = GetWindowLongPtrW(game, -16);
            var extendedStyle = GetWindowLongPtrW(game, -20);
            var placements = new GameViewPlacements(false);
            int? SavedPolicy()
            {
                var clip = RestoreEntries(placements).Single().GetType().GetProperty("SlotClip")!
                    .GetValue(RestoreEntries(placements).Single());
                return clip is null ? null : (int?)clip.GetType().GetProperty("PreviousFramePolicy")!.GetValue(clip);
            }
            Rectangle Place(bool hidden) => placements.PrepareSources([(game, Environment.ProcessId)], ["Fixture"], [slot],
                hideTitleBars: hidden).Single();
            var trace = new NativeGameSizeTrace();
            trace.AssignHandle(game);
            try
            {
                Place(false);
                Check(ThemedFrame(game), "A title-visible layout keeps DWM's native frame rendering.");
                var client = Place(true);
                var frame = GameViewPlacements.Bounds(game);
                var crop = WindowShape(game);
                var policy = SavedPolicy();
                Check(client == slot && !IsZoomed(game) && frame.Top < slot.Top && !ThemedFrame(game) && policy.HasValue,
                    "A restored full-screen client suppresses its DWM caption parked above the slot, even though its region fits.");
                Check(GetWindowLongPtrW(game, -16) == style && GetWindowLongPtrW(game, -20) == extendedStyle &&
                    crop == (2, new Rectangle(client.Left - frame.Left, client.Top - frame.Top, client.Width, client.Height)),
                    "Hiding the native caption preserves window styles, exact client dimensions, and the client-only crop.");
                int restores = trace.RestoreCommands, maximizes = trace.MaximizeCommands;
                trace.Sizes.Clear();
                Place(true);
                placements.VerifySlotClip(game, Environment.ProcessId, "Fixture");
                Check(!ThemedFrame(game) && SavedPolicy() == policy && trace.Sizes.Count == 0 &&
                    trace.RestoreCommands == restores && trace.MaximizeCommands == maximizes &&
                    GameViewPlacements.Bounds(game) == frame && GameViewPlacements.ClientBounds(game, Environment.ProcessId) == client,
                    "An unchanged hidden layout retains one original policy without resizing or cycling the renderer.");

                // USEWINDOWSTYLE can leave nonclient rendering disabled while a
                // custom region is present. Explicitly enable it to reproduce
                // the game's observed caption reset without changing the crop.
                SetCroppedCaptionPolicy(game, 2);
                string ResetState() => $"themed={ThemedFrame(game)}, explicitPolicy={CropFixtureFramePolicy(game)?.ToString() ?? "unreadable"}, " +
                    $"region={WindowShape(game)}, frame={GameViewPlacements.Bounds(game)}, " +
                    $"client={GameViewPlacements.ClientBounds(game, Environment.ProcessId)}, maximized={IsZoomed(game)}, " +
                    $"style=0x{GetWindowLongPtrW(game, -16):X}, extendedStyle=0x{GetWindowLongPtrW(game, -20):X}";
                string afterPolicyReset = ResetState();
                var region = CreateRectRgn(crop.Box.Left, crop.Box.Top, crop.Box.Right, crop.Box.Bottom);
                if (SetWindowRgn(game, region, false) == 0) { DeleteObject(region); throw new InvalidOperationException("Could not retain the fixture crop."); }
                GameViewWindows.FlushComposition();
                Check(WindowShape(game) == crop && GameViewPlacements.Bounds(game) == frame &&
                    GameViewPlacements.ClientBounds(game, Environment.ProcessId) == client,
                    "The forced policy-reset experiment preserves the exact native client-only region and geometry. " +
                    $"Expected region={crop}, frame={frame}, client={client}. " +
                    $"After policy reset: {afterPolicyReset}. After reapplying region: {ResetState()}.");
                if (ThemedFrame(game))
                {
                    placements.VerifySlotClip(game, Environment.ProcessId, "Fixture");
                    Check(!ThemedFrame(game) && SavedPolicy() == policy && WindowShape(game) == crop &&
                        GameViewPlacements.Bounds(game) == frame && GameViewPlacements.ClientBounds(game, Environment.ProcessId) == client &&
                        trace.RestoreCommands == restores && trace.MaximizeCommands == maximizes,
                        "A same-region caption reset is suppressed again without overwriting the original policy or changing game geometry.");
                }
                else
                {
                    unsupportedCases.Add("Normal-window physical same-region NCR reset: this Windows fixture does not retain enabled " +
                        "nonclient rendering after explicit policy 2 with a client-only region. No reset repair was verified. " +
                        $"After policy reset: {afterPolicyReset}; after reapplying region: {ResetState()}.");
                    // Restore the owned fixture's pre-experiment policy. A
                    // failed reproduction must not be reported as a repair.
                    SetCroppedCaptionPolicy(game, 1);
                    placements.VerifySlotClip(game, Environment.ProcessId, "Fixture");
                    Check(!ThemedFrame(game) && SavedPolicy() == policy && WindowShape(game) == crop &&
                        GameViewPlacements.Bounds(game) == frame && GameViewPlacements.ClientBounds(game, Environment.ProcessId) == client &&
                        trace.RestoreCommands == restores && trace.MaximizeCommands == maximizes,
                        "Cleanup of the unsupported reset experiment retains the hidden layout and original policy ownership.");
                }
                Place(false);
                Check(ThemedFrame(game) && SavedPolicy() is null, "Showing title bars restores the original DWM policy and releases policy ownership.");
                Place(true);
                Check(!ThemedFrame(game), "Hiding title bars again records a new reversible suppression.");
            }
            finally { placements.Restore(); trace.ReleaseHandle(); }
            Check(ThemedFrame(game) && GameViewPlacements.Bounds(game) == original &&
                GameViewPlacements.ClientBounds(game, Environment.ProcessId) == originalClient &&
                GetWindowLongPtrW(game, -16) == style && GetWindowLongPtrW(game, -20) == extendedStyle && RestoreEntries(placements).Length == 0,
                "Ending the layout restores the original DWM rendering, native frame, client, styles, and recovery ownership.");

            SetCroppedCaptionPolicy(game, 1);
            var predisabled = new GameViewPlacements(false);
            try
            {
                predisabled.PrepareSources([(game, Environment.ProcessId)], ["Fixture"], [slot], hideTitleBars: true);
                Check(!ThemedFrame(game), "A window whose DWM frame was already disabled remains disabled.");
            }
            finally { predisabled.Restore(); }
            Check(!ThemedFrame(game), "Ending the layout does not enable a frame policy that was disabled beforehand.");
            SetCroppedCaptionPolicy(game, 0);
        }
        finally
        {
            if (game != 0) DestroyWindow(game);
            UnregisterClassW(gameClass, module);
        }
        using (var borderless = new Source(Color.DarkBlue, slot.Location))
        {
            borderless.Open("Borderless caption fixture");
            bool originalPolicy = ThemedFrame(borderless.Handle);
            var placements = new GameViewPlacements(false);
            try
            {
                placements.PrepareSources([(borderless.Handle, Environment.ProcessId)], ["Borderless"],
                    [new Rectangle(slot.Left + 40, slot.Top + 40, 400, 240)], hideTitleBars: true);
                Check(ThemedFrame(borderless.Handle) == originalPolicy, "A native borderless window keeps its existing DWM policy.");
            }
            finally { placements.Restore(); }
        }
        TestMaximizedCroppedCaption(Check, unsupportedCases);
        TestLegacyDefaultRegion(Check);
        CollectorFormat.WriteNew(output, new { passed = true, checks, unsupportedCases, gameInputSent = false,
            scope = "Owned native fixtures only; verifies DWM state and geometry, not composited pixels on the user's desktop." });
    }
}
