using TeamBar.InputVirtualization;

namespace TeamBar;

internal static partial class GameViewRuntimeTests
{
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode,
        EntryPoint = "GetPropW", ExactSpelling = true)]
    private static extern nint ProjectionMarker(nint window, string name);

    private static bool IsProjectedSurface(nint window) => ProjectionMarker(window, "TeamBar.ProjectedSurface.1") == 1;

    private sealed class ViewReceiver : IInteractiveViewInput
    {
        internal List<(Point Location, int Buttons, int X, int Y)> Samples { get; } = [];
        internal List<(int Scan, bool Pressed)> Edges { get; } = [];
        internal bool Closed;
        internal List<bool> PrimaryOnly { get; } = [];
        public bool Pointer(Point point, int mask, int x, int y, bool primaryOnly)
        {
            Samples.Add((point, mask, x, y));
            PrimaryOnly.Add(primaryOnly);
            return !Closed;
        }
        public bool Key(int scan, int modifiers, bool pressed) { Edges.Add((scan, pressed)); return !Closed; }
        internal bool OutsidePicture;
        internal int Pulses;
        public bool Pulse(bool outsidePicture) { Pulses++; OutsidePicture = outsidePicture; return !Closed; }
        public void Dispose() => Closed = true;
    }

    // Optical check on a composited desktop. Only these three synthetic,
    // non-activating windows and their own thumbnail centers are sampled.
    private static void TestScaledPicture(Action<bool, string> check)
    {
        var desk = Screen.PrimaryScreen!.WorkingArea;
        var origin = new Point(desk.Left + (desk.Width - 680) / 2, desk.Top + (desk.Height - 410) / 2);
        var before = Native.GetForegroundWindow();
        using var a = new Source(Color.SteelBlue, origin, framed: true, showInactive: true);
        using var b = new Source(Color.SeaGreen, origin, framed: true, showInactive: true);
        using var c = new Source(Color.DarkOrchid, origin, framed: true, showInactive: true);
        Source[] fixtures = [a, b, c];
        foreach (var source in fixtures) source.Open("Team Bar picture fixture");
        var layout = new GameViewLayout("Picture", GameViewKind.MainStrip, "fixture", false, ["A","B","C"])
        {
            ScaledMaster = new(640,360), MasterSlot = 0, MatchMasterResolution = true, AlwaysOnTop = true
        };
        var slots = GameViewGeometry.Slots(layout, _ => new Rectangle(origin, new Size(680, 410)));
        using var session = GameViewSession.StartForTest(layout, slots, fixtures.Select(w => w.Handle).ToArray(),
            taskbars: () => [], background: true);
        session.PauseLayoutMonitorForTest();
        var surfaces = session.SurfaceHandles;
        void CheckFrames(string message)
        {
            PumpUntil(() =>
            {
                GameViewWindows.FlushComposition();
                for (int i = 0; i < fixtures.Length; i++)
                {
                    if (!session.TryGetVisibleClientRect(fixtures[i].Handle, out var rect)) return false;
                    var pt = new Point(rect.Left + rect.Width / 2, rect.Top + rect.Height / 2);
                    if (OwnerAt(pt) != surfaces[i] || Control.FromHandle(surfaces[i]) is not GameViewTile) return false;
                    var color = DesktopPixel(pt);
                    var expected = fixtures[i].BackColor;
                    if (OwnerAt(pt) != surfaces[i] || Math.Abs(color.R - expected.R) > 24 ||
                        Math.Abs(color.G - expected.G) > 24 || Math.Abs(color.B - expected.B) > 24) return false;
                }
                return true;
            }, message);
            check(session.IsActive && session.SurfaceHandles.SequenceEqual(surfaces), message);
        }
        CheckFrames("Three scaled windows show distinct, non-black pictures with all native clients behind the backing.");
        a.BackColor = Color.Coral;
        b.BackColor = Color.Teal;
        c.BackColor = Color.Goldenrod;
        foreach (var source in fixtures) source.Refresh();
        CheckFrames("Each inactive game picture follows its own color change without focus, input or a thumbnail reconnect.");
        check(!surfaces.Contains(Native.GetForegroundWindow()) && !fixtures.Any(f => f.Handle == Native.GetForegroundWindow()) &&
            Native.GetForegroundWindow() != session.BackdropForTest && !surfaces.Contains(before), "The synthetic pictures remain inactive.");
    }

    private static void TestScaledMouseMotion(Action<bool, string> check)
    {
        var source = new Rectangle(0, 0, 3440, 960);
        foreach (int divisor in new[] { 1, 2 })
        {
            var display = new Rectangle(0, 0, source.Width / divisor, source.Height / divisor);
            var view = new InteractiveView(42, 7, source.Size, source, display);
            var receiver = new ViewReceiver();
            using var gesture = new InteractiveGesture(view, receiver);
            var start = new Point(0, 0);
            var end = new Point(display.Right - 1, display.Bottom - 1);
            var mapped = new Point(3439, 959);
            gesture.Raw(new(-5, 2, 0, false), start, true);
            gesture.Raw(new(2, 1, 0, false), start, true);
            gesture.Pointer(start, 0); // WM_MOUSEMOVE carries a position, never a second delta.
            check(gesture.UpdatePointer(start, true) && gesture.UpdatePointer(start, true) &&
                receiver.Samples.Count == 1 && receiver.Samples[0] == (start, 0, -3, 3) && !receiver.PrimaryOnly[0],
                $"A {display.Size} view sends real hover motion once on its timer without waiting for a click.");

            gesture.Raw(new(4, -3, 0, false), start, true);
            gesture.Raw(new(1, 2, 1, false), end, true);
            gesture.Pointer(end, 1, activating: true);
            gesture.Raw(new(3, 6, 2, false), new(100, 100), false);
            gesture.Pointer(new(-10, -10), 0);
            check(receiver.Samples.Count == 5 && receiver.Samples[1] == (mapped, 0, 5, -1) &&
                receiver.Samples[2] == (mapped, 1, 0, 0) && receiver.Samples[3] == (start, 1, 3, 6) &&
                receiver.Samples[4] == (start, 0, 0, 0) && receiver.PrimaryOnly.Skip(1).All(x => x),
                "Private activation flushes hover before the press and final drag movement at the clamped release point.");

            gesture.Raw(new(7, 3, 0, false), end, true);
            gesture.UpdatePointer(end, false);
            gesture.Raw(new(5, 1, 0, false), end, false);
            gesture.Raw(new(1, 4, 0, false), new(-1, 0), true);
            gesture.Raw(new(500, 120, 0, true), end, true);
            check(receiver.OutsidePicture && receiver.Samples.Count == 5 && gesture.UpdatePointer(start, true) &&
                receiver.Samples[^1] == (start, 0, 0, 0) && gesture.HoverPackets == 2,
                "Covered areas, margins and absolute device coordinates never leak deltas into the next hover.");
            gesture.Raw(new(7, 3, 0, false), start, true);
            gesture.Pointer(end, 2);
            gesture.Pointer(end, 0);
            check(receiver.Samples[^3] == (mapped, 0, 7, 3) && receiver.Samples[^2] == (mapped, 2, 0, 0) &&
                receiver.Samples[^1] == (mapped, 0, 0, 0) && !receiver.PrimaryOnly.TakeLast(3).Any(x => x),
                "A shared right click publishes hover and exactly one press and release to the normal route.");
            receiver.Closed = true;
            gesture.Raw(new(1, 1, 0, false), start, true);
            check(!gesture.Pointer(start, 1) && receiver.Samples[^1].Buttons == 0 && gesture.Buttons == 0,
                "A refused hover cannot send the following click to a stale position.");
        }
    }

    private static void TestInteractiveViews(Action<bool, string> check)
    {
        TestScaledMouseMotion(check);
        // Preserve current UI on a 3440 x 1440 display. Both visible edges
        // map into desktop columns outside the fitted pictures.
        var source = new Rectangle(0, 0, 3440, 1369);
        foreach (var slot in new Rectangle[] { new(514, 0, 2412, 960), new(514, 960, 1206, 480), new(1720, 960, 1206, 480) })
        {
            var view = new InteractiveView(42, 7, source.Size, source, slot);
            var sink = new ViewReceiver();
            using var press = new InteractiveGesture(view, sink);
            var left = new Point(slot.Left, slot.Top + slot.Height / 2);
            var right = new Point(slot.Right - 1, left.Y);
            check(view.Display == slot && press.Pointer(left, 2) && press.Pointer(right, 0) &&
                sink.Samples[0].Location.X == 0 && sink.Samples[^1].Location.X == 3439 &&
                sink.Samples[0].Buttons == 2 && sink.Samples[^1].Buttons == 0,
                $"Both visible edges of {slot} map to the full client during a right drag.");
            int count = sink.Samples.Count;
            check(press.Pointer(new(left.X - 1, left.Y), 1) && press.Pointer(new(right.X + 1, right.Y), 1) &&
                press.UpdatePointer(left, false) && sink.OutsidePicture && sink.Samples.Count == count,
                "A genuine margin or a control covering the physical point still owns its input.");
        }
        var full = new Size(3440, 1440);
        var first = new InteractiveView(42, 7, full, new(180, 35, 900, 150), new(10, 20, 450, 140));
        var second = new InteractiveView(42, 7, full, new(2910, 900, 530, 540), new(460, 20, 265, 270));
        check(first.Display == new Rectangle(10, 52, 450, 75) && first.SourceCrop(new(8, 31, 3440, 1440)) == new Rectangle(188, 66, 900, 150),
            "A source crop retains its native frame offset and fits within a section.");
        check(first.Map(new(459, 126), false, out var a) && a == new Point(1079, 184) &&
            second.Map(new(724, 289), false, out var b) && b == new Point(3439, 1439),
            "Two regions of one HWND map independently into the same destination.");
        check(!first.Map(new(10, 51), false, out _) && !second.Map(new(459, 126), false, out _),
            "Neither the margins nor neighboring placements accept stray input.");
        var receiver = new ViewReceiver();
        using (var gesture = new InteractiveGesture(first, receiver))
        {
            gesture.Pointer(new(8, 16), 1);
            check(receiver.Samples.Count == 0 && gesture.Buttons == 0, "Margins do not start a press.");
            check(gesture.UpdatePointer(new(10, 51), true) && receiver.OutsidePicture &&
                gesture.UpdatePointer(new(10, 52), false) && receiver.OutsidePicture && receiver.Samples.Count == 0,
                "Margins and controls covering the view suspend shared hover without releasing the keyboard.");
            gesture.Pointer(new(10, 52), 1);
            check(gesture.UpdatePointer(new(620, 210), false) && !receiver.OutsidePicture && gesture.Buttons == 1,
                "A captured drag still mirrors when the cursor leaves the picture.");
            gesture.Pointer(new(620, 210), 0);
            check(receiver.Samples[0] == (new Point(180, 35), 1, 0, 0) && receiver.Samples[^1] == (a, 0, 0, 0),
                "A captured drag entering another region releases at the original region's edge.");
            check(gesture.UpdatePointer(new(620, 210), false) && receiver.OutsidePicture &&
                gesture.UpdatePointer(new(459, 126), true) && !receiver.OutsidePicture,
                "Hover pauses after a captured release and resumes even when the mapped point has not changed.");
            gesture.Pointer(new(30, 60), 2);
            for (int i = 0; i < 1000; i++) gesture.Raw(new(2, -1, 0, false), new(30, 60), true);
            gesture.Pointer(new(30, 60), 0);
            check(receiver.Samples[^2] == (receiver.Samples[^1].Location, 2, 2000, -1000) &&
                receiver.Samples[^1].Buttons == 0, "Relative camera motion flushes before button release without scaling.");
            gesture.Pointer(new(30, 60), 1, activating: true);
            gesture.UpdatePointer(new(60, 75), true);
            gesture.Pointer(new(60, 75), 0);
            gesture.Pointer(new(60, 75), 1);
            gesture.Pointer(new(60, 75), 0);
            check(receiver.PrimaryOnly.TakeLast(5).SequenceEqual([true, true, true, false, false]),
                "A focus click and its drag reach only the primary. The next click can be shared.");
            gesture.Key(17, 0, true);
            gesture.Key(17, 0, true);
            gesture.Key(17, 0, false);
            check(receiver.Edges.SequenceEqual([(17, true), (17, false)]), "Keyboard holds have one down and one up.");
        }
        check(receiver.Closed, "Disposing a view releases its input lease.");
        var buttons = new ViewReceiver();
        using (var gesture = new InteractiveGesture(first, buttons))
        {
            void Edge(int bit, bool down, bool raw, uint time)
            {
                if (!gesture.AcceptButton(bit, down, raw, time)) return;
                int mask = down ? gesture.Buttons | bit : gesture.Buttons & ~bit;
                gesture.Pointer(new(459, 126), mask, activating: time == 10);
            }
            gesture.Pointer(new(10, 52), 0);
            Edge(1, true, true, 10);
            Edge(1, false, true, 14);
            Edge(1, true, false, 10);
            Edge(1, false, false, 14);
            check(buttons.Samples.Select(s => s.Buttons).SequenceEqual([1, 0]) &&
                buttons.PrimaryOnly.All(x => x) && buttons.Samples.All(s => s.Location == a),
                "An entire raw focus click before the paired window messages stays private, mapped and single.");
            Edge(2, true, false, 100);
            Edge(2, false, false, 110);
            Edge(2, true, true, 100);
            Edge(2, false, true, 110);
            Edge(2, true, true, 154);
            Edge(2, false, true, 170);
            Edge(1, true, false, 201);
            Edge(1, false, true, 241);
            check(buttons.Samples.Select(s => s.Buttons).SequenceEqual([1, 0, 2, 0, 2, 0, 1, 0]) &&
                !buttons.PrimaryOnly.Skip(2).Any(x => x) && gesture.Buttons == 0,
                "Legacy first, raw-only taps and a missing window release deliver each press exactly once.");
        }
        var monitor = new Rectangle(0, 0, 3440, 1440);
        var output = GameViewRendererArea.Resolve(new(3440,1440), new(627,0,2185,947),
            [new(14,-1440,3440,1440), monitor, new(3454,-1440,3440,1440)]);
        check(output == monitor, "The full 3440 × 1440 client occupies the selected output, including when another display is above.");

        var desk = Screen.PrimaryScreen!.WorkingArea;
        var slots = new Rectangle[] { new(desk.X+10, desk.Y+10, 620, 370), new(desk.X+650, desk.Y+10, 420, 270) };
        using var one = new Source(Color.SteelBlue, desk.Location, framed: true);
        using var two = new Source(Color.SeaGreen, new Point(desk.X + 350, desk.Y + 100), framed: true);
        one.Open("Scaled source A");
        two.Open("Scaled source B");
        nint[] handles = [one.Handle, two.Handle];
        var homeA = one.Bounds;
        var homeB = two.Bounds;
        var layout = new GameViewLayout("Scaled", GameViewKind.EqualSplit, "fixture", true, ["A","B"])
            { HideTitleBars = true, MasterSlot = 0, MatchMasterResolution = true, ScaledMaster = new(1280, 720) };
        using (var session = GameViewSession.StartForTest(layout, slots, handles))
        {
            session.PauseLayoutMonitorForTest();
            GameViewTile? At(int slot) => Control.FromHandle(session.SurfaceHandles[slot]) as GameViewTile;
            var displays = Screen.AllScreens.Select(s => s.Bounds).ToArray();
            static IEnumerable<GameViewTile> Views(nint window) => System.Windows.Forms.Application.OpenForms
                .OfType<GameViewTile>().Where(tile => tile.Visible && tile.Source == window);
            bool SingleSurface(Source source, Rectangle[] monitors)
            {
                nint cover = session.BackdropForTest;
                var order = GameViewStacking.WindowOrder();
                var index = order.IndexOf(cover);
                return index >= 0 && order.IndexOf(source.Handle) > index &&
                    GameViewPlacements.Bounds(cover) == source.VisibleFrame &&
                    monitors.Any(m => m.Contains(source.VisibleFrame)) &&
                    session.SurfaceHandles.Where(w => w != 0).All(w => order.IndexOf(w) >= 0 && order.IndexOf(w) < index) &&
                    Views(source.Handle).Count() == 1 &&
                    session.TryGetVisibleTile(source.Handle, out var owner, out var picture) &&
                    owner != source.Handle && monitors.Any(m => m.Contains(picture));
            }
            check(At(0)?.Interactive == true && At(1)?.Interactive == false && one.ClientSize == new Size(1280,720) && two.ClientSize == one.ClientSize,
                "Quick Swap uses an interactive master and a selector over identical render sizes.");
            check(SingleSurface(one, displays) && SingleSurface(two, displays),
                "All full-size sources stay on the display and below the common background, with one visible tile each.");
            check(IsProjectedSurface(session.BackdropForTest) && session.SurfaceHandles.All(IsProjectedSurface) &&
                !handles.Any(IsProjectedSurface),
                "Only the scaled tiles and shared backdrop identify themselves as projection surfaces.");
            var originalBackdrop = session.BackdropForTest;
            check(Native.SetWindowPos(one.Handle, 0, 0, 0, 0, 0, 0x0213), "Raise a fixture source without activating it.");
            session.CheckWindowsForTest();
            check(SingleSurface(one, displays) && SingleSurface(two, displays) && originalBackdrop == session.BackdropForTest,
                "Raising a native window cannot leave another character's tile covered by the full-size game.");
            check(session.TryGetVisibleClientRect(one.Handle, out var displayed) && displayed == InteractiveView.Fit(one.ClientSize, slots[0]) &&
                GameViewWindows.InputRoot(session.SurfaceHandles[0]) == one.Handle, "The displayed picture anchors overlays and resolves the original leader.");
            // A private desktop cannot become the system input desktop. Inspect the actual
            // surface requested for activation there. On an input desktop exercise Windows.
            nint requested = 0;
            var live = new ViewReceiver();
            int opens = 0;
            session.ViewInputForTest = window => window == two.Handle && ++opens > 1 ? live : null;
            session.ViewFocusForTest = () => requested;
            bool interactiveDesktop = FixtureDesktopReceivesInput();
            if (!interactiveDesktop)
                session.ActivateSurfaceForTest = window =>
                {
                    requested = window;
                    return Control.FromHandle(window) is GameViewTile { Interactive: true, Visible: true };
                };
            check(session.PromoteOnClick(At(1)!) && At(0)?.Source == two.Handle && At(0)?.Interactive == true &&
                At(1)?.Source == one.Handle && one.ClientSize == two.ClientSize, "Promotion routes to the incoming client without changing render size.");
            check((interactiveDesktop ? Native.GetForegroundWindow() : requested) == session.SurfaceHandles[0],
                "Promotion requests focus on the incoming interactive view, never on the parked window.");
            if (interactiveDesktop) { requested = session.SurfaceHandles[0]; At(0)!.ResumeFocusedInput(); }
            check(opens == 2 && live.Pulses == 1 && !live.Closed, "Committing a focused view starts its heartbeat immediately, including a pending receiver handoff.");
            var active = At(0)!;
            active.ViewMessageForTest(0x100, (int)Keys.W, 17 << 16);
            active.ViewMessageForTest(0x100, (int)Keys.W, (17 << 16) | (1 << 30));
            active.ViewMessageForTest(0x101, (int)Keys.W, 17 << 16);
            check(live.Edges.SequenceEqual([(17, true), (17, false)]), "Movement works on the first key without an arming key, including a held key.");
            active.ViewMessageForTest(0x21, 0, 0x201 << 16);
            active.ViewMessageForTest(0x201, 1, (185 << 16) | 310);
            active.ViewMessageForTest(0x202, 0, (185 << 16) | 310);
            check(live.Samples.Count >= 2 && live.Samples[^2].Buttons == 1 && live.PrimaryOnly[^2] &&
                live.Samples[^1].Buttons == 0 && live.PrimaryOnly[^1], "The focus click and release reach only the clicked game.");
            int redraws = session.RedrawRequestsForTest;
            live.Closed = true;
            active.ViewMessageForTest(0x100, (int)Keys.W, 17 << 16);
            check(session.PreviewNotice?.Contains("paused") == true && session.RedrawRequestsForTest == redraws + 1,
                "A broken route reports the interruption and requests a nonactivating repaint.");
            live = new ViewReceiver();
            active.ViewMessageForTest(0x100, (int)Keys.W, 17 << 16);
            check(live.Edges.SequenceEqual([(17, true)]), "The next fresh key reopens the route without replaying the missed command.");
            requested = 0;
            active.ViewMessageForTest(0x100, (int)Keys.S, 31 << 16);
            check(live.Closed && live.Edges.Count == 1, "Losing focus closes the lease before any further key can be accepted.");
            session.ViewInputForTest = null;
            session.ViewFocusForTest = null;
            session.CheckWindowsForTest();
            check(session.IsActive, $"Scaled layouts survive monitoring. {session.EndReason}");
            check(SingleSurface(one, displays) && SingleSurface(two, displays),
                "Quick Swap retires both outgoing pictures without exposing a full-size window.");
            var surfaces = session.SurfaceHandles;
            Rectangle[] expanded = [.. displays, new(displays.Min(m => m.Left), displays.Min(m => m.Top) - 1200, 1920, 1200)];
            var beforeDisplayChange = one.Bounds;
            session.DisplayBoundsForTest = expanded;
            session.CheckWindowsForTest();
            check(session.IsActive && session.SurfaceHandles.SequenceEqual(surfaces) && At(0)?.Source == two.Handle &&
                SingleSurface(one, expanded) && SingleSurface(two, expanded) && one.Bounds == beforeDisplayChange,
                "Adding an upper monitor keeps the renderers, scaled views and promoted character on the chosen screen.");
            session.DisplayBoundsForTest = null;
            session.CheckWindowsForTest();
            session.ApplyForTest(layout with { SwapOnClick = false }, slots, handles);
            check(At(0)?.Interactive == true && At(1)?.Interactive == true && At(1)?.Source == one.Handle,
                "Turning off Quick Swap makes the same selector interactive without changing seats.");
            session.ApplyForTest(layout, slots, handles);
            check(At(0)?.Interactive == true && At(1)?.Interactive == false && At(1)?.Source == one.Handle,
                "Turning Quick Swap back on restores the selector even when the source and bounds stay the same.");
            var fixedLayout = layout with { SwapOnClick = false, MasterSlot = 1 };
            session.ApplyForTest(fixedLayout, slots, handles);
            check(At(0)?.Interactive == true && At(1)?.Interactive == true, "Fixed matching slots are independently interactive.");
            var secondary = session.SourceHandles[0];
            var priorMaster = session.SourceHandles[1];
            check(session.SelectCharacterSlot(secondary, -1) == false && session.SourceHandles[1] == priorMaster,
                "A changed owner cannot promote a character.");
            using (session.SuspendAutomaticPromotion())
                check(session.SelectCharacterSlot(secondary, Environment.ProcessId) == false && session.SourceHandles[1] == priorMaster,
                    "A deliberate character selection cannot interrupt loading an EQ UI.");
            requested = 0;
            check(session.SelectCharacterSlot(secondary, Environment.ProcessId) == true &&
                session.SourceHandles.SequenceEqual([priorMaster, secondary]) && At(1) is { Interactive: true } &&
                (interactiveDesktop ? Native.GetForegroundWindow() : requested) == session.SurfaceHandles[1],
                "Choosing a character swaps into the starred interactive view and focuses it even without Quick Swap or swap buttons.");
            var promotedSurfaces = session.SurfaceHandles;
            requested = 0;
            check(session.SelectCharacterSlot(secondary, Environment.ProcessId) == true &&
                session.SurfaceHandles.SequenceEqual(promotedSurfaces) &&
                (interactiveDesktop ? Native.GetForegroundWindow() : requested) == session.SurfaceHandles[1],
                "Selecting the current master refocuses its interactive view without rebuilding either surface.");
            check(session.SelectCharacterSlot(priorMaster, Environment.ProcessId) == true && session.SourceHandles[1] == priorMaster,
                "A second character selection resolves the live order after swapping.");
            session.ApplyForTest(fixedLayout with { MatchMasterResolution = false }, slots, handles);
            check(At(0) == null && At(1)?.Interactive == true && session.SurfaceHandles[0] == session.SourceHandles[0],
                "With matching disabled only the starred slot is scaled.");
            check(SingleSurface(session.SourceHandles[1] == one.Handle ? one : two, displays) && !Views(session.SourceHandles[0]).Any(),
                "An unscaled seat retains only its native window and no old picture.");
            session.ApplyForTest(fixedLayout with { HideTitleBars = false, ScaledMaster = new(1440,900) }, slots, handles);
            check(one.ClientSize == new Size(1440,900) && two.ClientSize == one.ClientSize && At(1)?.ClientSize.Height < slots[1].Height,
                "Changing resolution updates the renderer independently of the visible caption.");
            check(At(1)!.ClientSize + GameViewScaledPreset.CaptionFrame(slots[1]) == slots[1].Size,
                $"The preset includes the actual title frame. Client {At(1)!.ClientSize}, frame {GameViewScaledPreset.CaptionFrame(slots[1])}, slot {slots[1].Size}.");
            session.ApplyForTest(fixedLayout with { ScaledMaster = null, MatchMasterResolution = false }, slots, handles);
            check(session.SurfaceHandles.SequenceEqual(session.SourceHandles) && session.BackdropForTest == 0,
                "Turning scaling off brings the physical windows back and removes the shared background.");
            session.ApplyForTest(fixedLayout, slots, handles);
            one.WindowState = FormWindowState.Minimized;
            session.CheckWindowsForTest();
            check(session.IsActive && session.OccupiedCount == 1 && GameViewWindows.Minimized(one.Handle) &&
                SingleSurface(two, displays) && !Views(one.Handle).Any(),
                $"Minimizing one source removes just its picture and leaves the other source parked. {session.EndReason}");
            one.WindowState = FormWindowState.Normal;
            session.ApplyForTest(fixedLayout, slots, handles, background: true);
            check(SingleSurface(one, displays) && SingleSurface(two, displays),
                "Restoring a character reattaches one view without duplicating its native window.");
        }
        check(one.Bounds == homeA && two.Bounds == homeB, "Ending a scaled layout restores both original frames.");
    }
}
