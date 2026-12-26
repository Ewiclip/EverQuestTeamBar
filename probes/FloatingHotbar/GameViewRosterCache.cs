// Zoning can outlast any fixed grace period. Keep only the window assignment
// verified in this layout. Input and character discovery have their own checks.
internal sealed class GameViewRosterCache(GameViewLayout layout, Func<bool> detectionEnabled)
{
    private readonly (GameViewWindow Key, string Name)?[] verified = new (GameViewWindow, string)?[layout.Characters.Length];

    internal GameSession?[] ResolveOpenWindows(GameSession[] windows, Func<Discovery> discover, IReadOnlyList<GameSession?> previous)
    {
        // Manual assignments are exact process/window instances. An identity
        // scan can only help if there is both a free window and a name to match.
        var pinned = layout.Resolve(windows, []);
        if (windows.Length > pinned.Count(seat => seat is not null) &&
            layout.Characters.Where((name, i) => pinned[i] is null && !string.IsNullOrWhiteSpace(name)).Any())
            return Resolve(windows, discover(), previous);
        Array.Clear(verified);
        return pinned;
    }

    internal GameSession?[] Resolve(GameSession[] windows, Discovery discovery, IReadOnlyList<GameSession?> previous)
    {
        var resolved = layout.Resolve(windows, discovery.Clients, previous);
        var occupied = resolved.OfType<GameSession>().Select(GameViewWindow.From).ToHashSet();
        bool detecting = detectionEnabled();
        for (int i = 0; i < resolved.Length; i++)
        {
            string name = layout.Characters[i];
            bool SameName(DetectedClient c) => name.Length > 0 && string.Equals(name, c.Character.Name, StringComparison.OrdinalIgnoreCase);
            if (resolved[i] is { } found)
            {
                var key = GameViewWindow.From(found);
                // Explicit assignments are resolved afresh. Removing one must
                // not turn it into an automatic assignment on the next scan.
                verified[i] = detecting && discovery.Clients.Any(c => !c.UserAssigned && key.Matches(c) && SameName(c))
                    ? (key, name) : null;
                continue;
            }
            // Both a failed read and a scan with no player can occur while
            // loading. Require the exact live PID, process start and HWND on
            // every pass, and yield immediately to any conflicting identity.
            if (detecting && verified[i] is { } last && string.Equals(last.Name, name, StringComparison.OrdinalIgnoreCase) &&
                previous.Count == resolved.Length && previous[i] is { } prior && GameViewWindow.From(prior) == last.Key &&
                !discovery.Clients.Any(c => c.ProcessId == last.Key.ProcessId || SameName(c)) &&
                windows.FirstOrDefault(w => GameViewWindow.From(w) == last.Key) is { } live && occupied.Add(last.Key))
            {
                resolved[i] = live;
                continue;
            }
            verified[i] = null;
        }
        return resolved;
    }
}
