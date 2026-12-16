namespace TeamBar;

// Recovery is confined to a short presentation window after a layout commit.
// A delayed UI tick skips missed retries rather than issuing a burst of redraws.
internal sealed class GameViewRedrawSchedule(long started)
{
    private static readonly int[] Due = [400, 1200, 2400, 4000];
    private int next;
    internal bool Complete => next == Due.Length;
    internal bool TryTake(long now, out int pass, out bool repair)
    {
        pass = 0; repair = false;
        long elapsed = now - started;
        if (Complete || elapsed < Due[next]) return false;
        bool first = next == 0;
        while (next + 1 < Due.Length && elapsed >= Due[next + 1]) next++;
        pass = ++next;
        // If a busy UI/dialog delayed every tick, still allow exactly one
        // post-show repair. No missed retries are replayed afterward.
        repair = next < Due.Length || first;
        return true;
    }
}
