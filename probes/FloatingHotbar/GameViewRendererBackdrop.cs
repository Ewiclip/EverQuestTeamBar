namespace TeamBar;

// A single opaque, non-activating surface between the full-resolution clients
// and the playable tiles. Keep the native sources on an actual display so
// they continue to supply DWM with full pictures, including between clicks.
internal sealed class GameViewRendererBackdrop : Control
{
    internal GameViewRendererBackdrop()
    {
        SetStyle(ControlStyles.Selectable, false);
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.Opaque, true);
        GameViewWindows.TrackProjection(this);
        GameViewWindows.ConfigureTile(Handle);
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var p = base.CreateParams;
            p.Parent = 0;
            p.Style = unchecked((int)0x80000000); // WS_POPUP, initially hidden
            p.ExStyle = 0x08000000 | 0x80; // WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW
            return p;
        }
    }

    protected override void OnPaint(PaintEventArgs e) => e.Graphics.Clear(Color.FromArgb(17, 25, 33));

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x0021) { m.Result = 4; return; } // MA_NOACTIVATEANDEAT
        base.WndProc(ref m);
    }
}
