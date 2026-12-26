namespace TeamBar;

// EQ stores separate UI positions for the same client size in a maximized
// window and a restored window. Both values belong to the game, not its slot.
internal readonly record struct GameViewSourceUi(Size Client, bool Maximized, Size? MaximizedInset = null)
{
    // A maximized client is anchored to the work area of its monitor. Keep
    // the measured inset, including the caption, across monitor changes.
    internal static Size MeasureInset(Point clientOrigin, Point workOrigin) =>
        new(clientOrigin.X - workOrigin.X, clientOrigin.Y - workOrigin.Y);

    internal Rectangle? NaturalClient(Point workOrigin) =>
        Maximized && MaximizedInset is { } inset ? new Rectangle(workOrigin + inset, Client) : null;

    internal static GameViewResolution? Envelope(GameViewSourceUi?[] sources)
    {
        int width = 0, height = 0;
        foreach (var source in sources)
            if (source is { } ui)
            {
                width = Math.Max(width, ui.Client.Width);
                height = Math.Max(height, ui.Client.Height);
            }
        return width == 0 || height == 0 ? null : new(width, height);
    }

    internal Rectangle Inside(Rectangle area, Point workOrigin) =>
        NaturalClient(workOrigin) is { } client && area.Contains(client) ? client : new(
        area.Left + (area.Width - Client.Width) / 2,
        area.Top + (area.Height - Client.Height) / 2, Client.Width, Client.Height);

    internal static Rectangle[] FitViews(GameViewLayout layout, Rectangle[] cells, GameViewSourceUi?[] sources)
    {
        var result = cells.ToArray();
        if (!layout.MaintainAspectRatio) return result;
        int offset = 0;
        foreach (var screen in layout.ScreenPlans)
        {
            int end = offset + screen.Count;
            var slots = cells[offset..end];
            FitScreen(screen, slots, sources[offset..end].Select(s => s?.Client).ToArray(), layout.HideTitleBars);
            slots.CopyTo(result, offset);
            offset = end;
        }
        return result;
    }

    internal static void FitPreview(GameViewScreen screen, Rectangle[] cells, bool hideTitleBars,
        Func<int, GameViewResolution?> resolve)
    {
        var sources = new Size?[cells.Length];
        for (int i = 0; i < cells.Length; ++i)
            if (resolve(i) is { } size) sources[i] = new Size(size.Width, size.Height);
        FitScreen(screen, cells, sources, hideTitleBars);
    }

    // Edit, browse and live views use the same packing, including the actual
    // caption allowance. Keep saved slot bounds intact for future assignments.
    private static void FitScreen(GameViewScreen screen, Rectangle[] cells, Size?[] sources, bool hideTitleBars)
    {
        var sizes = sources.OfType<Size>().Distinct().ToArray();
        if (screen.Kind != GameViewKind.Custom && sizes.Length == 1)
        {
            GameViewScaledPreset.Arrange(cells, screen, cells.Aggregate(Rectangle.Union),
                new(sizes[0].Width, sizes[0].Height), true, 0, hideTitleBars);
            return;
        }
        for (int i = 0; i < cells.Length; ++i)
            if (sources[i] is { } source)
                cells[i] = FitCell(cells[i], source, hideTitleBars ? Size.Empty : GameViewScaledPreset.CaptionFrame(cells[i]));
    }

    internal static Rectangle FitCell(Rectangle cell, Size source, Size frame)
    {
        var size = GameViewScaledPreset.Fit(source, frame, cell.Size);
        return new Rectangle(cell.Left + (cell.Width - size.Width) / 2,
            cell.Top + (cell.Height - size.Height) / 2, size.Width, size.Height);
    }
}

internal sealed partial class GameViewPlacements
{
    internal GameViewSourceUi OriginalUi(nint window, int pid, long started)
    {
        var entry = entries.Find(e => e.Window == (long)window && e.Pid == pid && e.Started == started);
        if (entry?.OriginalClientSize is { } saved)
            return new GameViewSourceUi(saved, entry.OriginalPlacement.Maximized, entry.MaximizedClientInset);
        var client = ClientBounds(window, pid);
        bool maximized = IsZoomed(window);
        return new GameViewSourceUi(client.Size, maximized, maximized
            ? GameViewSourceUi.MeasureInset(client.Location, Screen.FromHandle(window).WorkingArea.Location) : null);
    }
}
