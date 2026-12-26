namespace TeamBar;

// Invite team by @fadwen (Ewiclip/EverQuestTeamBar#23).
// EQ accepts whichever invitation is pending. Verify the inviter and group
// before accepting, including retries and the final Enter of a typed accept.
internal static class GroupInviteRunner
{
    internal sealed record Timing(int ClearMs = 850, int InputWaitMs = 1000, int ArrivalMs = 100, int RetryMs = 1000, int JoinMs = 2000,
        int FocusMs = GroupCommandRunner.FocusWaitMs, int InvitationWaitMs = 3000);
    // Ignored is null when invites were sent or there was nothing to do.
    internal sealed record Result(string Status, ShortcutIgnoreReason? Ignored = null);
    private const int GroupSize = 6, ClearAttempts = 2, KeyAccepts = 5, TypedAccepts = 3, FinalReads = 5;
    private const string Command = "/invite";
    private const string Unread = "Group or target reading unavailable.";
    private const string Undelivered = "Sender busy, focus changed or delivery unconfirmed.";
    private const string NewTarget = "Selected a target before accepting. Check EQ chat and accept the invite there.";
    private const string OtherGroup = "Already in another group. Leave it before inviting.";
    private const string Full = "The group is full.";
    private const string NotJoined = "Did not join. Check EQ chat for the reason.";

    private const string Manual = "Could not verify a pending invitation. Check EQ and accept manually.";
    private const string Conflict = "Invitation changed. Check the inviter and accept manually.";
    private const string OtherInvite = "Another invitation is pending. Check EQ before trying again.";
    private const string AlreadyJoined = "Already in the group.";
    private sealed record Acceptance(bool Member = false, string? Problem = null, bool Retry = false);

    private sealed class Typing(DetectedClient client, TypeTextStep text, GroupCommandRunner.CheckChat check, long giveUp)
    {
        internal DetectedClient Client => client;
        internal DetectedClient? Invitee { get; init; }
        internal RoutedTap[] Keys { get; } = text.Expand(GroupCommandRunner.Tap(client, "/")).ToArray();
        internal GroupCommandRunner.CheckChat Check => check;
        internal int Index;
        // EQ can take a moment to close chat after the last command.
        internal long GiveUp = giveUp;
        internal string? Problem;
        internal bool Finished => Problem != null || Index == Keys.Length;
    }

    internal static async Task<Result> Run(DetectedClient sender, DetectedClient[] roster,
        Func<DetectedClient, GroupMembership> capture, Func<DetectedClient, string?> acceptKey, Func<RoutedTap[], long, bool, Task<bool>> send,
        Func<bool> inviting, Func<bool> accepting, CancellationToken token,
        Func<DetectedClient, TypeTextStep, GroupCommandRunner.CheckChat> chatGuard, Func<DetectedClient, DetectedClient, string?> serverProblem,
        Func<DetectedClient, RoutedTap, string?>? inputBlock = null, Timing? timing = null)
    {
        timing ??= new();
        var issues = new List<string>();
        string leader = sender.Character.Name;
        var skipped = new Dictionary<DetectedClient, string>();
        void Skip(DetectedClient client, string reason) => skipped[client] = reason;
        Result Report(string summary, ShortcutIgnoreReason? ignored = null) => new(string.Join(" ", issues.Prepend($"Invite · {summary}")
            .Concat(skipped.Select(s => $"{s.Key.Character.Name} · {s.Value}"))), ignored);

        if (roster.All(c => c.ProcessId == sender.ProcessId))
            return Report("Connect another character in Action Buttons.", ShortcutIgnoreReason.NoReceiver);
        if (sender.UserAssigned || sender.ClientChannel != "Live" || !ValidName(leader))
            return Report("Use a verified Live character.", ShortcutIgnoreReason.GroupUnavailable);
        static bool ValidName(string name) => name.Length > 0 && name.All(char.IsAsciiLetter);
        GroupMembership group = await Task.Run(() => capture(sender), token);
        var pending = new List<DetectedClient>();
        foreach (DetectedClient client in roster.Where(c => c.ProcessId != sender.ProcessId && !group.Includes(c.Character.Name)))
        {
            if (client.UserAssigned || client.ClientChannel != "Live") Skip(client, "Needs a verified Live session.");
            else if (!ValidName(client.Character.Name)) Skip(client, "This name can’t be typed in an invite.");
            else if (roster.Count(c => c.Character.Name.Equals(client.Character.Name, StringComparison.OrdinalIgnoreCase)) != 1)
                Skip(client, "Duplicate character name. Check your server and connections.");
            else pending.Add(client);
        }
        var conflicts = await Task.Run(() => pending.Select(c => (Client: c, Problem: serverProblem(sender, c))).ToArray(), token);
        foreach (var entry in conflicts)
            if (entry.Problem is { } problem) { Skip(entry.Client, problem); pending.Remove(entry.Client); }
        if (pending.Count == 0)
            return skipped.Count > 0 ? Report("No one to invite.", ShortcutIgnoreReason.GroupUnavailable)
                : Report($"Everyone connected is already in {leader}’s group.");
        string? CannotInvite(GroupMembership current)
        {
            if (current.Invitation == null) return "Could not verify the sender’s invitation status.";
            if (current.Invitation.Inviter != null) return OtherInvite;
            if (current.Leader is { } who && !who.Equals(leader, StringComparison.OrdinalIgnoreCase))
                return $"{who} leads this group. Invite from that character or leave the group first.";
            if (current.Others.Length > 0 && current.Leader == null) return "Could not verify the group leader.";
            return current.Others.Length >= GroupSize - 1 ? Full : null;
        }
        if (CannotInvite(group) is { } blocked) return Report(blocked, ShortcutIgnoreReason.GroupUnavailable);
        int free = GroupSize - 1 - group.Others.Length;

        // Everyone in pending is joined or named in the report, even after an interruption.
        var invited = new Dictionary<DetectedClient, long>();
        var joined = new HashSet<DetectedClient>();
        var seen = new HashSet<DetectedClient>();
        bool interrupted = false;
        string stoppedBefore = "";
        try
        {
            var ready = new List<DetectedClient>();
            for (int next = 0; next < pending.Count && ready.Count < free;)
            {
                var candidates = pending.Skip(next).Take(free - ready.Count).ToList();
                next += candidates.Count;
                ready.AddRange(await ClearTargets(candidates));
                if (ready.Count == free)
                    foreach (DetectedClient client in pending.Skip(next)) Skip(client, Full);
            }
            // An existing invitation from this leader needs no second command.
            foreach (DetectedClient client in ready.Where(seen.Contains)) invited[client] = Environment.TickCount64;
            foreach (DetectedClient client in ready.Where(c => !seen.Contains(c)))
            {
                stoppedBefore = $" before {client.Character.Name}";
                // EQ ignores case in names. Lowercase needs no Shift key.
                Typing command = Invitation(client);
                await Type([command], inviting, starting: true);
                if (command.Problem is not { } problem) { invited[client] = Environment.TickCount64; continue; }
                if (command.Index == 0 && problem is OtherInvite or OtherGroup or AlreadyJoined or Manual)
                {
                    Skip(client, problem);
                    continue;
                }
                if (command.Index == 0 && seen.Contains(client)) { invited[client] = Environment.TickCount64; continue; }
                // Never type another command after one that may still be in chat.
                issues.Add($"{leader} · Invites stopped{stoppedBefore}. {problem}");
                break;
            }
        }
        catch (Exception error) when (Interruption(error))
        {
            interrupted = true;
            issues.Add($"{leader} · Invites stopped{stoppedBefore}. {Reason(error)}");
        }
        foreach (DetectedClient client in pending.Where(c => !invited.ContainsKey(c))) skipped.TryAdd(client, "Not invited.");

        await Accept();
        await ConfirmMissing();
        foreach (DetectedClient client in joined) skipped.Remove(client);
        return Report($"{joined.Count} of {pending.Count} joined {leader}.", invited.Count > 0 ? null
            : interrupted ? ShortcutIgnoreReason.GroupChanged : ShortcutIgnoreReason.GroupUnavailable);

        static bool Interruption(Exception error) => error is OperationCanceledException || GroupCommandRunner.ReadFailure(error);
        static string Reason(Exception error) => error is OperationCanceledException ? "Invite was stopped or ran out of time." : error.Message;

        async Task Accept()
        {
            var waiting = invited.ToDictionary(s => s.Key, s => (Tries: 0, Due: s.Value + timing.ArrivalMs));
            try { await AcceptAll(waiting); }
            catch (Exception error) when (Interruption(error))
            {
                foreach (DetectedClient client in waiting.Keys) Skip(client, "Did not finish accepting. " + Reason(error));
            }
        }

        async Task AcceptAll(Dictionary<DetectedClient, (int Tries, long Due)> waiting)
        {
            Dictionary<DetectedClient, string?> keys = await Task.Run(() => invited.Keys.ToDictionary(c => c, acceptKey), token);
            while (waiting.Count > 0)
            {
                await Continue(accepting);
                long observed = Environment.TickCount64;
                var due = waiting.Where(w => w.Value.Due <= observed).Select(w => w.Key).ToHashSet();
                if (due.Count == 0) { await Task.Delay(50, token); continue; }
                var readings = await Task.Run(() => due.Select(c => (Client: c, State: CanAccept(c))).ToArray(), token);
                if (!accepting()) continue;
                var taps = new List<RoutedTap>();
                var typed = new List<Typing>();
                foreach ((DetectedClient client, Acceptance state) in readings)
                {
                    if (state.Member) { joined.Add(client); waiting.Remove(client); continue; }
                    (int tries, long dueAt) = waiting[client];
                    string? key = keys[client];
                    if (state.Problem is { } reason)
                    {
                        int wait = reason == Manual ? timing.InvitationWaitMs : timing.InputWaitMs;
                        if (state.Retry && observed < dueAt + wait) continue;
                        Skip(client, reason);
                        waiting.Remove(client);
                        continue;
                    }
                    if (tries == (key == null ? TypedAccepts : KeyAccepts)) { Skip(client, NotJoined); waiting.Remove(client); continue; }
                    if (key == null) { typed.Add(NewText(client, Command)); continue; }
                    RoutedTap tap = GroupCommandRunner.Tap(client, key);
                    if (inputBlock?.Invoke(client, tap) is not { } held) taps.Add(tap);
                    else if (observed >= dueAt + timing.InputWaitMs) { Skip(client, $"Accept skipped · {held}."); waiting.Remove(client); }
                }
                if (taps.Count > 0)
                {
                    await send(taps.ToArray(), observed, false);
                    foreach (DetectedClient client in taps.Select(t => invited.Keys.Single(c => c.ProcessId == t.ProcessId)))
                        waiting[client] = (waiting[client].Tries + 1, Environment.TickCount64 + timing.RetryMs);
                }
                if (typed.Count > 0)
                {
                    await Type(typed.ToArray(), accepting, starting: false);
                    foreach (Typing draft in typed)
                        if (draft.Problem == null) waiting[draft.Client] = (waiting[draft.Client].Tries + 1, Environment.TickCount64 + timing.JoinMs);
                        else { Skip(draft.Client, draft.Problem); waiting.Remove(draft.Client); }
                }
                if (waiting.Count > 0) await Task.Delay(50, token);
            }
        }

        Acceptance CanAccept(DetectedClient client, bool typing = false)
        {
            try
            {
                GroupMembership member = capture(client);
                if (member.Includes(leader)) return new(Member: true);
                if (member.Others.Length > 0) return new(Problem: OtherGroup);
                if (member.Target != null) return new(Problem: NewTarget);
                if (CannotInvite(capture(sender)) is { } stop) return new(Problem: stop);
                if (member.Invitation == null) return new(Problem: Manual);
                if (!member.Invitation.From(leader))
                {
                    if (member.Invitation.Inviter != null || seen.Contains(client)) return new(Problem: Conflict);
                    return new(Problem: Manual, Retry: true);
                }
                seen.Add(client);
                if (!typing && ChatBlock(client) is { } chat) return new(Problem: chat, Retry: true);
                return new();
            }
            catch (Exception error) when (GroupCommandRunner.ReadFailure(error)) { return new(Problem: Unread, Retry: true); }
        }

        // The last key can still succeed. This only reads, so it runs even after a timeout.
        async Task ConfirmMissing()
        {
            for (int read = 1; read <= FinalReads && invited.Keys.Except(joined).ToArray() is { Length: > 0 } unread; read++)
            {
                if (read > 1) await Task.Delay(50, CancellationToken.None);
                var readings = await Task.Run(() => unread.Select(c => (Client: c, Joined: Joined(c))).ToArray(), CancellationToken.None);
                foreach ((DetectedClient client, _) in readings.Where(r => r.Joined == true)) joined.Add(client);
                if (readings.All(r => r.Joined != null)) return;
                if (read < FinalReads) continue;
                foreach ((DetectedClient client, _) in readings.Where(r => r.Joined == null && skipped.GetValueOrDefault(r.Client) == NotJoined))
                    Skip(client, "Could not confirm the group. " + Unread);
            }
        }

        Typing Invitation(DetectedClient client) => NewText(sender, $"{Command} {client.Character.Name.ToLowerInvariant()}", client);

        Typing NewText(DetectedClient client, string text, DetectedClient? invitee = null)
        {
            var step = new TypeTextStep(text, true);
            return new(client, step, chatGuard(client, step), Environment.TickCount64 + timing.InputWaitMs) { Invitee = invitee };
        }

        // EQ rebuilds the group while someone joins. Null is a failed reading, not an answer.
        bool? Joined(DetectedClient client)
        {
            try { return capture(client).Includes(leader); }
            catch (Exception error) when (GroupCommandRunner.ReadFailure(error)) { return null; }
        }

        async Task<List<DetectedClient>> ClearTargets(List<DetectedClient> clients)
        {
            var ready = new List<DetectedClient>();
            var commands = clients.Select(Invitation).ToArray();
            var waiting = clients.ToDictionary(c => c, _ => (Sent: 0, Confirm: 0L, GiveUp: Environment.TickCount64 + timing.InputWaitMs));
            while (waiting.Count > 0)
            {
                await Continue(inviting);
                long observed = Environment.TickCount64;
                // Do not clear anyone's target if the inviter cannot start a command.
                var (readings, problemOnSender) = await Task.Run(() =>
                {
                    var reads = waiting.Keys.Select(c => (Client: c, Reading: Read(c))).ToArray();
                    string? reason = CannotInvite(capture(sender)) ?? ChatBlock(sender);
                    return (reads, reason);
                }, token);
                if (!inviting()) continue;
                if (inputBlock != null)
                    problemOnSender ??= commands.Select(d => GroupCommandRunner.BlockedText(sender, d.Keys, inputBlock)).FirstOrDefault(r => r != null);
                if (problemOnSender != null)
                {
                    if (Environment.TickCount64 < waiting.Values.Max(w => w.GiveUp)) { await Task.Delay(50, token); continue; }
                    issues.Add($"{leader} · {problemOnSender}");
                    return [];
                }
                var taps = new List<RoutedTap>();
                foreach ((DetectedClient client, (bool targeted, string? problem)) in readings)
                {
                    (int count, long confirm, long giveUp) = waiting[client];
                    long now = Environment.TickCount64;
                    bool late = now >= giveUp;
                    if (problem == null && !targeted) { ready.Add(client); waiting.Remove(client); }
                    else if (problem != null)
                    {
                        if (!late && problem is not (OtherGroup or AlreadyJoined or OtherInvite or Conflict or Manual)) continue;
                        Skip(client, problem);
                        waiting.Remove(client);
                    }
                    else if (now < confirm) continue; // Wait for EQ to show the last Escape.
                    else if (count >= ClearAttempts)
                    {
                        Skip(client, "Target could not be cleared. Not invited.");
                        waiting.Remove(client);
                    }
                    else
                    {
                        RoutedTap tap = GroupCommandRunner.Tap(client, "Escape");
                        if (inputBlock?.Invoke(client, tap) is not { } reason) taps.Add(tap);
                        else if (late) { Skip(client, $"Not invited · {reason}."); waiting.Remove(client); }
                    }
                }
                if (taps.Count > 0)
                {
                    bool sent = await send(taps.ToArray(), observed, true);
                    foreach (DetectedClient client in taps.Select(t => clients.Single(c => c.ProcessId == t.ProcessId)))
                    {
                        long shown = Environment.TickCount64 + timing.ClearMs;
                        if (sent) waiting[client] = (waiting[client].Sent + 1, shown, shown + timing.InputWaitMs);
                        else { Skip(client, Undelivered); waiting.Remove(client); }
                    }
                }
                if (waiting.Count > 0) await Task.Delay(50, token);
            }
            return clients.Where(ready.Contains).ToList();
        }

        string? ChatBlock(DetectedClient client)
        {
            AbilityCommandGuard.Result result = chatGuard(client, new(Command, true))(1, Environment.TickCount64);
            return result == AbilityCommandGuard.Result.Allow ? null : AbilityCommandGuard.Message(result);
        }

        string? BeforeInvite(DetectedClient client, GroupMembership member)
        {
            if (member.Includes(leader)) return AlreadyJoined;
            if (member.Others.Length > 0) return OtherGroup;
            if (member.Invitation == null) return Manual;
            if (member.Invitation.From(leader)) seen.Add(client);
            else if (member.Invitation.Inviter != null) return OtherInvite;
            else if (seen.Contains(client)) return Conflict;
            return null;
        }

        // Escape would discard a draft, and an accept key could type into it.
        (bool Targeted, string? Problem) Read(DetectedClient client)
        {
            try
            {
                GroupMembership reading = capture(client);
                return (reading.Target != null, BeforeInvite(client, reading) ?? ChatBlock(client));
            }
            catch (Exception error) when (GroupCommandRunner.ReadFailure(error)) { return (false, Unread); }
        }

        // Never send a key twice or press Enter on an interrupted command.
        async Task Type(Typing[] drafts, Func<bool> active, bool starting)
        {
            while (drafts.Any(d => !d.Finished))
            {
                await Continue(active);
                long observed = Environment.TickCount64;
                var open = drafts.Where(d => !d.Finished).ToArray();
                var checks = await Task.Run(() => open.Select(d => (Draft: d, Check: Check(d))).ToArray(), token);
                if (!active()) continue;
                var batch = new List<Typing>();
                foreach ((Typing draft, (bool allowed, string? problem)) in checks)
                {
                    if (draft.Problem != null) continue;
                    string? reason = problem;
                    if (allowed)
                    {
                        string? held = inputBlock == null ? null : draft.Index == 0
                            ? GroupCommandRunner.BlockedText(draft.Client, draft.Keys, inputBlock)
                            : inputBlock(draft.Client, draft.Keys[draft.Index]);
                        if (held == null) { batch.Add(draft); continue; }
                        reason = $"Command skipped · {held}.";
                    }
                    if (Environment.TickCount64 >= draft.GiveUp) draft.Problem = reason ?? Unread;
                }
                if (batch.Count > 0)
                {
                    bool sent = await send(batch.Select(d => d.Keys[d.Index]).ToArray(), observed, starting);
                    foreach (Typing draft in batch)
                    {
                        if (!sent) { draft.Problem = Undelivered; continue; }
                        draft.Index++;
                        draft.GiveUp = Environment.TickCount64 + timing.InputWaitMs;
                    }
                }
                if (drafts.Any(d => !d.Finished)) await Task.Delay(12, token);
            }
        }

        (bool Allowed, string? Problem) Check(Typing draft)
        {
            bool enter = draft.Index == draft.Keys.Length - 1;
            if (draft.Index == 0 || enter)
            {
                if (draft.Invitee is { } recipient)
                {
                    try
                    {
                        GroupMembership inviter = capture(sender);
                        var member = capture(recipient);
                        draft.Problem = CannotInvite(inviter) ?? BeforeInvite(recipient, member) ??
                            (inviter.Includes(member.Name) ? AlreadyJoined : seen.Contains(recipient) ? Conflict : null);
                    }
                    catch (Exception error) when (GroupCommandRunner.ReadFailure(error)) { return (false, Unread); }
                }
                else
                {
                    var state = CanAccept(draft.Client, typing: true);
                    if (state.Retry) return (false, state.Problem);
                    draft.Problem = state.Member ? AlreadyJoined : state.Problem;
                }
                if (draft.Problem != null) return (false, draft.Problem);
            }
            AbilityCommandGuard.Result result = draft.Check(draft.Index + 1, Environment.TickCount64);
            if (result == AbilityCommandGuard.Result.Allow) return (true, null);
            string problem = AbilityCommandGuard.Message(result);
            // Only a chat that has not closed or a key EQ has not shown can still become ready.
            if (result is not AbilityCommandGuard.Result.Wait && (result != AbilityCommandGuard.Result.Busy || draft.Index > 0))
                draft.Problem = problem;
            return (false, problem);
        }

        async Task Continue(Func<bool> active)
        {
            token.ThrowIfCancellationRequested();
            if (!await GroupCommandRunner.FocusSettled(active, Environment.TickCount64 + timing.FocusMs, token))
                throw new InvalidOperationException("Focus, connection or settings changed.");
        }
    }
}
