using System.Diagnostics;
using System.Reflection;
using System.Text.Json;

namespace TeamBar;

internal static class GameViewClientExitWatchTests
{
    internal static int RunFixture(string gate)
    {
        var until = Stopwatch.StartNew();
        while (!File.Exists(gate) && until.ElapsedMilliseconds < 15000) Thread.Sleep(10);
        return File.Exists(gate) ? 27 : 28;
    }

    internal static void Run(string output)
    {
        string directory = Path.GetFullPath(output) + ".fixtures";
        if (Directory.Exists(directory)) throw new IOException("Choose a fresh process-exit fixture path.");
        Directory.CreateDirectory(directory);
        string gate = Path.Combine(directory, "exit-now"), exits = Path.Combine(directory, "screen-layout-client-exits.json");
        var checks = new List<string>();
        void Check(bool condition, string name) { if (!condition) throw new InvalidOperationException(name); checks.Add(name); }
        var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true };
        if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(Assembly.GetEntryAssembly()!.Location);
        start.ArgumentList.Add("--game-view-trace-exit-fixture"); start.ArgumentList.Add(gate);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start the isolated exit fixture.");
        using var trace = new GameViewTrace(directory, "process exit fixture");
        const int window = 12345; // Synthetic identity only; never passed to Win32.
        long started = process.StartTime.ToUniversalTime().Ticks;
        trace.Register(window, process.Id, started, "Fixture");
        using var watch = new GameViewClientExitWatch(trace, window, process.Id, started, "Fixture");
        using var scope = trace.Enter("fixture operation");
        using var operation = GameViewTrace.Begin(window, "fixture-native-operation", "No native call is made by this fixture.");
        var retire = GameViewClientExitWatch.RetireAfter(trace, [watch], TimeSpan.FromSeconds(5));
        try
        {
            Check(watch.State().State == "process-running", "The watcher observes the exact live process before its exit.");
            File.WriteAllText(gate, "exit");
            Check(process.WaitForExit(5000) && process.ExitCode == 27, "Only the isolated fixture process exits with its expected code.");
            var wait = Stopwatch.StartNew();
            while (!File.Exists(exits) && wait.ElapsedMilliseconds < 5000) Thread.Sleep(10);
            Check(File.Exists(exits), "The process-exit callback persists evidence without a UI monitor tick.");
            using var incidents = JsonDocument.Parse(File.ReadAllBytes(exits));
            var incident = incidents.RootElement.EnumerateArray().Single();
            Check(incident.GetProperty("State").GetString() == "process-exited"
                && incident.GetProperty("Source").GetProperty("Pid").GetInt32() == process.Id
                && incident.GetProperty("Source").GetProperty("StartedUtcTicks").GetInt64() == started
                && incident.GetProperty("Detail").GetString()!.Contains("0x0000001B", StringComparison.Ordinal),
                "Exit evidence retains the exact process identity and its exit code without labeling it a crash.");
            var records = incident.GetProperty("Activity").GetProperty("Records").EnumerateArray().ToArray();
            Check(records.Any(r => r.GetProperty("Kind").GetString() == "native-begin")
                && !records.Any(r => r.GetProperty("Kind").GetString() == "native-end"),
                "An exit during a pending operation preserves its begin before the call has a result.");
            operation?.Complete(false, detail: "Fixture finished after exit observation.");
            trace.Flush();
            using var retained = JsonDocument.Parse(File.ReadAllBytes(exits));
            Check(retained.RootElement.GetArrayLength() == 1 && retained.RootElement[0].GetRawText() == incident.GetRawText(),
                "Later completion cannot replace the original exit-time snapshot.");
            Check(retire.Wait(6000) && GameViewTrace.Begin(window, "retired", "No operation after the grace period.") is null,
                "The post-layout grace period observes exits, then releases its watcher and trace.");
        }
        finally
        {
            // Release only our child through its explicit test gate; never terminate another process.
            File.WriteAllText(gate, "exit");
            process.WaitForExit(5000);
        }
        CollectorFormat.WriteNew(output, new { passed = true, checks, gameInputSent = false, processMemoryRead = false });
    }
}
