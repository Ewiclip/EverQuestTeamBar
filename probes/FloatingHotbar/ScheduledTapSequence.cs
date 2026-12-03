// A user-requested sequence. Each recipient has an independent action pause;
// one acknowledged batch is in flight at a time and no keys remain held during pauses.
internal sealed class ScheduledTapSequence
{
    private sealed class Recipient(RoutedTap[] steps)
    {
        internal readonly RoutedTap[] Steps = steps;
        internal int Next;
        internal long ReadyAt;
        internal bool Stopped;
    }
    private readonly Recipient[] recipients;
    private readonly RepeatInterval? repeat;
    private readonly Func<RepeatInterval, int> chooseRepeatDelay;
    private Recipient[] pending = [];
    internal ScheduledTapSequence() { recipients = []; chooseRepeatDelay = ChooseDelay; }
    internal ScheduledTapSequence(RoutedTap[] taps, Func<RepeatInterval, int>? chooseRepeatDelay = null)
    {
        // Retain the existing fan-out and per-character sequence limits.
        TapSequence.Create(taps);
        recipients = taps.GroupBy(t => t.ProcessId).Select(g => new Recipient(g.ToArray())).ToArray();
        repeat = taps[0].RepeatInterval;
        ActionSequenceSettings.ValidateRepeatInterval(repeat);
        if (taps.Any(t => t.RepeatInterval != repeat)) throw new InvalidDataException("A button needs one shared repeat interval.");
        this.chooseRepeatDelay = chooseRepeatDelay ?? ChooseDelay;
    }
    internal int Count => recipients.Where(r => !r.Stopped).Select(r => r.Steps.Length - r.Next).DefaultIfEmpty().Max();
    internal bool InFlight => pending.Length > 0;
    internal long NextReadyAt => recipients.Where(r => !r.Stopped && r.Next < r.Steps.Length)
        .Select(r => r.ReadyAt).DefaultIfEmpty(long.MaxValue).Min();
    internal IEnumerable<RoutedTap> ActiveRecipients => recipients.Where(r => !r.Stopped &&
        (repeat is not null || r.Next < r.Steps.Length || pending.Contains(r))).Select(r => r.Steps[0]);
    internal RoutedTap[] TakeReady(long now)
    {
        if (InFlight) throw new InvalidOperationException("Wait for release acknowledgement before the next action.");
        pending = recipients.Where(r => !r.Stopped && r.Next < r.Steps.Length && r.ReadyAt <= now).ToArray();
        return pending.Select(r => r.Steps[r.Next++]).ToArray();
    }
    internal void Acknowledge(long now)
    {
        foreach (var recipient in pending)
            recipient.ReadyAt = checked(now + recipient.Steps[recipient.Next - 1].PauseAfterMilliseconds);
        pending = [];
        ScheduleNextCycle(now);
    }
    // Results 2 (expired before key-down) and 3 (physical key already held)
    // confirm no action key was delivered; native completion also confirms
    // any preparatory modifiers have drained. Never replay successful peers.
    internal bool DeferUndelivered(long now, IReadOnlyDictionary<int, int> results)
    {
        if (repeat is null || pending.Length == 0 || results.Count != pending.Length
            || pending.Any(r => !results.TryGetValue(r.Steps[0].ProcessId, out int result) || result is not (1 or 2 or 3))
            || !results.Values.Any(result => result is 2 or 3)) return false;
        foreach (var recipient in pending)
        {
            if (results[recipient.Steps[0].ProcessId] == 1)
                recipient.ReadyAt = checked(now + recipient.Steps[recipient.Next - 1].PauseAfterMilliseconds);
            else
            {
                recipient.Next--;
                recipient.ReadyAt = checked(now + 1000);
            }
        }
        pending = [];
        ScheduleNextCycle(now);
        return true;
    }
    internal bool DeferUnsent(long now) => DeferUndelivered(now,
        pending.ToDictionary(r => r.Steps[0].ProcessId, _ => 2));
    private void ScheduleNextCycle(long now)
    {
        // A cycle includes every surviving recipient and its final action pause.
        // Choose a fresh delay once, after all keys in that cycle were released.
        var survivors = recipients.Where(r => !r.Stopped).ToArray();
        if (!InFlight && repeat is not null && survivors.Length > 0 && survivors.All(r => r.Next == r.Steps.Length))
        {
            int delay = chooseRepeatDelay(repeat);
            if (delay < repeat.MinimumMilliseconds || delay > repeat.MaximumMilliseconds)
                throw new InvalidOperationException("The repeat delay is outside its configured range.");
            long ready = checked(Math.Max(now, survivors.Max(r => r.ReadyAt)) + delay);
            foreach (var recipient in survivors) { recipient.Next = 0; recipient.ReadyAt = ready; }
        }
    }
    private static int ChooseDelay(RepeatInterval interval) => Random.Shared.Next(interval.MinimumMilliseconds, interval.MaximumMilliseconds + 1);
    internal void Stop(int processId, long now = 0)
    {
        foreach (var recipient in recipients.Where(r => r.Steps[0].ProcessId == processId)) recipient.Stopped = true;
        ScheduleNextCycle(now);
    }
    internal void Clear()
    {
        foreach (var recipient in recipients) recipient.Stopped = true;
        pending = [];
    }
}
