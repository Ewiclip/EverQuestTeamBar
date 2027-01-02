namespace TeamBar;

internal static partial class GameViewRuntimeTests
{
    private static void TestPreserveCurrentUi(Action<bool, string> check)
    {
        var layout = new GameViewLayout("Keep UI", GameViewKind.EqualSplit, "fixture", true, ["A", "B"])
            { HideTitleBars = true, MasterSlot = 0, MatchMasterResolution = false, PreserveCurrentUi = true };
        var desk = Screen.PrimaryScreen!.WorkingArea;
        Rectangle[] cells = [new(desk.X + 8, desk.Y + 10, 610, 370), new(desk.X + 640, desk.Y + 10, 405, 300)];
        var corner = layout with { Kind = GameViewKind.Corner, Characters = ["A", "B", "C"] };
        var wide = new Rectangle(0, 0, 3440, 1440);
        var cornerCells = GameViewGeometry.Slots(corner, _ => wide);
        var original = new GameViewSourceUi(new(3440, 1369), true);
        var fit = GameViewSourceUi.FitViews(corner, cornerCells, [original, null, original]);
        check(fit.All(s => s.Width > 0 && s.Height > 0 && wide.Contains(s)) &&
            fit[0].Bottom == fit[1].Top && fit[1].Right == fit[2].Left,
            "Ultrawide EQ client sizes pack into the corner preset even with a vacant seat.");
        var stretched = new InteractiveView(42, 7, wide.Size, wide, cells[1], maintainAspectRatio: false);
        check(stretched.Display == cells[1] && stretched.Map(cells[1].Location, false, out var firstPixel) &&
            firstPixel == Point.Empty && stretched.Map(new(cells[1].Right - 1, cells[1].Bottom - 1), false, out var lastPixel) &&
            lastPixel == new Point(3439, 1439) && !stretched.Map(new(cells[1].Right, cells[1].Top), false, out _),
            "A stretched preview maps both axes through the last EQ pixel and rejects clicks outside the slot.");
        using var one = new Source(Color.RosyBrown, desk.Location, framed: true);
        using var two = new Source(Color.SeaGreen, new(desk.X + 210, desk.Y + 120), framed: true);
        one.Open("Preserved A");
        two.Open("Preserved B");
        one.ClientSize = new(864, 486);
        two.ClientSize = new(600, 400);
        var first = one.Bounds;
        var second = two.Bounds;
        nint[] handles = [one.Handle, two.Handle];
        bool SizesKept() => one.ClientSize == new Size(864, 486) && two.ClientSize == new Size(600, 400);
        bool Covered(GameViewSession session) => handles.All(h => GameViewPlacements.Bounds(session.BackdropForTest)
            .Contains(GameViewPlacements.VisibleFrame(h, GameViewPlacements.Bounds(h))));
        one.ResizeTrace = [];
        two.ResizeTrace = [];
        using (var session = GameViewSession.StartForTest(layout, cells, handles))
        {
            session.PauseLayoutMonitorForTest();
            session.ActivateSurfaceForTest = _ => true;
            check(IsProjectedSurface(session.BackdropForTest) && session.SurfaceHandles.All(IsProjectedSurface) &&
                !handles.Any(IsProjectedSurface),
                "Preserved UI uses the same mouse hit test surfaces as a custom resolution.");
            bool Fitted(Source source, int i) =>
                session.TryGetVisibleTile(source.Handle, out var view, out var picture) && view != source.Handle &&
                picture.Width > 0 && cells[i].Contains(picture) &&
                Math.Abs(picture.Height - picture.Width * (double)source.ClientSize.Height / source.ClientSize.Width) <= 2;
            check(SizesKept() && Fitted(one, 0) && Fitted(two, 1) &&
                !one.ResizeTrace.Concat(two.ResizeTrace).Any(m => m.Message == EnterSizeMove),
                "A move to the backing area preserves both client sizes and avoids interactive resizing.");
            session.CheckWindowsForTest();
            check(Covered(session), "The backdrop covers the measured visible frames of both full-size sources.");
            check(Control.FromHandle(session.SurfaceHandles[1]) is GameViewTile tile && session.PromoteOnClick(tile) &&
                SizesKept() && Covered(session) && Fitted(two, 0) && Fitted(one, 1),
                "Promotion refits each view to its new cell without changing either game's UI size.");
            bool FillsSlots() => session.SourceHandles.Select((handle, i) =>
                session.TryGetVisibleTile(handle, out _, out var picture) && picture == cells[i]).All(ok => ok);
            session.ApplyForTest(layout with { MaintainAspectRatio = false }, cells, handles);
            check(SizesKept() && FillsSlots(), "Stretch replaces a fitted view and preserves both original client sizes.");
            check(Control.FromHandle(session.SurfaceHandles[1]) is GameViewTile small && session.PromoteOnClick(small) &&
                SizesKept() && FillsSlots(), "Swapping characters in stretch mode keeps both views fitted to the entire slot.");
            var custom = layout with { PreserveCurrentUi = false, ScaledMaster = new(960, 540), MatchMasterResolution = true };
            session.ApplyForTest(custom, cells, handles);
            check(one.ClientSize == new Size(960,540) && two.ClientSize == one.ClientSize,
                "Custom resolution can explicitly replace preserved sizes.");
            session.ApplyForTest(layout, cells, handles);
            check(SizesKept(), "Returning to preservation uses each original client size, not the last layout's dimensions.");
        }
        check(one.Bounds == first && two.Bounds == second, "Exiting preservation restores both original windows.");

        one.WindowState = FormWindowState.Maximized;
        GameViewWindows.FlushComposition();
        var maximum = one.ClientSize;
        using (var session = GameViewSession.StartForTest(layout with { SwapOnClick = false }, cells, handles))
        {
            session.PauseLayoutMonitorForTest();
            session.CheckWindowsForTest();
            check(one.WindowState == FormWindowState.Maximized && one.ClientSize == maximum &&
                two.WindowState == FormWindowState.Normal && two.ClientSize == new Size(600, 400) &&
                session.SurfaceHandles.All(h => Control.FromHandle(h) is GameViewTile { Interactive: true }),
                "A maximized and a restored source retain their separate EQ UI profiles with both tiles interactive.");
        }
        check(one.WindowState == FormWindowState.Maximized && one.ClientSize == maximum && two.Bounds == second,
            "Exiting the mixed layout preserves maximized and restored desktop states.");
        one.WindowState = FormWindowState.Normal;
        check(one.Bounds == first, "Restore Down still returns to the original desktop frame.");

        var other = Screen.AllScreens.FirstOrDefault(s => !s.Primary && s.WorkingArea.Size == desk.Size);
        if (other is null) return;
        using var remote = new Source(Color.SteelBlue, other.WorkingArea.Location + new Size(40, 40), framed: true);
        remote.Open("Preserved remote");
        remote.ClientSize = new(600, 400);
        var saved = remote.Bounds;
        remote.WindowState = FormWindowState.Maximized;
        GameViewWindows.FlushComposition();
        Rectangle ReadClient() => GameViewPlacements.ClientBounds(remote.Handle, Environment.ProcessId);
        var before = ReadClient();
        var expected = before;
        expected.Offset(desk.X - other.WorkingArea.X, desk.Y - other.WorkingArea.Y);
        using (var session = GameViewSession.StartForTest(layout with { SwapOnClick = false }, cells, [two.Handle, remote.Handle]))
        {
            session.PauseLayoutMonitorForTest();
            session.CheckWindowsForTest();
            check(session.IsActive && remote.WindowState == FormWindowState.Maximized && ReadClient() == expected,
                "The cross-monitor maximized window keeps its measured caption offset on the destination.");
        }
        check(remote.WindowState == FormWindowState.Maximized && ReadClient() == before,
            "Exiting returns a maximized window to its original screen.");
        remote.WindowState = FormWindowState.Normal;
        check(remote.Bounds == saved, "Cross-monitor preservation keeps the original Restore Down bounds.");
    }
}
