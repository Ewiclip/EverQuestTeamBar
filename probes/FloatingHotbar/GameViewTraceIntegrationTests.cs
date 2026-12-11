using System.Runtime.InteropServices;
using System.Text.Json;

namespace TeamBar;

internal static partial class GameViewRuntimeTests
{
    internal static void RunTraceIntegration(string output)
    {
        var checks = new List<string>();
        void Check(bool passed, string message)
        { if (!passed) throw new InvalidOperationException(message); checks.Add(message); }
        string fixtures = Path.GetFullPath(output) + ".fixtures";
        if (Directory.Exists(fixtures)) throw new IOException("Choose a fresh trace integration fixture path.");
        Directory.CreateDirectory(fixtures);
        TestTraceNativeError(Path.Combine(fixtures, "native-error"), Check);
        var screen = Screen.PrimaryScreen ?? throw new InvalidOperationException("A display is required for layout trace fixtures.");
        var area = PreferredArea(screen);

        foreach (string scenario in new[] { "monitor-closed", "roster-closed", "minimized", "unassigned" })
        {
            string directory = Path.Combine(fixtures, scenario);
            using var trace = new GameViewTrace(directory, "Owned-window integration fixture: " + scenario);
            using var survivor = new Source(Color.DarkSlateBlue, area.Location, framed: true, showInactive: true);
            using var departing = new Source(Color.DarkCyan, new(area.Left + 25, area.Top + 25), framed: true, showInactive: true);
            survivor.Open(); departing.Open();
            nint survivorWindow = survivor.Handle, departingWindow = departing.Handle;
            var originalFrame = survivor.Bounds;
            var originalClient = survivor.ClientSize;
            Rectangle[] slots = [new(area.Left, area.Top, 360, 260), new(area.Left + 370, area.Top, 360, 260)];
            var layout = new GameViewLayout("Trace integration fixture", GameViewKind.EqualSplit, screen.DeviceName, false,
                ["Remaining fixture", "Departing fixture"])
                { MatchMasterResolution = false, HideTitleBars = true };
            using var session = GameViewSession.StartForTest(layout, slots, [survivorWindow, departingWindow], trace: trace);
            session.PauseLayoutMonitorForTest();
            trace.Flush();
            string activityPath = Path.Combine(directory, "screen-layout-activity.json");
            string exitsPath = Path.Combine(directory, "screen-layout-client-exits.json");
            var applied = ReadTraceRecords(activityPath);
            var begins = applied.Where(record => TraceRecordText(record, "Kind") == "native-begin").ToArray();
            Check(begins.Any(record => TraceRecordWindow(record) == survivorWindow.ToInt64())
                && begins.Any(record => TraceRecordWindow(record) == departingWindow.ToInt64())
                && begins.All(begin => applied.Any(end => TraceRecordText(end, "Kind") == "native-end"
                    && TraceRecordNumber(end, "OperationId") == TraceRecordNumber(begin, "OperationId")
                    && TraceRecordNumber(end, "Sequence") > TraceRecordNumber(begin, "Sequence"))),
                $"{scenario}: native layout writes retain paired begin/end records for both owned source identities.");

            var activeFrame = survivor.Bounds;
            var activeClient = survivor.ClientSize;
            survivor.ResizeTrace = [];
            trace.Event("fixture-observation", "before " + scenario);
            if (scenario.EndsWith("closed", StringComparison.Ordinal)) departing.Close();
            else if (scenario == "minimized") departing.WindowState = FormWindowState.Minimized;
            if (scenario is "roster-closed" or "unassigned")
                session.ApplyForTest(layout, slots, [survivorWindow, 0], background: true);
            else session.CheckWindowsForTest();
            session.PauseLayoutMonitorForTest();
            Check(session.IsActive && session.OccupiedCount == 1
                && session.SourceHandles.SequenceEqual([survivorWindow, 0])
                && survivor.Bounds == activeFrame && survivor.ClientSize == activeClient && survivor.ResizeTrace.Count == 0,
                $"{scenario}: removing one seat leaves the other native window and active layout unchanged.");

            // Re-observing the missing seat and refreshing the same roster must
            // not create repeated incidents or describe a normal removal as a crash.
            session.CheckWindowsForTest();
            session.ApplyForTest(layout, slots, [survivorWindow, 0], background: true);
            session.PauseLayoutMonitorForTest();
            trace.Event("fixture-observation", "after " + scenario);
            trace.Flush();
            var observed = ReadTraceRecords(activityPath);
            var lost = observed.Where(record => TraceRecordText(record, "Kind") == "source-lost").ToArray();
            JsonElement? incident = null;
            long lossSequence = 0;
            if (scenario.EndsWith("closed", StringComparison.Ordinal))
            {
                var incidents = ReadTraceIncidents(exitsPath);
                Check(lost.Length == 1 && incidents.Length == 1
                    && TraceRecordWindow(lost[0]) == departingWindow.ToInt64()
                    && TraceRecordText(incidents[0], "State") == "window-closed"
                    && TraceRecordWindow(incidents[0]) == departingWindow.ToInt64()
                    && incidents[0].GetProperty("Source").GetProperty("Pid").GetInt32() == Environment.ProcessId,
                    $"{scenario}: one vanished HWND is recorded once as window-closed while its owning process remains alive.");
                incident = incidents[0];
                lossSequence = TraceRecordNumber(lost[0], "Sequence");
                var snapshot = incident.Value.GetProperty("Activity").GetProperty("Records").EnumerateArray().ToArray();
                long beforeSequence = observed.Single(record => TraceRecordText(record, "Kind") == "fixture-observation"
                    && TraceRecordText(record, "Detail") == "before " + scenario).GetProperty("Sequence").GetInt64();
                Check(snapshot.Any(record => TraceRecordText(record, "Kind") == "native-begin")
                    && snapshot.Any(record => TraceRecordText(record, "Kind") == "source-lost"
                        && TraceRecordNumber(record, "Sequence") == lossSequence)
                    && snapshot.All(record => TraceRecordNumber(record, "Sequence") <= lossSequence)
                    && !observed.Any(record => TraceRecordText(record, "Kind") == "native-begin"
                        && TraceRecordNumber(record, "Sequence") > beforeSequence
                        && TraceRecordNumber(record, "Sequence") < lossSequence),
                    $"{scenario}: the loss snapshot captures preceding native activity before roster cleanup can issue new native writes.");
            }
            else
            {
                Check(lost.Length == 0 && ReadTraceIncidents(exitsPath).Length == 0,
                    $"{scenario}: a live minimized or deliberately unassigned HWND creates no source-loss incident.");
                string expectedKind = scenario == "minimized" ? "source-minimized" : "source-unassigned";
                Check(observed.Any(record => TraceRecordText(record, "Kind") == expectedKind
                        && TraceRecordWindow(record) == departingWindow.ToInt64())
                    && IsWindow(departingWindow)
                    && (scenario != "minimized" || departing.WindowState == FormWindowState.Minimized),
                    $"{scenario}: the trace records the distinct lifecycle state while the source window remains alive.");
            }

            trace.Event("fixture-observation", "before end layout");
            session.Dispose();
            trace.Flush();
            var finished = ReadTraceRecords(activityPath);
            long endingSequence = finished.Single(record => TraceRecordText(record, "Kind") == "fixture-observation"
                && TraceRecordText(record, "Detail") == "before end layout").GetProperty("Sequence").GetInt64();
            var restoring = finished.Where(record => TraceRecordText(record, "Kind") == "native-begin"
                && TraceRecordWindow(record) == survivorWindow.ToInt64()
                && TraceRecordNumber(record, "Sequence") > endingSequence).ToArray();
            Check(restoring.Length > 0 && restoring.All(record => TraceRecordText(record, "Reason").Contains("end layout", StringComparison.Ordinal))
                && survivor.Bounds == originalFrame && survivor.ClientSize == originalClient,
                $"{scenario}: final native restoration carries its cleanup reason and restores the surviving window's original frame/client size.");
            if (incident is { } saved)
                Check(restoring.All(record => TraceRecordNumber(record, "Sequence") > lossSequence)
                    && ReadTraceIncidents(exitsPath).Single().GetRawText() == saved.GetRawText(),
                    $"{scenario}: later restoration writes cannot overwrite the original loss snapshot or create a duplicate incident.");
            Check(survivor.Input.Count == 0 && departing.Input.Count == 0,
                $"{scenario}: lifecycle tracing sends no mouse or keyboard actions to either owned fixture.");
        }
        CollectorFormat.WriteNew(output, new { passed = true, checks, gameInputSent = false, processMemoryRead = false });
    }

    private static void TestTraceNativeError(string directory, Action<bool, string> check)
    {
        // This sentinel cannot name a fixture or EQ window. The flags also
        // prohibit moving, sizing, reordering or activating any window.
        nint invalidWindow = -12345;
        check(!IsWindow(invalidWindow), "The native-error fixture uses an invalid HWND, never a real game or application window.");
        using var trace = new GameViewTrace(directory, "Invalid-window native error fixture");
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        trace.Register(invalidWindow, process.Id, process.StartTime.ToUniversalTime().Ticks, "Invalid fixture handle");
        bool result;
        int nativeError;
        using (trace.Enter("invalid fixture window handle"))
        {
            Marshal.SetLastPInvokeError(42);
            result = GameViewPlacements.SetWindowPos(invalidWindow, 0, 0, 0, 0, 0, 0x0217);
            nativeError = Marshal.GetLastPInvokeError();
        }
        check(!result && nativeError == 1400,
            "The instrumented native wrapper preserves ERROR_INVALID_WINDOW_HANDLE instead of its diagnostic work's last error.");
        trace.Flush();
        var records = ReadTraceRecords(Path.Combine(directory, "screen-layout-activity.json"));
        var begin = records.Single(record => TraceRecordText(record, "Kind") == "native-begin");
        var end = records.Single(record => TraceRecordText(record, "Kind") == "native-end");
        check(TraceRecordWindow(end) == invalidWindow.ToInt64() && TraceRecordText(end, "Operation") == "SetWindowPos"
            && TraceRecordNumber(end, "OperationId") == TraceRecordNumber(begin, "OperationId")
            && TraceRecordNumber(end, "NativeError") == 1400 && end.GetProperty("Success").ValueKind == JsonValueKind.False,
            "The failed native call records its paired operation, source identity and original Windows error.");
    }

    private static JsonElement[] ReadTraceRecords(string path)
    {
        using var document = JsonDocument.Parse(File.ReadAllBytes(path));
        return document.RootElement.GetProperty("Records").EnumerateArray().Select(record => record.Clone()).ToArray();
    }

    private static JsonElement[] ReadTraceIncidents(string path)
    {
        if (!File.Exists(path)) return [];
        using var document = JsonDocument.Parse(File.ReadAllBytes(path));
        return document.RootElement.EnumerateArray().Select(record => record.Clone()).ToArray();
    }

    private static string TraceRecordText(JsonElement record, string name) =>
        record.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "";
    private static long TraceRecordNumber(JsonElement record, string name) =>
        record.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetInt64() : 0;
    private static long TraceRecordWindow(JsonElement record) =>
        record.TryGetProperty("Source", out var source) && source.ValueKind == JsonValueKind.Object
            ? TraceRecordNumber(source, "Window") : 0;
}
