namespace TeamBar;

internal enum KeySharingMode { WhiteListOnly, All, AllExceptBlacklist }

internal sealed record KeySharing
{
    public bool Enabled { get; init; }
    public bool ShowIndicator { get; init; } = true;
    public bool ShowCharacterIcons { get; init; }
    public bool AllowToggleInChat { get; init; }
    public bool ShareInChat { get; init; }
    // Existing settings contain only Keys, which remains the white list.
    public KeySharingMode Mode { get; init; } = KeySharingMode.WhiteListOnly;
    public string[] Blacklist { get; init => field = Normalize(value); } = [];
    public string[] Keys { get; init => field = Normalize(value); } = InputKeys.Names.Take(12).ToArray();
    public string[] Excluded { get; init; } = [];

    private static string[] Normalize(string[] keys)
    {
        if (keys is not { Length: <= 1024 }) throw new InvalidDataException("Invalid pass-through key list.");
        return keys.Select(SpellOverlayKey.Parse).Select(k => SpellOverlayKey.Format(k.Key, k.Modifiers)).ToArray();
    }

    internal static void Validate(KeySharing? sharing)
    {
        if (sharing is null || !Enum.IsDefined(sharing.Mode) || sharing.Keys.Distinct().Count() != sharing.Keys.Length ||
            sharing.Blacklist.Distinct().Count() != sharing.Blacklist.Length ||
            sharing.Excluded is not { Length: <= 2048 } || sharing.Excluded.Any(string.IsNullOrWhiteSpace))
            throw new InvalidDataException("Check the pass-through keys and character list.");
    }

    internal bool Allows(ShortcutBinding binding, ShortcutFocus focus) =>
        focus == ShortcutFocus.Game || focus == ShortcutFocus.Chat &&
            (binding.Action == KeyboardShortcuts.Sharing ? AllowToggleInChat :
                Enabled && ShareInChat && KeyboardShortcuts.IsForward(binding.Action) && Shares(binding.Chord));

    internal bool Includes(string name) => !Excluded.Contains(name, StringComparer.OrdinalIgnoreCase);

    internal KeySharing WithIncluded(string name, bool included)
    {
        if (Includes(name) == included) return this;
        return this with { Excluded = included
            ? Excluded.Where(n => !n.Equals(name, StringComparison.OrdinalIgnoreCase)).ToArray()
            : [.. Excluded, name] };
    }

    private static readonly string[] AllChords = InputKeys.Names
        .SelectMany(key => Enumerable.Range(0, SpellOverlayKey.ModifierNames.Length)
            .Select(mask => SpellOverlayKey.Format(key, mask))).ToArray();

    internal bool HasKeys => Mode switch
    {
        KeySharingMode.WhiteListOnly => Keys.Length != 0,
        KeySharingMode.AllExceptBlacklist => Blacklist.Length < AllChords.Length,
        KeySharingMode.All => true,
        _ => false
    };

    internal string[] EditableKeys => Mode switch
    {
        KeySharingMode.WhiteListOnly => Keys,
        KeySharingMode.AllExceptBlacklist => Blacklist,
        _ => []
    };

    internal KeySharing WithEditedKeys(string[] keys) => Mode switch
    {
        KeySharingMode.WhiteListOnly => this with { Keys = keys },
        KeySharingMode.AllExceptBlacklist => this with { Blacklist = keys },
        _ => this
    };

    internal bool Shares(string chord) => Mode switch
    {
        KeySharingMode.WhiteListOnly => Keys.Contains(chord),
        KeySharingMode.AllExceptBlacklist => !Blacklist.Contains(chord),
        KeySharingMode.All => true,
        _ => false
    };

    internal IEnumerable<ShortcutBinding> Bindings()
    {
        if (!Enabled) return [];
        var chords = Mode == KeySharingMode.WhiteListOnly ? Keys : AllChords.Where(Shares);
        return chords.Select(key => new ShortcutBinding(KeyboardShortcuts.Forward + key, key, true));
    }

    // Match within the active profile first. Never forward a second copy of a trigger.
    internal static ShortcutBinding? Select(ShortcutBinding[] matches, Func<ShortcutBinding, bool> eligible)
    {
        ShortcutBinding? trigger = null, forward = null;
        foreach (var binding in matches)
        {
            if (!eligible(binding)) continue;
            if (KeyboardShortcuts.IsForward(binding.Action)) forward = binding;
            else if (trigger is null) trigger = binding;
            else return null;
        }
        return trigger ?? forward;
    }

    internal static DetectedClient? FindCharacter(DetectedClient[] roster, string action)
    {
        var matches = roster.Where(c => KeyboardShortcuts.SwitchTo(c.Character.Name) == action).Take(2).ToArray();
        return matches is [{ UserAssigned: false, ClientChannel: "Live" } client] ? client : null;
    }

    internal (RoutedTap[] Taps, string Status) Plan(DetectedClient[] roster, long foreground, string chord,
        Func<DetectedClient, ShortcutFocus> readFocus, ShortcutFocus expected = ShortcutFocus.Game)
    {
        var sender = roster.Where(c => c.Window == foreground && foreground != 0).ToArray();
        if (!Enabled || sender.Length != 1 || sender[0].ClientChannel != "Live" || sender[0].UserAssigned || !Includes(sender[0].Character.Name))
            return ([], "Pass-through needs an included, verified EQ window.");
        var key = SpellOverlayKey.Parse(chord);
        var canonical = SpellOverlayKey.Format(key.Key, key.Modifiers);
        if (!Shares(canonical)) return ([], "Key excluded by pass-through settings.");
        if (expected == ShortcutFocus.Blocked || (expected == ShortcutFocus.Chat && !ShareInChat) ||
            readFocus(sender[0]) != expected) return ([], "Pass-through paused · check chat focus.");
        var taps = new List<RoutedTap>();
        var summary = new List<string>();
        foreach (var client in roster.Where(c => c.ProcessId != sender[0].ProcessId).DistinctBy(c => c.ProcessId))
        {
            string name = client.Character.Name;
            if (!Includes(name)) { summary.Add(name + " (excluded)"); continue; }
            if (client.UserAssigned || client.ClientChannel != "Live") { summary.Add(name + " (unverified)"); continue; }
            try
            {
                if (readFocus(client) != expected)
                {
                    summary.Add(name + (expected == ShortcutFocus.Chat ? " (chat inactive)" : " (typing)"));
                    continue;
                }
                taps.Add(new(client.ProcessId, name, name, chord, key.Scan, key.Modifiers));
                summary.Add(name);
            }
            catch (Exception e) when (GroupCommandRunner.ReadFailure(e)) { summary.Add(name + " (chat focus unavailable)"); }
        }
        return (taps.ToArray(), summary.Count == 0 ? "No other connected characters." : (expected == ShortcutFocus.Chat ? "Chat" : chord) + " · " + string.Join(", ", summary));
    }
}
