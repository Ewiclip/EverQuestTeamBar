namespace TeamBar;

internal sealed partial class TeamBarApplication
{
    private readonly EqUiProfileCoordinator eqUiProfiles = new();
    private CancellationTokenSource? layoutUiLoad;
    private string? layoutUiStatus;

    // Only explicit "End layout" actions come here. Failed layout cleanup,
    // shutting down, and recovery must never start an in-game command.
    internal void EndGameViewWithUi()
    {
        if (activeGameView is not { } view) return;
        if (view.EndUiLayouts is not { Length: > 0 } bindings || layoutUiLoad is not null ||
            EqUiInputPause.Active || exiting || disposed || installerExit?.IsRequested == true)
        {
            EndGameView();
            return;
        }

        uint inputStamp = 0;
        EqUiPendingLoad[] pending = [];
        string? failure = null;
        try
        {
            inputStamp = EqUiProfileCoordinator.InputStamp();
            pending = PrepareForExit(view, bindings);
        }
        catch (Exception error) { failure = error.Message; }
        finally
        {
            // Never strand the desktop in a screen preset if an INI is
            // missing, its reviewed size is stale or a character logged out.
            view.Session.Dispose();
        }
        if (activeGameView is not null || view.Session.EndReason is not null || exiting || disposed) return;
        if (failure is not null)
            ReportUiStatus(null, "UI sync skipped. " + failure, failed: true);
        else
            LoadPreparedUis(null, pending, inputStamp);
    }

    private EqUiPendingLoad[] PrepareForExit(RunningView view, EqUiLayoutBinding[] bindings)
    {
        var synced = bindings.Where(b => eqUiProfiles.Store.Load(b.SnapshotId).Metadata.Sync is not null).ToArray();
        if (synced.Length == 0) return [];
        var clients = view.Clients.Where(c => c is not null &&
            GameViewWindows.Available((nint)c.Window, c.ProcessId)).ToArray();
        var pending = eqUiProfiles.PrepareForLayout(view.Layout with { UiLayouts = synced }, clients);
        for (int i = 0; i < pending.Length; i++)
        {
            var item = pending[i];
            var destination = ExitUiDestination(item.Profile.Metadata, view.Session.OriginalUiState(item.Client));
            EqUiProfileCoordinator.ValidatePreview(item.Profile, destination);
            pending[i] = item with { Binding = destination };
        }
        return pending;
    }

    internal static EqUiLayoutBinding ExitUiDestination(EqUiProfileMetadata metadata, (bool Maximized, Size Size)? original)
    {
        if (metadata.Sync is not { } sync || original is not { } source)
            throw new InvalidDataException($"No verified UI sync destination is available for {metadata.Character}.");
        var binding = sync.ForMode(metadata.Id, source.Maximized);
        if (!EqUiSyncSettings.Fits(binding, source.Size))
            throw new InvalidDataException($"{metadata.Character} will return to {source.Size.Width} × {source.Size.Height}. " +
                "Save a synchronized UI for that size first.");
        return binding;
    }

    private void ReportUiStatus(RunningView? view, string detail, bool failed = false)
    {
        if (!ReferenceEquals(activeGameView, view) || exiting || disposed) return;
        if (view is not null)
        {
            ShowLayoutStatus(layoutUiStatus = detail);
            return;
        }
        GameViewStatus = "Screen layout ended. " + detail;
        GameViewChanged?.Invoke(this, EventArgs.Empty);
        if (failed) tray.ShowBalloonTip(5000, "Team Bar UI sync", detail, System.Windows.Forms.ToolTipIcon.Warning);
    }

    // A null view is an explicit end after successful desktop restoration.
    private async void LoadPreparedUis(RunningView? view, EqUiPendingLoad[] pending, uint inputStamp)
    {
        if (pending.Length == 0) return;
        var cancellation = new CancellationTokenSource();
        layoutUiLoad = cancellation;
        int submitted = 0;
        try
        {
            if (EqUiProfileCoordinator.InputStamp() != inputStamp)
                throw new OperationCanceledException("Saved UI loading stopped because mouse or keyboard input changed.");
            foreach (var item in pending)
            {
                if (!ReferenceEquals(activeGameView, view) || exiting || disposed || installerExit?.IsRequested == true)
                    throw new OperationCanceledException("The screen layout changed before the saved UI was loaded.");
                cancellation.Token.ThrowIfCancellationRequested();
                ReportUiStatus(view, $"Loading saved UI for {item.Client.Character.Name} · keep mouse and keyboard idle.");
                Func<bool>? stillAllowed = view is null ? () => activeGameView is null && !exiting && !disposed &&
                    installerExit?.IsRequested != true && GameViewPlacements.MatchesUiDestination(item.Client, item.Binding) : null;
                var result = await eqUiProfiles.ApplyPreparedAsync(item, cancellation.Token, inputStamp, stillAllowed);
                submitted++;
                if (!result.ContinueBatch || result.CompletedInputStamp is not { } completedStamp)
                    throw new OperationCanceledException("The last command was sent, but input or focus changed. Remaining characters were left unchanged.");
                inputStamp = completedStamp;
            }
            ReportUiStatus(view, $"Sent saved UI commands to {submitted} character(s). Check the arrangement in EQ.");
        }
        catch (Exception error)
        {
            ReportUiStatus(view, $"Saved UI loading stopped ({submitted}/{pending.Length} commands sent). {error.Message}", failed: true);
        }
        finally
        {
            if (ReferenceEquals(layoutUiLoad, cancellation)) layoutUiLoad = null;
            cancellation.Dispose();
            if (activeGameView is null) CheckIdle();
        }
    }
}
