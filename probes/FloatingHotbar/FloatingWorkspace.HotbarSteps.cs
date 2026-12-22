using TeamBar;

internal sealed partial class FloatingWorkspace
{
    internal Func<DetectedClient, GroupHotbutton.SavedBindings> ReadHotbarBindings = GroupHotbutton.ReadForGroup;

    private async Task<Dictionary<int, RoutedTap>> PrepareHotbarSteps(SequenceRun run,
        (RoutedTap[] Steps, int Index, HotbarSequence.PageAttempt? SentPage)[] checks, long due, long revision)
    {
        var taps = new Dictionary<int, RoutedTap>();
        var requests = checks.Select(c => (Step: c, Client: current.SingleOrDefault(client =>
            client.ProcessId == c.Steps[c.Index].ProcessId))).ToArray();
        var results = await Task.Run(() => requests.Select(request =>
        {
            var step = request.Step;
            try
            {
                if (request.Client is { UserAssigned: false, ClientChannel: "Live" } client &&
                    GameDataAccess.IsEnabled(MemoryFeature.SpellBarData))
                {
                    var files = ReadHotbarBindings(client);
                    return HotbarSequence.Evaluate(step.Steps, step.Index, step.SentPage, TapClock(), files);
                }
            }
            catch (Exception error) when (GroupCommandRunner.ReadFailure(error))
            { return new HotbarSequence.Decision(Problem: "Cannot read EQ hotbar pages or key settings."); }
            return new HotbarSequence.Decision(Problem: "Verify the Live character and enable Spell Bar Data.");
        }).ToArray());
        if (revision != priorityRevision || !sequenceRuns.Contains(run) || !busy || !connected || cancelInFlight || IsDisposed || Disposing)
            return taps;
        long now = TapClock();
        for (int i = 0; i < requests.Length; i++)
        {
            var (step, client) = requests[i];
            var action = step.Steps[step.Index];
            int pid = action.ProcessId;
            var result = results[i];
            if (result.Problem != null || now - due >= 400 || client == null ||
                !current.Any(c => Identity.Same(client, c)) || !GameDataAccess.IsEnabled(MemoryFeature.SpellBarData))
            {
                run.Plan.Stop(pid, now);
                sequenceRecipientsSkipped = true;
                lastSequenceStopStatus = $"{action.Label} · {result.Problem ?? "Hotbar reading expired."}";
                TeamBarApplication.Current?.ReportHotbarProblem(lastSequenceStopStatus);
                Write("hotbar_step_skipped", new { pid, step.Index, reason = lastSequenceStopStatus });
            }
            else if (result.Tap is { } tap)
            {
                if (result.Attempt is { } attempt)
                {
                    run.Plan.PreparePage(pid, attempt);
                    if (attempt.Retry) Write("hotbar_page_retry_requested", new { pid, step.Index, action.PageStep });
                }
                taps.Add(pid, tap);
            }
            else if (result.PageConfirmed is bool confirmed)
            {
                run.Plan.ObserveSelection(pid, now, confirmed);
                if (confirmed) Write("hotbar_page_confirmed", new { pid, action.PageStep });
            }
        }
        return taps;
    }
}
