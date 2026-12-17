namespace TeamBar;

internal static class GroupFollow
{
    private sealed record Follower(DetectedClient Client, string? Override, int Slot = 0, uint SpawnId = 0,
        FollowHotbutton? Detected = null);
    private sealed record Step(Follower Follower, RoutedTap? Tap, bool Selecting, string? Problem);

    internal static bool ReadFailure(Exception error) => error is InvalidDataException or IOException
        or UnauthorizedAccessException or InvalidOperationException or ArgumentException
        or System.ComponentModel.Win32Exception or OverflowException;

    internal static async Task<string> Run(DetectedClient sender, DetectedClient[] roster, ShortcutBinding[] bindings,
        Func<DetectedClient, FollowSnapshot> capture, Func<DetectedClient, int, string> partyKey,
        Func<RoutedTap[], long, Task<bool>> send, Func<bool> active, CancellationToken token)
    {
        var issues = new List<string>();
        var pending = new List<Follower>();
        foreach (var client in roster.Where(c => c.ProcessId != sender.ProcessId))
        {
            string? key = KeyboardShortcuts.FollowKey(bindings, client.Character);
            if (client.UserAssigned || client.ClientChannel != "Live")
                issues.Add(client.Character.Name + " needs a verified Live session.");
            else pending.Add(new(client, key));
        }

        int sent = 0;
        long deadline = 0;
        FollowSnapshot? original = null;
        while (pending.Count > 0)
        {
            token.ThrowIfCancellationRequested();
            if (!active()) { issues.Add("Leader or settings changed."); break; }
            long observed = Environment.TickCount64;
            var reading = await Task.Run(() =>
            {
                var leader = capture(sender);
                if (original is not null && (original.Self != leader.Self || original.Zone != leader.Zone))
                    throw new InvalidDataException("Leader changed or zoned.");
                return (Leader: leader, Steps: pending.Select(f => Prepare(f, leader, capture, partyKey)).ToArray());
            }, token);
            original ??= reading.Leader;
            if (!active()) { issues.Add("Leader or settings changed."); break; }

            pending.Clear();
            foreach (var step in reading.Steps)
            {
                if (step.Problem is not null)
                    issues.Add(step.Follower.Client.Character.Name + " · " + step.Problem);
                else if (step.Selecting || step.Tap is null)
                    pending.Add(step.Follower);
            }

            var batch = reading.Steps.Where(s => s.Tap is not null).ToArray();
            if (batch.Length > 0)
            {
                if (!await send(batch.Select(s => s.Tap!).ToArray(), observed))
                { issues.Add("Sender busy, focus changed or delivery unconfirmed."); break; }
                sent += batch.Count(s => !s.Selecting);
            }
            if (pending.Count == 0) break;
            // Wait from the native release acknowledgement. Poll a slow client
            // without ever replaying its targeting key or a delivered Follow.
            if (deadline == 0)
            {
                deadline = Environment.TickCount64 + 850;
                await Task.Delay(100, token);
            }
            else if (Environment.TickCount64 >= deadline)
            {
                issues.Add("Target unconfirmed for " + string.Join(", ", pending.Select(f => f.Client.Character.Name)) + ".");
                break;
            }
            else await Task.Delay(50, token);
        }
        if (roster.Length < 2) issues.Add("Connect another group member in Hot Keys.");
        return $"Follow {sender.Character.Name} · {sent} of {roster.Length - 1} hotkeys sent. " + string.Join(" ", issues);
    }

    private static Step Prepare(Follower follower, FollowSnapshot leader, Func<DetectedClient, FollowSnapshot> capture,
        Func<DetectedClient, int, string> partyKey)
    {
        var client = follower.Client;
        Step Skip(string message) => new(follower, null, false, message);
        try
        {
            var current = capture(client);
            int slot = current.Slot(leader.Self);
            if (current.Zone != leader.Zone || slot == 0 || leader.Slot(current.Self) == 0)
                return Skip("Outside the group or zone.");
            if (follower.Slot != 0 && (slot != follower.Slot || current.Self.SpawnId != follower.SpawnId))
                return Skip("Group position or character changed.");

            bool selecting = !current.Targets(leader.Self);
            if (selecting && follower.Slot != 0) return new(follower, null, false, null);
            string? follow = follower.Override;
            if (follow is null)
            {
                // Check before changing targets and again before pressing Follow.
                var detected = FollowHotbutton.Find(client);
                if (detected.Key is null) return Skip(detected.Detail);
                if (follower.Detected is not null && follower.Detected != detected)
                    return Skip("The EQ Follow binding changed.");
                follower = follower with { Detected = detected };
                follow = detected.Key;
            }
            string chord = selecting ? partyKey(client, slot) : follow;
            var key = SpellOverlayKey.Parse(chord);
            if (!selecting && key.Modifiers == 0 && key.Scan is >= 0x3b and <= 0x40)
                return Skip("Choose a Follow key outside F1–F6.");
            var tap = new RoutedTap(client.ProcessId, client.Character.Class, client.Character.Name, chord, key.Scan, key.Modifiers);
            return new(follower with { Slot = slot, SpawnId = current.Self.SpawnId }, tap, selecting, null);
        }
        catch (Exception error) when (ReadFailure(error))
        {
            return Skip(error is InvalidDataException ? error.Message : "Group data or EQ key settings unavailable.");
        }
    }
}
