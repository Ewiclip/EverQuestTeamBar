namespace TeamBar;

internal sealed partial class GameViewSession
{
    private GameViewRedrawSchedule? redrawSchedule;
    private bool firstRedrawPass;
#if !TEAMBAR_PUBLIC_RELEASE
    internal Func<long>? RedrawClockForTest;
    internal Func<nint, int, Rectangle, GameViewPictureObservation>? PictureProbeForTest;
    internal int RedrawRequestsForTest { get; private set; }
    internal bool RedrawCompleteForTest => redrawSchedule is null || redrawSchedule.Complete;
    internal void RestartRedrawForTest() { if (plan is { } current) BeginRedrawRecovery(current); }
#endif

    private long RedrawClock()
    {
#if !TEAMBAR_PUBLIC_RELEASE
        if (RedrawClockForTest is { } clock) return clock();
#endif
        return Environment.TickCount64;
    }

    private GameViewPictureObservation ObservePicture(nint window, int pid, Rectangle client)
    {
#if !TEAMBAR_PUBLIC_RELEASE
        if (PictureProbeForTest is { } probe) return probe(window, pid, client);
#endif
        return GameViewPictureProbe.Read(window, pid, client);
    }

    private void BeginRedrawRecovery(Plan current)
    {
        redrawSchedule = new(RedrawClock());
        firstRedrawPass = true;
        trace?.Event("picture-settling", "Geometry committed; requesting client repaint. Game pixels are not yet verified.");
        // Invalidate only after the final placement/crop/stacking has finished.
        // Do not synchronously send WM_PAINT, erase the backbuffer, resize again,
        // maximize/restore, or change focus to recover a delayed picture.
        foreach (var client in current.Homes.OfType<Client>()) RequestPictureRedraw(client);
    }

    private void RequestPictureRedraw(Client client)
    {
        if (!GameViewWindows.Available(client.Handle, client.Pid)) return;
        bool requested = GameViewWindows.RequestClientRedraw(client.Handle, client.Pid);
#if !TEAMBAR_PUBLIC_RELEASE
        RedrawRequestsForTest++;
#endif
        trace?.Event("picture-redraw-request", $"Queued={requested}; asynchronous client/child repaint only; no resize or activation.", client.Handle);
    }

    private void RecoverPictures(Plan current)
    {
        if (redrawSchedule is null || !redrawSchedule.TryTake(RedrawClock(), out int pass, out bool repair)) return;
        bool reconnectVisibleDestinations = firstRedrawPass;
        firstRedrawPass = false;
        for (int slot = 0; slot < current.Homes.Length; slot++)
        {
            if (current.At(slot) is not { } client || !GameViewWindows.Available(client.Handle, client.Pid)) continue;
            var tile = previews[slot];
            try
            {
                var source = ObservePicture(client.Handle, client.Pid, nativeClients[slot]);
                var picture = tile is null ? source : tile.TryGetDisplayedClient(out var rectangle)
                    ? ObservePicture(tile.Handle, Environment.ProcessId, rectangle)
                    : new(GameViewPictureKind.Unknown, 0, "Preview geometry is settling.");
                string distinction = tile is null ? "native-window" :
                    picture.Kind == GameViewPictureKind.PartialDark && source.Kind == GameViewPictureKind.Content
                    ? "preview-partially-dark-source-content" :
                    picture.Kind == GameViewPictureKind.Dark && source.Kind == GameViewPictureKind.Content
                    ? "preview-dark-source-content" : source.Kind == GameViewPictureKind.PartialDark
                    ? "source-partially-dark" : source.Kind == GameViewPictureKind.Dark
                    ? "source-dark" : "source-obscured-or-not-independently-confirmed";
                trace?.Event("picture-observation", $"Pass={pass}; slot={slot + 1}; {distinction}; " +
                    $"source={source.Kind}({source.Samples}, {source.Reason}); picture={picture.Kind}({picture.Samples}, {picture.Reason}). " +
                    "Samples are diagnostic, not proof of a fresh frame.", client.Handle);
                // Reconnect once after a new destination is visible, even if the
                // initial picture had the expected dimensions. Later retries are
                // limited to dark, partially dark or unobservable pictures;
                // these observations never cause resizing, activation or a
                // layout failure, including legitimate dark EQ scenes.
                if (repair && (reconnectVisibleDestinations || tile?.NeedsPictureReconnect == true || picture.Kind != GameViewPictureKind.Content))
                {
                    RequestPictureRedraw(client);
                    if (tile is not null && tile.ReconnectPicture())
                        trace?.Event("picture-reconnected", $"Pass={pass}; recreated thumbnail registration without changing game geometry.", client.Handle);
                }
                else if (!repair && picture.Kind != GameViewPictureKind.Content)
                    trace?.Event("picture-unconfirmed", "Startup retries finished. Keeping the layout; the visible picture is dark, partially dark or could not be sampled reliably.", client.Handle);
            }
            catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception or
                System.Runtime.InteropServices.ExternalException or ArgumentException)
            {
                // The original thumbnail remains registered if replacement fails.
                // Geometry/ownership failures are handled by the normal monitor.
                trace?.Event("picture-refresh-deferred", $"Pass={pass}; {error.Message}", client.Handle);
            }
        }
        if (redrawSchedule.Complete)
            trace?.Event("picture-settling-ended", "Bounded startup picture recovery finished; no further redraw requests are scheduled.");
    }
}
