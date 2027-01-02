namespace TeamBar;

internal sealed partial class GameViewSession
{
    private readonly GameViewTrace? trace;
    private readonly bool ownsTrace;
    private readonly Dictionary<(nint Window, int Pid, long Started), GameViewClientExitWatch> traceClients = [];
    private readonly Dictionary<(nint Window, int Pid, long Started), bool> traceMinimized = [];

    private void RegisterTraceClients(Client?[] clients)
    {
        if (trace is null) return;
        foreach (var client in clients.OfType<Client>())
        {
            var key = (client.Handle, client.Pid, client.Started);
            trace.Register(client.Handle, client.Pid, client.Started, client.Name);
            if (traceClients.ContainsKey(key)) continue;
            // Retain recent departed sources long enough to catch a process exit
            // after its HWND vanished, without accumulating handles indefinitely.
            if (traceClients.Count >= 64)
            {
                var retired = traceClients.Keys.FirstOrDefault(k => !clients.OfType<Client>()
                    .Any(c => (c.Handle, c.Pid, c.Started) == k));
                if (traceClients.Remove(retired, out var watch)) watch.Dispose();
                traceMinimized.Remove(retired);
            }
            traceClients[key] = new(trace, client.Handle, client.Pid, client.Started, client.Name);
            traceMinimized[key] = false;
        }
    }

    private void ObserveTraceSources()
    {
        if (trace is null || plan is not { } current) return;
        for (int i = 0; i < current.Homes.Length; i++)
        {
            if (current.At(i) is not { } client) continue;
            var key = (client.Handle, client.Pid, client.Started);
            if (!GameViewWindows.SameOwner(client.Handle, client.Pid))
            {
                var state = traceClients.TryGetValue(key, out var watch) ? watch.State()
                    : (State: "process-state-unavailable", Detail: "No process observation was available.");
                string geometry = $"Layout {current.Layout.Name}; slot {i + 1}; expected {current.Target(i)}; " +
                    $"last client {(i < nativeClients.Length ? nativeClients[i].ToString() : "unavailable")}.";
                trace.SourceLost(client.Handle, state.State == "process-running" ? "window-closed" : state.State,
                    geometry + " " + state.Detail, expectedPid: client.Pid, expectedStarted: client.Started);
                trace.Unregister(client.Handle, client.Pid, client.Started);
                continue;
            }
            bool minimized = GameViewWindows.Minimized(client.Handle);
            if (traceMinimized.GetValueOrDefault(key) != minimized)
            {
                traceMinimized[key] = minimized;
                trace.Event(minimized ? "source-minimized" : "source-restored", "Window state changed; this is not a confirmed process exit.", client.Handle);
            }
        }
    }

    private void TraceLayout(GameViewLayout layout, Rectangle[] slots, Client?[] clients, int[] order)
    {
        if (trace is null) return;
        trace.Event("layout-change", $"{layout.Name}; hideTitleBars={layout.HideTitleBars}; " +
            $"matchMasterResolution={layout.MatchMasterResolution}; swapOnClick={layout.SwapOnClick}; " +
            $"avoidTaskbar={layout.AvoidTaskbar}; master={layout.MasterIndex}; order={string.Join(',', order)}; " +
            $"preserveCurrentUi={layout.PreserveCurrentUi} maintainAspectRatio={layout.MaintainAspectRatio}; " +
            $"dpiMode={System.Windows.Forms.Application.HighDpiMode}");
        for (int i = 0; i < slots.Length; i++)
            trace.Event("layout-slot", $"Slot {i + 1}; destination {slots[i]}; occupant home {order[i] + 1}.", clients[order[i]]?.Handle ?? 0);
    }

    private void TraceApplyFailure(GameViewLayout requested, Plan? previous, Exception error)
    {
        if (trace is null) return;
        int nativeError = System.Runtime.InteropServices.Marshal.GetLastPInvokeError();
        try
        {
            string recovery = previous is null ? "no previous layout" : ended ? "layout ended" :
                !ReferenceEquals(plan, previous) ? "active plan changed" :
                NativePositionsMatch(previous) ? "previous layout retained; native geometry verified" :
                "previous plan retained; native geometry differs";
            trace.Event("layout-apply-failed", $"{error.GetType().Name}: {error.Message}; recovery={recovery}; " +
                $"requested={requested.Name}; matchMasterResolution={requested.MatchMasterResolution}; " +
                $"hideTitleBars={requested.HideTitleBars}; avoidTaskbar={requested.AvoidTaskbar}; " +
                $"swapOnClick={requested.SwapOnClick}; alwaysOnTop={requested.AlwaysOnTop}");
            trace.Flush();
        }
        catch (Exception)
        {
            // Observing recovery is best effort and must not replace the error
            // that caused the setting to be rejected.
            trace.Event("layout-apply-failed", $"{error.GetType().Name}: {error.Message}; recovery state unavailable.");
        }
        finally { System.Runtime.InteropServices.Marshal.SetLastPInvokeError(nativeError); }
    }

    private void CloseTrace()
    {
        var retired = traceClients.Values.ToArray();
        foreach (var key in traceClients.Keys) trace?.Unregister(key.Window, key.Pid, key.Started);
        traceClients.Clear();
        traceMinimized.Clear();
        trace?.Flush();
        if (ownsTrace && trace is not null)
            _ = GameViewClientExitWatch.RetireAfter(trace, retired, TimeSpan.FromSeconds(30));
        else foreach (var watch in retired) watch.Dispose();
    }

    private void RetireTraceSources(Client?[]? previous, Client?[] current)
    {
        if (trace is null || previous is null) return;
        foreach (var old in previous.OfType<Client>())
            if (!current.OfType<Client>().Any(c => (c.Handle, c.Pid, c.Started) == (old.Handle, old.Pid, old.Started)))
            {
                if (GameViewWindows.SameOwner(old.Handle, old.Pid) && !GameViewWindows.Minimized(old.Handle))
                    trace.Event("source-unassigned", "A running window was removed or replaced in the committed layout assignment.", old.Handle);
                trace.Unregister(old.Handle, old.Pid, old.Started);
            }
    }
}
