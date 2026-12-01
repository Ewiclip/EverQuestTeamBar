internal static class ActionSequenceTargetGuard
{
    internal static bool Required(RoutedTap action) => action.TargetRequirement != TargetRequirement.Any || action.StopOnTargetChange;

    internal static bool Matches(DetectedClient client, RoutedTap action, TargetCapture current, TargetCapture? original,
        DateTimeOffset now)
    {
        var age = now - current.ObservedAtUtc;
        if (age < TimeSpan.FromMilliseconds(-100) || age > TimeSpan.FromSeconds(1)
            || current.ProcessId != client.ProcessId || current.ProcessStartedUtcTicks != client.StartedUtcTicks
            || current.CharacterName != client.Character.Name || current.CharacterClass != client.Character.Class
            || current.ClientChannel != client.ClientChannel
            || !client.UserAssigned && !current.BuildSha256.Equals(client.BuildSha256, StringComparison.OrdinalIgnoreCase)
            || current.Target is not { RawType: 0 or 1, SpawnId: > 0 } target) return false;
        bool allowed = action.TargetRequirement switch
        {
            TargetRequirement.Any => true,
            TargetRequirement.Beneficial => target.RawType == 0 || target.IsPlayerPet == true,
            TargetRequirement.Detrimental => target.RawType == 1 && target.IsPlayerPet == false,
            _ => false
        };
        if (!allowed) return false;
        return !action.StopOnTargetChange || original is null ||
            current.Zone == original.Zone && original.Target is { } before &&
            target.SpawnId == before.SpawnId && target.Name == before.Name && target.RawType == before.RawType;
    }
}
