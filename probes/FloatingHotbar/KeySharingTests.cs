namespace TeamBar;

internal static class KeySharingTests
{
    internal static void Run(Action<bool, string> check)
    {
        KeyboardShortcutListener.TestGestures(check);
        var sharing = new KeySharing();
        check(!sharing.Bindings().Any() && sharing.Keys.SequenceEqual("1 2 3 4 5 6 7 8 9 0 - =".Split(' ')),
            "Number row defaults are opt-in.");
        sharing = sharing with { Enabled = true };
        DetectedClient[] roster = Enumerable.Range(1, 3).Select(i => new DetectedClient(i, i, i * 10, 0,
            new("Character" + i, i, 100))).ToArray();
        foreach (var client in roster)
            foreach (string key in sharing.Keys)
            {
                var result = sharing.Plan(roster, client.Window, key, _ => ShortcutFocus.Game);
                check(result.Taps.Length == 2 && result.Taps.Select(t => t.ProcessId).Distinct().Count() == 2 &&
                    result.Taps.All(t => t.ProcessId != client.ProcessId && t.Scan == InputKeys.Scan(key) && t.Modifiers == 0),
                    "Exactly one background tap for " + key + " from " + client.Character.Name);
            }
        var all = sharing with { Mode = KeySharingMode.All, Keys = [] };
        var allBindings = all.Bindings().ToArray();
        check(all.HasKeys && allBindings.Length == InputKeys.Names.Length * 8 &&
            allBindings.Select(b => SpellOverlayKey.Parse(b.Chord)).Distinct().Count() == allBindings.Length &&
            all.Plan(roster, 10, "Ctrl+Shift+Alt+NumpadEnter", _ => ShortcutFocus.Game).Taps is
                [{ Modifiers: 7, Scan: 0x9c }, { Modifiers: 7, Scan: 0x9c }],
            "All covers every supported scan and modifier combination once, even with an empty white list.");
        var except = all with { Mode = KeySharingMode.AllExceptBlacklist, Blacklist = ["F", "alt + shift + 1"] };
        check(except.Bindings().Count() == allBindings.Length - 2 &&
            !except.Bindings().Any(b => b.Chord is "F" or "Shift+Alt+1") &&
            except.Plan(roster, 10, "Shift+Alt+1", _ => ShortcutFocus.Game).Taps.Length == 0 &&
            except.Plan(roster, 10, "Shift+F", _ => ShortcutFocus.Game).Taps.Length == 2,
            "The blacklist matches exact combinations and normalizes modifier order.");
        check(!(all with { Mode = KeySharingMode.WhiteListOnly }).HasKeys &&
            !(except with { Blacklist = allBindings.Select(b => b.Chord).ToArray() }).HasKeys &&
            !(all with { Enabled = false }).Bindings().Any(), "An empty allow list, full blacklist and global pause are respected.");
        try { KeySharing.Validate(all with { Blacklist = ["Ctrl+G", "ctrl+g"] }); check(false, "Duplicate exclusion accepted."); }
        catch (InvalidDataException) { check(true, "Duplicate exclusions are rejected."); }
        var filtered = sharing.WithIncluded("character3", false) with { Keys = ["Shift+Alt+1"] };
        var joined = filtered.WithIncluded("CHARACTER3", true);
        check(joined.Plan(roster, 30, "Shift+Alt+1", _ => ShortcutFocus.Game).Taps.Length == 2 &&
            joined.Plan(roster, 10, "Shift+Alt+1", _ => ShortcutFocus.Game).Taps.Any(t => t.ProcessId == 3),
            "Rejoining restores both sending and receiving without changing the shared key list.");
        check(filtered.Plan(roster, 10, "Shift+Alt+1", _ => ShortcutFocus.Game).Taps is [{ ProcessId: 2, Modifiers: 5, Scan: 2 }],
            "Modifier and recipient selection are preserved.");
        check(filtered.Plan(roster, 30, "1", _ => ShortcutFocus.Game).Taps.Length == 0 &&
            sharing.Plan(roster, 999, "1", _ => ShortcutFocus.Game).Taps.Length == 0 &&
            sharing.Plan(roster, 10, "1", c => c.ProcessId == 1 ? ShortcutFocus.Chat : ShortcutFocus.Game).Taps.Length == 0, "Excluded, foreign and typing windows never broadcast.");
        check(sharing.Plan(roster, 10, "1", c => c.ProcessId == 2 ? ShortcutFocus.Chat : ShortcutFocus.Game).Taps is [{ ProcessId: 3 }] &&
            sharing.Plan(roster, 10, "1", c => c.ProcessId == 3 ? throw new InvalidDataException() : ShortcutFocus.Game).Taps is [{ ProcessId: 2 }],
            "Typing and unreadable recipients are skipped.");
        var chats = sharing with { ShareInChat = true };
        ShortcutFocus ChatOrGame(DetectedClient c) => c.ProcessId == 3 ? ShortcutFocus.Game : ShortcutFocus.Chat;
        var broad = chats with { Mode = KeySharingMode.All };
        var limited = broad with { Mode = KeySharingMode.AllExceptBlacklist, Blacklist = ["1"] };
        check(broad.Plan(roster, 10, "A", ChatOrGame, ShortcutFocus.Chat).Taps is [{ ProcessId: 2 }] &&
            broad.Plan(roster, 10, "Shift+F", _ => ShortcutFocus.Chat, ShortcutFocus.Chat).Taps is
                [{ ProcessId: 2, Modifiers: 1 }, { ProcessId: 3, Modifiers: 1 }] &&
            broad.Allows(new(KeyboardShortcuts.Forward + "A", "A", true), ShortcutFocus.Chat),
            "All forwards ordinary and shifted letters to each other active chat.");
        check(limited.Plan(roster, 10, "1", ChatOrGame, ShortcutFocus.Chat).Taps.Length == 0 &&
            !limited.Allows(new(KeyboardShortcuts.Forward + "1", "1", true), ShortcutFocus.Chat) &&
            limited.Plan(roster, 10, "Shift+1", ChatOrGame, ShortcutFocus.Chat).Taps is [{ ProcessId: 2, Modifiers: 1 }] &&
            limited.Plan(roster, 10, "A", ChatOrGame, ShortcutFocus.Chat).Taps.Length == 1,
            "All Except Blacklist applies exact exclusions to active chats.");
        check((broad with { ShareInChat = false }).Plan(roster, 10, "A", ChatOrGame, ShortcutFocus.Chat).Taps.Length == 0 &&
            broad.WithIncluded("Character2", false).Plan(roster, 10, "A", ChatOrGame, ShortcutFocus.Chat).Taps.Length == 0 &&
            broad.Plan(roster, 10, "A", c => c.ProcessId == 1 ? ShortcutFocus.Chat : ShortcutFocus.Blocked, ShortcutFocus.Chat).Taps.Length == 0,
            "All still requires chat opt-in, recipient inclusion and verified chat focus.");
        var chatPlan = chats.Plan(roster, 10, "1", ChatOrGame, ShortcutFocus.Chat);
        check(chatPlan.Taps is [{ ProcessId: 2 }] && !chatPlan.Status.Contains('1') &&
            chats.Plan(roster, 30, "1", ChatOrGame).Taps.Length == 0,
            "Chat sends only to chat, game taps skip chat and chat diagnostics omit the key.");
        check(chats.Plan(roster, 10, "F", ChatOrGame, ShortcutFocus.Chat).Taps.Length == 0 &&
            chats.WithIncluded("Character2", false).Plan(roster, 10, "1", ChatOrGame, ShortcutFocus.Chat).Taps.Length == 0 &&
            chats.Plan(roster, 10, "1", c => c.ProcessId == 1 ? ShortcutFocus.Chat : ShortcutFocus.Blocked, ShortcutFocus.Chat).Taps.Length == 0,
            "Chat sharing requires configured keys and respects exclusions and other text inputs.");
        check((sharing with { AllowToggleInChat = true }).Plan(roster, 10, "1", ChatOrGame, ShortcutFocus.Chat).Taps.Length == 0 &&
            chats.Plan(roster, 10, "1", ChatOrGame).Taps.Length == 0 &&
            chats.Plan(roster, 30, "1", ChatOrGame, ShortcutFocus.Chat).Taps.Length == 0,
            "Toggle permission cannot share chat keys, and queued taps cannot cross a chat boundary.");
        var trigger = new ShortcutBinding("button:run:example", "1");
        var forward = sharing.Bindings().First();
        check(KeySharing.Select([forward, trigger], _ => true) == trigger && KeySharing.Select([trigger, forward], _ => true) == trigger &&
            KeySharing.Select([forward, trigger], b => b != trigger) == forward, "Eligible triggers win regardless of ordering.");
        string action = KeyboardShortcuts.SwitchTo("CHARACTER1");
        var otherPersona = roster[0] with { Character = new("Character1", 9, 101) };
        check(KeySharing.FindCharacter(roster, action) == roster[0] && KeySharing.FindCharacter([otherPersona], action) == otherPersona &&
            KeySharing.FindCharacter([.. roster, otherPersona], action) == null &&
            KeySharing.FindCharacter([roster[0] with { UserAssigned = true }], action) == null, "Switching follows the name across personas and rejects ambiguous or unverified windows.");
        try { KeySharing.Validate(sharing with { Keys = ["Shift+Alt+1", "alt+shift+1"] }); check(false, "Duplicate key accepted."); }
        catch (InvalidDataException) { check(true, "Duplicate key shares are rejected after normalizing modifiers."); }
    }
}

internal sealed partial class KeyboardShortcutListener
{
    internal static void TestGestures(Action<bool, string> check)
    {
        List<string> fired = [];
        var follow = new ShortcutBinding("follow-sender", "Shift+F");
        var swap = new ShortcutBinding(KeyboardShortcuts.SwitchTo("Elm"), "Shift+Alt+1");
        var sharing = new KeySharing { Enabled = true };
        Func<Task<ShortcutFocus>> permits = () => Task.FromResult(ShortcutFocus.Game);
        using var listener = new KeyboardShortcutListener(System.Windows.Threading.Dispatcher.CurrentDispatcher,
            (_, window) => window == 7, (b, _) => fired.Add(b.Action), _ => permits(), (b, focus) => sharing.Allows(b, focus))
            { bindings = Index([follow, swap, new(KeyboardShortcuts.Forward + "1", "1")]) };
        void Key(string key, int modifiers, uint flags, int foreground = 7) =>
            listener.Observe(new KeyEvent { Scan = (uint)InputKeys.Scan(key), Flags = flags }, foreground, modifiers, _ => false);
        Key("F", 1, 0); Key("F", 1, 0); Key("F", 1, 0x80);
        listener.DispatchReleased(7, 1);
        check(fired.Count == 0, "A held modifier never leaks into a Follow key.");
        listener.DispatchReleased(7, 0);
        check(fired.SequenceEqual([follow.Action]), "Shift+F is observed once even for existing shortcuts that used to swallow the key.");
        Key("F", 1, 0x10); Key("F", 1, 0x90);
        Key("F", 1, 0, 8); Key("F", 1, 0x80, 8);
        Key("F", 1, 0); Key("F", 1, 0x80, 8);
        Key("1", 4, 0); Key("1", 4, 0x80);
        listener.DispatchReleased(7, 0);
        check(fired.Count == 1, "Injected keys, foreign windows, changed focus and other modifiers are ignored.");
        Key("1", 5, 0); Key("1", 5, 0x80);
        Key("1", 0, 0); Key("1", 0, 0x80);
        listener.DispatchReleased(7, 0); listener.DispatchReleased(7, 0);
        check(fired.SequenceEqual([follow.Action, swap.Action, KeyboardShortcuts.Forward + "1"]),
            "Two quick releases preserve order and Shift+Alt+1 does not also forward 1.");

        fired.Clear();
        permits = () => Task.FromResult(ShortcutFocus.Chat);
        Key("F", 1, 0); Key("F", 1, 0x80);
        permits = () => Task.FromResult(ShortcutFocus.Game);
        listener.DispatchReleased(7, 0);
        check(fired.Count == 0, "Shift+F typed into chat cannot start Follow after chat closes.");
        Key("F", 1, 0); Key("F", 1, 0x80);
        listener.DispatchReleased(7, 1);
        permits = () => Task.FromResult(ShortcutFocus.Chat);
        listener.DispatchReleased(7, 0);
        check(fired.Count == 0, "Opening chat while Shift is held also cancels Follow.");

        var delayed = new TaskCompletionSource<ShortcutFocus>();
        permits = () => delayed.Task;
        Key("F", 1, 0); Key("F", 1, 0x80);
        listener.DispatchReleased(7, 0);
        Key("Enter", 0, 0); Key("Enter", 0, 0x80);
        delayed.SetResult(ShortcutFocus.Game);
        listener.DispatchReleased(7, 0);
        check(fired.Count == 0, "Sending chat before a focus check finishes discards the pending shortcut.");
        permits = () => Task.FromResult(ShortcutFocus.Chat);
        listener.bindings = Index([follow, swap, new(KeyboardShortcuts.Forward + "1", "1"),
            new(GroupCommand.Assist.Trigger, "A"), new("button:run:sample", "R"), new("button:repeat:sample", "T"),
            new(KeyboardShortcuts.Master, "M"), new(KeyboardShortcuts.Buttons, "B"), new(KeyboardShortcuts.Sharing, "S"),
            new(KeyboardShortcuts.Overlays, "O")]);
        foreach (var (scan, mods) in listener.bindings.Keys)
        {
            var key = KeyboardShortcuts.KeysByScan[scan];
            Key(key, mods, 0); Key(key, mods, 0x80); listener.DispatchReleased(7, 0);
        }
        check(fired.Count == 0, "Chat suppresses group commands, switches, saved buttons, pass-through and global toggles.");
        void Tap(string name)
        {
            Key(name, 0, 0); Key(name, 0, 0x80); listener.DispatchReleased(7, 0);
        }
        sharing = sharing with { AllowToggleInChat = true, Enabled = false };
        Tap("S"); Tap("1"); Tap("M");
        check(fired.SequenceEqual([KeyboardShortcuts.Sharing]), "Only the opted-in toggle can enable pass-through during chat.");
        fired.Clear();
        sharing = sharing with { AllowToggleInChat = false, ShareInChat = true, Enabled = true };
        Tap("S"); Tap("1"); Tap("A");
        check(fired.SequenceEqual([KeyboardShortcuts.Forward + "1"]), "Chat sharing does not authorize toggles or Assist.");
        fired.Clear();
        sharing = sharing with { AllowToggleInChat = true };
        Key("1", 0, 0); Key("1", 0, 0x80);
        permits = () => Task.FromResult(ShortcutFocus.Game);
        listener.DispatchReleased(7, 0);
        Key("1", 0, 0); Key("1", 0, 0x80);
        permits = () => Task.FromResult(ShortcutFocus.Chat);
        listener.DispatchReleased(7, 0);
        permits = () => Task.FromResult(ShortcutFocus.Blocked);
        Tap("S"); Tap("1");
        check(fired.Count == 0, "Both options reject non-chat text, uncertain focus and changes while a key is held.");
        permits = () => Task.FromCanceled<ShortcutFocus>(new CancellationToken(true));
        Key("F", 1, 0); Key("F", 1, 0x80); listener.DispatchReleased(7, 0);
        check(fired.Count == 0, "A cancelled focus check cannot authorize a shortcut.");
        permits = () => Task.FromResult(ShortcutFocus.Game);
        Key("F", 1, 0); Key("F", 1, 0x80);
        var releaseCheck = new TaskCompletionSource<ShortcutFocus>();
        permits = () => releaseCheck.Task;
        listener.DispatchReleased(7, 0);
        check(fired.Count == 0, "A shortcut waits for the second focus check without blocking.");
        releaseCheck.SetResult(ShortcutFocus.Chat);
        listener.DispatchReleased(7, 0);
        check(fired.Count == 0, "A late chat focus result discards the release.");
        permits = () => Task.FromResult(ShortcutFocus.Game);
        Key("F", 1, 0); Key("F", 1, 0x80); listener.DispatchReleased(7, 0);
        check(fired.SequenceEqual([follow.Action]), "A fresh Shift+F works normally after chat closes.");

        fired.Clear();
        sharing = sharing with { Mode = KeySharingMode.All, ShareInChat = true, AllowToggleInChat = false };
        listener.bindings = Index([follow, new(KeyboardShortcuts.Sharing, "S"), .. sharing.Bindings()]);
        permits = () => Task.FromResult(ShortcutFocus.Chat);
        Key("F", 1, 0); Key("A", 0, 0); Key("A", 0, 0x80);
        listener.DispatchReleased(7, 0);
        check(fired.Count == 0, "An overlapping chat letter waits for the earlier letter to be released.");
        Key("F", 1, 0x80);
        listener.DispatchReleased(7, 0); listener.DispatchReleased(7, 0);
        Tap("S"); Tap("T"); Tap("Space"); Tap("1"); Tap("1"); Tap("Backspace");
        Key("1", 1, 0); Key("1", 1, 0x80); listener.DispatchReleased(7, 0);
        string[] typed = ["Shift+F", "A", "S", "T", "Space", "1", "1", "Backspace", "Shift+1"];
        check(fired.SequenceEqual(typed.Select(key => KeyboardShortcuts.Forward + key)),
            "All preserves key-down order, repeated letters and punctuation without firing gameplay shortcuts in chat.");
        fired.Clear();
        sharing = sharing with { AllowToggleInChat = true };
        Tap("S");
        check(fired.SequenceEqual([KeyboardShortcuts.Sharing]), "An enabled chat toggle wins over forwarding its own key.");
        fired.Clear();
        sharing = sharing with { ShareInChat = false };
        Tap("A"); Key("F", 1, 0); Key("F", 1, 0x80); listener.DispatchReleased(7, 0);
        check(fired.Count == 0, "All mode cannot share ordinary typing when chat sharing is disabled.");
        permits = () => Task.FromResult(ShortcutFocus.Game);
        Key("F", 1, 0); Key("F", 1, 0x80); listener.DispatchReleased(7, 0);
        check(fired.SequenceEqual([follow.Action]), "Outside chat the same key still runs Follow exactly once.");
    }
}
