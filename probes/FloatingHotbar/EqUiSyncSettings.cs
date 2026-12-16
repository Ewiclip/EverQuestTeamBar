namespace TeamBar;

// These are the two client areas reviewed at save time. The window frame, monitor
// and desktop work area can all be different sizes from EQ's drawable client.
internal sealed record EqUiSyncSettings(int MaximizedWidth, int MaximizedHeight, int WindowedWidth, int WindowedHeight,
    bool SourceMaximized = false)
{
    internal EqUiLayoutBinding ForMode(string snapshotId, bool maximized) => maximized
        ? new(snapshotId, $"{MaximizedWidth}x{MaximizedHeight}", MaximizedWidth, MaximizedHeight)
        : new(snapshotId, "Windowed", WindowedWidth, WindowedHeight);

    // EQ can settle one pixel either side of the reviewed client area. Require
    // the original mode separately, and a completely stable rectangle while typing.
    internal static bool Fits(EqUiLayoutBinding binding, Size size) =>
        Math.Abs((long)size.Width - binding.Width) <= 1 && Math.Abs((long)size.Height - binding.Height) <= 1;

    internal void Validate(int? width, int? height)
    {
        var source = ForMode("", SourceMaximized);
        if (new[] { MaximizedWidth, MaximizedHeight, WindowedWidth, WindowedHeight }
                .Any(value => value is < 32 or > EqUiLayoutParser.MaximumCanvasDimension) ||
            width != source.Width || height != source.Height)
            throw new InvalidDataException("Check the windowed and maximized game client sizes before syncing.");
    }

    internal string Render(string text)
    {
        var source = ForMode("", SourceMaximized);
        Validate(source.Width, source.Height);
        var other = ForMode("", !SourceMaximized);
        string result = EqUiGameplayGeometry.Synchronize(text, source.LayoutKey, source.Width, source.Height,
            MaximizedWidth, MaximizedHeight, WindowedWidth, WindowedHeight);
        foreach (var mode in new[] { source, other })
        {
            var preview = EqUiGameplayGeometry.Preview(result, mode.LayoutKey, mode.Width, mode.Height);
            if (preview.HasErrors || !preview.HasUsableWindows)
                throw new InvalidDataException($"Check the {mode.LayoutKey} preview before syncing these layouts.");
            if (preview.Windows.FirstOrDefault(w => w.Offscreen && w.Visibility != EqUiWindowVisibility.Hidden) is { } outside)
                throw new InvalidDataException($"{outside.Label} is outside the {mode.LayoutKey} client area. Check the destination size.");
        }
        return result;
    }
}
