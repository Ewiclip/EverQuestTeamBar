using System.Runtime.InteropServices;
using TeamBar.InputVirtualization;

namespace TeamBar;

internal sealed partial class GameViewTile
{
    private readonly bool projected;
    internal bool Interactive { get; }
    internal nint ActiveSource => !ending && Interactive && GameViewWindows.Available(Source, pid) ? Source : 0;
    private InteractiveView? projection;
    private InteractiveGesture? gesture;
    private System.Windows.Forms.Timer? inputTimer;
    private int lostButtons;
    private int activationPress;
    private int tracedEdges;
    private long retryAfter;
    private bool closingGesture;
    private long lastInterruption;
    private string? inputNotice;
    private static readonly HashSet<int> playable = InputKeys.Names.Select(InputKeys.Scan).ToHashSet();

    private void SetUpInteraction()
    {
        inputTimer = new() { Interval = 15 };
        inputTimer.Tick += (_, _) =>
        {
            try { TickInput(); }
            catch (Exception ex) { ReleaseInput(); session.SetPreviewNotice(ex.Message); }
        };
        Activated += (_, _) => ResumeFocusedInput();
        Deactivate += (_, _) =>
        {
            activationPress = 0;
            inputTimer.Stop();
            ReleaseInput();
            if (inputNotice != null && session.PreviewNotice == inputNotice) session.SetPreviewNotice(null);
            inputNotice = null;
        };
    }

    private bool FocusedView()
    {
        if (!Interactive || ending || !IsHandleCreated) return false;
#if !TEAMBAR_PUBLIC_RELEASE
        if (session.ViewFocusForTest is { } foreground) return foreground() == Handle;
#endif
        return Native.GetForegroundWindow() == Handle;
    }

    internal void ResumeFocusedInput(bool onlyIfStopped = false)
    {
        if (!FocusedView() || onlyIfStopped && inputTimer!.Enabled) return;
        inputTimer!.Start();
        if (gesture != null || !session.CanRoute(this)) return;
        retryAfter = 0;
        try
        {
            // Arm on activation or layout commit. The activating press itself
            // still goes through the normal click path, private to this viewer.
            if (GetInput(firstPress: true) && activationPress == 0) TickInput();
        }
        catch (Exception ex) { ReleaseInput(); session.SetPreviewNotice(ex.Message); }
    }

    private void ReportInputPause(string reason)
    {
        if (!FocusedView()) return;
        var message = $"{Text} · {reason}";
        if (inputNotice == message) return;
        inputNotice = message;
        session.TraceViewInput(Source, reason);
        session.SetPreviewNotice(message);
    }

    private void InputInterrupted()
    {
        ReleaseInput();
        if (!FocusedView()) return;
        // A stalled client can stop both drawing and polling. Nudge just this
        // client once, without repeatedly repainting a disconnected game.
        if (lastInterruption == 0) session.RefreshInterruptedView(this);
        lastInterruption = Environment.TickCount64;
        ReportInputPause("Scaled input paused. Waiting for EQ to respond.");
    }

    private IInteractiveViewInput? OpenInput(Size size, out string status)
    {
#if !TEAMBAR_PUBLIC_RELEASE
        if (session.ViewInputForTest is { } open)
        {
            status = "Fixture pending.";
            return open(Source);
        }
#endif
        return AppInputSession.OpenViewInput(Handle, Source, pid, size, ViewRaw, out status);
    }

    private bool OverPicture(Point screen, Point point) =>
        displayedClient.Contains(point) && (GetCapture() == 0 || Capture) &&
        Native.WindowFromPoint(new Native.Point { X = screen.X, Y = screen.Y }) == Handle;

    private void ViewRaw(RawMouse packet)
    {
        if (gesture is not { } current) return;
        try
        {
            bool hasEdge = (packet.Flags & 15) != 0;
            if (!hasEdge && (packet.Absolute || packet.X == 0 && packet.Y == 0)) return;
            if (!FocusedView()) return;
            // Use the point attached to the input, not the current cursor,
            // which may already be on a different control or another tile.
            uint pos = GetMessagePos();
            var screen = new Point((short)pos, (short)(pos >> 16));
            var point = PointToClient(screen);
            if (!hasEdge)
            {
                // Batch high-rate movement for the next tick or button edge.
                current.Raw(packet, point, current.Buttons != 0 || OverPicture(screen, point));
                return;
            }
            uint time = GetMessageTime();
            RawMouse motion = packet;
            for (int flag = 1; flag <= 8 && gesture == current; flag *= 2)
            {
                if ((packet.Flags & flag) == 0) continue;
                int bit = flag <= 2 ? 1 : 2;
                bool down = flag is 1 or 4;
                if (down)
                {
                    // Never steal clicks from an overlay, a margin, another
                    // capture owner or the view's own exit shortcut.
                    if (!OverPicture(screen, point) ||
                        bit == 2 && ModifierKeys.HasFlag(Keys.Control | Keys.Shift)) continue;
                }
                if (!GetInput() || gesture != current) return;
                ViewButton(current, point, bit, down, true, time, motion);
                motion = default; // One device sample can contain multiple button edges.
            }
        }
        catch (Exception ex) { ReleaseInput(); session.SetPreviewNotice(ex.Message); }
    }

    private void ViewButton(InteractiveGesture current, Point point, int bit, bool down, bool raw, uint time,
        RawMouse motion = default)
    {
        if (!current.AcceptButton(bit, down, raw, time)) return;
        bool activating = down && (bit == 1 ? activationPress is 0x201 or 0x203 : activationPress is 0x204 or 0x206);
        activationPress = 0;
        int mask = down ? current.Buttons | bit : current.Buttons & ~bit;
        if (down && !Capture) Capture = true;
        if (gesture != current) return;
        // Never replay a duplicate raw packet's motion after the window
        // message has already completed the click or ended the drag.
        if (raw) current.Raw(motion, point, overViewer: true);
        if ((down && !Capture) || !current.Pointer(point, mask, activating)) { InputInterrupted(); return; }
        if (mask == 0 && Capture) Capture = false;
        if (tracedEdges < 6)
        {
            tracedEdges++;
            session.TraceViewInput(Source, $"Scaled mouse {(raw ? "raw" : "window")} {(bit == 1 ? "left" : "right")} " +
                $"{(down ? "down" : "up")} accepted at {current.Location.X},{current.Location.Y} in {projection!.ClientSize.Width}×{projection.ClientSize.Height}. " +
                $"Relative hover packets={current.HoverPackets}.");
        }
    }

    private void InputReady()
    {
        if (lastInterruption != 0 && Environment.TickCount64 - lastInterruption < 1000) return;
        lastInterruption = 0;
        inputNotice = null;
        session.TraceViewInput(Source, "View connected.");
        session.SetPreviewNotice(null);
    }

    internal void ReleaseInput()
    {
        if (gesture == null || closingGesture) return;
        closingGesture = true;
        var previous = gesture;
        gesture = null;
        try
        {
            previous.Dispose();
            if (IsHandleCreated) TeamBarApplication.Current?.EndViewKeySharing(Handle);
            if (IsHandleCreated && Capture) Capture = false;
            lostButtons = 0;
        }
        finally { closingGesture = false; }
    }

    internal bool EnsureKeyboardInput() => Interactive && !IsDisposed && IsHandleCreated && GetInput(firstPress: true);

    private bool GetInput(bool firstPress = false)
    {
        if (closingGesture || projection == null || !FocusedView() ||
            !session.CanRoute(this))
        {
            ReleaseInput();
            return false;
        }
        if (gesture != null) return true;
        long now = Environment.TickCount64;
        if (!firstPress && (now < retryAfter || MouseButtons != MouseButtons.None)) return false;
        retryAfter = now + 350;
        if (!MatchesSourceGeometry()) { ReportInputPause("Waiting for the game picture to finish resizing."); return false; }
        var input = OpenInput(projection.ClientSize, out var status);
        // A recipient becoming primary can still be acknowledging its previous
        // mouse release. Retry the open only, never the user's command.
        for (int i = 0; input == null && firstPress && i < 3; i++)
        {
            Thread.Sleep(2);
            if (!FocusedView() || !session.CanRoute(this) || !MatchesSourceGeometry()) return false;
            input = OpenInput(projection.ClientSize, out status);
        }
        if (input == null)
        {
            ReportInputPause(status);
            return false;
        }
        gesture = new(projection, input);
        InputReady();
        AppInputSession.Current?.NoteCharacterSelection(Source, pid);
        return true;
    }

    private void TickInput()
    {
        if (!GetInput()) return;
        var active = gesture!;
        if (active.Buttons != 0)
        {
            int down = ((MouseButtons & MouseButtons.Left) != 0 ? 1 : 0) | ((MouseButtons & MouseButtons.Right) != 0 ? 2 : 0);
            lostButtons = (active.Buttons & ~down) == 0 ? 0 : lostButtons + 1;
            if (!Capture || lostButtons > 5) { ReleaseInput(); return; }
        }
        var cursor = Cursor.Position;
        var point = PointToClient(cursor);
        if (!active.UpdatePointer(point, active.Buttons != 0 || OverPicture(cursor, point))) InputInterrupted();
        else if (lastInterruption != 0) InputReady();
    }

    protected override bool IsInputKey(Keys keyData) => Interactive || base.IsInputKey(keyData);

#if !TEAMBAR_PUBLIC_RELEASE
    internal void ViewMessageForTest(int msg, int key, int data)
    {
        if (session.ViewInputForTest == null || pid != Environment.ProcessId) throw new InvalidOperationException();
        var message = Message.Create(Handle, msg, key, data);
        InteractiveMessage(ref message);
    }
#endif

    private bool InteractiveMessage(ref Message m)
    {
        if (m.Msg is 0x0008 or 0x001F or 0x0231 or 0x007E or 0x02E0 ||
            m.Msg == 0x0215 && gesture?.Buttons > 0) ReleaseInput();
        if (m.Msg == 0x0010) { session.Dispose(); return true; }
        if (m.Msg == 0x00A1) return true; // The caption is fixed to this slot.
        if (m.Msg == 0x0021)
        {
            // Match normal EQ pass-through. The click that chooses a new
            // source belongs to that character alone, including its drag.
            activationPress = (int)((m.LParam.ToInt64() >> 16) & 0xffff);
            m.Result = 1;
            return true;
        }
        if (m.Msg is 0x100 or 0x101 or 0x104 or 0x105)
        {
            bool pressed = m.Msg is 0x100 or 0x104;
            long info = m.LParam.ToInt64();
            int key = (int)m.WParam;
            if (key is (int)Keys.LWin or (int)Keys.RWin ||
                (ModifierKeys & Keys.Alt) != 0 && key is (int)Keys.Tab or (int)Keys.F4 or (int)Keys.Space)
            {
                ReleaseInput();
                return false;
            }
            if (pressed && (info & (1L << 30)) != 0) return true;
            if (!GetInput(firstPress: true)) return true;
            int modifiers = ((ModifierKeys & Keys.Shift) != 0 ? 1 : 0) |
                ((ModifierKeys & Keys.Control) != 0 ? 2 : 0) | ((ModifierKeys & Keys.Alt) != 0 ? 4 : 0);
            int scan = (int)((info >> 16) & 0x7f) | ((info & 0x01000000) != 0 ? 128 : 0);
            if (key is (int)Keys.ShiftKey or (int)Keys.ControlKey or (int)Keys.Menu)
            {
                if (!pressed && !gesture!.Key(0, modifiers, false)) InputInterrupted();
            }
            else if (playable.Contains(scan) && !gesture!.Key(scan, modifiers, pressed)) InputInterrupted();
            return true;
        }
        if (m.Msg is < 0x0200 or > 0x020E) return false;
        int bit = m.Msg switch { 0x201 or 0x202 or 0x203 => 1, 0x204 or 0x205 or 0x206 => 2, _ => 0 };
        bool down = m.Msg is 0x201 or 0x203 or 0x204 or 0x206;
        bool wheel = m.Msg == 0x20A;
        long lp = m.LParam.ToInt64();
        var point = new Point((short)lp, (short)(lp >> 16));
        if (wheel) point = PointToClient(point);
        if (down && bit == 2 && (m.WParam.ToInt64() & 12) == 12)
        {
            ReleaseInput();
            session.Dispose();
            return true;
        }
        if ((down || wheel) && !displayedClient.Contains(point)) { activationPress = 0; return true; }
        if (!GetInput(down || wheel)) return true;
        var current = gesture!;
        if (bit != 0) { ViewButton(current, point, bit, down, false, GetMessageTime()); return true; }
        if (!current.Pointer(point, current.Buttons)) InputInterrupted();
        else if (wheel)
        {
            // Release 45's mouse queue has no wheel axis. Offer one ordinary
            // wheel message at the mapped position, never a global wheel event.
            if (!current.Flush() || !current.Pulse()) { InputInterrupted(); return true; }
            int x = sourceClient.Left + current.Location.X, y = sourceClient.Top + current.Location.Y;
            if (x is >= short.MinValue and <= short.MaxValue && y is >= short.MinValue and <= short.MaxValue &&
                Native.GetForegroundWindow() == Handle && GameViewWindows.Available(Source, pid))
                PostMessageW(Source, 0x020A, m.WParam, (nint)((y << 16) | (ushort)x));
        }
        return true;
    }

    [DllImport("user32.dll")] private static extern uint GetMessagePos();
    [DllImport("user32.dll")] private static extern uint GetMessageTime();
    [DllImport("user32.dll")] private static extern nint GetCapture();
    [DllImport("user32.dll")] private static extern bool PostMessageW(nint window, uint message, nint wparam, nint lparam);
}
