using TeamBar;

namespace TeamBar
{
    internal sealed record SequenceCommand(AbilityStep Step, TypeTextStep Text, AbilityCommandGuard Guard,
        string Source, ObservedZone Zone, uint? Target);
    internal sealed record AbilityReading(AbilityPick Pick, TargetCapture? Target);
}

internal sealed partial class FloatingWorkspace
{
    // Allow EQ to report a newly applied effect before trying that same cast again.
    private readonly Dictionary<(int Pid, long Started, int Zone, uint Spawn, SpellTargetKind Kind, int Id), long> settling = [];
    private static (int, long, int, uint, SpellTargetKind, int) EffectKey(TargetCapture target, AbilityAction source) =>
        (target.ProcessId, target.ProcessStartedUtcTicks, target.Zone.Id, target.Target!.SpawnId, source.Kind, source.Id);

#if !TEAMBAR_PUBLIC_RELEASE
    internal Func<DetectedClient, AbilityStep, AbilityReading>? SequenceAbilityFixture;
#endif
    private AbilityReading ReadSequenceAbility(DetectedClient client, AbilityStep step, long due)
    {
#if !TEAMBAR_PUBLIC_RELEASE
        if (SequenceAbilityFixture != null) return SequenceAbilityFixture(client, step);
#endif
        if (!GameDataAccess.IsEnabled(MemoryFeature.SpellBarData) || client.UserAssigned || client.ClientChannel != "Live")
            return new(AbilityPick.Unavailable("Enable Spell Bar Data and connect a verified Live character."), null);
        var names = SpellNameCatalog.ReadForClient(client);
        var snapshot = AbilityReader.Capture(client, names,
            step.Entries.Any(e => e.Kind == SpellTargetKind.AlternateAbility || e.Slow == SlowTracking.LanguidBite),
            step.Entries.Any(e => e.Kind == SpellTargetKind.Item));
        var target = step.Mode == AbilityMode.FirstMissing
            ? TargetBuffDecoder.CaptureTarget(client.ProcessId, client.StartedUtcTicks, MemoryFeature.SpellBarData, classifyPets: true)
            : ReadSpellTarget(client.ProcessId, client.StartedUtcTicks);
        return new(AbilityPriority.Evaluate(step, snapshot, names, target,
            a => step.Mode == AbilityMode.FirstMissing && settling.GetValueOrDefault(EffectKey(target, a)) > due), target);
    }

    private async Task<bool> PrepareAbilities(SequenceRun run, RoutedTap[] steps, Dictionary<int, RoutedTap> selections,
        Dictionary<int, (AbilityAction Source, TargetCapture Target)> applied, long due, long revision)
    {
        foreach (var key in settling.Where(p => p.Value <= due).Select(p => p.Key).ToArray()) settling.Remove(key);
        var requests = steps.Select(t => (Tap: t, Client: current.SingleOrDefault(c => c.ProcessId == t.ProcessId))).ToArray();
        var results = await Task.Run(() => requests.Select(pair =>
        {
            try
            {
                return pair.Client == null ? null : ReadSequenceAbility(pair.Client, pair.Tap.Ability ?? pair.Tap.Generated!.Step, due);
            }
            catch (Exception e) when (GroupCommandRunner.ReadFailure(e)) { return null; }
        }).ToArray());
        if (revision != priorityRevision || !sequenceRuns.Contains(run) || !busy || !connected || cancelInFlight || IsDisposed || Disposing)
            return false;
        if (run.SourceValid?.Invoke() == false)
        { SkipStaleButton(run, "Ability sequence changed", "settings_changed"); return false; }
        for (int i = 0; i < steps.Length; i++)
        {
            var (tap, client) = requests[i];
            var pid = tap.ProcessId;
            var pick = results[i]?.Pick;
            var target = results[i]?.Target;
            var step = tap.Ability ?? tap.Generated!.Step;
            var command = tap.Generated;
            if (client == null || !current.Any(c => Identity.Same(c, client)) || target == null ||
                target.ProcessId != pid || target.ProcessStartedUtcTicks != client.StartedUtcTicks ||
                target.CharacterName != client.Character.Name || target.CharacterClass != client.Character.Class ||
                target.ClientChannel != client.ClientChannel || target.BuildSha256 != client.BuildSha256 ||
                (DateTimeOffset.UtcNow - target.ObservedAtUtc).TotalMilliseconds is < -100 or > 1000 ||
                TapClock() - due >= 1000 || !GameDataAccess.IsEnabled(MemoryFeature.SpellBarData) ||
                run.Confirmed.TryGetValue(pid, out var member) && (member.Member.SpawnId != target.Target?.SpawnId || member.Zone != target.Zone) ||
                tap.StopOnTargetChange && run.Targets.TryGetValue(pid, out var baseline) &&
                    (baseline.Target?.SpawnId != target.Target?.SpawnId || baseline.Zone != target.Zone) ||
                pick?.Action == null || command != null && (pick.Command != command.Text || pick.Action.Identity != command.Source ||
                    command.Zone != target.Zone || command.Target != target.Target?.SpawnId))
            {
                BlockAbility(run, pid, command != null ? "Command changed · check unfinished chat text"
                    : pick?.Action == null ? pick?.Status ?? "Ability unavailable" : "Target or character changed", command == null);
                continue;
            }
            if (step.Mode == AbilityMode.FirstMissing) applied[pid] = (pick.Action, target);
            if (command != null) continue; // Verified the pinned command before typing or submitting.
            if (pick.Command is { } text)
            {
                run.Plan.ExpandAbility(tap, new(step, text, new(client, text), pick.Action.Identity, target.Zone, target.Target?.SpawnId));
                continue;
            }
            if (pick.Key is not { } key) { BlockAbility(run, pid, "No verified shortcut", true); continue; }
            var chord = SpellOverlayKey.Parse(key);
            selections[pid] = tap with { Ability = null, Key = key, Scan = chord.Scan, Modifiers = chord.Modifiers };
        }
        return true;
    }

    private void BlockAbility(SequenceRun run, int pid, string message, bool retry)
    {
        EndBlockedAction(run, pid, TapClock(), skipCycle: retry && run == repeatRun);
        sequenceRecipientsSkipped = true;
        lastSequenceStopStatus = message;
        Write("sequence_ability_skipped", new { pid, message });
    }

    private void CheckGeneratedCommands(SequenceRun run, long due)
    {
        foreach (var tap in run.Plan.Due(due).Where(t => t.Generated != null).ToArray())
        {
            var result = tap.Generated!.Guard.Check(tap.TextIndex, TapClock());
            if (result == AbilityCommandGuard.Result.Wait)
            {
                run.Plan.WaitForInput(tap.ProcessId, TapClock(), awaitingChat: true);
                _ = WakeForChatRefresh(run, tap, run.Plan.NextReadyAt);
            }
            else if (result != AbilityCommandGuard.Result.Allow)
                BlockAbility(run, tap.ProcessId, AbilityCommandGuard.Message(result), false);
        }
    }
}
