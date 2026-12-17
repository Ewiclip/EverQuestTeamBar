using TeamBar;

internal static class GroupFollowTests
{
    internal static async Task Run(Action<bool, string> check)
    {
        var leader = new DetectedClient(1, 1, 1, 0, new("Oak", 2, 130));
        var first = new DetectedClient(2, 2, 2, 0, new("Elm", 10, 130));
        var second = new DetectedClient(3, 3, 3, 0, new("Ash", 16, 130));
        PartyMember oak = new("Oak", 23), elm = new("Elm", 24), ash = new("Ash", 25);
        var target = new ObservedTarget(23, oak.Name, 130, 0, "Player");
        var zone = new ObservedZone(5, "forest", "Forest");
        var source = new FollowSnapshot(zone, oak, [elm, ash], null);
        var left = new FollowSnapshot(zone, elm, [ash, oak], null);
        var right = new FollowSnapshot(zone, ash, [oak, elm], null);
        ShortcutBinding[] keys = [];
        foreach (string name in new[] { "Elm", "Ash" })
            keys = KeyboardShortcuts.Change(keys, "", new(KeyboardShortcuts.FollowKeyId(name, null), "Ctrl+Shift+T"), []);
        keys = KeyboardShortcuts.Change(keys, "", new(KeyboardShortcuts.FollowKeyId("Elm", "Shaman"), "Alt+1"), []);
        keys = KeyboardShortcuts.Change(keys, "", new(KeyboardShortcuts.FollowSender, "Alt+F"), []);
        check(keys.Length == 4, "Follow assignments can share a key independently of the global trigger.");
        var sent = new List<RoutedTap[]>();
        int reads = 0;
        FollowSnapshot Capture(DetectedClient client)
        {
            if (client == leader) { reads++; return source; }
            if (client == first) return reads >= 3 ? left with { Target = target } : left;
            return reads >= 2 ? right with { Target = target } : right;
        }
        Task<bool> Send(RoutedTap[] taps, long observed) { sent.Add(taps); return Task.FromResult(true); }
        string SlotKey(DetectedClient _, int slot) => GroupFollowReader.PartyKey([], slot);
        var result = await GroupFollow.Run(leader, [leader, first, second], keys, Capture, SlotKey, Send, () => true, default);
        check(result.Contains("2 of 2") && sent.Count == 3 &&
            sent[0] is [{ ProcessId: 2, Key: "F3" }, { ProcessId: 3, Key: "F2" }] &&
            sent[1] is [{ ProcessId: 3, Modifiers: 3 }] && sent[2] is [{ ProcessId: 2, Modifiers: 4 }],
            "Mixed party orders use independent F keys, wait for the correct spawn and send each hotbutton once.");
        sent.Clear();
        await GroupFollow.Run(leader, [leader, first, second], keys,
            c => c == leader ? source : c == first ? left with { Target = target } : right with { Zone = zone with { Id = 6 } },
            SlotKey, Send, () => true, default);
        check(sent.Count == 1 && sent[0] is [{ ProcessId: 2, Key: "Alt+1" }],
            "Already targeted leaders skip selection and other zones receive no key.");
        sent.Clear();
        await GroupFollow.Run(leader, [leader, first, second], keys,
            c => c == leader ? source : c == first ? left with { Target = target with { RawType = 1 } }
                : right with { Members = [elm] }, SlotKey, Send, () => true, default);
        check(sent.Count == 1 && sent[0] is [{ ProcessId: 2, Key: "F3" }],
            "A missing group member receives nothing and a persistent non-player target times out without Follow.");
        sent.Clear();
        await GroupFollow.Run(leader, [leader, first], keys, c => c == leader ? source :
            sent.Count == 0 ? left : left with { Members = [oak, ash], Target = target }, SlotKey, Send, () => true, default);
        check(sent.Count == 1 && sent[0][0].Key == "F3", "Group reordering cancels the unconfirmed step.");
        sent.Clear();
        await GroupFollow.Run(leader, [leader, first], keys, c => c == leader ? source : left,
            (_, slot) => GroupFollowReader.PartyKey(["[KeyMaps]", "KEYMAPPING_PARTY2_1=0"], slot), Send, () => true, default);
        check(sent.Count == 0, "An unbound party key blocks the targeting action.");

        string[] social = ["[Socials]", "Page9Button1Name=Go", "Page9Button1Line1= /FOLLOW ",
            "[HotButtons4]", "Page1Button1=E96,@-1,0000000000000000,0,Go,"];
        string[] map = ["[KeyMaps]", "KEYMAPPING_HOT4_1_1=1610612757"];
        string[] unbound = ["[KeyMaps]", "KEYMAPPING_HOT4_1_1=0"];
        string[] personal = [.. social, "[KeyMaps]", "KEYMAPPING_HOT4_1_1=1610612756"];
        check(FollowHotbutton.Resolve(personal, unbound).Key == "Ctrl+Shift+T" &&
              FollowHotbutton.Resolve(personal, map).Key == "Ctrl+Shift+T" &&
              FollowHotbutton.Resolve(personal, [.. map, "KEYMAPPING_HOT7_5_1=1610612756"]).Key is null &&
              FollowHotbutton.Resolve([.. personal, "KEYMAPPING_HOT7_5_1=0"],
                  [.. map, "KEYMAPPING_HOT7_5_1=1610612756"]).Key == "Ctrl+Shift+T",
              "Persona mappings replace disabled or stale installation keys before checking multibinds.");
        check(FollowHotbutton.Resolve([.. social, .. unbound], map).Key is null &&
              FollowHotbutton.Resolve([.. social, .. unbound], [.. map, "KEYMAPPING_HOT4_1_2=268435491"]).Key == "Alt+H" &&
              FollowHotbutton.Resolve([.. social, "[Other]", "KEYMAPPING_HOT4_1_1=0"], map).Key == "Ctrl+Shift+Y",
              "An explicit persona unbind clears only that key, leaving unspecified alternates intact.");
        check(GroupFollowReader.PartyKey(["[KeyMaps]", "KEYMAPPING_PARTY1_1=0"], 1,
                  ["[KeyMaps]", "KEYMAPPING_PARTY1_1=60"]) == "F2",
              "A persona’s restored F2 binding takes precedence over a disabled installation mapping.");
        check(FollowHotbutton.Resolve(social, map).Key == "Ctrl+Shift+Y" &&
            FollowHotbutton.Resolve(social, ["[KeyMaps]", "KEYMAPPING_HOT4_1_1=0","KEYMAPPING_HOT4_1_2=268435491"]).Key == "Alt+H",
            "A single generic social resolves to its primary or alternate saved EQ chord.");
        foreach (var change in new[] { "Page9Button1Line1=/follow Elm", "Page9Button1Line1=/say /follow" })
            check(FollowHotbutton.Resolve([.. social[..2], .. change.Split('\n'), .. social[3..]], map).Key is null,
                "Named commands and chat mentioning /follow do not select the current leader.");
        string[] multi = ["[HotButtons11]", "Page3Button12=E17,@-1,0000000000000000,0,Travel,",
            "[Socials]", "Page2Button6Name=Move", "Page2Button6Line1=/stand", "Page2Button6Line4= /FoLlOw "];
        string[] mapped = [.. map, "KEYMAPPING_HOT11_12_2=268435491"];
        var found = FollowHotbutton.Resolve(multi, mapped);
        check(found.Key == "Alt+H" && found.Detail.Contains("Hotbar 11, page 3, button 12") &&
              found.Detail.Contains("entire social"),
              "A renamed hotbutton on a different bar and page resolves a standalone /follow on line four.");
        check(FollowHotbutton.Resolve([.. multi, .. social], mapped).Key == "Ctrl+Shift+Y" &&
              FollowHotbutton.Resolve([.. social, .. multi], mapped).Key == "Ctrl+Shift+Y" &&
              FollowHotbutton.Resolve([.. social, .. multi], ["[KeyMaps]", mapped[2]]).Key == "Alt+H",
              "A usable plain Follow wins regardless of order. An unbound one allows the combined social.");
        check(FollowHotbutton.Resolve([.. multi, "[HotButtons]", "Page2Button5=E17,@-1,0000000000000000,0,Move,"],
                  [.. mapped, "KEYMAPPING_HOT1_5_1=1610612756"]).Key is null &&
              FollowHotbutton.Resolve([.. multi, "Page2Button6Line3=/sit"], mapped) != found,
              "Equally ranked options remain ambiguous and editing other lines invalidates an earlier selection.");
        check(FollowHotbutton.Resolve([.. social, "Page2Button1=E700,@-1,0000000000000000,0,,"], map).Key is null &&
              FollowHotbutton.Resolve(social, [.. map, "KEYMAPPING_HOT7_5_1=1610612757"]).Key is null &&
              FollowHotbutton.Resolve(social, ["[KeyMaps]", "KEYMAPPING_HOT4_1_1=60"]).Key is null &&
              FollowHotbutton.Resolve(social, ["[KeyMaps]", "KEYMAPPING_HOT4_1_1=0"]).Key is null,
              "Ambiguous pages, shared keys, party keys and unbound slots are skipped.");

        string folder = Directory.CreateTempSubdirectory("follow-").FullName;
        try
        {
            var client = first with { ExecutablePath = Path.Combine(folder, "eqgame.exe") };
            string characterPath = Path.Combine(folder, "Elm_test_SHM.ini");
            File.WriteAllLines(characterPath, social);
            File.WriteAllLines(Path.Combine(folder, "Elm_test_CLR.ini"), []);
            string ini = Path.Combine(folder, "eqclient.ini");
            File.WriteAllLines(ini, unbound);
            await GroupFollow.Run(leader, [leader, client], [], c => c == leader ? source : left,
                GroupFollowReader.PartyKey, Send, () => true, default);
            check(sent.Count == 0, "An initially unbound persona receives no target or Follow key.");
            File.WriteAllLines(characterPath, personal);
            await GroupFollow.Run(leader, [leader, client], [], c => c == leader ? source :
                sent.Count == 0 ? left : left with { Target = target }, GroupFollowReader.PartyKey, Send, () => true, default);
            check(sent.Count == 2 && sent[0][0].Key == "F3" && sent[1][0].Key == "Ctrl+Shift+T",
                "The next request discovers a new persona binding without reloading settings or restarting.");
            sent.Clear();
            File.WriteAllLines(characterPath, [.. personal, "KEYMAPPING_PARTY2_1=0"]);
            await GroupFollow.Run(leader, [leader, client], [], c => c == leader ? source : left,
                GroupFollowReader.PartyKey, Send, () => true, default);
            check(sent.Count == 0, "A disabled persona party key prevents targeting and Follow.");
            File.WriteAllLines(characterPath, social);
            File.WriteAllLines(ini, map);
            await GroupFollow.Run(leader, [leader, client], [], c => c == leader ? source :
                sent.Count == 0 ? left : left with { Target = target }, SlotKey, Send, () => true, default);
            check(sent.Count == 2 && sent[0][0].Key == "F3" && sent[1][0].Key == "Ctrl+Shift+Y",
                "An unconfigured follower targets the leader then uses the active persona’s saved Follow key.");
            sent.Clear();
            await GroupFollow.Run(leader, [leader, client], [], c => c == leader ? source :
                sent.Count == 0 ? left : left with { Target = target }, SlotKey, (batch, time) =>
                {
                    File.WriteAllLines(ini, ["[KeyMaps]", "KEYMAPPING_HOT4_1_1=268435491"]);
                    return Send(batch, time);
                }, () => true, default);
            check(sent.Count == 1 && sent[0][0].Key == "F3", "A binding change while targeting cancels Follow.");
            sent.Clear();
            File.WriteAllLines(Path.Combine(folder, "Elm_test_SHM.ini"), multi);
            File.WriteAllLines(ini, mapped);
            await GroupFollow.Run(leader, [leader, client], [], c => c == leader ? source :
                sent.Count == 0 ? left : left with { Target = target }, SlotKey, Send, () => true, default);
            check(sent.Count == 2 && sent[0][0].Key == "F3" && sent[1][0].Key == "Alt+H",
                "A fresh follow request finds the moved multi-line hotbutton and presses it once.");
            File.WriteAllLines(Path.Combine(folder, "Elm_other_SHM.ini"), social);
            check(FollowHotbutton.Find(client).Key is null, "Same-name characters on different servers require an override.");
        }
        finally { Directory.Delete(folder, true); }
    }
}
