namespace TeamBar;

internal static class GroupCommandRunner
{
    private sealed record Recipient(DetectedClient Client, string? Override, int Slot = 0, uint SpawnId = 0,
        GroupHotbutton? Detected = null);
    private sealed record Step(Recipient Recipient, RoutedTap? Tap, bool Selecting, string? Problem);

    internal static bool ReadFailure(Exception error) => error is InvalidDataException or IOException
        or UnauthorizedAccessException or InvalidOperationException or ArgumentException
        or System.ComponentModel.Win32Exception or OverflowException;

    internal static async Task<string> Run(GroupCommand command, DetectedClient sender, DetectedClient[] roster, ShortcutBinding[] bindings,
        Func<DetectedClient, GroupSnapshot> capture, Func<DetectedClient, int, string> partyKey,
        Func<RoutedTap[], long, Task<bool>> send, Func<bool> active, CancellationToken token)
    {
        var issues = new List<string>();
        var pending = new List<Recipient>();
        foreach (var client in roster.Where(c => c.ProcessId != sender.ProcessId))
        {
            string? key = command.Key(bindings, client.Character);
            if (client.UserAssigned || client.ClientChannel != "Live")
                issues.Add(client.Character.Name + " needs a verified Live session.");
            else pending.Add(new(client, key));
        }

        int sent = 0;
        long deadline = 0;
        GroupSnapshot? original = null;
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
                return (Leader: leader, Steps: pending.Select(f => Prepare(command, f, leader, capture, partyKey)).ToArray());
            }, token);
            original ??= reading.Leader;
            if (!active()) { issues.Add("Leader or settings changed."); break; }

            pending.Clear();
            foreach (var step in reading.Steps)
            {
                if (step.Problem is not null)
                    issues.Add(step.Recipient.Client.Character.Name + " · " + step.Problem);
                else if (step.Selecting || step.Tap is null)
                    pending.Add(step.Recipient);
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
            // without ever replaying its targeting key or a delivered command.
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
        return $"{command.Name} {sender.Character.Name} · {sent} of {roster.Length - 1} hotkeys sent. " + string.Join(" ", issues);
    }

    private static Step Prepare(GroupCommand command, Recipient recipient, GroupSnapshot leader, Func<DetectedClient, GroupSnapshot> capture,
        Func<DetectedClient, int, string> partyKey)
    {
        var client = recipient.Client;
        Step Skip(string message) => new(recipient, null, false, message);
        try
        {
            var current = capture(client);
            int slot = current.Slot(leader.Self);
            if (current.Zone != leader.Zone || slot == 0 || leader.Slot(current.Self) == 0)
                return Skip("Outside the group or zone.");
            if (recipient.Slot != 0 && (slot != recipient.Slot || current.Self.SpawnId != recipient.SpawnId))
                return Skip("Group position or character changed.");

            bool selecting = !current.Targets(leader.Self);
            if (selecting && recipient.Slot != 0) return new(recipient, null, false, null);
            string? hotkey = recipient.Override;
            if (hotkey is null)
            {
                // Check before changing targets and again before pressing the hotbutton.
                var detected = GroupHotbutton.Find(command, client);
                if (detected.Key is null) return Skip(detected.Detail);
                if (recipient.Detected is not null && recipient.Detected != detected)
                    return Skip($"The EQ {command.Name} binding changed.");
                recipient = recipient with { Detected = detected };
                hotkey = detected.Key;
            }
            string chord = selecting ? partyKey(client, slot) : hotkey;
            var key = SpellOverlayKey.Parse(chord);
            if (!selecting && key.Modifiers == 0 && key.Scan is >= 0x3b and <= 0x40)
                return Skip($"Choose a {command.Name} key outside F1–F6.");
            var tap = new RoutedTap(client.ProcessId, client.Character.Class, client.Character.Name, chord, key.Scan, key.Modifiers);
            return new(recipient with { Slot = slot, SpawnId = current.Self.SpawnId }, tap, selecting, null);
        }
        catch (Exception error) when (ReadFailure(error))
        {
            return Skip(error is InvalidDataException ? error.Message : "Group data or EQ key settings unavailable.");
        }
    }
}
