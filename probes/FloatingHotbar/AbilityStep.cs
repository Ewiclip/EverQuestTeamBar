using System.Text.Json;
using System.Text.Json.Serialization;

namespace TeamBar;

internal enum AbilityMode { Single, FirstMissing, FirstReady }

internal sealed record AbilityEntry(SpellTargetKind Kind, int Id, string Name, SpellAlternative? Effect = null,
    SlowTracking? Slow = null, string? ManualKey = null)
{
    internal bool NeedsTrackedEffect(AbilityMode mode) =>
        mode == AbilityMode.FirstMissing && Kind != SpellTargetKind.Cooldown && Effect == null && Slow == null;
    internal SpellWatch Watch => new(Id, Name, Kind) { AutoKey = ManualKey == null, ClickKey = ManualKey };
    internal string Label => Kind switch { SpellTargetKind.Item => "Item", SpellTargetKind.AlternateAbility => "AA", _ => "Spell" };
}

// Keep the existing string-based step format. Persist identities and preferences,
// never a detected binding, target, timer, or an automatically generated command.
internal sealed record AbilityStep(AbilityMode Mode, AbilityEntry[] Entries,
    SpellCasterKind Caster = SpellCasterKind.Mine, int RefreshSeconds = 0)
{
    internal const string Prefix = "Ability v1: ";
    internal const int Limit = 24;
    internal static bool MoveEntry(List<AbilityEntry> entries, int from, int to)
    {
        if (from == to || from < 0 || to < 0 || from >= entries.Count || to >= entries.Count) return false;
        var entry = entries[from];
        entries.RemoveAt(from);
        entries.Insert(to, entry);
        return true;
    }

    private static readonly JsonSerializerOptions Options = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter() }
    };
    internal string Summary => Mode switch
    {
        AbilityMode.Single => Entries[0].Name,
        AbilityMode.FirstMissing => $"First missing · {Entries.Length}",
        _ => $"First ready · {Entries.Length}"
    };
    internal string Key
    {
        get { Validate(); return Prefix + JsonSerializer.Serialize(this, Options); }
    }
    internal static AbilityStep? Parse(string? value)
    {
        if (value?.StartsWith(Prefix, StringComparison.Ordinal) != true) return null;
        try
        {
            if (value.Length > 100000) throw new JsonException();
            var step = JsonSerializer.Deserialize<AbilityStep>(value[Prefix.Length..], Options) ?? throw new JsonException();
            step.Validate();
            return step;
        }
        catch (JsonException e) { throw new InvalidDataException("Invalid saved ability step.", e); }
    }

    private void Validate()
    {
        if (!Enum.IsDefined(Mode) || !Enum.IsDefined(Caster) || RefreshSeconds is < 0 or > 600 ||
            Entries is not { Length: >= 1 and <= Limit } || Mode == AbilityMode.Single && Entries.Length != 1)
            throw new InvalidDataException("Choose an ability or a priority list of up to 24 abilities.");
        var seen = new HashSet<(SpellTargetKind, int)>();
        foreach (var entry in Entries)
        {
            if (entry == null || !seen.Add((entry.Kind, entry.Id)) ||
                entry.Slow != null && (!Enum.IsDefined(entry.Slow.Value) || entry.Kind == SpellTargetKind.Item || entry.Effect != null))
                throw new InvalidDataException("Each ability may appear once per list. Check its tracked effect.");
            new ButtonCooldown("Recipient", entry.Kind, entry.Id, entry.Name).Validate();
            if (entry.Effect is { } effect)
                new ButtonCooldown("Recipient", SpellTargetKind.Cooldown, effect.SpellId, effect.Name).Validate();
            if (entry.ManualKey != null) SpellOverlayKey.Parse(entry.ManualKey);
            if (entry.NeedsTrackedEffect(Mode))
                throw new InvalidDataException($"Select the effect to track for {entry.Name}.");
        }
    }
}

internal sealed record AbilityPick(AbilityAction? Action, string Status, string Detail, int? Seconds = null,
    string? ManualKey = null)
{
    internal string? Key => ManualKey ?? Action?.Key;
    internal TypeTextStep? Command => ManualKey == null ? Action?.Command : null;
    internal static AbilityPick Unavailable(string reason) => new(null, "Unknown", reason);
}

internal static class AbilityPriority
{
    internal static AbilityPick Evaluate(AbilityStep step, AbilitySnapshot snapshot, SpellNames names,
        TargetCapture? target, Func<AbilityAction, bool>? pending = null)
    {
        if (step.Mode == AbilityMode.FirstMissing && (target?.Target is not { RawType: 1, SpawnId: > 0, IsPlayerPet: false } ||
            !MyTargetSpells.Matches(target) || target.TargetHealthPercent == 0))
            return AbilityPick.Unavailable("Waiting for a living NPC and verified target effects.");
        var catalog = SpellOverlayClickRules.Catalog(names);
        lock (catalog)
        {
            var lines = new List<string>();
            AbilityAction? chosen = null;
            string? manual = null;
            int? earliest = null, expires = null;
            bool complete = step.Mode == AbilityMode.FirstMissing;
            foreach (var entry in step.Entries)
            {
                var action = snapshot.Find(entry.Watch, catalog);
                string? reason = null;
                if (step.Mode == AbilityMode.FirstMissing)
                {
                    reason = EffectStatus(step, entry, target!, catalog, names, snapshot, ref expires, out var active);
                    complete &= active;
                }
                if (reason == null)
                {
                    if (action == null) reason = "Unavailable or ambiguous";
                    else if (action.Seconds is null or < 0) reason = "Cooldown unknown";
                    else if (entry.ManualKey == null && action.AutomaticKey == null) reason = "No verified shortcut";
                    else if (action.OnCooldown)
                    {
                        reason = action.Countdown;
                        earliest = Math.Min(earliest ?? int.MaxValue, action.Seconds.Value);
                    }
                    else if (pending?.Invoke(action) == true) reason = "Waiting for EQ";
                    else if (chosen != null) reason = "Ready";
                    else
                    {
                        chosen = action;
                        manual = entry.ManualKey;
                        reason = "Next · " + (manual ?? action.AutomaticKey);
                    }
                }
                lines.Add($"{entry.Name} · {reason}");
            }
            var detail = string.Join("\n", lines);
            if (chosen != null) return new(chosen, chosen.Name, detail, 0, manual);
            if (complete) return new(null, "Complete" + (expires == null ? "" : " · " + AbilityAction.FormatCountdown(expires)), detail);
            return new(null, earliest == null ? "Unavailable" : AbilityAction.FormatCountdown(earliest), detail, earliest);
        }
    }

    private static string? EffectStatus(AbilityStep step, AbilityEntry entry, TargetCapture target, SpellOverlayCatalog catalog,
        SpellNames names, AbilitySnapshot snapshot, ref int? expires, out bool active)
    {
        active = false;
        if (names.Records == null || names.Error != null) return "Spell data unavailable";
        SpellWatch rule;
        if (entry.Effect is { } effect)
        {
            if (!names.Records.ContainsKey(effect.SpellId)) return "Unknown effect";
            rule = new(effect.SpellId, effect.Name, SpellTargetKind.Npc, step.Caster);
        }
        else if (entry.Slow != null)
        {
            if (entry.Slow == SlowTracking.LanguidBite && !snapshot.HasLanguidBite) return "Languid Bite unavailable";
            rule = entry.Watch with { Caster = step.Caster, TrackSlow = entry.Slow,
                Target = entry.Kind == SpellTargetKind.Cooldown ? SpellTargetKind.Npc : entry.Kind };
        }
        else
        {
            if (!names.Records.TryGetValue(entry.Id, out var spell) ||
                spell.Duration <= 0 && catalog.Resolve(entry.Id).Children.Length == 0) return "Choose a lasting effect";
            rule = new(entry.Id, entry.Name, SpellTargetKind.Npc, step.Caster);
        }
        var definition = new SpellOverlayDefinition("sequence", "", target.CharacterName, [rule]);
        var row = entry.Effect == null ? SpellOverlayRules.Evaluate(definition, target, catalog: catalog).Rows.SingleOrDefault()
            : SpellOverlayRules.EvaluateTrackedEffects(definition, target, catalog).GetValueOrDefault(rule.SpellId);
        if (row == null) return "Effect unknown";
        if (row.Missing) return null;
        if (!row.Applied) return row.Time;
        var ms = (row.Children ?? [row]).Select(c => c.RemainingMilliseconds).Where(t => t >= 0).Min();
        if (step.RefreshSeconds > 0 && ms <= step.RefreshSeconds * 1000) return null;
        active = true;
        if (ms == null) return "Active";
        int seconds = (int)Math.Ceiling(ms.Value / 1000d);
        expires = Math.Min(expires ?? int.MaxValue, seconds);
        return "Active · " + AbilityAction.FormatCountdown(seconds);
    }
}
