using TeamBar;

internal sealed partial class AppInputSession
{
    internal static async Task<IDisposable> PauseForUiLayout(CancellationToken token)
    {
        var lease = EqUiInputPause.Enter();
        try
        {
            var prior = Current;
            prior?.workspace.StopForUiLayout();
            long until = Environment.TickCount64 + 4000;
            while (prior is { IsClosed: false } && !prior.workspace.QuietForUiLayout)
            {
                token.ThrowIfCancellationRequested();
                if (Environment.TickCount64 >= until)
                    throw new InvalidOperationException("Waiting for game keys to release. Try loading the UI again.");
                await Task.Delay(25, token);
            }
            token.ThrowIfCancellationRequested();
            if (prior is null || prior.IsClosed) await Backend.WaitForNativeShutdown().WaitAsync(token);
            if (Current is not null && !ReferenceEquals(Current, prior))
                throw new InvalidOperationException("The input connection changed. Try loading the UI again.");
            return lease;
        }
        catch { lease.Dispose(); throw; }
    }
}

internal sealed partial class FloatingWorkspace
{
    internal bool QuietForUiLayout => !busy && !tapInFlight && !cancelInFlight && !sequenceReadPending
        && pressed is null && dragged is null && !Capture;
    internal void StopForUiLayout()
    {
        pressed = dragged = null; pressedAction = -1; Capture = false;
        CancelPendingInput("Loading saved EQ UI · click again when finished", "ui_layout_load");
    }
}

namespace TeamBar
{
    // STA-owned global gate also covers an input host reconnecting during a load.
    internal static class EqUiInputPause
    {
        private static int leases;
        internal static bool Active => leases != 0;
        internal static IDisposable Enter() { leases++; return new Lease(); }
        private sealed class Lease : IDisposable
        {
            private bool disposed;
            public void Dispose() { if (!disposed) { disposed = true; leases--; } }
        }
    }
}
