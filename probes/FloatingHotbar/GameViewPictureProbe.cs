using System.Numerics;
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
    private const uint AllSamples = 0xffff;

    internal static GameViewPictureObservation Read(nint expectedWindow, int pid, Rectangle screenClient)
    {
        int savedError = Marshal.GetLastPInvokeError();
        nint dc = 0, memoryDc = 0, bitmap = 0, previousBitmap = 0;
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
            // A dock or status strip can obscure one part of a projected picture.
            // Keep the original all-or-nothing rule for external/native windows.
            bool tile = pid == Environment.ProcessId && Control.FromHandle(expectedWindow) is GameViewTile;
            uint visible = VisibleSamples(expectedWindow, points);
            if (!ReliableCoverage(visible, tile))
                return Unknown($"Insufficient uncovered samples ({BitOperations.PopCount(visible)} of 16) or stacking order unavailable.");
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
            if (!Usable(expectedWindow, pid)) return Unknown("Window ownership changed.");
            visible &= OwnedSamples(expectedWindow, points, visible);
            if (!ReliableCoverage(visible, tile)) return Unknown("Too few samples belong to the expected window.");
            if (tile && visible != AllSamples && !ClipToSamples(memoryDc, points, visible))
                return Unknown("Could not isolate the uncovered samples.");
            // Copy the smallest rectangle containing the exact sample locations
            // once. Repeated screen GetPixel calls each incur a GPU readback.
            // This temporary top-down DIB is capped at 16 MiB and never saved.
            const uint copyVisiblePixels = 0x00CC0020 | 0x40000000; // SRCCOPY | CAPTUREBLT
            if (!BitBlt(memoryDc, 0, 0, captureWidth, captureHeight, dc, left, top, copyVisiblePixels) || !GdiFlush())
                return Unknown("Windows could not read visible pixels.");
            // WindowFromPoint omits disabled windows. This second conservative
            // z-order check also rejects disabled, transparent and owned overlays.
            // Only read positions verified on both sides of the copy.
            if (!Usable(expectedWindow, pid) || !ClientBounds(expectedWindow, out var currentClient) ||
                currentClient != initialClient)
                return Unknown("Window geometry or visibility changed during the observation.");
            visible &= OwnedSamples(expectedWindow, points, visible);
            visible &= VisibleSamples(expectedWindow, points);
            if (!ReliableCoverage(visible, tile)) return Unknown("Too few samples remained visible.");
            Span<uint> samples = stackalloc uint[GridSide * GridSide];
            for (int i = 0; i < points.Length; i++)
            {
                if ((visible & (1u << i)) == 0) continue;
                var point = points[i];
                int offset = checked((point.Y - top) * stride + (point.X - left) * sizeof(int));
                samples[i] = unchecked((uint)Marshal.ReadInt32(pixels, offset));
            }
            return ClassifyGrid(samples, visible);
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

        GameViewPictureObservation Unknown(string reason) => new(GameViewPictureKind.Unknown, 0, reason);
    }

    // Partial observations must include at least half the grid and every
    // quadrant. A narrow strip of sky or a single black corner is inconclusive.
    internal static bool ReliableCoverage(uint mask, bool tile) => mask == AllSamples ||
        tile && (mask & ~AllSamples) == 0 && BitOperations.PopCount(mask) >= 8 &&
        (mask & 0x0033) != 0 && (mask & 0x00cc) != 0 && (mask & 0x3300) != 0 && (mask & 0xcc00) != 0;

    // Classify the same fixed row-major sample grid already read from the DIB.
    // An old render surface can occupy only one half of an otherwise black
    // client. Any colored pixel alone must not hide that diagnostic pattern.
    // This still cannot distinguish a damaged frame from a legitimate scene.
    internal static GameViewPictureObservation ClassifyGrid(ReadOnlySpan<uint> samples, uint visible = AllSamples)
    {
        if (samples.Length != GridSide * GridSide)
            throw new ArgumentException("Picture observations require a four-by-four sample grid.", nameof(samples));
        if (!ReliableCoverage(visible, tile: true))
            return new(GameViewPictureKind.Unknown, 0, "Too few uncovered samples across the picture.");
        int count = BitOperations.PopCount(visible);
        uint dark = 0;
        for (int index = 0; index < samples.Length; index++)
        {
            if ((visible & (1u << index)) == 0) continue;
            uint color = samples[index];
            if ((color & 0xff) <= 3 && ((color >> 8) & 0xff) <= 3 && ((color >> 16) & 0xff) <= 3)
                dark |= 1u << index;
        }
        if (dark == visible)
            return new(GameViewPictureKind.Dark, count, "All visible samples were near black. Frame freshness is unknown.");
        bool DarkHalf(uint half) => (dark & half) == (visible & half) && BitOperations.PopCount(visible & half) >= 4;
        if (DarkHalf(0x3333) || DarkHalf(0xcccc) || DarkHalf(0x00ff) || DarkHalf(0xff00))
            return new(GameViewPictureKind.PartialDark, count,
                "Visible samples on one half were near black with color opposite. Frame freshness is unknown.");
        return new(GameViewPictureKind.Content, count, "Visible samples contained color. Frame freshness is unknown.");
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

    private static uint OwnedSamples(nint window, Point[] points, uint mask)
    {
        for (int i = 0; i < points.Length; i++)
            if ((mask & (1u << i)) != 0 && RootAt(points[i]) != window) mask &= ~(1u << i);
        return mask;
    }

    private static uint VisibleSamples(nint expectedWindow, Point[] points)
    {
        bool found = false;
        uint mask = AllSamples;
        int windows = 0;
        EnumWindows((window, _) =>
        {
            if (++windows > MaximumWindows) return false;
            if (window == expectedWindow) { found = true; return false; }
            if (!IsWindowVisible(window) || IsIconic(window)) return true;
            if (!GetWindowRect(window, out var bounds)) return false;
            for (int i = 0; i < points.Length; i++)
                if (points[i].X >= bounds.Left && points[i].Y >= bounds.Top &&
                    points[i].X < bounds.Right && points[i].Y < bounds.Bottom) mask &= ~(1u << i);
            return mask != 0;
        }, 0);
        return found ? mask : 0;
    }

    // Limit the destination of the single readback to the verified points
    // when a window overlaps the grid. This DC is local to the observation.
    private static bool ClipToSamples(nint dc, Point[] points, uint visible)
    {
        int left = points[0].X, top = points[0].Y;
        int width = points[^1].X - left + 1, height = points[^1].Y - top + 1;
        for (int i = 1; i < GridSide; i++)
        {
            int x = points[i - 1].X - left + 1, nextX = points[i].X - left;
            int y = points[(i - 1) * GridSide].Y - top + 1, nextY = points[i * GridSide].Y - top;
            if (x < nextX && ExcludeClipRect(dc, x, 0, nextX, height) == 0) return false;
            if (y < nextY && ExcludeClipRect(dc, 0, y, width, nextY) == 0) return false;
        }
        for (int i = 0; i < points.Length; i++)
        {
            if ((visible & (1u << i)) != 0) continue;
            int x = points[i].X - left, y = points[i].Y - top;
            if (ExcludeClipRect(dc, x, y, x + 1, y + 1) == 0) return false;
        }
        return true;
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
    [DllImport("gdi32.dll")] private static extern int ExcludeClipRect(nint dc, int left, int top, int right, int bottom);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint bitmap);
}
