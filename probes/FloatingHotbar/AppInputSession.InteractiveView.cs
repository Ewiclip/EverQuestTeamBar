using TeamBar;
using TeamBar.InputVirtualization;

namespace TeamBar
{
    // An exclusive foreground lease. The viewer supplies already-mapped client
    // coordinates and physical device deltas. It may be one of several regions.
    internal interface IInteractiveViewInput : IDisposable
    {
        bool Pointer(Point clientPoint, int buttons, int dx, int dy, bool primaryOnly);
        bool Key(int scan, int modifiers, bool pressed);
        bool Pulse(bool outsidePicture);
    }
}

internal sealed partial class AppInputSession
{
    private static long lastViewToken;
    private ViewInput? activeView;

    internal long ActiveViewToken(nint viewer, nint game) => activeView?.TokenFor(viewer, game) ?? 0;

    internal static IInteractiveViewInput? OpenViewInput(nint viewer, nint game, int pid, Size client, Action<RawMouse> raw,
        out string status)
    {
        status = "Waiting for the view to have focus.";
        if (viewer == 0 || game == 0 || viewer == game || pid <= 0 || Native.GetForegroundWindow() != viewer) return null;
        status = "Waiting for the EQ UI to finish loading.";
        if (EqUiInputPause.Active) return null;
        status = "Waiting for a connected sender.";
        if (Current is not { SharingReady: true, MouseBackend: { } backend } owner) return null;
        status = "This EQ window is missing from the sender session.";
        if (!owner.OwnsShortcutWindow(game, (uint)pid)) return null;
        var observer = TeamBarApplication.Current?.ViewMouseObserver;
        status = "Waiting for the mouse observer.";
        if (observer == null) return null;
        // A newly focused viewer can take over before the previous window's
        // Deactivate arrives. Closing either lease twice is always harmless.
        owner.activeView?.Dispose();
        var token = Interlocked.Increment(ref lastViewToken);
        status = "Waiting for the input controller to accept the view.";
        if (!backend.ViewInput(new() { Op = Backend.ViewOperation.Open, Token = token,
            Viewer = viewer, Target = game, Pid = pid, X = client.Width, Y = client.Height })) return null;
        var lease = new ViewInput(owner, backend, viewer, game, pid, token, observer);
        owner.activeView = lease;
        if (!observer.ObserveView(token, viewer, raw))
        {
            status = "Windows could not start mouse observation.";
            lease.Dispose();
            return null;
        }
        status = string.Empty;
        return lease;
    }

    private sealed class ViewInput(AppInputSession owner, Backend backend, nint viewer, nint game, int pid,
        long token, MouseSharingService? observer) : IInteractiveViewInput
    {
        internal long TokenFor(nint window, nint source) => window == viewer && source == game ? token : 0;

        public bool Pointer(Point clientPoint, int buttons, int dx, int dy, bool primaryOnly) =>
            Send(new() { Op = Backend.ViewOperation.Pointer, X = clientPoint.X, Y = clientPoint.Y,
                DX = dx, DY = dy, Buttons = buttons, PrimaryOnly = primaryOnly ? 1 : 0 });

        public bool Key(int scan, int modifiers, bool pressed) =>
            Send(new() { Op = Backend.ViewOperation.Key, X = scan, Y = modifiers, Buttons = pressed ? 1 : 0 });

        // Pause mouse recipients off the picture without cancelling a held key.
        public bool Pulse(bool outsidePicture) => Send(new() { Op = Backend.ViewOperation.Pulse, PrimaryOnly = outsidePicture ? 1 : 0 });

        private bool Send(Backend.ViewPacket packet)
        {
            packet.Token = token;
            if (owner.activeView == this && owner == Current && owner.MouseBackend == backend &&
                owner.SharingReady && !EqUiInputPause.Active && Native.GetForegroundWindow() == viewer &&
                owner.OwnsShortcutWindow(game, (uint)pid) && backend.ViewInput(packet)) return true;
            Dispose();
            return false;
        }

        public void Dispose()
        {
            if (owner.activeView != this) return;
            owner.activeView = null;
            backend.ViewInput(new() { Token = token, Op = Backend.ViewOperation.Close });
            observer?.EndView(token);
        }
    }
}
