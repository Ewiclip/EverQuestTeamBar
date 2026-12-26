namespace TeamBar;

// All dimensions here are monitor-local pixels. Only the edited edge snaps.
// The other dimension always comes from the original, unrounded ratio.
internal static class GameViewCustomAspect
{
    private static int Scale(int value, int numerator, int denominator) =>
        (int)Math.Clamp(((long)value * numerator + denominator / 2) / denominator, 1, int.MaxValue);

    private static Size FromWidth(int width, GameViewResolution ratio) =>
        new(width, Scale(width, ratio.Height, ratio.Width));

    private static Size FromHeight(int height, GameViewResolution ratio) =>
        new(Scale(height, ratio.Width, ratio.Height), height);

    internal static Rectangle Fit(Rectangle available, GameViewResolution ratio)
    {
        // A size typed by height can round differently when recalculated from
        // width. Retain any pair already correct to the nearest pixel.
        long difference = (long)available.Width * ratio.Height - (long)available.Height * ratio.Width;
        if (Math.Abs(difference) <= Math.Max(ratio.Width, ratio.Height) / 2) return available;
        return InteractiveView.Fit(new Size(ratio.Width, ratio.Height), available);
    }

    internal static Size Resize(Size current, Size available, GameViewResolution ratio, bool byWidth, int value,
        Size frame = default)
    {
        // The edit fields and handles refer to outer edges. Only the client
        // area scales, so keep any caption and borders at their native size.
        int minWidth = Math.Max(1, Math.Min(current.Width, 320) - frame.Width);
        int minHeight = Math.Max(1, Math.Min(current.Height, 240) - frame.Height);
        available -= frame;
        value -= byWidth ? frame.Width : frame.Height;
        var result = byWidth ? FromWidth(Math.Max(value, minWidth), ratio) : FromHeight(Math.Max(value, minHeight), ratio);
        if (result.Width < minWidth) result = FromWidth(minWidth, ratio);
        if (result.Height < minHeight) result = FromHeight(minHeight, ratio);
        if (result.Width > available.Width || result.Height > available.Height)
            return Fit(new Rectangle(Point.Empty, available), ratio).Size + frame;
        return result + frame;
    }

    internal static Rectangle Place(Rectangle bounds, Size size, Size canvas) =>
        new(Math.Min(bounds.X, canvas.Width - size.Width), Math.Min(bounds.Y, canvas.Height - size.Height),
            size.Width, size.Height);
}
