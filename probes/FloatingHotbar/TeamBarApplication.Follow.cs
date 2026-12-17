namespace TeamBar;

internal sealed partial class TeamBarApplication
{
    private CancellationTokenSource? followCancellation;
    private Task? followTask;
    private ShortcutBinding[] followKeys = [];
    internal string FollowStatus { get; private set; } = "";

    private void FollowShortcut(nint leaderWindow)
    {
        if (followTask is { IsCompleted: false }) return;
        followTask = FollowActiveCharacter(leaderWindow);
    }

    private async Task FollowActiveCharacter(nint leaderWindow)
    {
        var session = AppInputSession.Current;
        if (session is not { Ready: true })
        { ReportFollow("Wait for Hot Keys to reconnect."); return; }
        if (!GameDataAccess.IsEnabled(MemoryFeature.SpellBarData))
        { ReportFollow("Enable spell bar data to verify group members and targets."); return; }
        var roster = session.ShortcutClients;
        var sender = roster.SingleOrDefault(c => c.Window == leaderWindow.ToInt64());
        if (sender is null || sender.UserAssigned || sender.ClientChannel != "Live")
        { ReportFollow("Select a verified Live character to lead."); return; }

        var keys = followKeys;
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        followCancellation = cancellation;
        var token = cancellation.Token;
        bool Active() => !exiting && !disposed && installerExit?.IsRequested != true && keyboardShortcutsEnabled &&
            !token.IsCancellationRequested && !EqUiInputPause.Active && ReferenceEquals(followKeys, keys) &&
            GameDataAccess.IsEnabled(MemoryFeature.SpellBarData) && session.Ready &&
            ReferenceEquals(AppInputSession.Current, session) && Native.GetForegroundWindow() == leaderWindow &&
            session.ShortcutClients.Any(c => Identity.Same(c, sender) && !c.UserAssigned);

        async Task<bool> Send(RoutedTap[] taps, long observed)
        {
            bool Valid() => Active() && Environment.TickCount64 - observed < 400 &&
                taps.All(tap => roster.Any(c => c.ProcessId == tap.ProcessId &&
                    session.ShortcutClients.Any(now => Identity.Same(c, now) && !now.UserAssigned)));
            return Valid() && await session.SendFollowStep(taps, Valid).WaitAsync(token);
        }

        try
        {
            var result = await GroupFollow.Run(sender, roster, keys, GroupFollowReader.Capture,
                GroupFollowReader.PartyKey, Send, Active, token);
            ReportFollow(result);
        }
        catch (OperationCanceledException) { ReportFollow("Follow stopped. Check the connected characters."); }
        catch (Exception error) when (GroupFollow.ReadFailure(error)) { ReportFollow("Follow stopped · " + error.Message); }
        finally { followCancellation = null; }
    }

    private void ReportFollow(string message)
    {
        if (exiting || disposed) return;
        FollowStatus = message;
        foreach (var setup in setups.Values) setup.ShowFollowShortcutStatus(message);
        UpdateInputStatus(message);
        tray.ShowBalloonTip(4500, "All follow sender", message, System.Windows.Forms.ToolTipIcon.Info);
    }
}
