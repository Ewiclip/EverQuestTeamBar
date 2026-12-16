namespace TeamBar;

internal sealed partial class GameViewSession
{
    internal (bool Maximized, Size Size)? OriginalUiState(DetectedClient client) =>
        ended ? null : placements.OriginalUiState(client);

    private int automaticPromotionSuspensions;
    internal bool AutomaticPromotionSuspended => automaticPromotionSuspensions != 0;

    // The caller holds this on the layout dispatcher while focusing a character
    // for /copylayout, including restoring focus before releasing the lease.
    // Placement verification and renderer recovery continue during the load.
    internal IDisposable SuspendAutomaticPromotion()
    {
        foregroundDispatcher.VerifyAccess();
        ObjectDisposedException.ThrowIf(ended, this);
        if (updating || fixedClick is not null)
            throw new InvalidOperationException("Wait for the current screen layout change or preview click to finish before loading an EQ UI.");
        automaticPromotionSuspensions++;
        foregroundCheck?.Abort();
        foregroundCheck = null;
        CancelCursorReturn();
        return new UiLoadingLease(this);
    }

    private sealed class UiLoadingLease(GameViewSession session) : IDisposable
    {
        private GameViewSession? owner = session;
        public void Dispose()
        {
            if (owner is not { } current) return;
            current.foregroundDispatcher.VerifyAccess();
            owner = null;
            current.automaticPromotionSuspensions--;
        }
    }

#if !TEAMBAR_PUBLIC_RELEASE
    internal bool QueueForegroundActivationForTest(nint window)
    {
        OnForegroundChanged(foregroundHook, ForegroundEvent, window, 0, 0, 0, 0);
        return foregroundCheck is not null;
    }
#endif
}

internal sealed partial class GameViewPlacements
{
    // Look up the first placement for this precise game session. The current
    // slot can change when windows swap, and restoration removes the entry.
    internal (bool Maximized, Size Size)? OriginalUiState(DetectedClient client)
    {
        var entry = entries.FirstOrDefault(e => e.Pid == client.ProcessId && e.Started == client.StartedUtcTicks &&
            e.Window == client.Window);
        if (entry?.OriginalClientSize is not { Width: > 0, Height: > 0 } size) return null;
        return (entry.OriginalPlacement.Maximized, size);
    }

    internal static bool MatchesUiDestination(DetectedClient client, EqUiLayoutBinding destination)
    {
        nint window = (nint)client.Window;
        return GameViewWindows.Available(window, client.ProcessId) && !RequiresWindowedMode(window) &&
            IsZoomed(window) == (destination.LayoutKey != "Windowed") && GetClientRect(window, out var bounds) &&
            EqUiSyncSettings.Fits(destination, bounds.Rectangle.Size);
    }
}
