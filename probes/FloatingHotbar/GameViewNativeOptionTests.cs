using System.Runtime.InteropServices;

namespace TeamBar;

internal static partial class GameViewRuntimeTests
{
    private sealed class NativeOptionInputTrace : NativeWindow
    {
        internal int InputMessages;
        protected override void WndProc(ref Message message)
        {
            if (message.Msg is >= 0x0100 and <= 0x0109 or >= 0x0201 and <= 0x020E)
                InputMessages++;
            base.WndProc(ref message);
        }
    }

    // Uses native captioned EQ-class fixtures rather than the borderless forms
    // in the interactive switch matrix. No cursor, key, focus or pixel test is
    // needed: this exercises native maximum/crop transitions on real monitors.
    internal static void RunNativeOptions(string output)
    {
        var primary = Screen.PrimaryScreen ?? throw new InvalidOperationException("A display is required.");
        var other = Screen.AllScreens.FirstOrDefault(s => s.DeviceName != primary.DeviceName);
        string secondaryMonitor = other?.DeviceName ?? "Native option fixture secondary area";
        // Single-monitor CI still exercises native maximum/restored transitions.
        // Its secondary slots overlap the primary; it cannot prove a real
        // cross-monitor seam and the receipt explicitly records that limitation.
        var secondaryArea = other?.Bounds ?? new Rectangle(primary.WorkingArea.Left + 30,
            primary.WorkingArea.Top + 30, Math.Min(800, primary.WorkingArea.Width - 60),
            Math.Min(600, primary.WorkingArea.Height - 60));
        var recipe = new GameViewLayout("Native independent options", GameViewKind.EqualSplit,
            primary.DeviceName, true, ["Primary fixture", "Second fixture", "Third fixture"])
        {
            MasterSlot = 0,
            Screens = [new(primary.DeviceName, GameViewKind.EqualSplit, 1), new(secondaryMonitor, GameViewKind.EqualSplit, 2)]
        };
        Rectangle[] Resolve(GameViewLayout layout)
        {
            var primaryArea = layout.AvoidTaskbar ? primary.WorkingArea : primary.Bounds;
            if (other is null)
                return [primaryArea, .. GameViewGeometry.Slots(GameViewKind.EqualSplit, secondaryArea, 2)];
            return GameViewGeometry.Slots(layout, name => name == primary.DeviceName ? primaryArea :
                layout.AvoidTaskbar ? other.WorkingArea : other.Bounds);
        }
        static int Flags(GameViewLayout layout) => (layout.MatchMasterResolution ? 1 : 0) |
            (layout.HideTitleBars ? 2 : 0) | (layout.AvoidTaskbar ? 4 : 0) |
            (layout.SwapOnClick ? 8 : 0) | (layout.AlwaysOnTop ? 16 : 0);
        static string State(nint game) => $"frame={GameViewPlacements.Bounds(game)}, " +
            $"client={GameViewPlacements.ClientBounds(game, Environment.ProcessId)}, visible={VisibleFrame(game)}, " +
            $"shape={WindowShape(game)}, zoomed={IsZoomed(game)}, themed={ThemedFrame(game)}, " +
            $"policy={CropFixtureFramePolicy(game)?.ToString() ?? "unreadable"}, " +
            $"style=0x{GetWindowLongPtrW(game, -16):X}, extendedStyle=0x{GetWindowLongPtrW(game, -20):X}";

        string profile = Path.GetFullPath(output) + ".fixture-profile";
        var checks = new List<string>();
        var unsupportedCases = new List<string>();
        var combinations = new List<object>();
        var visited = new HashSet<int>();
        var games = new List<nint>();
        var inputs = new List<NativeOptionInputTrace>();
        GameViewSession? session = null;
        Exception? failure = null;
        bool restored = false;
        int captionSeamCases = 0;
        void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
            checks.Add(message);
        }
        const string gameClass = "_EverQuestwndclass";
        nint module = Native.GetModuleHandleW(null);
        RegisterFixtureClass(gameClass, module);
        try
        {
            for (int i = 0; i < 3; i++)
            {
                var origin = (i == 0 ? primary : other ?? primary).WorkingArea.Location;
                nint game = CreateWindowExW(0x80, gameClass, recipe.Characters[i], 0x14CF0000,
                    origin.X + 40 + i * 30, origin.Y + 50 + i * 25, 420, 280, 0, 0, module, 0);
                if (game == 0) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                games.Add(game);
                // Override only this owned fixture's inherited startup show flag.
                Native.SetWindowPos(game, 0, 0, 0, 0, 0, 0x0057);
                var input = new NativeOptionInputTrace();
                input.AssignHandle(game);
                inputs.Add(input);
            }
            var handles = games.ToArray();
            GameViewWindows.FlushComposition();
            var originals = handles.Select(State).ToArray();
            var originalStyles = handles.Select(h => GetWindowLongPtrW(h, -16).ToInt64()).ToArray();
            try
            {
                // All five options vary independently, one switch at a time.
                // Start at the reported working configuration, then immediately
                // turn matching off and titles on without ending the session.
                for (int step = 0; step < 32; step++)
                {
                    int flags = 11 ^ step ^ (step >> 1);
                    var layout = recipe with
                    {
                        MatchMasterResolution = (flags & 1) != 0, HideTitleBars = (flags & 2) != 0,
                        AvoidTaskbar = (flags & 4) != 0, SwapOnClick = (flags & 8) != 0,
                        AlwaysOnTop = (flags & 16) != 0
                    };
                    var slots = Resolve(layout);
                    string[] before = handles.Select(State).ToArray();
                    int? previousFlags = session?.LayoutForTest is { } previous ? Flags(previous) : null;
                    int firstCheck = checks.Count;
                    try
                    {
                        if (session is null)
                            session = GameViewSession.StartForTest(layout, slots, handles, Resolve, _ => false, () => []);
                        else session.ApplyForTest(layout, slots, handles, background: true);
                        session.PauseLayoutMonitorForTest();
                        GameViewWindows.FlushComposition();
                        Check(session.IsActive && session.LayoutForTest == layout && session.OccupiedCount == 3 &&
                            session.SourceHandles.SequenceEqual(handles),
                            $"Options {flags}: all five settings apply without rollback, losing occupants, or moving them to different seats.");
                        var clients = handles.Select(h => GameViewPlacements.ClientBounds(h, Environment.ProcessId)).ToArray();
                        for (int seat = 0; seat < handles.Length; seat++)
                        {
                            nint game = handles[seat];
                            var target = slots[layout.MatchMasterResolution ? 0 : seat];
                            var client = clients[seat];
                            bool expectedMaximum = !layout.MatchMasterResolution && seat == 0;
                            bool preview = seat != 0 && (layout.SwapOnClick || layout.MatchMasterResolution);
                            bool fits = layout.HideTitleBars ? client == target :
                                VisibleFrame(game) == target && target.Contains(client) && client.Top > target.Top;
                            Check(fits && IsZoomed(game) == expectedMaximum &&
                                (GetWindowLongPtrW(game, -16).ToInt64() & ~0x01000000L) == (originalStyles[seat] & ~0x01000000L),
                                $"Options {flags}, seat {seat}: native geometry, caption selection, window mode and caption styles match the independent options. " +
                                $"Expected target={target}, maximum={expectedMaximum}; {State(game)}.");
                            Check((session.SurfaceHandles[seat] != game) == preview &&
                                session.TryGetVisibleClientRect(game, out var visible) && slots[seat].Contains(visible) &&
                                visible.Width > 0 && visible.Height > 0,
                                $"Options {flags}, seat {seat}: the correct native/preview surface exposes a client rectangle inside its own slot.");
                            Check(GameViewStacking.IsTopmost(session.SurfaceHandles[seat]) == layout.AlwaysOnTop &&
                                GameViewStacking.IsTopmost(game) == (layout.AlwaysOnTop && !preview),
                                $"Options {flags}, seat {seat}: topmost affects the displayed surface without pinning a parked preview source.");
                            if (layout.HideTitleBars)
                                Check(!ThemedFrame(game), $"Options {flags}, seat {seat}: the cropped caption has no native DWM frame rendering.");
                        }
                        Check(!layout.MatchMasterResolution || clients.All(c => c.Size == clients[0].Size),
                            $"Options {flags}: matching uses one native client size; disabling it independently fits each seat.");
                        if (!layout.HideTitleBars && !layout.MatchMasterResolution &&
                            slots.Skip(1).Any(slot => !slot.IntersectsWith(slots[0]) && slot.IntersectsWith(GameViewPlacements.Bounds(handles[0]))))
                        {
                            var clip = slots[0];
                            clip.Offset(-GameViewPlacements.Bounds(handles[0]).X, -GameViewPlacements.Bounds(handles[0]).Y);
                            Check(WindowShape(handles[0]) == (2, clip),
                                $"Options {flags}: the title-visible native master has an exact seam crop beside the other monitor.");
                            captionSeamCases++;
                        }
                        GameViewLayouts.Save(profile, layout);
                        var saved = GameViewLayouts.Load(profile).Single();
                        Check(Flags(saved) == flags && saved.Characters.SequenceEqual(recipe.Characters) &&
                            saved.ScreenPlans.SequenceEqual(recipe.ScreenPlans) && saved.MasterSlot == recipe.MasterSlot,
                            $"Options {flags}: saving and reloading preserves every switch, character and screen assignment independently.");
                        visited.Add(flags);
                        combinations.Add(new { step, flags, previousFlags, layout, slots, passed = true,
                            before, after = handles.Select(State).ToArray(), checks = checks.Skip(firstCheck).ToArray() });
                    }
                    catch (Exception error)
                    {
                        combinations.Add(new { step, flags, previousFlags, layout, slots, passed = false,
                            before, after = handles.Select(State).ToArray(), active = session?.IsActive,
                            actualFlags = session?.LayoutForTest is { } active ? Flags(active) : (int?)null,
                            occupants = session?.SourceHandles.Select(h => h.ToInt64()).ToArray(), error = error.ToString(),
                            checks = checks.Skip(firstCheck).ToArray() });
                        throw;
                    }
                }
                Check(visited.SetEquals(Enumerable.Range(0, 32)), "All 32 combinations succeed in one continuous native session.");
                if (captionSeamCases > 0)
                    Check(true, "The real monitor arrangement exercises a title-visible native-master seam crop.");
                else unsupportedCases.Add("The connected monitor arrangement has no adjacent native-master frame seam; cross-monitor seam clipping was not exercised.");
            }
            catch (Exception error) { failure = error; }
            finally
            {
                try
                {
                    session?.Dispose();
                    GameViewWindows.FlushComposition();
                    Check(handles.Select(State).SequenceEqual(originals),
                        "Ending the session restores the original native frames, clients, modes, styles, regions and DWM policies.");
                    Check(inputs.All(trace => trace.InputMessages == 0), "No mouse or keyboard input was sent to any fixture.");
                    restored = true;
                }
                catch (Exception error) { failure = failure is null ? error : new AggregateException(failure, error); }
            }
        }
        catch (Exception error) { failure = failure is null ? error : new AggregateException(failure, error); }
        finally
        {
            foreach (var input in inputs) input.ReleaseHandle();
            foreach (nint game in games) DestroyWindow(game);
            UnregisterClassW(gameClass, module);
        }
        CollectorFormat.WriteNew(output, new { passed = failure is null, checks, combinations,
            completedCombinations = visited.Count, crossMonitorCoverage = other is not null, captionSeamCases,
            unsupportedCases, restored, error = failure?.ToString(),
            gameInputSent = inputs.Any(trace => trace.InputMessages != 0), processMemoryRead = false, pixelsSampled = false,
            scope = "Owned native EQ-class fixtures on an isolated desktop; native state, preview metadata and settings persistence only." });
        if (failure is not null) throw new InvalidOperationException("Native option combinations failed; see the receipt.", failure);
    }
}
