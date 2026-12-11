using System.Runtime.InteropServices;
using System.Text.Json;

namespace TeamBar;

internal static class GameViewTraceTests
{
    internal static void Run(string output)
    {
        var checks = new List<string>();
        void Check(bool passed, string name) { if (!passed) throw new InvalidOperationException(name); checks.Add(name); }
        string fixtures = Path.GetFullPath(output) + ".fixtures";
        if (Directory.Exists(fixtures)) throw new IOException("Choose a fresh trace fixture directory.");
        Directory.CreateDirectory(fixtures);
        string Folder(string name) => Path.Combine(fixtures, name);
        static string ActivityFile(string directory) => Path.Combine(directory, "screen-layout-activity.json");
        static string ExitFile(string directory) => Path.Combine(directory, "screen-layout-client-exits.json");
        static GameViewTraceSnapshot Activity(string directory) =>
            JsonSerializer.Deserialize<GameViewTraceSnapshot>(File.ReadAllBytes(ActivityFile(directory)))!;
        static GameViewTraceIncident[] Exits(string directory) =>
            JsonSerializer.Deserialize<GameViewTraceIncident[]>(File.ReadAllBytes(ExitFile(directory)))!;
        const int pid = 101;
        nint window = 0x1234;
        Check(GameViewTrace.Begin(window, "outside", "No ambient trace.") is null,
            "Native calls outside a layout trace create no records.");

        string basic = Folder("basic");
        using (var trace = new GameViewTrace(basic, "Fixture layout"))
        {
            Marshal.SetLastPInvokeError(42);
            trace.Register(window, pid, 100, "Fixture");
            Check(Marshal.GetLastPInvokeError() == 42, "Registering a source preserves the caller's native error.");
            using (trace.Enter("apply layout"))
            {
                Check(GameViewTrace.Begin(window + 1, "unregistered", "UI window.") is null,
                    "Unregistered HWNDs, including Team Bar controls, are excluded from native tracing.");
                using (trace.Enter("fit source"))
                using (var operation = GameViewTrace.Begin(window, "SetWindowPos", "x=20 y=30 width=800 height=600 flags=0x214"))
                {
                    Check(operation is not null, "A registered source gets an operation before its native call.");
                    Marshal.SetLastPInvokeError(5);
                    operation!.Complete(false, 5, "Native call refused.");
                    Check(Marshal.GetLastPInvokeError() == 5, "Completing an operation preserves its native error value.");
                }
                Task.Run(() =>
                {
                    using var operation = GameViewTrace.Begin(window, "renderer-command", "SC_RESTORE");
                    operation!.Complete(true);
                }).GetAwaiter().GetResult();
                using (GameViewTrace.Begin(window, "incomplete", "Native call interrupted.")) { }
            }
            Check(GameViewTrace.Begin(window, "after-scope", "Ambient scope restored.") is null,
                "Leaving a layout scope restores the previous ambient context.");
            trace.Flush();
            var snapshot = Activity(basic);
            var position = snapshot.Records.Where(item => item.Operation == "SetWindowPos").ToArray();
            Check(position.Length == 2 && position[0].Kind == "native-begin" && position[1].Kind == "native-end" &&
                position[0].OperationId == position[1].OperationId && position[0].Sequence < position[1].Sequence,
                "Native begin and result records share an operation ID and preserve request-before-result order.");
            Check(position[1].Success == false && position[1].NativeError == 5 &&
                position[0].Detail.Contains("width=800") && position[0].Reason == "apply layout > fit source",
                "Native results retain requested geometry, failure code and nested reason.");
            Check(snapshot.Records.Where(item => item.Operation == "renderer-command").All(item => item.Reason == "apply layout") &&
                snapshot.Records.Count(item => item.Operation == "renderer-command") == 2,
                "The reason scope flows into a Task.Run renderer worker.");
            Check(snapshot.Records.Single(item => item.Kind == "native-incomplete").Success is null,
                "An interrupted operation is marked incomplete without inventing a native result.");
            Check(snapshot.Records.All(item => item.AtUtc.Offset == TimeSpan.Zero && item.MonotonicMilliseconds >= 0 && item.ThreadId > 0) &&
                !string.IsNullOrWhiteSpace(snapshot.SessionId) && !string.IsNullOrWhiteSpace(snapshot.BuildId) &&
                !string.IsNullOrWhiteSpace(snapshot.AppVersion),
                "Each snapshot identifies its build/session, and records have UTC, monotonic time and thread identity.");

            using (trace.Enter("process exits during native call"))
            {
                using var pending = GameViewTrace.Begin(window, "in-flight renderer", "SC_MAXIMIZE");
                Task.Run(() => trace.SourceLost(window, "window-closed", "Process is still running.", pid, 100)).GetAwaiter().GetResult();
                var saved = Exits(basic).Single();
                Check(saved.State == "window-closed" && saved.Source.Pid == pid && saved.Source.StartedUtcTicks == 100 &&
                    saved.Activity.Records.Last().Kind == "source-lost" &&
                    saved.Activity.Records.Any(item => item.Operation == "in-flight renderer" && item.Kind == "native-begin") &&
                    !saved.Activity.Records.Any(item => item.Operation == "in-flight renderer" && item.Kind == "native-end"),
                    "A concurrent source loss immediately saves the in-flight request before survivor cleanup or its result.");
                string incidentBefore = JsonSerializer.Serialize(saved);
                pending!.Complete(true);
                trace.SourceLost(window, "window-closed", "Duplicate observation.", pid, 100);
                Check(Exits(basic).Length == 1, "Repeated loss observations for the same identity and state are deduplicated.");
                trace.SourceLost(window, "process-exited", "ExitCode=0xC0000409", pid, 100);
                var exits = Exits(basic);
                Check(exits.Length == 2 && exits[1].State == "process-exited" && exits[1].Detail.Contains("ExitCode="),
                    "A later confirmed process exit remains distinct from an earlier closed-window observation.");
                Check(JsonSerializer.Serialize(exits[0]) == incidentBefore,
                    "Later native results and exit observations do not rewrite the earlier incident snapshot.");
            }

            using (trace.Enter("identity replacement"))
            {
                using var oldOperation = GameViewTrace.Begin(window, "old-owner-call", "Old source.");
                trace.Register(window, pid + 1, 200, "Replacement");
                oldOperation!.Complete(true);
                trace.Unregister(window, pid, 100);
                using (var replacement = GameViewTrace.Begin(window, "replacement-call", "New source."))
                {
                    Check(replacement is not null, "Retiring an older identity does not unregister a reused HWND's new owner.");
                    replacement!.Complete(true);
                }
                trace.SourceLost(window, "process-state-unavailable", "Late callback for old owner.", pid, 100);
                Check(Exits(basic).Last().Source.Pid == pid && Exits(basic).Last().Source.StartedUtcTicks == 100,
                    "A late process callback retains the original identity after HWND reuse.");
                trace.Unregister(window, pid + 1, 200);
                Check(GameViewTrace.Begin(window, "unregistered-reuse", "Former game HWND.") is null,
                    "Unregistering a departed source prevents misattributing later UI operations on its HWND.");
            }
            trace.Flush();
            snapshot = Activity(basic);
            Check(snapshot.Records.Where(item => item.Operation == "old-owner-call").All(item => item.Source?.Pid == pid) &&
                snapshot.Records.Where(item => item.Operation == "replacement-call").All(item => item.Source?.Pid == pid + 1),
                "An operation snapshots its process identity at begin instead of adopting a later HWND owner.");
        }

        string concurrent = Folder("concurrent");
        using (var trace = new GameViewTrace(concurrent, "Parallel renderer fixture"))
        {
            trace.Register(window, pid, 100, "Parallel");
            using (trace.Enter("parallel refresh"))
                Task.WhenAll(Enumerable.Range(0, 8).Select(worker => Task.Run(() =>
                {
                    for (int i = 0; i < 16; i++)
                    {
                        using var operation = GameViewTrace.Begin(window, "parallel-call", $"worker={worker}; call={i}");
                        operation!.Complete(true);
                    }
                }))).GetAwaiter().GetResult();
            trace.Flush();
            var entries = Activity(concurrent).Records;
            var operations = entries.Where(item => item.OperationId.HasValue).GroupBy(item => item.OperationId).ToArray();
            Check(operations.Length == 128 && operations.All(group => group.Count() == 2 &&
                group.First().Kind == "native-begin" && group.Last().Kind == "native-end"),
                "Concurrent renderer workers retain all 128 begin/result pairs without ID collisions.");
            Check(entries.Select(item => item.Sequence).Distinct().Count() == entries.Length &&
                entries.Zip(entries.Skip(1)).All(pair => pair.First.Sequence < pair.Second.Sequence),
                "Concurrent trace records have unique sequence numbers in saved order.");
            using (trace.Enter(new string('r', 10000)))
                for (int i = 0; i < 600; i++) trace.Event("bounded-event", new string('d', 10000), window);
            trace.SourceLost(window, "process-exited", new string('e', 10000), pid, 100);
            var bounded = Activity(concurrent);
            Check(bounded.Records.Length == 512 && bounded.DroppedRecords > 0 &&
                bounded.Records.All(item => item.Detail.Length <= 1024 && item.Reason.Length <= 512),
                "Activity history and event text stay bounded even during a sustained burst.");
            var incident = Exits(concurrent).Single();
            Check(incident.Activity.Records.Length == 256 && incident.Activity.DroppedRecords > bounded.DroppedRecords && incident.Detail.Length == 1024,
                "Exit snapshots retain at most 256 recent records and disclose discarded history.");
        }

        string pendingPath = Folder("pending-native");
        using (var trace = new GameViewTrace(pendingPath, "Slow native operation fixture"))
        using (trace.Enter("renderer still waiting"))
        {
            trace.Register(window, pid, 100, "Waiting fixture");
            using (var pending = GameViewTrace.Begin(window, "long-running-command", "SC_RESTORE has not returned."))
            {
                Task.Run(() =>
                {
                    for (int i = 0; i < 600; i++)
                    {
                        using var chatter = GameViewTrace.Begin(window, "other-thread-command", "Completed request " + i);
                        chatter!.Complete(true);
                    }
                }).GetAwaiter().GetResult();
                trace.SourceLost(window, "process-exited", "Exit while the first request is still in progress.");
                var incident = Exits(pendingPath).Single();
                Check(!incident.Activity.Records.Any(item => item.Operation == "long-running-command") &&
                    incident.Activity.PendingOperations is [{ Operation: "long-running-command", Kind: "native-begin" }] &&
                    incident.Activity.PendingOperations[0].Reason == "renderer still waiting" &&
                    incident.Activity.OmittedPendingOperations == 0,
                    "An in-flight request remains in the exit snapshot after unrelated worker operations push its begin out of the recent ring.");
                pending!.Complete(true);
                trace.Flush();
                Check(Activity(pendingPath).PendingOperations.Length == 0 &&
                    Exits(pendingPath).Single().Activity.PendingOperations.Length == 1,
                    "Completing a long request clears current pending state without rewriting the saved incident's in-flight evidence.");
            }
            var overflow = new List<GameViewTrace.Operation>();
            try
            {
                for (int i = 0; i < GameViewTrace.MaximumPendingOperations + 3; i++)
                    overflow.Add(GameViewTrace.Begin(window, "bounded-pending", "Pending request " + i)!);
                trace.Flush();
                var bounded = Activity(pendingPath);
                Check(bounded.PendingOperations.Length == 128 && bounded.OmittedPendingOperations == 3 &&
                    bounded.PendingOperations[0].Detail == "Pending request 0" &&
                    bounded.PendingOperations[^1].Detail == "Pending request 127",
                    "Pending metadata is bounded independently, preserves the oldest active requests and reports the count omitted by overflow.");
                overflow[0].Complete(true);
                using var newer = GameViewTrace.Begin(window, "newly-retained", "A retained pending slot is available again.");
                newer!.Complete(false, 5);
            }
            finally { foreach (var operation in overflow) operation.Dispose(); }
            trace.Flush();
            Check(Activity(pendingPath).PendingOperations.Length == 0 && Activity(pendingPath).OmittedPendingOperations == 0,
                "Completed and interrupted operations release both retained and overflow pending counts exactly once.");
        }

        string history = Folder("restart-history");
        for (int i = 0; i < 12; i++)
        {
            using var trace = new GameViewTrace(history, "Restart " + i);
            trace.Register(window, pid + i, 100 + i, "Restart fixture");
            trace.SourceLost(window, "process-exited", "Exit " + i);
        }
        var retained = Exits(history);
        Check(retained.Length == 10 && retained[0].Detail == "Exit 2" && retained[^1].Detail == "Exit 11" &&
            retained.Select(item => item.Activity.SessionId).Distinct().Count() == 10,
            "The newest ten exit incidents survive subsequent sessions while older incidents are retired.");
        File.WriteAllText(ExitFile(history), "interrupted JSON");
        using (var trace = new GameViewTrace(history, "After interrupted write"))
        {
            trace.Register(window, pid, 100, "Recovered log");
            trace.SourceLost(window, "process-exited", "New valid incident");
        }
        Check(Exits(history).Length == 1 && Exits(history)[0].Detail == "New valid incident",
            "A malformed old incident file does not prevent recording the next exit.");

        string replacementPath = Folder("replacing-session");
        var older = new GameViewTrace(replacementPath, "Older layout");
        older.Register(window, pid, 100, "Older");
        using (var newer = new GameViewTrace(replacementPath, "Newer layout"))
        {
            newer.Register(window, pid + 1, 200, "Newer");
            newer.Event("new-layout", "New layout is active.");
            newer.Flush();
            string newerSession = Activity(replacementPath).SessionId;
            older.SourceLost(window, "process-exited", "Late old-session callback.");
            older.Dispose();
            Check(Activity(replacementPath).SessionId == newerSession &&
                Exits(replacementPath).Single().Source.Pid == pid,
                "A retired session can preserve its exit incident without replacing the newer active session log.");
        }

        string blocked = Folder("blocked-directory");
        File.WriteAllText(blocked, "This file blocks creating a log directory.");
        using (var trace = new GameViewTrace(blocked, "Unavailable diagnostic storage"))
        using (trace.Enter("failed storage"))
        {
            trace.Register(window, pid, 100, "Still usable");
            using var operation = GameViewTrace.Begin(window, "native-result", "Result must remain unchanged.");
            Marshal.SetLastPInvokeError(87);
            operation!.Complete(false, 87);
            trace.SourceLost(window, "process-exited", "Write will fail.");
            trace.Flush();
            Check(Marshal.GetLastPInvokeError() == 87 && File.ReadAllText(blocked).StartsWith("This file"),
                "An unwritable diagnostic directory neither throws nor changes native errors or existing data.");
        }
        string blockedIncident = Folder("blocked-incident");
        Directory.CreateDirectory(ExitFile(blockedIncident));
        using (var trace = new GameViewTrace(blockedIncident, "Only incident storage unavailable"))
        {
            trace.Register(window, pid, 100, "Still traced");
            trace.SourceLost(window, "process-exited", "Incident destination is a directory.");
            Check(Activity(blockedIncident).Records.Any(item => item.Kind == "source-lost"),
                "A failed incident write still flushes the activity record of the exit.");
        }

        string periodic = Folder("periodic");
        using (var trace = new GameViewTrace(periodic, "Periodic flush fixture"))
        {
            trace.Event("pending-native-change", "No explicit flush follows.");
            Check(SpinWait.SpinUntil(() => File.Exists(ActivityFile(periodic)), 5000),
                "The background timer persists dirty activity without a source exit or explicit flush.");
            var modified = File.GetLastWriteTimeUtc(ActivityFile(periodic));
            trace.Flush();
            Check(File.GetLastWriteTimeUtc(ActivityFile(periodic)) == modified,
                "An unchanged trace does not rewrite its activity file.");
        }
        CollectorFormat.WriteNew(output, new { passed = true, checks, gameInputSent = false, processMemoryRead = false });
    }
}
