using System.Runtime.InteropServices;

namespace TeamBar;

internal enum GameViewPictureKind { Unknown, Dark, Content, PartialDark }
internal readonly record struct GameViewPictureObservation(GameViewPictureKind Kind, int Samples, string Reason);

// A small observation of visible desktop pixels, not a capture of the game's
// hidden render surface. Dark/PartialDark can be legitimate game scenes; Content
// can be an old frame. No result proves that EQ has presented a fresh frame.
// Callers bound when this runs. No image or pixel values are retained or logged.
internal static class GameViewPictureProbe
{
    private const int GridSide = 4, MaximumWindows = 512, MaximumCapturePixels = 4 * 1024 * 1024;

    internal static GameViewPictureObservation Read(nint expectedWindow, int pid, Rectangle screenClient)
    {
        int savedError = Marshal.GetLastPInvokeError();
        nint dc = 0, memoryDc = 0, bitmap = 0, previousBitmap = 0;
        int sampled = 0;
        try
        {
            if (!Usable(expectedWindow, pid) || !ClientBounds(expectedWindow, out var initialClient) ||
                !ContainsClient(initialClient, screenClient))
                return Unknown("Source is unavailable or its client bounds changed.");
            var displays = Screen.AllScreens.Select(screen => screen.Bounds).ToArray();
            var points = new Point[GridSide * GridSide];
            for (int row = 0; row < GridSide; row++)
                for (int column = 0; column < GridSide; column++)
                {
                    long x = screenClient.X + (long)(column + 1) * screenClient.Width / (GridSide + 1);
                    long y = screenClient.Y + (long)(row + 1) * screenClient.Height / (GridSide + 1);
                    if (x is < int.MinValue or > int.MaxValue || y is < int.MinValue or > int.MaxValue)
                        return Unknown("Sample coordinates are outside the desktop range.");
                    var point = new Point((int)x, (int)y);
                    if (!displays.Any(display => display.Contains(point)))
                        return Unknown("A sample is outside the connected displays.");
                    points[row * GridSide + column] = point;
                }
            if (!Uncovered(expectedWindow, points))
                return Unknown("The sampled area is covered or its stacking order is unavailable.");
            int left = points[0].X, top = points[0].Y;
            long width = (long)points[^1].X - left + 1, height = (long)points[^1].Y - top + 1;
            if (width <= 0 || height <= 0 || width > MaximumCapturePixels ||
                height > MaximumCapturePixels || width * height > MaximumCapturePixels)
                return Unknown("The sampled area exceeds the bounded observation size.");
            int captureWidth = checked((int)width), captureHeight = checked((int)height);
            int stride = checked(captureWidth * sizeof(int));
            int bytes = checked(stride * captureHeight);
            dc = GetDC(0);
            if (dc == 0) return Unknown("The desktop device context is unavailable.");
            memoryDc = CreateCompatibleDC(dc);
            if (memoryDc == 0) return Unknown("The observation device context is unavailable.");
            var information = new BitmapInfo
            {
                Header = new()
                {
                    Size = (uint)Marshal.SizeOf<BitmapInfoHeader>(), Width = captureWidth, Height = -captureHeight,
                    Planes = 1, BitCount = 32, SizeImage = checked((uint)bytes)
                }
            };
            bitmap = CreateDIBSection(dc, ref information, 0, out var pixels, 0, 0);
            if (bitmap == 0 || pixels == 0) return Unknown("The observation bitmap is unavailable.");
            previousBitmap = SelectObject(memoryDc, bitmap);
            if (previousBitmap == 0 || previousBitmap == -1)
                return Unknown("The observation bitmap could not be selected.");
            foreach (var point in points)
                if (!Usable(expectedWindow, pid) || RootAt(point) != expectedWindow)
                    return Unknown("A sample is covered or window ownership changed.");
            // Copy the smallest rectangle containing the exact sample locations
            // once. Repeated screen GetPixel calls each incur a GPU readback.
            // This temporary top-down DIB is capped at 16 MiB and never saved.
            const uint copyVisiblePixels = 0x00CC0020 | 0x40000000; // SRCCOPY | CAPTUREBLT
            if (!BitBlt(memoryDc, 0, 0, captureWidth, captureHeight, dc, left, top, copyVisiblePixels) || !GdiFlush())
                return Unknown("Windows could not read visible pixels.");
            foreach (var point in points)
                if (!Usable(expectedWindow, pid) || RootAt(point) != expectedWindow)
                    return Unknown("A sample became covered or window ownership changed.");
            Span<uint> samples = stackalloc uint[GridSide * GridSide];
            foreach (var point in points)
            {
                int offset = checked((point.Y - top) * stride + (point.X - left) * sizeof(int));
                samples[sampled++] = unchecked((uint)Marshal.ReadInt32(pixels, offset));
            }
            // WindowFromPoint omits disabled windows. This second conservative
            // z-order check also rejects disabled, transparent and owned overlays
            // instead of mistaking their visible pixels for the game's picture.
            if (!Usable(expectedWindow, pid) || !ClientBounds(expectedWindow, out var currentClient) ||
                currentClient != initialClient ||
                !Uncovered(expectedWindow, points))
                return Unknown("Window geometry or visibility changed during the observation.");
            return ClassifyGrid(samples);
        }
        catch (Exception error) when (error is ExternalException or InvalidOperationException or ArgumentException or OverflowException)
        {
            return Unknown("Visible pixels could not be observed.");
        }
        finally
        {
            if (memoryDc != 0 && previousBitmap != 0 && previousBitmap != -1) SelectObject(memoryDc, previousBitmap);
            if (memoryDc != 0) DeleteDC(memoryDc);
            if (bitmap != 0) DeleteObject(bitmap);
            if (dc != 0) ReleaseDC(0, dc);
            Marshal.SetLastPInvokeError(savedError);
        }

        GameViewPictureObservation Unknown(string reason) => new(GameViewPictureKind.Unknown, sampled, reason);
    }

    // Classify the same fixed row-major sample grid already read from the DIB.
    // An old render surface can occupy only one half of an otherwise black
    // client. Any colored pixel alone must not hide that diagnostic pattern.
    // This still cannot distinguish a damaged frame from a legitimate scene.
    internal static GameViewPictureObservation ClassifyGrid(ReadOnlySpan<uint> samples)
    {
        if (samples.Length != GridSide * GridSide)
            throw new ArgumentException("Picture observations require a four-by-four sample grid.", nameof(samples));
        uint dark = 0;
        for (int index = 0; index < samples.Length; index++)
        {
            uint color = samples[index];
            if ((color & 0xff) <= 3 && ((color >> 8) & 0xff) <= 3 && ((color >> 16) & 0xff) <= 3)
                dark |= 1u << index;
        }
        if (dark == 0xffff)
            return new(GameViewPictureKind.Dark, samples.Length,
                "All visible samples were near black; this does not prove a failed redraw.");
        // Each mask covers two complete columns or rows. All-black grids were
        // handled above, so a matching half has color somewhere opposite it.
        if ((dark & 0x3333) == 0x3333 || (dark & 0xcccc) == 0xcccc ||
            (dark & 0x00ff) == 0x00ff || (dark & 0xff00) == 0xff00)
            return new(GameViewPictureKind.PartialDark, samples.Length,
                "One half of the visible sample grid was near black with color opposite it; this does not prove a failed redraw.");
        return new(GameViewPictureKind.Content, samples.Length,
            "Visible samples contained color; frame freshness is unknown.");
    }

    private static bool Usable(nint window, int pid) => GameViewWindows.Available(window, pid) &&
        GetAncestor(window, 2) == window;

    private static bool ClientBounds(nint window, out Rectangle bounds)
    {
        bounds = Rectangle.Empty;
        if (!GetClientRect(window, out var client) || client.Right <= 0 || client.Bottom <= 0) return false;
        var origin = Point.Empty;
        if (!ClientToScreen(window, ref origin)) return false;
        bounds = new(origin, new Size(client.Right, client.Bottom));
        return true;
    }

    private static bool ContainsClient(Rectangle bounds, Rectangle crop) =>
        crop.Width >= GridSide + 1 && crop.Height >= GridSide + 1 &&
        crop.X >= bounds.X && crop.Y >= bounds.Y &&
        (long)crop.X + crop.Width <= (long)bounds.X + bounds.Width &&
        (long)crop.Y + crop.Height <= (long)bounds.Y + bounds.Height;

    private static nint RootAt(Point point) => GetAncestor(WindowFromPoint(point), 2);

    private static bool Uncovered(nint expectedWindow, Point[] points)
    {
        bool found = false, blocked = false;
        int windows = 0;
        EnumWindows((window, _) =>
        {
            if (++windows > MaximumWindows) { blocked = true; return false; }
            if (window == expectedWindow) { found = true; return false; }
            if (!IsWindowVisible(window) || IsIconic(window)) return true;
            if (!GetWindowRect(window, out var bounds)) { blocked = true; return false; }
            if (points.Any(point => point.X >= bounds.Left && point.Y >= bounds.Top &&
                point.X < bounds.Right && point.Y < bounds.Bottom)) { blocked = true; return false; }
            return true;
        }, 0);
        return found && !blocked;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { internal int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        internal uint Size;
        internal int Width, Height;
        internal ushort Planes, BitCount;
        internal uint Compression, SizeImage;
        internal int XPelsPerMeter, YPelsPerMeter;
        internal uint ColorsUsed, ColorsImportant;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo { internal BitmapInfoHeader Header; internal uint Colors; }
    private delegate bool EnumWindowsCallback(nint window, nint parameter);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsCallback callback, nint parameter);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint window);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint window, out Rect rect);
    [DllImport("user32.dll")] private static extern bool GetClientRect(nint window, out Rect rect);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(nint window, ref Point point);
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint window, uint flags);
    [DllImport("user32.dll")] private static extern nint WindowFromPoint(Point point);
    [DllImport("user32.dll")] private static extern nint GetDC(nint window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint window, nint dc);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] private static extern nint CreateDIBSection(nint dc, ref BitmapInfo information,
        uint usage, out nint pixels, nint section, uint offset);
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint dc, nint bitmap);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(nint destination, int x, int y, int width, int height,
        nint source, int sourceX, int sourceY, uint operation);
    [DllImport("gdi32.dll")] private static extern bool GdiFlush();
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint bitmap);
}
