using System.Diagnostics;

namespace TeamBar;

// Query/synchronize access only. No game memory, injection, input or window writes.
internal sealed class GameViewClientExitWatch : IDisposable
{
    private readonly object gate = new();
    private readonly GameViewTrace trace;
    private readonly nint window;
    private readonly int pid;
    private readonly long started;
    private Process? process;
    private bool disposed;
    private string? unavailable;

    internal GameViewClientExitWatch(GameViewTrace trace, nint window, int pid, long started, string name)
    {
        this.trace = trace; this.window = window; this.pid = pid; this.started = started;
        try
        {
            process = Process.GetProcessById(pid);
            if (process.StartTime.ToUniversalTime().Ticks != started)
            { process.Dispose(); process = null; unavailable = "Process identity changed before observation."; return; }
            process.Exited += OnExited;
            // Do not carry an old apply/swap reason into a later exit callback.
            using (ExecutionContext.SuppressFlow()) process.EnableRaisingEvents = true;
            if (process.HasExited) OnExited(process, EventArgs.Empty);
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or
            System.ComponentModel.Win32Exception or NotSupportedException or System.Security.SecurityException)
        {
            process?.Dispose(); process = null;
            unavailable = error.Message;
            trace.Event("process-watch-unavailable", $"Could not observe {name}: {error.Message}", window);
        }
    }

    internal (string State, string Detail) State()
    {
        lock (gate)
        {
            if (process is null)
            {
                try
                {
                    using var current = Process.GetProcessById(pid);
                    if (current.StartTime.ToUniversalTime().Ticks != started)
                        return ("process-identity-changed", "Windows reused the process ID; this is a different process.");
                    return current.HasExited ? ("process-exited", "Process exit confirmed; exit code was not retained.")
                        : ("process-running", "The original process is still running; its game window disappeared.");
                }
                catch (ArgumentException) { return ("process-exited", "The process no longer exists; exit code is unavailable."); }
                catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception or System.Security.SecurityException)
                { return ("process-state-unavailable", unavailable ?? error.Message); }
            }
            try
            {
                if (!process.HasExited) return ("process-running", "The original process is still running; its game window disappeared.");
                int code = process.ExitCode;
                return ("process-exited", $"Process exit confirmed; exit code {code} (0x{unchecked((uint)code):X8}). This alone does not classify a crash or its cause.");
            }
            catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception)
            { return ("process-state-unavailable", error.Message); }
        }
    }

    private void OnExited(object? sender, EventArgs args)
    {
        lock (gate)
        {
            if (disposed) return;
            var state = State();
            using var scope = trace.Enter("EQ process exit notification");
            trace.SourceLost(window, state.State, state.Detail, expectedPid: pid, expectedStarted: started);
            trace.Unregister(window, pid, started);
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            if (process is not null) { process.Exited -= OnExited; process.Dispose(); process = null; }
        }
    }

    internal static async Task RetireAfter(GameViewTrace trace, GameViewClientExitWatch[] watches, TimeSpan delay)
    {
        // EQ can finish terminating after the native restore call has returned.
        // Retain query handles briefly without keeping the layout or UI alive.
        trace.Event("exit-watch-grace", $"Observing previously managed processes for {delay.TotalSeconds:0.###} seconds after layout end.");
        trace.Flush();
        await Task.Delay(delay).ConfigureAwait(false);
        foreach (var watch in watches) watch.Dispose();
        trace.Dispose();
    }
}
