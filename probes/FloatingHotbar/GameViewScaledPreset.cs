using System.Runtime.InteropServices;

// A projected tile has an aspect-constrained client and, optionally, an
// unscaled Windows frame. Pack the resulting windows, not the letterboxes.
internal static class GameViewScaledPreset
{
    internal static void Arrange(Rectangle[] slots, GameViewScreen screen, Rectangle bounds,
        TeamBar.GameViewResolution resolution, bool match, int master, bool hideTitleBars)
    {
        var source = new Size(resolution.Width, resolution.Height);
        var frame = hideTitleBars ? Size.Empty : CaptionFrame(bounds);
        if (!match)
        {
            // All other slots are native EQ windows, including those on other displays.
            var cell = slots[master];
            var size = Fit(source, frame, cell.Size);
            slots[master] = new(cell.X + (cell.Width - size.Width) / 2, cell.Y + (cell.Height - size.Height) / 2,
                size.Width, size.Height);
        }
        else if (screen.Kind == GameViewKind.Stacked)
            Array.Fill(slots, TeamBar.GameViewSourceUi.FitCell(bounds, source, frame));
        else if (screen.Kind == GameViewKind.MainStrip)
            Strip(slots, screen.Edge, bounds, source, frame);
        else if (screen.Kind == GameViewKind.Corner)
        {
            var main = Fit(source, frame, slots[0].Size);
            var small = Fit(source, frame, slots[1].Size);
            slots[0] = new(bounds.Location, main);
            for (int i = 1; i < slots.Length; i++)
                slots[i] = new(new Point(bounds.X + (i - 1) * small.Width, slots[0].Bottom), small);
        }
        else
            Grid(slots, screen.Kind, bounds, source, frame);
    }

    internal static Size Fit(Size source, Size frame, Size available)
    {
        var client = TeamBar.InteractiveView.Fit(source, new Rectangle(Point.Empty, available - frame));
        if (client.IsEmpty)
            throw new ArgumentOutOfRangeException(nameof(available), "The selected display is too small for this arrangement.");
        // Account for rounding when the compositor fits again in the smaller client.
        return TeamBar.InteractiveView.Fit(source, client).Size + frame;
    }

    private static void Strip(Rectangle[] slots, GameViewEdge edge, Rectangle bounds, Size source, Size frame)
    {
        // Work in rows, transposing the entire calculation for left/right strips.
        bool vertical = edge is GameViewEdge.Left or GameViewEdge.Right;
        Size Orient(Size size) => vertical ? new(size.Height, size.Width) : size;
        Rectangle Place(int x, int y, Size size) =>
            new(new Point(bounds.Left + (vertical ? y : x), bounds.Top + (vertical ? x : y)), Orient(size));
        source = Orient(source);
        frame = Orient(frame);
        var area = Orient(bounds.Size);
        int count = slots.Length - 1;

        // Keep the preset's proportions when possible. If width limits one
        // row, give the other row its unused height before centering the pair.
        int preferred = frame.Height + (area.Height - 2 * frame.Height) / Math.Max(3, count);
        var largest = Fit(source, frame, area);
        var preview = Fit(source, frame, new(area.Width / count, Math.Max(preferred, area.Height - largest.Height)));
        var main = Fit(source, frame, new(area.Width, area.Height - preview.Height));
        bool first = edge is GameViewEdge.Left or GameViewEdge.Top;
        int y = (area.Height - main.Height - preview.Height) / 2;
        slots[0] = Place((area.Width - main.Width) / 2, y + (first ? preview.Height : 0), main);
        int start = (area.Width - count * preview.Width) / 2;
        for (int i = 1; i < slots.Length; i++)
            slots[i] = Place(start + (i - 1) * preview.Width, y + (first ? 0 : main.Height), preview);
    }

    private static void Grid(Rectangle[] slots, GameViewKind kind, Rectangle bounds, Size source, Size frame)
    {
        int count = slots.Length;
        int Rows(int cols) => (count + cols - 1) / cols;
        Size Cell(int cols) => Fit(source, frame, new(bounds.Width / cols, bounds.Height / Rows(cols)));
        int columns = kind switch { GameViewKind.Rows => 1, GameViewKind.Grid => (count + 1) / 2, _ => count };
        var size = Cell(columns);
        // For five or six clients the transposed grid can yield larger views.
        if (kind == GameViewKind.Grid && columns == 3 && bounds.Height / 3 > frame.Height)
        {
            var tall = Cell(2);
            if (tall.Width > size.Width) (columns, size) = (2, tall);
        }
        int y = bounds.Y + (bounds.Height - Rows(columns) * size.Height) / 2;
        for (int i = 0; i < count; i++)
        {
            int row = i / columns;
            int inRow = Math.Min(columns, count - row * columns);
            int x = bounds.X + (bounds.Width - inRow * size.Width) / 2;
            slots[i] = new(new Point(x + i % columns * size.Width, y + row * size.Height), size);
        }
    }

    // Match GameViewTile's fixed caption and tool-window style at the
    // destination DPI, which can differ from the editor's own monitor.
    internal static Size CaptionFrame(Rectangle bounds)
    {
        const uint caption = 0x00C00000, toolWindow = 0x80;
        nint display = MonitorFromPoint(new(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2), 2);
        if (GetDpiForMonitor(display, 0, out uint dpi, out _) != 0) dpi = 96;
        Rect frame = default;
        if (!AdjustWindowRectExForDpi(ref frame, caption, false, toolWindow, dpi))
            throw new InvalidOperationException("Windows could not measure the scaled tile title bar.");
        return new(frame.Right - frame.Left, frame.Bottom - frame.Top);
    }

    [StructLayout(LayoutKind.Sequential)] private struct Rect { internal int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern nint MonitorFromPoint(Point point, uint flags);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(nint monitor, int type, out uint x, out uint y);
    [DllImport("user32.dll")] private static extern bool AdjustWindowRectExForDpi(ref Rect rect, uint style,
        bool menu, uint extendedStyle, uint dpi);
}
