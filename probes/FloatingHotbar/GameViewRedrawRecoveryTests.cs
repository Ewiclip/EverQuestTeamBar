using System.Diagnostics;

namespace TeamBar;

internal static partial class GameViewRuntimeTests
{
    private sealed record RedrawRecoveryTiming(string Phase, bool HiddenTitleBars, double ElapsedMilliseconds);
    private sealed record PictureProbeTiming(string Kind, int Samples, double ElapsedMilliseconds);

    // No desktop pixel capture or DWM dependency, so the native-window retry
    // policy can also run on an isolated noninteractive Windows desktop.
    internal static void RunNativeRedrawPolicy(string output)
    {
        var checks = new List<string>();
        void Check(bool passed, string message)
        { if (!passed) throw new InvalidOperationException(message); checks.Add(message); }
        var screen = Screen.PrimaryScreen ?? throw new InvalidOperationException("A display is required for the redraw fixture.");
        var area = PreferredArea(screen);
        using var source = new Source(Color.Teal, area.Location, framed: true, passive: true, showInactive: true);
        source.Open("Native redraw policy fixture");
        Rectangle[] slots = [new(area.Left, area.Top, 420, 300)];
        var layout = new GameViewLayout("Native redraw policy fixture", GameViewKind.MainStrip, screen.DeviceName, false,
            ["Fixture"]) { MatchMasterResolution = false, HideTitleBars = false };
        using var session = GameViewSession.StartForTest(layout, slots, [source.Handle],
            controlFilter: _ => false, taskbars: () => []);
        session.PauseLayoutMonitorForTest();
        var originalFrame = GameViewPlacements.Bounds(source.Handle);
        var originalClient = GameViewPlacements.ClientBounds(source.Handle, Environment.ProcessId);
        var foreground = Native.GetForegroundWindow();
        source.ResizeTrace = [];
        long clock = 1000;
        session.RedrawClockForTest = () => clock;
        foreach (var kind in new[] { GameViewPictureKind.Content, GameViewPictureKind.Dark,
            GameViewPictureKind.PartialDark, GameViewPictureKind.Unknown })
        {
            session.PictureProbeForTest = (_, _, _) => new(kind, kind == GameViewPictureKind.Unknown ? 0 : 16,
                "Injected observation, not proof of a frame failure.");
            int requests = session.RedrawRequestsForTest;
            long started = clock;
            session.RestartRedrawForTest();
            foreach (long elapsed in new long[] { 400, 1200, 2400, 4000 })
            { clock = started + elapsed; session.CheckWindowsForTest(); }
            int expectedRequests = kind == GameViewPictureKind.Content ? 2 : 4; // Initial request plus bounded delayed repairs.
            Check(session.IsActive && session.RedrawCompleteForTest &&
                session.RedrawRequestsForTest == requests + expectedRequests,
                $"Native {kind} observations receive only {expectedRequests} bounded asynchronous repaint requests.");
            clock += 60000;
            session.CheckWindowsForTest();
            Check(session.IsActive && session.RedrawRequestsForTest == requests + expectedRequests,
                $"Native {kind} observations cannot end the layout or start an indefinite repaint loop.");
        }
        Check(GameViewPlacements.Bounds(source.Handle) == originalFrame &&
            GameViewPlacements.ClientBounds(source.Handle, Environment.ProcessId) == originalClient && source.ResizeTrace.Count == 0,
            "Native picture retries send no sizing, maximize or restore messages and preserve geometry.");
        Check(source.Input.Count == 0 && Native.GetForegroundWindow() == foreground,
            "Native picture retries send no input or activation.");
        CollectorFormat.WriteNew(output, new { passed = true, checks, gameInputSent = false,
            processMemoryRead = false, desktopObserved = false,
            scope = "An owned native-window fixture with injected observations; no real game or desktop pixel capture." });
    }

    internal static void RunRedrawRecovery(string output)
    {
        var checks = new List<string>();
        var recoveryPassTimings = new List<RedrawRecoveryTiming>();
        var pictureProbeTimings = new List<PictureProbeTiming>();
        void Check(bool passed, string message)
        { if (!passed) throw new InvalidOperationException(message); checks.Add(message); }
        var screen = Screen.PrimaryScreen ?? throw new InvalidOperationException("A display is required for the redraw fixture.");
        var area = PreferredArea(screen);
        foreach (bool hiddenTitle in new[] { false, true })
        {
            using var master = new Source(Color.DarkBlue, area.Location, framed: true, passive: true, showInactive: true);
            using var source = new Source(Color.DarkCyan, area.Location, framed: true, passive: true, showInactive: true);
            master.Open(); source.Open();
            Rectangle[] slots = [new(area.Left, area.Top, 420, 300), new(area.Left + 420, area.Top, 240, 160)];
            var layout = new GameViewLayout("Redraw recovery fixture", GameViewKind.MainStrip, screen.DeviceName, true,
                ["Master", "Preview"]) { MatchMasterResolution = true, HideTitleBars = hiddenTitle, AlwaysOnTop = true };
            using var session = GameViewSession.StartForTest(layout, slots, [master.Handle, source.Handle],
                controlFilter: _ => false, taskbars: () => []);
            session.PauseLayoutMonitorForTest();
            void CheckWindows(string phase)
            {
                long started = Stopwatch.GetTimestamp();
                session.CheckWindowsForTest();
                recoveryPassTimings.Add(new(phase, hiddenTitle, Math.Round(Stopwatch.GetElapsedTime(started).TotalMilliseconds, 3)));
            }
            var tile = Control.FromHandle(session.SurfaceHandles[1]) as GameViewTile
                ?? throw new InvalidOperationException("The redraw fixture requires an owned preview.");
            // Real games can already be topmost. Raise only the owned fixture
            // surfaces without activation; the layout's own AlwaysOnTop setting
            // keeps these surfaces in the same band during health checks.
            foreach (nint surface in session.SurfaceHandles)
            {
                if (!GameViewWindows.SameOwner(surface, Environment.ProcessId))
                    throw new InvalidOperationException("Only this test's windows may be raised.");
                GameViewStacking.SetBand(surface, true);
            }
            var point = Center(slots[1]);
            PumpUntil(() => ColorVisible(tile.Handle, source.BackColor, point), "The initial owned preview must display its source.");
            var originalFrame = GameViewPlacements.Bounds(source.Handle);
            var originalClient = GameViewPlacements.ClientBounds(source.Handle, Environment.ProcessId);
            var masterFrame = GameViewPlacements.Bounds(master.Handle);
            nint foreground = Native.GetForegroundWindow();
            master.ResizeTrace = []; source.ResizeTrace = [];
            long clock = 1000;
            session.RedrawClockForTest = () => clock;
            session.RestartRedrawForTest();
            int originalReconnects = tile.ReconnectsForTest;
            nint originalThumbnail = tile.ThumbnailForTest;

            // A hidden DWM relationship has valid HWND ownership and bitmap size.
            // This reproduces the old health-check blind spot without changing
            // the game fixture's native geometry or its painted content.
            tile.SuppressPictureForTest();
            tile.Invalidate();
            PumpUntil(() => ColorVisible(tile.Handle, Color.Black, point), "Suppressed preview must expose its black background.");
            Check(tile.MatchesSourceGeometry() && !tile.WaitingForPicture && GameViewWindows.SourceLinkAlive(originalThumbnail),
                $"A visibly blank preview can still have valid geometry and a live DWM registration (hidden title {hiddenTitle}).");
            clock = 1399;
            CheckWindows("Before first recovery deadline");
            Check(tile.ThumbnailForTest == originalThumbnail && tile.ReconnectsForTest == originalReconnects,
                "The delayed recovery does not synchronously replace a just-opened thumbnail.");
            clock = 1400;
            CheckWindows("Blank preview mandatory repair with real pixel probe");
            PumpUntil(() => ColorVisible(tile.Handle, source.BackColor, point), "Post-show reconnection must recover the real preview pixels.");
            Check(session.IsActive && tile.ReconnectsForTest == originalReconnects + 1 &&
                tile.ThumbnailForTest != originalThumbnail && GameViewWindows.SourceLinkAlive(tile.ThumbnailForTest),
                "A blank preview with unchanged dimensions recovers through a fresh thumbnail registration.");
            Check(!GameViewWindows.SourceLinkAlive(originalThumbnail), "Successful replacement releases the retired DWM registration.");

            nint retained = tile.ThumbnailForTest;
            tile.ReconnectUpdateForTest = () => throw new InvalidOperationException("Synthetic thumbnail update failure");
            bool failed = false;
            try { tile.ReconnectPicture(); }
            catch (InvalidOperationException error) when (error.Message == "Synthetic thumbnail update failure") { failed = true; }
            finally { tile.ReconnectUpdateForTest = null; }
            Check(failed && tile.ThumbnailForTest == retained && GameViewWindows.SourceLinkAlive(retained) && tile.MatchesSourceGeometry(),
                "Failed replacement preserves the previous live registration and its verified geometry.");
            PumpUntil(() => ColorVisible(tile.Handle, source.BackColor, point), "Failed replacement must preserve the visible source picture.");

            session.PictureProbeForTest = (_, _, _) => new(GameViewPictureKind.Content, 16, "Fixture content; freshness unknown.");
            int healthyRequests = session.RedrawRequestsForTest;
            foreach (long at in new long[] { 2200, 3400, 5000 }) { clock = at; CheckWindows("Healthy injected content observation"); }
            Check(session.RedrawCompleteForTest && tile.ReconnectsForTest == originalReconnects + 1 &&
                session.RedrawRequestsForTest == healthyRequests,
                "A visible content observation avoids repeated redraws after the mandatory post-show reconnection.");

            foreach (var kind in new[] { GameViewPictureKind.Dark, GameViewPictureKind.PartialDark, GameViewPictureKind.Unknown })
            {
                clock += 1000;
                long started = clock;
                int reconnects = tile.ReconnectsForTest;
                session.PictureProbeForTest = (_, _, _) => new(kind, kind == GameViewPictureKind.Unknown ? 0 : 16,
                    kind == GameViewPictureKind.Unknown ? "Fixture is obscured." : "Legitimate dark or partially dark fixture scene.");
                session.RestartRedrawForTest();
                foreach (long elapsed in new long[] { 400, 1200, 2400, 4000 })
                { clock = started + elapsed; CheckWindows($"Injected {kind} recovery at {elapsed} ms"); }
                Check(session.IsActive && session.RedrawCompleteForTest && tile.ReconnectsForTest == reconnects + 3,
                    $"{kind} observations receive bounded retries without declaring the game or layout failed.");
                int requests = session.RedrawRequestsForTest;
                clock += 60000;
                CheckWindows($"Completed {kind} recovery");
                Check(session.RedrawRequestsForTest == requests && tile.ReconnectsForTest == reconnects + 3,
                    $"{kind} observations cannot cause an indefinite redraw loop.");
            }
            session.PictureProbeForTest = (_, _, _) => new(GameViewPictureKind.Content, 16, "Healthy but not proof of thumbnail freshness.");
            int lateReconnects = tile.ReconnectsForTest;
            session.RestartRedrawForTest();
            clock += 10000;
            CheckWindows("Overdue first recovery pass");
            Check(session.RedrawCompleteForTest && tile.ReconnectsForTest == lateReconnects + 1,
                "A delayed first monitor tick still performs one mandatory reconnection before ending recovery.");
            int lateRequests = session.RedrawRequestsForTest;
            clock += 10000;
            CheckWindows("Completed overdue recovery");
            Check(tile.ReconnectsForTest == lateReconnects + 1 && session.RedrawRequestsForTest == lateRequests,
                "An overdue recovery performs one repair without a catch-up burst or a later retry loop.");
            Check(GameViewPlacements.Bounds(source.Handle) == originalFrame &&
                GameViewPlacements.ClientBounds(source.Handle, Environment.ProcessId) == originalClient &&
                GameViewPlacements.Bounds(master.Handle) == masterFrame && master.ResizeTrace.Count == 0 && source.ResizeTrace.Count == 0,
                "Picture recovery preserves both native windows and sends no sizing, maximize or restore messages.");
            Check(Native.GetForegroundWindow() == foreground && master.Input.Count == 0 && source.Input.Count == 0,
                "Recovery does not change foreground ownership or send game input.");
            int retiredRequests = session.RedrawRequestsForTest;
            session.Dispose();
            clock += 60000;
            CheckWindows("Disposed layout");
            Check(!session.IsActive && session.RedrawRequestsForTest == retiredRequests,
                "A disposed layout cannot issue later repaint requests.");
        }
        TestClientRepaintRequest(area, Check);
        TestVisiblePictureObservations(area, Check, pictureProbeTimings);
        CollectorFormat.WriteNew(output, new { passed = true, checks, gameInputSent = false, processMemoryRead = false,
            timings = new
            {
                unit = "milliseconds",
                note = "Observed wall-clock durations only; no timing pass/fail threshold. Recovery passes include normal window checks and any repair; injected observations are labeled.",
                recoveryPasses = recoveryPassTimings,
                realPixelProbes = pictureProbeTimings,
                maximumRecoveryPass = recoveryPassTimings.Select(t => t.ElapsedMilliseconds).DefaultIfEmpty().Max(),
                maximumRealPixelProbe = pictureProbeTimings.Select(t => t.ElapsedMilliseconds).DefaultIfEmpty().Max()
            },
            scope = "Owned Windows forms and DWM previews only; no real game clients or synthetic desktop input." });
    }

    private static void TestClientRepaintRequest(Rectangle area, Action<bool, string> check)
    {
        using var source = new Source(Color.Teal, area.Location, passive: true, showInactive: true) { TopMost = true };
        using var child = new Panel { Bounds = new(80, 45, 100, 60), BackColor = Color.Gold };
        int clientPaints = 0, childPaints = 0;
        source.Paint += (_, _) => clientPaints++;
        child.Paint += (_, _) => childPaints++;
        source.Controls.Add(child);
        source.Open("Client repaint fixture");
        GameViewStacking.SetBand(source.Handle, true);
        PumpUntil(() => clientPaints > 0 && childPaints > 0, "The owned parent and child must finish their initial paints.");
        Application.DoEvents();
        int paintedClient = clientPaints, paintedChild = childPaints;
        var frame = GameViewPlacements.Bounds(source.Handle);
        var client = GameViewPlacements.ClientBounds(source.Handle, Environment.ProcessId);
        var foreground = Native.GetForegroundWindow();
        source.ResizeTrace = [];
        check(GameViewWindows.RequestClientRedraw(source.Handle, Environment.ProcessId),
            "The native repaint request is accepted for an owned visible client.");
        check(clientPaints == paintedClient && childPaints == paintedChild,
            "The repaint request queues work instead of synchronously entering the client's paint handler.");
        PumpUntil(() => clientPaints > paintedClient && childPaints > paintedChild,
            "The production native request must repaint both client and child windows.");
        check(clientPaints > paintedClient && childPaints > paintedChild,
            "The production native request repaints both the client and its child controls.");
        check(GameViewPlacements.Bounds(source.Handle) == frame &&
            GameViewPlacements.ClientBounds(source.Handle, Environment.ProcessId) == client &&
            source.ResizeTrace.Count == 0 && source.Input.Count == 0 && Native.GetForegroundWindow() == foreground,
            "Native client redraw leaves geometry, foreground ownership and input untouched.");
    }

    private static void TestVisiblePictureObservations(Rectangle area, Action<bool, string> check, List<PictureProbeTiming> timings)
    {
        using var source = new Source(Color.Black, area.Location, passive: true, showInactive: true) { TopMost = true };
        source.Open("Picture observation fixture");
        GameViewStacking.SetBand(source.Handle, true);
        var client = source.RectangleToScreen(source.ClientRectangle);
        GameViewPictureObservation Read()
        {
            long started = Stopwatch.GetTimestamp();
            var observation = GameViewPictureProbe.Read(source.Handle, Environment.ProcessId, client);
            timings.Add(new(observation.Kind.ToString(), observation.Samples,
                Math.Round(Stopwatch.GetElapsedTime(started).TotalMilliseconds, 3)));
            var firstSample = new Point(client.Left + client.Width / 5, client.Top + client.Height / 5);
            lastSample = $"Probe {observation.Kind}, {observation.Samples} samples: {observation.Reason} " +
                $"Expected {WindowDescription(source.Handle)}, client {client}, first sample {firstSample} " +
                $"owner {WindowDescription(OwnerAt(firstSample))}, center owner {WindowDescription(OwnerAt(Center(client)))}; " +
                $"visible {source.Visible}, enabled {source.Enabled}, topmost {GameViewStacking.IsTopmost(source.Handle)}, background {source.BackColor}.";
            return observation;
        }
        PumpUntil(() => Read().Kind == GameViewPictureKind.Dark, "A fully visible black fixture must produce dark samples.");
        var dark = Read();
        check(dark.Kind == GameViewPictureKind.Dark && dark.Samples == 16,
            "The real pixel probe reports sampled darkness without guessing that a game has failed.");
        source.BackColor = Color.Teal;
        source.Invalidate();
        PumpUntil(() => Read().Kind == GameViewPictureKind.Content, "A painted fixture must produce content samples.");
        check(Read().Samples == 16, "The real probe bounds each visible observation to sixteen pixels.");
        var originalFrame = GameViewPlacements.Bounds(source.Handle);
        var foreground = Native.GetForegroundWindow();
        source.ResizeTrace = [];
        foreach (string half in new[] { "left", "right", "top", "bottom" })
        {
            PaintEventHandler paintHalf = (_, paint) =>
            {
                int width = source.ClientSize.Width, height = source.ClientSize.Height;
                Rectangle black = half switch
                {
                    "left" => new(0, 0, width / 2, height),
                    "right" => new(width / 2, 0, width - width / 2, height),
                    "top" => new(0, 0, width, height / 2),
                    _ => new(0, height / 2, width, height - height / 2)
                };
                paint.Graphics.FillRectangle(Brushes.Black, black);
            };
            source.Paint += paintHalf;
            try
            {
                source.Invalidate();
                PumpUntil(() => Read().Kind == GameViewPictureKind.PartialDark,
                    $"A fixture painted black on its {half} half must produce PartialDark samples.");
                var partial = Read();
                check(partial.Kind == GameViewPictureKind.PartialDark && partial.Samples == 16,
                    $"The real probe diagnoses a black {half} half using the same sixteen samples.");
            }
            finally { source.Paint -= paintHalf; }
            source.Invalidate();
            PumpUntil(() => Read().Kind == GameViewPictureKind.Content,
                $"Removing the black {half} half must restore content before another orientation is tested.");
        }
        check(GameViewPlacements.Bounds(source.Handle) == originalFrame &&
            source.RectangleToScreen(source.ClientRectangle) == client && source.ResizeTrace.Count == 0 &&
            source.Input.Count == 0 && Native.GetForegroundWindow() == foreground,
            "Partial-frame observations preserve native geometry and send no input or activation.");
        check(GameViewPictureProbe.Read(source.Handle, Environment.ProcessId + 1, client).Kind == GameViewPictureKind.Unknown,
            "A different process owner cannot be observed as healthy content.");
        check(GameViewPictureProbe.Read(source.Handle, Environment.ProcessId, new(client.X - 1, client.Y, client.Width, client.Height)).Kind
            == GameViewPictureKind.Unknown, "A crop outside the verified client area is not sampled.");
        using var blocker = new Source(Color.OrangeRed, source.Location, passive: true, showInactive: true) { TopMost = true };
        blocker.Open("Disabled picture occluder fixture");
        GameViewStacking.SetBand(blocker.Handle, true);
        blocker.Enabled = false;
        Application.DoEvents();
        var covered = Read();
        check(covered.Kind == GameViewPictureKind.Unknown && covered.Samples == 0,
            "A disabled occluding window is detected before its pixels can be mistaken for the underlying source.");
        blocker.Close();
        PumpUntil(() => Read().Kind == GameViewPictureKind.Content, "Uncovering the source must make it observable again.");
        check(Read().Kind == GameViewPictureKind.Content, "Observation recovers after an occluder closes.");
        using var process = Process.GetCurrentProcess();
        uint resourcesBefore = RedrawGdiResources(process.Handle, 0);
        bool observed = true;
        for (int repeat = 0; repeat < 12; repeat++) observed &= Read().Kind == GameViewPictureKind.Content;
        uint resourcesAfter = RedrawGdiResources(process.Handle, 0);
        check(observed && resourcesBefore > 0 && resourcesAfter == resourcesBefore,
            "Repeated real observations release all temporary GDI bitmaps and device contexts.");
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetGuiResources")]
    private static extern uint RedrawGdiResources(nint process, uint flags);
}
