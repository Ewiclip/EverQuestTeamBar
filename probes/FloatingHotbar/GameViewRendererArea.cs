namespace TeamBar;

// Keep the full EQ client on the same output as the starred view. Its backing
// window can cover the renderer without obscuring a neighboring desktop.
internal static class GameViewRendererArea
{
    internal static Rectangle Resolve(GameViewResolution size, Rectangle slot, IEnumerable<Rectangle> monitors,
        GameViewSourceUi?[]? preserved = null, Point? workOrigin = null)
    {
        var displays = monitors.Where(m => m.Width > 0 && m.Height > 0).Distinct().ToArray();
        if (displays.Length == 0)
            throw new InvalidOperationException("Connect the master display before scaling EQ windows.");

        var display = displays.OrderByDescending(m => Area(m, slot)).ThenBy(m => Distance(m, slot))
            .ThenBy(m => m.Top).ThenBy(m => m.Left).First();
        // A maximized client starts below the caption, not at the origin of
        // the monitor. Windows can snap it back when asked to move a few pixels.
        // Cover its natural position so no move or UI reload is needed.
        if (preserved != null)
        {
            var anchor = preserved.Select(s => s?.NaturalClient(workOrigin ?? display.Location)).OfType<Rectangle>()
                .Where(display.Contains).OrderByDescending(r => (long)r.Width * r.Height)
                .ThenBy(r => r.Top).ThenBy(r => r.Left).FirstOrDefault();
            if (!anchor.IsEmpty) slot = anchor;
        }
        int x = Math.Clamp(slot.Left + (slot.Width - size.Width) / 2, display.Left, Math.Max(display.Left, display.Right - size.Width));
        int y = Math.Clamp(slot.Top + (slot.Height - size.Height) / 2, display.Top, Math.Max(display.Top, display.Bottom - size.Height));
        var preferred = new Rectangle(x, y, size.Width, size.Height);
        bool Clear(Rectangle candidate) => !displays.Any(m => m != display && m.IntersectsWith(candidate));
        if (Clear(preferred)) return preferred;

        // An oversized client can extend beyond the desktop. Overlap changes
        // slope at display edges, so try both alignments there on each axis.
        // Never trade most of the available overlap for a sliver of the game.
        var xs = Origins(displays.SelectMany(m => new[] { m.Left, m.Right }), size.Width, x);
        var ys = Origins(displays.SelectMany(m => new[] { m.Top, m.Bottom }), size.Height, y);
        var options = from left in xs
                      from top in ys
                      select new Rectangle(left, top, size.Width, size.Height);
        long available = Area(display, preferred);
        var best = options.Where(r => Clear(r) && Area(display, r) * 2 >= available)
            .OrderByDescending(r => Area(display, r))
            .ThenByDescending(r => r.Top >= display.Top)
            .ThenByDescending(r => r.Left >= display.Left)
            .ThenBy(r => Math.Abs((long)r.Left - x) + Math.Abs((long)r.Top - y))
            .FirstOrDefault();
        if (best.IsEmpty)
            throw new InvalidOperationException("The master resolution would cover another screen. Choose a smaller resolution or move the master to an outside display.");
        return best;
    }

    private static int[] Origins(IEnumerable<int> edges, int length, int preferred) =>
        edges.SelectMany(edge => new[] { edge, edge - length }).Append(preferred).Distinct().Order().ToArray();

    private static long Area(Rectangle a, Rectangle b)
    {
        var overlap = Rectangle.Intersect(a, b);
        return (long)overlap.Width * overlap.Height;
    }

    private static double Distance(Rectangle a, Rectangle b)
    {
        double dx = Math.Max(0, Math.Max(a.Left, b.Left) - (double)Math.Min(a.Right, b.Right));
        double dy = Math.Max(0, Math.Max(a.Top, b.Top) - (double)Math.Min(a.Bottom, b.Bottom));
        return dx * dx + dy * dy;
    }
}
