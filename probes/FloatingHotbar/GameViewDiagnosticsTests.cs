using System.Text.Json;

namespace TeamBar;

internal static class GameViewDiagnosticsTests
{
    internal static void Run(string output)
    {
        var checks = new List<string>();
        void Check(bool condition, string name) { if (!condition) throw new InvalidOperationException(name); checks.Add(name); }
        string directory = Path.GetFullPath(output) + ".fixtures";
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "screen-layout-diagnostics.json");
        if (File.Exists(path)) throw new IOException("Choose a fresh diagnostic fixture path.");
        GameViewFailureWindow[] before = [new(0, "Fixture", true, [0, 0, 800, 600], [0, 0, 816, 639], [8, 31, 800, 600])];
        GameViewFailureWindow[] after = [before[0] with { Client = [40, 40, 1200, 800] }];
        var sample = new GameViewFailure(DateTimeOffset.UtcNow, "Fixture layout", true, true, "Original failure", before, after);
        for (int i = 0; i < 25; i++) GameViewDiagnostics.Record(path, sample with { Reason = "Failure " + i });
        var history = JsonSerializer.Deserialize<GameViewFailure[]>(File.ReadAllBytes(path))!;
        Check(history.Length == 20 && history[0].Reason == "Failure 5" && history[^1].Reason == "Failure 24",
            "Only the newest 20 failures survive; the log cannot grow with every layout stop.");
        Check(history[^1].BeforeRestore[0].Client!.SequenceEqual(before[0].Client!)
            && history[^1].AfterRestore[0].Client!.SequenceEqual(after[0].Client!), "Diagnostics retain separate pre-cleanup and restored client sizes.");
        Check(GameViewDiagnostics.CombineReason("Preview failure", "Restore failed") == "Preview failure Cleanup: Restore failed"
            && GameViewDiagnostics.CombineReason(null, "Restore failed") == "Restore failed", "Cleanup preserves the original stop reason and its restoration failure.");
        GameViewDiagnostics.Record(path, sample with { Reason = new string('x', 10000) });
        Check(JsonSerializer.Deserialize<GameViewFailure[]>(File.ReadAllBytes(path))![^1].Reason.Length == 2048,
            "Oversized diagnostic text is bounded.");
        File.WriteAllText(path, "interrupted JSON");
        GameViewDiagnostics.Record(path, sample);
        Check(JsonSerializer.Deserialize<GameViewFailure[]>(File.ReadAllBytes(path))!.Length == 1, "An unreadable old log cannot block a new failure record.");
        GameViewDiagnostics.Record(Path.Combine(path, "blocked.json"), sample);
        Check(File.Exists(path), "A diagnostic write failure does not escape into window cleanup.");

        var recoveryFailure = new InvalidOperationException("Could not recover a saved window layout. " +
            "Expected frame {X=-8,Y=-1448,Width=3456,Height=1456}; actual frame {X=-8,Y=-8,Width=3456,Height=1408}.");
        Exception? caught = null;
        try { GameViewSession.RecoverPendingPlacements(directory, () => throw recoveryFailure); }
        catch (Exception error) { caught = error; }
        Check(ReferenceEquals(caught, recoveryFailure), "Recovery logging rethrows the original failure without replacing it.");
        var activity = JsonSerializer.Deserialize<GameViewTraceSnapshot>(File.ReadAllBytes(
            Path.Combine(directory, "screen-layout-activity.json")))!;
        Check(activity.Records.Single(item => item.Kind == "recovery-failed").Detail == recoveryFailure.Message &&
            !activity.Records.Any(item => item.Kind == "recovery-completed"),
            "The saved-recovery trace records expected and actual geometry failures even when native calls succeeded.");
        history = JsonSerializer.Deserialize<GameViewFailure[]>(File.ReadAllBytes(path))!;
        Check(history.Length == 2 && history[0].Reason == sample.Reason && history[0].HideTitleBars == true &&
            history[1].Reason == recoveryFailure.Message && history[1].Layout == "Saved layout recovery" &&
            history[1].HideTitleBars is null && history[1].MatchMasterResolution is null &&
            !string.IsNullOrWhiteSpace(history[1].BuildId),
            "Recovery appends bounded history without discarding the prior layout failure or inventing unknown layout options.");
        GameViewSession.RecoverPendingPlacements(directory, () => { });
        activity = JsonSerializer.Deserialize<GameViewTraceSnapshot>(File.ReadAllBytes(
            Path.Combine(directory, "screen-layout-activity.json")))!;
        Check(activity.Records.Any(item => item.Kind == "recovery-completed") &&
            !activity.Records.Any(item => item.Kind == "recovery-failed") &&
            JsonSerializer.Deserialize<GameViewFailure[]>(File.ReadAllBytes(path))![^1].Reason == recoveryFailure.Message,
            "A later successful recovery replaces activity while preserving the earlier failure in bounded history.");
        caught = null;
        try { GameViewSession.RecoverPendingPlacements(Path.Combine(path, "blocked"), () => throw recoveryFailure); }
        catch (Exception error) { caught = error; }
        Check(ReferenceEquals(caught, recoveryFailure), "An inaccessible diagnostic directory cannot mask a saved-recovery failure.");
        CollectorFormat.WriteNew(output, new { passed = true, checks, gameInputSent = false, processMemoryRead = false });
    }
}
