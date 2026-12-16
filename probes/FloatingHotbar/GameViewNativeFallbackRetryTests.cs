using System.Runtime.InteropServices;

namespace TeamBar;

internal static partial class GameViewRuntimeTests
{
    private sealed class NativeFallbackTrace(Rectangle master) : NativeWindow
    {
        internal Rectangle? RefusedMaximum;
        internal Rectangle? RefusedRestoredFrame;
        internal Rectangle? RejectCombinedFitTo;
        internal Rectangle? ResetAfterCrop;
        internal Action? OnRestoredRefusal, OnCropReset;
        internal bool RetainResetCrop;
        internal int RejectedPlacements, CropResets, InputMessages, PositionChanges, DesktopCommands;
        internal readonly Queue<string> PositionEvents = new();
        private bool changing;
        private int dispatchDepth;

        private void RecordPosition(string text)
        {
            PositionEvents.Enqueue(text);
            while (PositionEvents.Count > 128) PositionEvents.Dequeue();
        }

        protected override void WndProc(ref Message message)
        {
            int depth = ++dispatchDepth;
            try
            {
                bool isPosition = message.Msg == 0x0047;
                var incoming = isPosition ? Marshal.PtrToStructure<WindowPos>(message.LParam) : default;
                var beforeBase = isPosition ? GameViewPlacements.Bounds(Handle) : Rectangle.Empty;
                var beforeClient = isPosition ? GameViewPlacements.ClientBounds(Handle, Environment.ProcessId) : Rectangle.Empty;
                bool beforeMaximum = isPosition && IsZoomed(Handle);
                if (message.Msg is >= 0x0100 and <= 0x0109 or >= 0x0201 and <= 0x020E) InputMessages++;
                if (message.Msg == SystemCommand && (message.WParam.ToInt64() & 0xFFF0) is RestoreCommand or MaximizeCommand)
                    DesktopCommands++;
                base.WndProc(ref message);
                if (message.Msg != 0x0047) return;
                PositionChanges++;
                var afterPosition = Marshal.PtrToStructure<WindowPos>(message.LParam);
                RecordPosition($"depth={depth}; synthetic={changing}; incoming=({incoming.X},{incoming.Y},{incoming.Width},{incoming.Height}) " +
                    $"flags=0x{incoming.Flags:X}; afterFlags=0x{afterPosition.Flags:X}; before={beforeBase}; beforeClient={beforeClient}; beforeMax={beforeMaximum}; " +
                    $"after={GameViewPlacements.Bounds(Handle)}; client={GameViewPlacements.ClientBounds(Handle, Environment.ProcessId)}; max={IsZoomed(Handle)}");
                if (changing) return;
                var frame = GameViewPlacements.Bounds(Handle);
                if (!IsZoomed(Handle))
                {
                    if (RefusedRestoredFrame is { } restored && frame != restored)
                    {
                        RejectedPlacements++;
                        RecordPosition($"Reject restored change at depth {depth}; reset={restored}");
                        changing = true;
                        try { Native.SetWindowPos(Handle, 0, restored.X, restored.Y, restored.Width, restored.Height, 0x0614); }
                        finally { changing = false; }
                        OnRestoredRefusal?.Invoke();
                    }
                    return;
                }
                var position = Marshal.PtrToStructure<WindowPos>(message.LParam);
                // Model the native rejection being investigated: natural maximize
                // is accepted, but a simultaneous move and size is reset. A real
                // move-only followed by size-only operation remains supported.
                if (RejectCombinedFitTo is { } natural && frame != natural && (position.Flags & 3) == 0)
                {
                    RejectedPlacements++;
                    RecordPosition($"Reject combined change at depth {depth}; incomingFlags=0x{incoming.Flags:X}; afterFlags=0x{position.Flags:X}; reset={natural}");
                    changing = true;
                    try { Native.SetWindowPos(Handle, 0, natural.X, natural.Y, natural.Width, natural.Height, 0x0614); }
                    finally { changing = false; }
                    return;
                }
                if (RefusedMaximum is { } native && frame != native)
                {
                    RejectedPlacements++;
                    RecordPosition($"Reject maximum change at depth {depth}; reset={native}");
                    changing = true;
                    try { Native.SetWindowPos(Handle, 0, native.X, native.Y, native.Width, native.Height, 0x0614); }
                    finally { changing = false; }
                    return;
                }
                var crop = master;
                crop.Offset(-frame.X, -frame.Y);
                if (ResetAfterCrop is not { } reset || CropResets != 0 ||
                    GameViewPlacements.ClientBounds(Handle, Environment.ProcessId) != master || WindowShape(Handle) != (2, crop)) return;
                CropResets++;
                RecordPosition($"Reset full-client crop at depth {depth}; retain={RetainResetCrop}; reset={reset}");
                OnCropReset?.Invoke();
                changing = true;
                try
                {
                    if (!RetainResetCrop) SetWindowRgn(Handle, 0, true);
                    Native.SetWindowPos(Handle, 0, reset.X, reset.Y, reset.Width, reset.Height, 0x0614);
                }
                finally { changing = false; }
            }
            finally { dispatchDepth--; }
        }
    }

    internal static void RunNativeFallbackRetry(string output)
    {
        var primary = Screen.PrimaryScreen ?? throw new InvalidOperationException("A display is required.");
        var other = Screen.AllScreens.FirstOrDefault(s => s.DeviceName != primary.DeviceName) ?? primary;
        var secondary = other.WorkingArea;
        if (other == primary) secondary = secondary with { Width = secondary.Width / 2, Height = secondary.Height / 2 };
        Rectangle[] slots = [primary.Bounds,
            new(secondary.Left, secondary.Top, secondary.Width / 2, secondary.Height),
            new(secondary.Left + secondary.Width / 2, secondary.Top, secondary.Width / 2, secondary.Height)];
        var checks = new List<string>();
        var scenarios = new List<object>();
        void Check(bool ok, string message)
        { if (!ok) throw new InvalidOperationException(message); checks.Add(message); }
        static string State(nint game) => $"frame={GameViewPlacements.Bounds(game)}, " +
            $"client={GameViewPlacements.ClientBounds(game, Environment.ProcessId)}, " +
            $"region={WindowShape(game)}, max={IsZoomed(game)}, themed={ThemedFrame(game)}, " +
            $"style=0x{GetWindowLongPtrW(game, -16):X}, extendedStyle=0x{GetWindowLongPtrW(game, -20):X}";
        const string gameClass = "_EverQuestwndclass";
        nint module = Native.GetModuleHandleW(null);
        RegisterFixtureClass(gameClass, module);
        Exception? failure = null;
        try
        {
            TestNativeFallbackRollback(primary, other, slots, Check);
            foreach (uint extendedStyle in new uint[] { 0, 0x80 })
            foreach (string scenario in new[] { "temporary size refusal", "retained crop reset", "dropped crop reset", "persistent size refusal", "combined resize refusal" })
            {
                using var activity = new GameViewTrace(Path.GetFullPath(output) + $".traces/{extendedStyle:X}-{scenario.Replace(' ', '-')}",
                    "Owned native fallback regression");
                using var fixtureProcess = System.Diagnostics.Process.GetCurrentProcess();
                var games = new List<nint>();
                var traces = new List<NativeFallbackTrace>();
                var placements = new GameViewPlacements(false);
                var observations = new List<object>();
                int firstCheck = checks.Count;
                Exception? scenarioFailure = null;
                try
                {
                    for (int i = 0; i < 3; i++)
                    {
                        var origin = (i == 0 ? primary : other).WorkingArea.Location;
                        nint game = CreateWindowExW(extendedStyle, gameClass, $"Fallback fixture {i + 1}", 0x14CF0000,
                            origin.X + 60 + i * 24, origin.Y + 70 + i * 24, 480, 320, 0, 0, module, 0);
                        if (game == 0) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                        games.Add(game);
                        Native.SetWindowPos(game, 0, 0, 0, 0, 0, 0x0057);
                        var trace = new NativeFallbackTrace(slots[0]);
                        trace.AssignHandle(game);
                        traces.Add(trace);
                        activity.Register(game, Environment.ProcessId, fixtureProcess.StartTime.ToUniversalTime().Ticks, $"Fixture {i + 1}");
                    }
                    SendMessageW(games[0], SystemCommand, MaximizeCommand, 0);
                    GameViewWindows.FlushComposition();
                    var nativeFrame = GameViewPlacements.Bounds(games[0]);
                    var nativeClient = GameViewPlacements.ClientBounds(games[0], Environment.ProcessId);
                    SendMessageW(games[0], SystemCommand, RestoreCommand, 0);
                    GameViewWindows.FlushComposition();
                    var originals = games.Select(h => (Frame: GameViewPlacements.Bounds(h),
                        Client: GameViewPlacements.ClientBounds(h, Environment.ProcessId),
                        Style: GetWindowLongPtrW(h, -16), Extended: GetWindowLongPtrW(h, -20), Themed: ThemedFrame(h))).ToArray();
                    int[] order = [0, 1, 2];
                    Rectangle[] Place(string phase)
                    {
                        using var traceScope = activity.Enter(phase);
                        string[] before = games.Select(State).ToArray();
                        try
                        {
                            var result = placements.PrepareSources(order.Select(i => (games[i], Environment.ProcessId)).ToArray(),
                                order.Select(i => $"Fixture {i + 1}").ToArray(), slots, games[order[0]], slots,
                                hideTitleBars: true, preserveWholeMasterHud: true);
                            observations.Add(new { phase, order = order.ToArray(), before, after = games.Select(State).ToArray(),
                                notice = placements.NativeMaximumNotice, result,
                                rejectedPlacements = traces.Select(trace => trace.RejectedPlacements).ToArray(),
                                cropResets = traces.Select(trace => trace.CropResets).ToArray() });
                            for (int seat = 0; seat < 3; seat++)
                            {
                                nint game = games[order[seat]];
                                Check(placements.MatchesActiveSlot(game, slots[seat]) && IsZoomed(game) == (seat == 0) &&
                                    (GetWindowLongPtrW(game, -16).ToInt64() & ~0x01000000L) ==
                                        (originals[order[seat]].Style.ToInt64() & ~0x01000000L),
                                    $"{scenario}, ex=0x{extendedStyle:X}, {phase}: seat {seat} keeps its intended native mode, slot and caption styles.");
                                if (seat != 0)
                                    Check(result[seat] == slots[seat] && placements.CaptionCoverForTest(game) == 0,
                                        $"{scenario}, ex=0x{extendedStyle:X}, {phase}: secondary {seat} fills its exact client slot with no caption cover.");
                            }
                            return result;
                        }
                        catch (Exception error)
                        {
                            observations.Add(new { phase, order = order.ToArray(), before, after = games.Select(State).ToArray(), error = error.ToString() });
                            throw;
                        }
                        finally { activity.Flush(); }
                    }
                    var trace0 = traces[0];
                    bool persistent = scenario == "persistent size refusal";
                    bool combined = scenario == "combined resize refusal";
                    bool sizeRefusal = scenario is "temporary size refusal" or "persistent size refusal";
                    if (combined) trace0.RejectCombinedFitTo = nativeFrame;
                    else if (sizeRefusal) trace0.RefusedMaximum = nativeFrame;
                    else
                    {
                        trace0.ResetAfterCrop = nativeFrame;
                        trace0.RetainResetCrop = scenario == "retained crop reset";
                    }
                    var initial = Place("initial bounded refusal");
                    if (combined)
                        Check(initial[0] == slots[0] && placements.NativeMaximumNotice is null &&
                            trace0.RejectedPlacements > 0 && trace0.RejectedPlacements <= 5,
                            $"Combined resize refusal, ex=0x{extendedStyle:X}: a bounded alternate move-then-size sequence obtains the complete client in the initial native promotion.");
                    else
                        Check(initial[0] == nativeClient && placements.NativeMaximumNotice is not null &&
                            (sizeRefusal ? trace0.RejectedPlacements > 0 : trace0.CropResets == 1),
                            $"{scenario}, ex=0x{extendedStyle:X}: the initial synthetic refusal uses the measured native client without changing to a restored HUD.");
                    nint initialCover = placements.CaptionCoverForTest(games[0]);
                    if (sizeRefusal)
                        Check(initialCover == 0, $"{scenario}, ex=0x{extendedStyle:X}: the size refusal is a client-only crop, matching the reported live fallback.");
                    int rejections = trace0.RejectedPlacements, commands = trace0.DesktopCommands;
                    var positions = traces.Select(trace => trace.PositionChanges).ToArray();
                    Place("unchanged fallback reapply");
                    Check(trace0.RejectedPlacements == rejections && trace0.DesktopCommands == commands &&
                        placements.CaptionCoverForTest(games[0]) == initialCover &&
                        traces.Select(trace => trace.PositionChanges).SequenceEqual(positions),
                        $"{scenario}, ex=0x{extendedStyle:X}: an unchanged fallback reapply does not retry sizing, cycle native mode or replace its cover.");
                    if (!persistent) trace0.RefusedMaximum = null;
                    for (int cycle = 0; cycle < 3; cycle++)
                    {
                        int secondarySeat = cycle % 2 + 1;
                        (order[0], order[secondarySeat]) = (order[secondarySeat], order[0]);
                        var demoted = Place($"demotion {cycle + 1}");
                        Check(demoted[0] == slots[0] && placements.CaptionCoverForTest(games[0]) == 0 &&
                            placements.NativeMaximumNotice is null,
                            $"{scenario}, ex=0x{extendedStyle:X}: another occupant fills the complete primary while the old occupant fits its secondary.");
                        rejections = trace0.RejectedPlacements;
                        (order[0], order[secondarySeat]) = (order[secondarySeat], order[0]);
                        var promoted = Place($"promotion {cycle + 1}");
                        if (persistent)
                            Check(promoted[0] == nativeClient && trace0.RejectedPlacements > rejections &&
                                trace0.RejectedPlacements - rejections <= 5 && placements.NativeMaximumNotice is not null,
                                $"Persistent refusal, ex=0x{extendedStyle:X}: each new promotion gets a bounded fit attempt and retains the verified native client when refused.");
                        else
                            Check(promoted[0] == slots[0] && GameViewPlacements.ClientBounds(games[0], Environment.ProcessId) == slots[0] &&
                                placements.CaptionCoverForTest(games[0]) == 0 && placements.NativeMaximumNotice is null &&
                                (!combined || trace0.RejectedPlacements > rejections && trace0.RejectedPlacements - rejections <= 5),
                                combined
                                    ? $"Combined resize refusal, ex=0x{extendedStyle:X}: another bounded alternate-order fit fills the complete primary without changing out of maximized mode."
                                    : $"{scenario}, ex=0x{extendedStyle:X}: a new promotion recovers the complete client over the caption and taskbar strips after the transient refusal ends.");
                        rejections = trace0.RejectedPlacements;
                        commands = trace0.DesktopCommands;
                        positions = traces.Select(trace => trace.PositionChanges).ToArray();
                        var stable = Place($"unchanged promotion {cycle + 1}");
                        Check(stable.SequenceEqual(promoted) && trace0.RejectedPlacements == rejections && trace0.DesktopCommands == commands &&
                            traces.Select(trace => trace.PositionChanges).SequenceEqual(positions),
                            $"{scenario}, ex=0x{extendedStyle:X}: unchanged reapply after promotion leaves native size and mode alone.");
                    }
                    trace0.RefusedMaximum = null;
                    trace0.RejectCombinedFitTo = null;
                    trace0.ResetAfterCrop = null;
                    placements.Restore();
                    Check(games.Select((h, i) => !IsZoomed(h) && GameViewPlacements.Bounds(h) == originals[i].Frame &&
                        GameViewPlacements.ClientBounds(h, Environment.ProcessId) == originals[i].Client &&
                        GetWindowLongPtrW(h, -16) == originals[i].Style && GetWindowLongPtrW(h, -20) == originals[i].Extended &&
                        ThemedFrame(h) == originals[i].Themed).All(v => v) && RestoreEntries(placements).Length == 0,
                        $"{scenario}, ex=0x{extendedStyle:X}: ending restores all three original windows, styles, rendering policies and native sizes.");
                    Check(traces.All(trace => trace.InputMessages == 0), "The repeated native slot changes send no mouse or keyboard input.");
                }
                catch (Exception error) { scenarioFailure = error; throw; }
                finally
                {
                    foreach (var trace in traces) { trace.RefusedMaximum = null; trace.RejectCombinedFitTo = null; trace.ResetAfterCrop = null; }
                    try { placements.Restore(); }
                    finally
                    {
                        scenarios.Add(new { scenario, extendedStyle, passed = scenarioFailure is null,
                            error = scenarioFailure?.ToString(), observations, checks = checks.Skip(firstCheck).ToArray(),
                            nativeMessages = traces.Select(trace => trace.PositionEvents.ToArray()).ToArray() });
                        foreach (var trace in traces) trace.ReleaseHandle();
                        foreach (nint game in games) DestroyWindow(game);
                    }
                }
            }
        }
        catch (Exception error) { failure = error; }
        finally { UnregisterClassW(gameClass, module); }
        CollectorFormat.WriteNew(output, new { passed = failure is null, checks, scenarios, error = failure?.ToString(),
            gameInputSent = false, processMemoryRead = false, pixelsSampled = false,
            scope = "Three owned native EQ-class windows; ordinary and tool-window styles, full-monitor hidden-title primary, native secondary slots, temporary and persistent refusal." });
        if (failure is not null) throw new InvalidOperationException("Native fallback retry failed; see the receipt.", failure);
    }
}
