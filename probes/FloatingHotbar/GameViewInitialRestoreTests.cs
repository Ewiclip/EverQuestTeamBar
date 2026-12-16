using System.Runtime.InteropServices;

namespace TeamBar;

internal static partial class GameViewRuntimeTests
{
    // Model a game whose restored renderer changes size only in its real
    // SC_RESTORE handler. WM_SIZE alone updates the native client, not this
    // renderer, so matching window geometry is insufficient for this test.
    private sealed class InitialRestoreRenderer : NativeWindow
    {
        internal sealed record RestoreSample(uint Show, Rectangle Normal, Size Rendered);
        internal List<int> Commands { get; } = [];
        internal List<RestoreSample> Restores { get; } = [];
        internal List<int> SizingMessages { get; } = [];
        internal Size Rendered;

        protected override void WndProc(ref Message message)
        {
            int command = message.Msg == SystemCommand ? (int)(message.WParam.ToInt64() & 0xFFF0) : 0;
            if (command is RestoreCommand or MaximizeCommand) Commands.Add(command);
            if (message.Msg is EnterSizeMove or ExitSizeMove) SizingMessages.Add(message.Msg);
            var staged = command == RestoreCommand ? RestoreFixtureState(Handle) : default;
            base.WndProc(ref message);
            if (command == RestoreCommand)
            {
                Rendered = GameViewPlacements.ClientBounds(Handle, Environment.ProcessId).Size;
                Restores.Add(new(staged.Show, staged.Normal.Bounds, Rendered));
            }
        }

        internal void ResetTrace()
        {
            Commands.Clear(); Restores.Clear(); SizingMessages.Clear();
        }
    }

    internal static void RunInitialRestore(string output)
    {
        var checks = new List<string>();
        var observations = new List<object>();
        void Check(bool ok, string message)
        { if (!ok) throw new InvalidOperationException(message); checks.Add(message); }
        var primary = Screen.PrimaryScreen ?? throw new InvalidOperationException("A display is required.");
        var screens = new[] { primary }.Concat(Screen.AllScreens.Where(s => !s.Primary && s.Bounds.Top < 0));
        const string gameClass = "_EverQuestwndclass";
        nint module = Native.GetModuleHandleW(null);
        RegisterFixtureClass(gameClass, module);
        try
        {
            foreach (var (screen, hideTitleBars) in screens.SelectMany(s => new[] { (s, false), (s, true) }))
            {
                var area = PreferredArea(screen);
                nint game = CreateWindowExW(0x80, gameClass, "Initial restore fixture", 0x14CF0000u,
                    area.Left + 20, area.Top + 20, 360, 240, 0, 0, module, 0);
                if (game == 0) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                // A hidden-desktop runner can inherit STARTF_USESHOWWINDOW;
                // explicitly show only this owned native fixture.
                Native.SetWindowPos(game, 0, 0, 0, 0, 0, 0x0057);
                var renderer = new InitialRestoreRenderer();
                renderer.AssignHandle(game);
                try
                {
                    using var other = new Source(Color.DarkBlue, new(area.Left + 10, area.Top + 10), framed: true);
                    other.Open("Restore foreground fixture");
                    var slot = screen.Bounds.Top < 0 ? screen.Bounds with { Width = screen.Bounds.Width / 2 }
                        : new Rectangle(area.Left + 40, area.Top + 40, 520, 324);
                    Rectangle[] slots = [slot, slot with { X = slot.Right }];
                    nint[] handles = [game, 0];
                    var layout = new GameViewLayout("Initial restore", GameViewKind.EqualSplit, screen.DeviceName, false, ["Fixture", "Vacant"])
                        { MatchMasterResolution = false, HideTitleBars = hideTitleBars, SwapOnClick = false };
                    using (var first = GameViewSession.StartForTest(layout, slots, handles, controlFilter: _ => false, taskbars: () => []))
                    {
                        first.PauseLayoutMonitorForTest();
                        var initialClient = GameViewPlacements.ClientBounds(game, Environment.ProcessId);
                        Check(first.IsActive && (hideTitleBars ? initialClient : VisibleFrame(game)) == slot,
                            $"Hidden title {hideTitleBars}: the initial normal layout occupies its intended slot.");
                        renderer.Rendered = initialClient.Size; // Start with the user's healthy picture.
                        // This is the user's sequence: manually maximize a working
                        // layout, let its monitor end it, then reapply the preset.
                        SendMessageW(game, SystemCommand, MaximizeCommand, 0);
                        GameViewWindows.FlushComposition();
                        var maximizedFrame = GameViewPlacements.Bounds(game);
                        first.CheckWindowsForTest();
                        Check(!first.IsActive && first.EndReason?.Contains("moved or resized", StringComparison.Ordinal) == true &&
                            IsZoomed(game) && GameViewPlacements.Bounds(game) == maximizedFrame,
                            $"Hidden title {hideTitleBars}: a manual maximize ends the old layout and preserves the user's maximized window. " +
                            $"Active={first.IsActive}, zoomed={IsZoomed(game)}, reason={first.EndReason}, before={maximizedFrame}, after={GameViewPlacements.Bounds(game)}.");
                    }
                    var maxFrame = GameViewPlacements.Bounds(game);
                    var maxVisible = hideTitleBars ? GameViewPlacements.ClientBounds(game, Environment.ProcessId) : VisibleFrame(game);
                    var stagedFrame = Rectangle.FromLTRB(slot.Left - (maxVisible.Left - maxFrame.Left),
                        slot.Top - (maxVisible.Top - maxFrame.Top), slot.Right + (maxFrame.Right - maxVisible.Right),
                        slot.Bottom + (maxFrame.Bottom - maxVisible.Bottom));
                    var savedMaximum = RestoreFixtureState(game);
                    renderer.Rendered = GameViewPlacements.ClientBounds(game, Environment.ProcessId).Size;
                    renderer.ResetTrace();
                    SetForegroundWindow(other.Handle);
                    nint foreground = Native.GetForegroundWindow();
                    Check(foreground == other.Handle || (!FixtureDesktopReceivesInput() && foreground == 0),
                        $"Hidden title {hideTitleBars}: the owned foreground fixture is selected, or an isolated non-input desktop has no foreground.");
                    using (var reapplied = GameViewSession.StartForTest(layout, slots, handles, controlFilter: _ => false, taskbars: () => []))
                    {
                        reapplied.PauseLayoutMonitorForTest();
                        var client = GameViewPlacements.ClientBounds(game, Environment.ProcessId);
                        Check(reapplied.IsActive && !IsZoomed(game) && (hideTitleBars ? client : VisibleFrame(game)) == slot,
                            $"Hidden title {hideTitleBars}: reapplying reaches the exact normal slot.");
                        Check(renderer.Rendered == client.Size && renderer.Restores.Count > 0,
                            $"Hidden title {hideTitleBars}: the renderer matches the final client {client.Size}; observed {renderer.Rendered}, restores {renderer.Restores.Count}.");
                        Check(renderer.Commands[0] == RestoreCommand && renderer.Restores[0].Show == 3 &&
                            renderer.Restores[0].Normal == stagedFrame,
                            $"Hidden title {hideTitleBars}: the new normal rectangle is staged while maximized before the first real SC_RESTORE.");
                        bool corrected = renderer.Restores[0].Rendered != client.Size;
                        Check(renderer.Commands.SequenceEqual(corrected
                                ? new[] { RestoreCommand, MaximizeCommand, RestoreCommand } : new[] { RestoreCommand }),
                            $"Hidden title {hideTitleBars}: an additional renderer cycle occurs only for a real final-size correction ({corrected}).");
                        Check(renderer.SizingMessages.SequenceEqual([EnterSizeMove, ExitSizeMove]) &&
                            Native.GetForegroundWindow() == foreground,
                            $"Hidden title {hideTitleBars}: sizing notifications stay balanced and the foreground is preserved.");
                        observations.Add(new { hideTitleBars, finalClient = client, renderer.Rendered, corrected, foregroundAvailable = foreground != 0,
                            commands = renderer.Commands.ToArray(), restores = renderer.Restores.ToArray() });
                        renderer.ResetTrace();
                        reapplied.ApplyForTest(layout, slots, handles);
                        reapplied.ApplyForTest(layout, slots, handles, background: true);
                        reapplied.CheckWindowsForTest();
                        Check(reapplied.IsActive && renderer.Commands.Count == 0 && renderer.SizingMessages.Count == 0 &&
                            renderer.Rendered == client.Size && GameViewPlacements.ClientBounds(game, Environment.ProcessId) == client,
                            $"Hidden title {hideTitleBars}: repeated foreground/background application leaves the correct renderer alone.");
                    }
                    Check(IsZoomed(game) && RestoreFixtureState(game).Normal.Bounds == savedMaximum.Normal.Bounds,
                        $"Hidden title {hideTitleBars}: ending the reapplied layout restores the original maximized state and normal rectangle.");
                    Check(other.Input.Count == 0, "No mouse or keyboard input is sent to the foreground fixture.");
                }
                finally { renderer.ReleaseHandle(); DestroyWindow(game); }
            }
        }
        finally { UnregisterClassW(gameClass, module); }
        CollectorFormat.WriteNew(output, new { passed = true, checks, observations, gameInputSent = false,
            scope = "Owned native fixtures only; no game windows are discovered or controlled." });
    }
}
