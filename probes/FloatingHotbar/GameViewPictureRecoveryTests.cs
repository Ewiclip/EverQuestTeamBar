namespace TeamBar;

internal static partial class GameViewRuntimeTests
{
    internal static void RunPictureRecovery(string output)
    {
        var checks = new List<string>();
        void Check(bool passed, string message)
        { if (!passed) throw new InvalidOperationException(message); checks.Add(message); }
        var screen = Screen.PrimaryScreen ?? throw new InvalidOperationException("A display is required for the preview recovery fixture.");
        var area = PreferredArea(screen);
        foreach (bool hiddenTitle in new[] { false, true })
        foreach (string scenario in new[] { "recover", "expires", "moved", "foreign region" })
        {
            using var master = new Source(Color.DarkBlue, area.Location, framed: true);
            using var source = new Source(Color.DarkCyan, area.Location, framed: true);
            master.Open(); source.Open();
            var original = GameViewPlacements.Bounds(source.Handle);
            var originalClient = GameViewPlacements.ClientBounds(source.Handle, Environment.ProcessId);
            Rectangle[] slots = [new(area.Left, area.Top, 420, 300), new(area.Left + 420, area.Top, 240, 160)];
            var layout = new GameViewLayout("Picture recovery fixture", GameViewKind.MainStrip, screen.DeviceName, true,
                ["Master", "Preview"]) { MatchMasterResolution = true, HideTitleBars = hiddenTitle };
            using var session = GameViewSession.StartForTest(layout, slots, [master.Handle, source.Handle]);
            session.PauseLayoutMonitorForTest();
            AcquireFixtureFocus(master);
            var tile = Control.FromHandle(session.SurfaceHandles[1]) as GameViewTile
                ?? throw new InvalidOperationException("The recovery fixture needs an owned preview.");
            nint surface = tile.Handle;
            var frame = GameViewPlacements.Bounds(source.Handle);
            var client = GameViewPlacements.ClientBounds(source.Handle, Environment.ProcessId);
            var picture = tile.ThumbnailDiagnostics;
            source.ResizeTrace = [];
            master.ResizeTrace = [];
            long clock = 1000;
            tile.PictureClockForTest = () => clock;
            void Lag()
            {
                // Only the DWM-reported bitmap dimensions are stale. All actual
                // HWND ownership, geometry, regions and painting remain real.
                tile.ThumbnailSizeForTest = _ => new Size(1, 1);
                session.CheckWindowsForTest();
            }
            Lag();
            Check(session.IsActive && tile.WaitingForPicture && tile.Visible && tile.Handle == surface
                && tile.ThumbnailDiagnostics == picture && !tile.TryGetDisplayedClient(out _) && !tile.MatchesSourceGeometry(),
                $"A transient bitmap mismatch retains the prior preview and blocks its anchors/input geometry ({scenario}, hidden title {hiddenTitle}).");
            Check(!session.PromoteOnClick(tile) && session.SourceHandles[0] == master.Handle
                && source.Input.Count == 0 && master.Input.Count == 0,
                "An unverified preview cannot promote or project a click into either fixture.");
            if (scenario == "recover")
            {
                for (int occurrence = 0; occurrence < 3; occurrence++)
                {
                    if (occurrence > 0) { clock += 10_000; Lag(); }
                    clock += GameViewTile.PictureRetryMilliseconds - 1;
                    session.CheckWindowsForTest();
                    Check(session.IsActive && tile.WaitingForPicture,
                        $"Bitmap mismatch {occurrence + 1} remains pending before its bounded deadline.");
                    tile.ThumbnailSizeForTest = null;
                    session.CheckWindowsForTest();
                    Check(session.IsActive && !tile.WaitingForPicture && tile.TryGetDisplayedClient(out _)
                        && tile.MatchesSourceGeometry() && tile.Handle == surface,
                        $"Bitmap mismatch {occurrence + 1} recovers in place and resets the retry budget.");
                }
                Check(GameViewPlacements.Bounds(source.Handle) == frame
                    && GameViewPlacements.ClientBounds(source.Handle, Environment.ProcessId) == client
                    && source.ResizeTrace.Count == 0 && master.ResizeTrace.Count == 0,
                    "Preview recovery sends no sizing, maximize or restore commands and preserves native game resolution.");
                session.Dispose();
                Check(GameViewPlacements.Bounds(source.Handle) == original
                    && GameViewPlacements.ClientBounds(source.Handle, Environment.ProcessId) == originalClient,
                    "Ending a recovered session restores the original fixture frame and client.");
            }
            else if (scenario == "expires")
            {
                Check(source.ResizeTrace.Count == 0 && master.ResizeTrace.Count == 0,
                    "Waiting for a persistent mismatch has not resized either native window.");
                clock += GameViewTile.PictureRetryMilliseconds;
                session.CheckWindowsForTest();
                Check(!session.IsActive && session.EndReason?.Contains("live preview remained unavailable", StringComparison.Ordinal) == true,
                    "A persistent bitmap mismatch stops at its deadline with a specific reason.");
                Check(GameViewPlacements.Bounds(source.Handle) == original
                    && GameViewPlacements.ClientBounds(source.Handle, Environment.ProcessId) == originalClient,
                    "A failed preview restores the original fixture frame and client.");
            }
            else
            {
                if (scenario == "moved")
                {
                    if (!Native.SetWindowPos(source.Handle, 0, frame.Left + 5, frame.Top, 0, 0, 0x0215))
                        throw new InvalidOperationException("Could not move the owned fixture window.");
                }
                else if (SetWindowRgn(source.Handle, CreateRectRgn(12, 12, 75, 75), true) == 0)
                    throw new InvalidOperationException("Could not create the owned fixture's foreign region.");
                session.CheckWindowsForTest();
                Check(!session.IsActive && session.EndReason?.Contains("live preview remained unavailable", StringComparison.Ordinal) != true,
                    $"A real {scenario} still ends the layout immediately while a bitmap retry is pending.");
            }
        }
        TestPictureCleanupFailure(area, screen.DeviceName, Check);
        CollectorFormat.WriteNew(output, new { passed = true, checks, gameInputSent = false, processMemoryRead = false });
    }

    private static void TestPictureCleanupFailure(Rectangle area, string screen, Action<bool, string> check)
    {
        using var master = new Source(Color.DarkBlue, area.Location, framed: true);
        using var first = new Source(Color.DarkCyan, area.Location, framed: true);
        using var second = new Source(Color.DarkGreen, area.Location, framed: true);
        Source[] sources = [master, first, second];
        foreach (var source in sources) source.Open();
        var originals = sources.Select(source => GameViewPlacements.Bounds(source.Handle)).ToArray();
        var clients = sources.Select(source => GameViewPlacements.ClientBounds(source.Handle, Environment.ProcessId)).ToArray();
        Rectangle[] slots = [new(area.Left, area.Top, 420, 300), new(area.Left + 420, area.Top, 240, 150),
            new(area.Left + 420, area.Top + 150, 240, 150)];
        var layout = new GameViewLayout("Cleanup recovery fixture", GameViewKind.MainStrip, screen, true,
            ["Master", "First preview", "Second preview"]) { MatchMasterResolution = true, HideTitleBars = true, AddSwapButton = true };
        using var session = GameViewSession.StartForTest(layout, slots, sources.Select(source => source.Handle).ToArray());
        session.PauseLayoutMonitorForTest();
        var preview = (GameViewTile)Control.FromHandle(session.SurfaceHandles[1])!;
        var remaining = (GameViewTile)Control.FromHandle(session.SurfaceHandles[2])!;
        var buttons = Enumerable.Range(0, sources.Length).Select(slot => session.SwapButtonAt(slot)
            ?? throw new InvalidOperationException("The cleanup fixture needs a swap button for each occupied slot.")).ToArray();
        bool secondDisposed = false;
        bool lastButtonDisposed = false;
        buttons[0].Disposed += (_, _) => throw new InvalidOperationException("Synthetic swap-button cleanup failure");
        buttons[^1].Disposed += (_, _) => lastButtonDisposed = true;
        preview.Disposed += (_, _) => throw new InvalidOperationException("Synthetic preview cleanup failure");
        remaining.Disposed += (_, _) => secondDisposed = true;
        session.Stop("Synthetic original layout failure");
        check(!session.IsActive && preview.IsDisposed && remaining.IsDisposed && secondDisposed,
            "A failing preview-disposal callback cannot skip disposal of later preview windows.");
        check(buttons.All(button => button.IsDisposed) && lastButtonDisposed
            && Enumerable.Range(0, sources.Length).All(slot => session.SwapButtonAt(slot) is null),
            "A failing swap-button disposal cannot skip later buttons or retain retired controls in the session.");
        check(sources.Select(source => GameViewPlacements.Bounds(source.Handle)).SequenceEqual(originals)
            && sources.Select(source => GameViewPlacements.ClientBounds(source.Handle, Environment.ProcessId)).SequenceEqual(clients),
            "Native placement and renderer-size restoration runs even after swap-button and preview cleanup throw.");
        check(session.EndReason?.Contains("Synthetic original layout failure", StringComparison.Ordinal) == true
            && session.EndReason.Contains("Synthetic preview cleanup failure", StringComparison.Ordinal)
            && session.EndReason.Contains("Synthetic swap-button cleanup failure", StringComparison.Ordinal),
            "The original layout failure remains visible alongside both cleanup failure details.");
    }
}
