namespace TeamBar;

internal static class GroupCommandRunner
{
    private enum Stage { Command, Page, Target }
    private sealed record Recipient(DetectedClient Client, string? Override, int Slot = 0, uint SpawnId = 0,
        GroupHotbutton? Detected = null, ObservedTarget? Previous = null, string? Toggle = null,
        Stage WaitingFor = Stage.Command, long Deadline = 0);
    private sealed record Step(Recipient Recipient, RoutedTap? Tap = null, string? Problem = null, bool Matched = false);

    // Only compare identities after verifying the zone. A name alone cannot
    // distinguish two nearby NPCs, and a corpse can retain its old spawn ID.
    private static bool SameTarget(ObservedTarget? current, ObservedTarget? expected) =>
        current is not null && expected is not null && current.SpawnId == expected.SpawnId &&
        current.RawType == expected.RawType && current.Name == expected.Name;

    internal static bool ReadFailure(Exception error) => error is InvalidDataException or IOException
        or UnauthorizedAccessException or InvalidOperationException or ArgumentException
        or System.ComponentModel.Win32Exception or OverflowException;

    internal static async Task<string> Run(GroupCommand command, DetectedClient sender, DetectedClient[] roster, ShortcutBinding[] bindings,
        Func<DetectedClient, GroupSnapshot> capture, Func<DetectedClient, int, string> partyKey,
        Func<RoutedTap[], long, Task<bool>> send, Func<bool> active, CancellationToken token, Func<DetectedClient, string?>? lastTargetKey = null,
        bool repeatAssist = false, bool waitForAssist = false, Func<DetectedClient, GroupHotbutton.SavedBindings>? readButtons = null)
    {
        readButtons ??= GroupHotbutton.ReadForGroup;
        var issues = new List<string>();
        var pending = new List<Recipient>();
        var restore = new List<Recipient>();
        var switched = new List<Recipient>();
        var assisting = new List<Recipient>();
        if (command != GroupCommand.Follow) lastTargetKey = null;
        repeatAssist &= command == GroupCommand.Assist;
        foreach (var client in roster.Where(c => c.ProcessId != sender.ProcessId))
        {
            string? key = command.Key(bindings, client.Character);
            if (client.UserAssigned || client.ClientChannel != "Live")
                issues.Add(client.Character.Name + " needs a verified Live session.");
            else pending.Add(new(client, key));
        }

        int sent = 0, matched = 0;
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
                // Keep the same goal through the party-key / Assist handshake.
                // A later cycle starts fresh if the leader switches targets.
                var goal = repeatAssist ? leader.Target : null;
                bool wait = repeatAssist && (goal is not { SpawnId: > 0, RawType: 0 or 1, Level: > 0 } ||
                    string.IsNullOrWhiteSpace(goal.Name) || original is not null && !SameTarget(goal, original.Target));
                return (Leader: leader, Steps: wait ? null :
                    pending.Select(f => Prepare(command, f, leader, capture, partyKey, lastTargetKey, goal, readButtons)).ToArray());
            }, token);
            if (!active()) { issues.Add("Leader or settings changed."); break; }
            if (reading.Steps is null)
            {
                issues.Add(original is null ? "Waiting for the leader to target a player or NPC." :
                    "Leader's target changed. Waiting for the next cycle.");
                break;
            }
            original ??= reading.Leader;

            pending.Clear();
            foreach (var step in reading.Steps)
            {
                if (step.Matched) matched++;
                else if (step.Problem is not null)
                    issues.Add(step.Recipient.Client.Character.Name + " · " + step.Problem);
                else if (step.Tap is null)
                    pending.Add(step.Recipient);
            }

            var batch = reading.Steps.Where(s => s.Tap is not null).ToArray();
            if (batch.Length > 0)
            {
                if (!await send(batch.Select(s => s.Tap!).ToArray(), observed))
                {
                    issues.Add("Sender busy, focus changed or delivery unconfirmed.");
                    foreach (var step in batch.Where(s => s.Recipient.WaitingFor == Stage.Page))
                        issues.Add($"{step.Recipient.Client.Character.Name} · Hotbar page selection unconfirmed.");
                    break;
                }
                foreach (var step in batch)
                {
                    var receiver = step.Recipient;
                    if (receiver.WaitingFor != Stage.Command)
                    {
                        if (receiver.WaitingFor == Stage.Page) switched.Add(receiver);
                        pending.Add(receiver with { Deadline = Environment.TickCount64 + 850 });
                        continue;
                    }
                    sent++;
                    if (command == GroupCommand.Assist && waitForAssist) assisting.Add(receiver);
                    if (receiver.Previous is not null) restore.Add(receiver);
                }
            }
            if (pending.Count == 0) break;
            // Each page and target key gets its own confirmation window from
            // release. A slow receiver cannot cause another key to be replayed.
            await Task.Delay(batch.Any(s => s.Recipient.WaitingFor != Stage.Command) ? 100 : 50, token);
        }
        if (switched.Count > 0 && original is not null)
            await RestorePages(switched, original, capture, readButtons, send, active, issues, token);
        if (restore.Count > 0 && lastTargetKey is not null && original is not null && active())
            await RestoreTargets(restore, sender, original, capture, lastTargetKey, send, active, issues, token);

        if (assisting.Count > 0 && original is not null)
        {
            // A native release can precede EQ switching away from the group
            // member. Give it a bounded window before letting a due repeat run.
            long until = Environment.TickCount64 + 400;
            while (assisting.Count > 0 && active())
            {
                await Task.Delay(50, token);
                if (!active()) break;
                var remaining = await Task.Run(() => assisting.Where(recipient =>
                {
                    try
                    {
                        var view = capture(recipient.Client);
                        return view.Zone == original.Zone && view.Self.SpawnId == recipient.SpawnId && view.Targets(original.Self);
                    }
                    catch (Exception error) when (ReadFailure(error)) { return true; }
                }).ToList(), token);
                assisting = remaining;
                if (Environment.TickCount64 >= until)
                {
                    if (assisting.Count > 0) issues.Add("Target change unconfirmed for " +
                        string.Join(", ", assisting.Select(r => r.Client.Character.Name)) + ".");
                    break;
                }
            }
        }

        if (matched > 0) issues.Add($"{matched} already on target.");
        if (roster.Length < 2) issues.Add("Connect another group member in Action Buttons.");
        return $"{command.Name} {sender.Character.Name} · {sent} of {roster.Length - 1} hotkeys sent. " + string.Join(" ", issues);
    }

    private static Step Prepare(GroupCommand command, Recipient recipient, GroupSnapshot leader, Func<DetectedClient, GroupSnapshot> capture,
        Func<DetectedClient, int, string> partyKey, Func<DetectedClient, string?>? lastTargetKey, ObservedTarget? goal,
        Func<DetectedClient, GroupHotbutton.SavedBindings> readButtons)
    {
        var client = recipient.Client;
        Step Skip(string message) => new(recipient, Problem: message);
        try
        {
            if (recipient.Deadline != 0 && Environment.TickCount64 >= recipient.Deadline)
                return Skip(recipient.WaitingFor == Stage.Page ? "Hotbar page unconfirmed." : "Target unconfirmed.");
            var current = capture(client);
            int slot = current.Slot(leader.Self);
            if (current.Zone != leader.Zone || slot == 0 || leader.Slot(current.Self) == 0)
                return Skip("Outside the group or zone.");
            if (recipient.Slot != 0 && (slot != recipient.Slot || current.Self.SpawnId != recipient.SpawnId))
                return Skip("Group position or character changed.");

            if (goal is not null && current.Target?.SpawnId == goal.SpawnId)
                return SameTarget(current.Target, goal) ? new(recipient, Matched: true)
                    : Skip("Target readings disagree. Waiting for the next cycle.");
            bool selecting = !current.Targets(leader.Self);
            if (selecting && recipient.WaitingFor == Stage.Target) return new(recipient);
            recipient = recipient with { Slot = slot, SpawnId = current.Self.SpawnId };
            string? hotkey = recipient.Override;
            if (hotkey is null)
            {
                var files = readButtons(client);
                var detected = files.Find(command);
                // Select a page once, then require the exact same social on the
                // confirmed page before changing targets or pressing its key.
                if (recipient.Detected is { Slot: { } destination, Switch: { } change } original)
                {
                    int? activePage = files.Pages?.Selected(destination.Bar);
                    if (recipient.WaitingFor == Stage.Page && activePage == change.OriginalPage && detected == original)
                        return new(recipient);
                    if (activePage != destination.Page || detected.Switch != null || !original.SameAction(detected))
                        return Skip($"The EQ {command.Name} page or binding changed.");
                }
                else if (recipient.Detected != null && recipient.Detected != detected)
                    return Skip($"The EQ {command.Name} binding changed.");
                if (detected.Key is null) return Skip(detected.Detail);
                recipient = recipient with { Detected = recipient.Detected ?? detected };
                if (detected.Switch is { } page)
                {
                    if (recipient.WaitingFor != Stage.Command) return Skip("Hotbar page changed.");
                    if (selecting) _ = partyKey(client, slot); // Check that selection is possible before moving pages.
                    return new(recipient with { WaitingFor = Stage.Page }, Tap(client, page.SelectKey));
                }
                hotkey = detected.Key;
            }
            if (selecting && lastTargetKey is not null && current.Target is { SpawnId: > 0, RawType: 0 or 1 } prior)
            {
                string? toggle = null;
                try { toggle = lastTargetKey(client); }
                catch (Exception e) when (ReadFailure(e)) { /* Optional restore must never block Follow. */ }
                recipient = recipient with { Previous = prior, Toggle = toggle == hotkey ? null : toggle };
            }
            string chord = selecting ? partyKey(client, slot) : hotkey;
            var tap = Tap(client, chord);
            if (!selecting && tap.Modifiers == 0 && tap.Scan is >= 0x3b and <= 0x40)
                return Skip($"Choose a {command.Name} key outside F1–F6.");
            return new(recipient with { WaitingFor = selecting ? Stage.Target : Stage.Command }, tap);
        }
        catch (Exception error) when (ReadFailure(error))
        {
            return Skip(error is InvalidDataException ? error.Message : "Group data or EQ key settings unavailable.");
        }
    }

    private static RoutedTap Tap(DetectedClient client, string chord)
    {
        var key = SpellOverlayKey.Parse(chord);
        return new(client.ProcessId, client.Character.Class, client.Character.Name, chord, key.Scan, key.Modifiers);
    }

    // Restore only a page we selected and only while it is still selected.
    // A manual page change or remapped key always takes precedence.
    private static async Task RestorePages(List<Recipient> switched, GroupSnapshot leader, Func<DetectedClient, GroupSnapshot> capture,
        Func<DetectedClient, GroupHotbutton.SavedBindings> readButtons, Func<RoutedTap[], long, Task<bool>> send,
        Func<bool> active, List<string> issues, CancellationToken token)
    {
        if (active()) await Task.Delay(100, token);
        if (!active()) { issues.Add("Hotbar page restoration cancelled."); return; }
        var pending = new List<Recipient>();
        long observed = Environment.TickCount64;
        var taps = await Task.Run(() =>
        {
            var batch = new List<RoutedTap>();
            foreach (var recipient in switched)
            {
                var client = recipient.Client;
                var page = recipient.Detected!.Switch!;
                var slot = recipient.Detected.Slot!;
                string reason;
                try
                {
                    var files = readButtons(client);
                    int? selected = files.Pages?.Selected(slot.Bar);
                    if (selected == page.OriginalPage) continue;
                    if (selected != slot.Page) reason = "page changed or unavailable";
                    else if (files.PageKey(slot.Bar, page.OriginalPage) != page.RestoreKey) reason = "page shortcut changed";
                    else
                    {
                        var current = capture(client);
                        if (current.Zone == leader.Zone && current.Self.SpawnId == recipient.SpawnId && current.Slot(leader.Self) == recipient.Slot)
                        {
                            batch.Add(Tap(client, page.RestoreKey));
                            pending.Add(recipient);
                            continue;
                        }
                        reason = "group or zone changed";
                    }
                }
                catch (Exception error) when (ReadFailure(error)) { reason = "EQ data unavailable"; }
                issues.Add($"{client.Character.Name} · Hotbar {slot.Bar} page {page.OriginalPage} restore skipped · {reason}.");
            }
            return batch.ToArray();
        }, token);
        if (taps.Length == 0) return;
        if (!active() || !await send(taps, observed))
        { issues.Add("Hotbar page restoration cancelled or delivery unconfirmed."); return; }
        await ConfirmRestores(pending, r => readButtons(r.Client).Pages?.Selected(r.Detected!.Slot!.Bar)
            == r.Detected!.Switch!.OriginalPage, "Hotbar page restore", active, issues, token);
    }

    // Only recipients that needed a selection and acknowledged Follow enter this pass.
    // A second toggle would undo a successful restore. Poll for confirmation without replay.
    private static async Task RestoreTargets(List<Recipient> recipients, DetectedClient sender, GroupSnapshot leader,
        Func<DetectedClient, GroupSnapshot> capture, Func<DetectedClient, string?> lastTargetKey,
        Func<RoutedTap[], long, Task<bool>> send, Func<bool> active, List<string> issues, CancellationToken token)
    {
        await Task.Delay(120, token);
        if (!active()) return;
        var pending = new List<Recipient>();
        var taps = new List<RoutedTap>();
        long observed = Environment.TickCount64;
        GroupSnapshot currentLeader;
        try { currentLeader = await Task.Run(() => capture(sender), token); }
        catch (Exception e) when (ReadFailure(e))
        { issues.Add("Restore skipped · Cannot verify the sender."); return; }
        if (currentLeader.Zone != leader.Zone || currentLeader.Self != leader.Self)
        { issues.Add("Restore skipped · Sender changed or zoned."); return; }
        var checks = await Task.Run(() => recipients.Select(r =>
        {
            try
            {
                var current = capture(r.Client);
                if (current.Zone != leader.Zone || current.Self.SpawnId != r.SpawnId ||
                    currentLeader.Slot(current.Self) == 0 || current.Slot(leader.Self) != r.Slot || !current.Targets(leader.Self))
                    return "target or group changed";
                if (r.Toggle is null || lastTargetKey(r.Client) != r.Toggle)
                    return "check Toggle Last Two Targets in EQ";
                taps.Add(Tap(r.Client, r.Toggle));
                pending.Add(r);
                return null;
            }
            catch (Exception e) when (ReadFailure(e)) { return "EQ data unavailable"; }
        }).ToArray(), token);
        for (int i = 0; i < checks.Length; ++i)
            if (checks[i] is { } reason) issues.Add($"{recipients[i].Client.Character.Name} · Restore skipped · {reason}.");
        if (taps.Count == 0) return;
        if (!active() || !await send(taps.ToArray(), observed))
        { issues.Add("Target restoration cancelled or delivery unconfirmed."); return; }
        await ConfirmRestores(pending, r =>
        {
            var current = capture(r.Client);
            return current.Zone == leader.Zone && current.Self.SpawnId == r.SpawnId && SameTarget(current.Target, r.Previous);
        }, "Previous target", active, issues, token);
    }

    // Poll for the observed change. A slow response is never a reason to resend.
    private static async Task ConfirmRestores(List<Recipient> pending, Func<Recipient, bool> restored,
        string description, Func<bool> active, List<string> issues, CancellationToken token)
    {
        long deadline = Environment.TickCount64 + 850;
        while (pending.Count > 0 && Environment.TickCount64 < deadline && active())
        {
            await Task.Delay(70, token);
            var confirmed = await Task.Run(() => pending.Where(r =>
            {
                try { return restored(r); }
                catch (Exception e) when (ReadFailure(e)) { return false; }
            }).ToArray(), token);
            foreach (var r in confirmed) pending.Remove(r);
        }
        foreach (var r in pending) issues.Add($"{r.Client.Character.Name} · {description} unconfirmed.");
    }
}
