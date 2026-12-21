using TeamBar;

internal sealed partial class FloatingWorkspace
{
    // A repeated Assist is a series of fresh group observations, never a
    // scheduled series of F-keys. It has its own clock alongside repeatRun.
    private sealed class AssistRepeat(string key, RepeatInterval interval, long sourceWindow,
        bool keyboard, DetectedClient leader, Func<bool> valid, Func<DetectedClient, Func<bool>, Task?> request)
    {
        internal readonly string Key = key;
        internal readonly RepeatInterval Interval = interval;
        internal readonly long SourceWindow = sourceWindow;
        internal readonly bool Keyboard = keyboard;
        internal readonly DetectedClient Leader = leader;
        internal readonly Func<bool> Valid = valid;
        internal long? FocusLostAt;
        internal readonly Func<DetectedClient, Func<bool>, Task?> Request = request;
        internal Task? Cycle;
        internal long Due;
    }

    private AssistRepeat? assistRepeat;
    private const string AssistRepeatStatus = "Repeating Assist · click to stop";

    private (bool Ok, string Message) DispatchGroupButton(StandaloneButton button, nint foreground,
        Func<bool> unchanged, bool repeat, long sourceWindow = 0, bool keyboard = false)
    {
        if (button.Preset is not { } command || TeamBarApplication.Current is not { } app ||
            foreground == 0 || foreground != Native.GetForegroundWindow() ||
            AppInputSession.Current?.UsesWorkspace(this) != true || !unchanged() ||
            current.SingleOrDefault(c => c.Window == foreground.ToInt64()) is not { UserAssigned: false, ClientChannel: "Live" } leader)
            return (false, "Select a connected EQ window.");
        if (!repeat || command != GroupCommand.Assist)
            return app.GroupShortcut(command, foreground, unchanged) == null
                ? (false, "Wait for the current group command to finish.") : (true, "Group action requested");
        if (!GameDataAccess.IsEnabled(MemoryFeature.SpellBarData))
            return (false, "Enable column data to verify group members and targets.");
        if (assistRepeat != null) return (false, "Stop the other repeating Assist button first.");
        if (TeamBarApplication.AssistRecipients(current, leader, button).Length < 2)
            return (false, "Select another connected character for repeated Assist.");
        var run = new AssistRepeat(RepeatActionKeys.Saved(button.Id), button.RepeatInterval ?? ActionSequenceSettings.DefaultRepeatInterval,
            sourceWindow, keyboard, leader,
            () => GameDataAccess.IsEnabled(MemoryFeature.SpellBarData) && AppInputSession.Current?.UsesWorkspace(this) == true,
            (sender, valid) =>
            {
                if (!unchanged()) { StopAssistRepeat("settings_changed"); return null; }
                return app.GroupShortcut(command, (nint)sender.Window, () => valid() && unchanged(), button);
            });
        assistRepeat = run;
        Write("assist_repeat_started", new { actionKey = run.Key, keyboard, leaderProcessId = leader.ProcessId });
        Invalidate();
        CheckAssistRepeat();
        return ReferenceEquals(run, assistRepeat) ? (true, AssistRepeatStatus) : (false, "Assist stopped · check the sending character.");
    }

    private void CheckAssistRepeat()
    {
        if (assistRepeat is not { } run) return;
        bool HasFocus() => TeamBarApplication.GroupFocusAllowed(ReadInputForeground(), run.Leader, current, repeatedAssist: true);
        bool HasSource() => ReferenceEquals(assistRepeat, run) && Ready && !cancelInFlight && !EqUiInputPause.Active && run.Valid() &&
            current.Any(c => !c.UserAssigned && Identity.Same(run.Leader, c)) &&
            (run.SourceWindow == 0 || IsWindow((nint)run.SourceWindow) && IsWindowVisible((nint)run.SourceWindow));
        bool Valid() => HasSource() && HasFocus();
        if (!HasSource()) { StopAssistRepeat("source_changed"); return; }
        // Windows can briefly focus the task switcher or no window at all.
        // Never send during that gap, and stop if focus stays outside EQ.
        if (!HasFocus())
        {
            long now = TapClock();
            run.FocusLostAt ??= now;
            if (now - run.FocusLostAt.Value >= 1000) StopAssistRepeat("focus_changed");
            return;
        }
        run.FocusLostAt = null;
        if (run.Cycle is { } prior)
        {
            if (!prior.IsCompleted) return;
            if (!prior.IsCompletedSuccessfully) { StopAssistRepeat("command_failed"); return; }
            run.Cycle = null;
            run.Due = TapClock() + (ChooseRepeatDelay ?? ScheduledTapSequence.ChooseDelay)(run.Interval);
        }
        if (TapClock() < run.Due || groupReservations != 0 || sequenceRuns.Any(r => r.KeyboardShortcut &&
            (r.Plan.InFlight || r.Plan.NextReadyAt <= TapClock() || r.Selecting.Count != 0 || r.Confirmed.Count != 0))) return;
        try
        {
            if (!CheckIdentities() || !HasSource()) { StopAssistRepeat("identity_changed"); return; }
            if (HasFocus()) run.Cycle = run.Request(run.Leader, Valid);
        }
        catch (InputSettingsPendingException) { run.Due = TapClock() + 100; }
        catch (Exception error) when (GroupCommandRunner.ReadFailure(error)) { StopAssistRepeat("settings_unavailable"); }
    }

    private void StopAssistRepeat(string reason)
    {
        if (assistRepeat is not { } run) return;
        assistRepeat = null;
        Write("assist_repeat_stopped", new { actionKey = run.Key, reason });
        status = "Assist repeat stopped";
        Invalidate();
    }
}
