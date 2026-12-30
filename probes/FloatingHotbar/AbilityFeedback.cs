namespace TeamBar;

// Display-only. The scheduler always resolves the step again before sending.
internal sealed record AbilityFeedback(string Status, int? Seconds, string Detail)
{
    internal static Dictionary<string,AbilityFeedback> Sample(StandaloneButton[] buttons, DetectedClient[] clients,
        Dictionary<string,AbilitySnapshot>? snapshots = null, Func<string,TargetCapture?>? targets = null)
    {
        Dictionary<string,AbilityFeedback> result = [];
        if (buttons.Length == 0 || !GameDataAccess.IsEnabled(MemoryFeature.SpellBarData)) return result;
        var routes = new List<(string Id, int Pid, AbilityStep Step)>();
        foreach (var button in buttons)
        {
            try
            {
                foreach (var tap in StandaloneButtons.Resolve(button, clients).Where(t => t.Ability != null)
                    .DistinctBy(t => t.ProcessId)) routes.Add((button.Id, tap.ProcessId, tap.Ability!));
            }
            catch (InvalidDataException) { /* Routing conflicts have their own diagnostics. */ }
        }
        var picks = new List<(string Id, string Name, AbilityPick Pick)>();
        foreach (var group in routes.GroupBy(r => r.Pid))
        {
            if (clients.Where(c => c.ProcessId == group.Key).ToArray() is not [var client] ||
                client.UserAssigned || client.ClientChannel != "Live") continue;
            var character = client.Character.Name;
            try
            {
                var entries = group.SelectMany(r => r.Step.Entries).ToArray();
                var names = SpellNameCatalog.ReadForClient(client);
                var snapshot = snapshots?.GetValueOrDefault(character) ?? AbilityReader.Capture(client, names,
                    entries.Any(e => e.Kind == SpellTargetKind.AlternateAbility || e.Slow == SlowTracking.LanguidBite),
                    entries.Any(e => e.Kind == SpellTargetKind.Item));
                var target = targets?.Invoke(character);
                if (group.Any(r => r.Step.Mode == AbilityMode.FirstMissing) && target == null)
                    target = TargetBuffDecoder.CaptureTarget(client.ProcessId, client.StartedUtcTicks,
                        MemoryFeature.SpellBarData, classifyPets: true);
                if (target != null && (target.ProcessId != client.ProcessId || target.CharacterName != character ||
                    target.CharacterClass != client.Character.Class)) continue;
                foreach (var route in group)
                    picks.Add((route.Id, character, AbilityPriority.Evaluate(route.Step, snapshot, names, target)));
            }
            catch (Exception e) when (GroupCommandRunner.ReadFailure(e)) { /* Retry next display refresh. */ }
        }
        foreach (var button in picks.GroupBy(p => p.Id))
        {
            var first = button.OrderBy(p => p.Pick.Seconds ?? int.MaxValue).First().Pick;
            result.Add(button.Key, new(first.Status, first.Seconds,
                string.Join("\n", button.Select(p => $"{p.Name} · {p.Pick.Status}\n{p.Pick.Detail}"))));
        }
        return result;
    }
}
