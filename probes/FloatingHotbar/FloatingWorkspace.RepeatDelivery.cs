using System.Text.Json;

internal sealed partial class FloatingWorkspace
{
    private bool TryDeferRepeatDelivery(JsonElement data)
    {
        if (activeRun != repeatRun || repeatingActionKey is null || cancelInFlight || userCancelledTap == sequence
            || !data.TryGetProperty("targets", out var targets) || targets.ValueKind != JsonValueKind.Array) return false;
        var results = new Dictionary<int, int>();
        foreach (var target in targets.EnumerateArray())
            if (target.ValueKind != JsonValueKind.Object
                || !target.TryGetProperty("pid", out var pid) || !pid.TryGetInt32(out int processId)
                || !target.TryGetProperty("result", out var result) || !result.TryGetInt32(out int code)
                || !results.TryAdd(processId, code)) return false;
        if (!remainingTaps.DeferUndelivered(TapClock(), results)) return false;
        tapInFlight = false;
        if (++activeRun.DeliveryRetries >= 5)
        {
            StopRepeating(repeatingActionKey, "delivery_unavailable");
            status = "Repeat stopped · game input remained unavailable; click again when ready";
            Write("repeat_delivery_stopped", new { id = sequence, reason = "Five consecutive undelivered attempts", results });
        }
        else
        {
            status = "Repeating · waiting for game input";
            Write("repeat_delivery_deferred", new { id = sequence, results, retryAfterMilliseconds = 1000 });
        }
        // CheckDelivery still checks identity, source settings and the original
        // target before any retry, including while waiting for the deadline.
        return true;
    }
}
