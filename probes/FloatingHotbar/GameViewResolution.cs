namespace TeamBar;

// EQ's client pixels, independent of the screen slot and of Windows display scaling.
internal sealed record GameViewResolution(int Width, int Height)
{
    internal const string RangeHint = "Enter a width from 640 to 8192 and a height from 360 to 8192 pixels.";
    internal bool Valid => Width is >= 640 and <= 8192 && Height is >= 360 and <= 8192;
    public override string ToString() => $"{Width} × {Height}";
}

// A scaled character's visible slot identifies the monitor. EQ's own client area
// supplies the resolution, even when the native window is parked off screen.
internal sealed record GameViewClientResolution(string Character, Rectangle Visible, GameViewResolution Size)
{
    internal GameViewWindow? Window { get; init; }
    // The resolution picker still labels the actual current size. The
    // Preserve preview follows the same pre-layout size used on Apply.
    internal GameViewResolution? PreservedSize { get; init; }

    internal static GameViewResolution? ForSlot(GameViewClientResolution[] clients, string character, GameViewWindow? window)
    {
        // A reconnected character can have a new process. A name-only match
        // must be unique, and an unassigned slot has no source size yet.
        bool named = !string.IsNullOrWhiteSpace(character);
        GameViewClientResolution? source = null;
        bool ambiguous = false;
        foreach (var client in clients)
        {
            if (named && !string.Equals(character, client.Character, StringComparison.OrdinalIgnoreCase)) continue;
            if (window is not null && client.Window == window)
            {
                source = client;
                ambiguous = false;
                break;
            }
            if (!named) continue;
            ambiguous |= source is not null;
            source = client;
        }
        return !ambiguous && (source?.PreservedSize ?? source?.Size) is { Width: > 1, Height: > 1 } size ? size : null;
    }

    internal static GameViewClientResolution[] Capture(IEnumerable<DetectedClient> roster, GameViewSession? session)
    {
        List<GameViewClientResolution> result = [];
        foreach (var client in roster.DistinctBy(c => c.Window))
        {
            var window = (nint)client.Window;
            if (string.IsNullOrWhiteSpace(client.Character.Name) || !GameViewWindows.Available(window, client.ProcessId)) continue;
            try
            {
                var bounds = GameViewPlacements.ClientBounds(window, client.ProcessId);
                var visible = bounds;
                if (session?.ManagesSource(window) == true &&
                    !session.TryGetVisibleTile(window, out _, out visible, clipToSlot: true)) continue;
                result.Add(new(client.Character.Name, visible, new(bounds.Width, bounds.Height))
                {
                    Window = new(client.ProcessId, client.StartedUtcTicks, client.Window),
                    PreservedSize = session?.OriginalUiState(client) is { } original
                        ? new(original.Size.Width, original.Size.Height) : null
                });
            }
            catch (InvalidOperationException)
            {
                // One window closing or minimizing must not block the other choices.
            }
        }
        return result.ToArray();
    }

    internal string? Label(IEnumerable<GameViewMonitor> monitors)
    {
        if (!Size.Valid) return null;
        var screen = monitors.Where(m => m.Bounds.IntersectsWith(Visible)).MaxBy(m =>
        {
            var overlap = Rectangle.Intersect(m.Bounds, Visible);
            return (long)overlap.Width * overlap.Height;
        });
        return screen is null ? null : $"{MonitorIdentification.Label(screen.Device)} – {Character} (Current)  ·  {Size}";
    }
}
