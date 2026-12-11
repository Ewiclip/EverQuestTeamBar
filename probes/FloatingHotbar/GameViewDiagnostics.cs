using System.Text.Json;

namespace TeamBar;

internal sealed record GameViewFailureWindow(int Slot, string Character, bool Available,
    int[] ExpectedSlot, int[]? Frame, int[]? Client);
internal sealed record GameViewFailure(DateTimeOffset AtUtc, string Layout, bool? HideTitleBars,
    bool? MatchMasterResolution, string Reason, GameViewFailureWindow[] BeforeRestore, GameViewFailureWindow[] AfterRestore,
    string? BuildId = null);

// A bounded local history survives the tray notification. Nothing here reads
// game memory or enters the contributions/upload pipelines.
internal static class GameViewDiagnostics
{
    internal const int MaximumEntries = 20;
    internal static string CombineReason(string? original, string failure) =>
        string.IsNullOrWhiteSpace(original) ? failure : original + " Cleanup: " + failure;

    internal static void Record(string path, GameViewFailure failure)
    {
        try
        {
            GameViewFailure[] prior = [];
            if (File.Exists(path) && new FileInfo(path).Length <= 1024 * 1024)
                try { prior = JsonSerializer.Deserialize<GameViewFailure[]>(File.ReadAllBytes(path)) ?? []; }
                catch (JsonException) { }
            failure = failure with { Layout = failure.Layout[..Math.Min(128, failure.Layout.Length)],
                Reason = failure.Reason[..Math.Min(2048, failure.Reason.Length)] };
            WindowLayouts.SaveJson(path, prior.TakeLast(MaximumEntries - 1).Append(failure).ToArray());
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        { /* Diagnostic storage must never interrupt window restoration. */ }
    }
}

internal sealed partial class GameViewSession
{
    private readonly bool recordFailures;
    private GameViewFailureWindow[] CaptureFailureWindows()
    {
        if (!recordFailures || plan is null) return [];
        static int[] Rect(Rectangle value) => [value.Left, value.Top, value.Width, value.Height];
        return Enumerable.Range(0, Math.Min(24, plan.Homes.Length)).Where(i => plan.At(i) is not null).Select(i =>
        {
            var client = plan.At(i)!;
            bool available = GameViewWindows.SameOwner(client.Handle, client.Pid);
            int[]? frame = null, bounds = null;
            if (available)
                try { frame = Rect(GameViewPlacements.Bounds(client.Handle)); bounds = Rect(GameViewPlacements.ClientBounds(client.Handle, client.Pid)); }
                catch (InvalidOperationException) { }
            return new GameViewFailureWindow(i, client.Name, available, Rect(plan.Target(i)), frame, bounds);
        }).ToArray();
    }
    private void RecordFailure(GameViewFailureWindow[] before)
    {
        if (!recordFailures || plan is null || string.IsNullOrWhiteSpace(EndReason)) return;
        GameViewDiagnostics.Record(Path.Combine(InstalledAppData.DataDirectory, "screen-layout-diagnostics.json"),
            new(DateTimeOffset.UtcNow, plan.Layout.Name, plan.Layout.HideTitleBars, plan.Layout.MatchMasterResolution,
                EndReason, before, CaptureFailureWindows(), typeof(GameViewSession).Module.ModuleVersionId.ToString("D")));
    }
}
