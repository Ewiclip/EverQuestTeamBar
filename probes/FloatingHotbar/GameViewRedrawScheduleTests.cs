namespace TeamBar;

internal static class GameViewRedrawScheduleTests
{
    internal static void Run(string output)
    {
        var checks = new List<string>();
        void Check(bool passed, string name) { if (!passed) throw new InvalidOperationException(name); checks.Add(name); }
        var schedule = new GameViewRedrawSchedule(1000);
        Check(!schedule.TryTake(1399, out _, out _) && !schedule.Complete, "Startup returns without a synchronous redraw wait.");
        Check(schedule.TryTake(1400, out int pass, out bool repair) && pass == 1 && repair,
            "First delayed pass can reconnect a visible preview with unchanged geometry.");
        Check(!schedule.TryTake(1400, out _, out _), "Repeated monitor calls cannot duplicate a redraw pass.");
        Check(schedule.TryTake(2200, out pass, out repair) && pass == 2 && repair, "Second retry has its own delay.");
        Check(schedule.TryTake(3400, out pass, out repair) && pass == 3 && repair, "Third retry remains bounded.");
        Check(schedule.TryTake(5000, out pass, out repair) && pass == 4 && !repair && schedule.Complete,
            "Final observation issues no additional redraw.");
        Check(!schedule.TryTake(60000, out _, out _), "Recovery never runs indefinitely for a legitimate dark game scene.");
        var delayed = new GameViewRedrawSchedule(1000);
        Check(delayed.TryTake(3400, out pass, out repair) && pass == 3 && repair && !delayed.TryTake(3400, out _, out _),
            "A delayed UI tick skips earlier retries instead of issuing a burst.");
        var expired = new GameViewRedrawSchedule(1000);
        Check(expired.TryTake(9000, out pass, out repair) && pass == 4 && repair && expired.Complete &&
            !expired.TryTake(9001, out _, out _),
            "A delayed first tick still permits one post-show repair without replaying missed retries.");
        var replacement = new GameViewRedrawSchedule(9000);
        Check(!replacement.TryTake(9000, out _, out _) && replacement.TryTake(9400, out pass, out repair) && pass == 1 && repair,
            "A newly committed layout has an independent bounded recovery window.");
        CollectorFormat.WriteNew(output, new { passed = true, checks, gameInputSent = false });
    }
}
