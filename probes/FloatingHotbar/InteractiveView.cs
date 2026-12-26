using TeamBar.InputVirtualization;

namespace TeamBar;

// One view describes one placement. Multiple source rectangles, including
// overlapping crops of the same client, can be composed in one destination.
// The owner holds one registration per placement and only one input capture.
internal sealed record InteractiveView
{
    internal nint Source { get; }
    internal int Pid { get; }
    internal Size ClientSize { get; }
    internal Rectangle Region { get; }
    internal Rectangle Display { get; }
    private readonly InputSurface surface;

    internal InteractiveView(nint source, int pid, Size clientSize, Rectangle region, Rectangle available,
        bool maintainAspectRatio = true)
    {
        if (clientSize.Width is < 2 or > 32768 || clientSize.Height is < 2 or > 32768 ||
            !new Rectangle(Point.Empty, clientSize).Contains(region) || region.Width < 2 || region.Height < 2)
            throw new ArgumentException("The view is outside the source client.");
        Source = source;
        Pid = pid;
        ClientSize = clientSize;
        Region = region;
        Display = maintainAspectRatio ? Fit(region.Size, available) : available;
        surface = new(source.ToInt64(), pid, 1, 1, Display, region.Size, region.Location);
        if (!surface.Valid) throw new InvalidOperationException("The slot is too small for a scaled view.");
    }

    internal static Rectangle Fit(Size source, Rectangle available)
    {
        if (available.Width <= 0 || available.Height <= 0 || source.Width <= 0 || source.Height <= 0)
            return Rectangle.Empty;
        double scale = Math.Min((double)available.Width / source.Width, (double)available.Height / source.Height);
        int w = Math.Max(1, (int)Math.Round(source.Width * scale, MidpointRounding.AwayFromZero));
        int h = Math.Max(1, (int)Math.Round(source.Height * scale, MidpointRounding.AwayFromZero));
        return new(available.X + (available.Width - w) / 2, available.Y + (available.Height - h) / 2, w, h);
    }

    internal Rectangle SourceCrop(Rectangle clientCrop)
    {
        if (clientCrop.Size != ClientSize) throw new InvalidOperationException("The game client changed size.");
        return new(clientCrop.Left + Region.X, clientCrop.Top + Region.Y, Region.Width, Region.Height);
    }

    internal bool Map(Point location, bool captured, out Point client)
    {
        client = default;
        if (!surface.TryNormalize(location, captured, out var point)) return false;
        client = surface.ClientToVirtualScreen(surface.LogicalPoint(point));
        return true;
    }
}

// A gesture stays associated with its original placement. Moving between
// regions during a drag must never change its source or strand a release.
internal sealed class InteractiveGesture(InteractiveView view, IInteractiveViewInput input) : IDisposable
{
    private readonly HashSet<int> held = [];
    private readonly List<(uint Time, int Edge, bool Raw)> unpaired = [];
    private int dx, dy;
    private bool pending;
    private Point location;
    internal int Buttons { get; private set; }
    internal Point Location => location;

    // Raw input and WM_* can arrive in either order. A fast tap can even have
    // both device edges queued before Windows dispatches its first WM_*.
    // Pair matching edges using their message time, never the processing time.
    // State alone would replay the entire tap when its second copy arrived.
    internal bool AcceptButton(int bit, bool down, bool raw, uint messageTime)
    {
        int edge = down ? bit : -bit;
        for (int i = 0; i < unpaired.Count; i++)
        {
            var other = unpaired[i];
            if (other.Raw == raw || other.Edge != edge ||
                unchecked((int)(messageTime - other.Time)) is < -16 or > 16) continue;
            unpaired.RemoveAt(i);
            return false;
        }
        if (unpaired.Count == 12) unpaired.RemoveAt(0);
        unpaired.Add((messageTime, edge, raw));
        return ((Buttons & bit) == 0) == down;
    }

    private bool activationDrag;
    internal bool Pointer(Point point, int mask, bool activating = false)
    {
        if (!view.Map(point, Buttons != 0, out var client)) { LeavePicture(); return true; }
        bool edge = mask != Buttons;
        pending |= location != client || !positionKnown;
        location = client;
        positionKnown = true;
        if (!edge) return true;
        // Deliver the last physical motion at this edge's mapped point, still
        // under the old buttons. A hover must not turn into camera movement,
        // and a final drag must not arrive after its release.
        if (Buttons == 0) activationDrag = activating;
        if ((Buttons != 0 || dx != 0 || dy != 0) && !Flush()) return false;
        pending = true;
        Buttons = mask;
        if (!Flush()) return false;
        if (mask == 0) activationDrag = false;
        return true;
    }

    private bool positionKnown;
    private void LeavePicture()
    {
        if (Buttons != 0) return;
        positionKnown = pending = false;
        dx = dy = 0;
    }

    // EQ consumes relative movement while hovering as well as dragging.
    // The cursor location scales with the picture, device units do not.
    internal void Raw(RawMouse packet, Point point, bool overViewer)
    {
        if (packet.Absolute || packet.X == 0 && packet.Y == 0) return;
        if ((Buttons == 0 && !overViewer) || !view.Map(point, Buttons != 0, out var client))
        {
            LeavePicture();
            return;
        }
        location = client;
        positionKnown = true;
        dx += packet.X;
        dy += packet.Y;
        pending = true;
    }
    internal int HoverPackets { get; private set; }
    internal bool Flush()
    {
        if (!pending) return true;
        pending = false;
        bool ok = input.Pointer(location, Buttons, dx, dy, activationDrag);
        if (ok && Buttons == 0 && (dx != 0 || dy != 0)) HoverPackets++;
        dx = dy = 0;
        return ok;
    }
    internal bool Pulse(bool outsidePicture = false) => Flush() && input.Pulse(activationDrag || outsidePicture && Buttons == 0);

    // A captured drag still owns its release over another window or a margin.
    internal bool UpdatePointer(Point point, bool overViewer)
    {
        if (Buttons == 0 && (!overViewer || !view.Display.Contains(point)))
        {
            LeavePicture();
            return Pulse(outsidePicture: true);
        }
        return Pointer(point, Buttons) && Pulse();
    }
    internal bool Key(int scan, int modifiers, bool down)
    {
        if (scan != 0 && !(down ? held.Add(scan) : held.Remove(scan))) return true;
        return input.Key(scan, modifiers, down);
    }
    public void Dispose() => input.Dispose();
}
