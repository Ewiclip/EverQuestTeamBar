using TeamBar;

internal sealed partial class FloatingWorkspace
{
    internal void ConfigurationSelfTest(string profile, Action<bool, string> check)
    {
        var oldTeam = live.Team; var oldButtons = appliedButtons;
        var edited = appliedButtons.Select(b => b with { Value = b.Value with { Label = "Updated without apply",
            Rules = [new(new(CharacterId: "fixture"), "E"), new(new(CharacterId: "fixture"), "Alt+E"), new(new(CharacterId: "fixture"), "Ctrl+Shift+H")] } }).ToArray();
        busy = true; QueueConfiguration(profile, oldTeam, edited);
        check(pendingConfiguration is not null && appliedButtons == oldButtons, "Live updates wait until an in-progress click finishes.");
        check(RecoverySnapshot().Buttons[0].Value.Label == "Updated without apply", "A disconnect retains an already-saved edit even before the old click finishes.");
        var expected = live.Identities; var observed = current;
        current = []; identityBlocked = true; busy = false; ApplyPendingConfiguration();
        check(pendingConfiguration is not null && live.Identities == expected,
            "Autosave cannot replace the bound roster with a partial mismatched identity observation.");
        identityBlocked = false; identityUnavailable = true; ApplyPendingConfiguration();
        check(pendingConfiguration is not null && live.Identities == expected,
            "Autosave waits for all clients to finish loading before updating live routes.");
        identityUnavailable = false; current = observed;
        busy = false; ApplyPendingConfiguration();
        var single = surfaces.Single(s => s.Condition is not null);
        check(pendingConfiguration is null && single.Actions.Single().Label == "Updated without apply"
            && single.Taps.Single().Select(t => t.Key).SequenceEqual(["E", "Alt+E", "Ctrl+Shift+H"]),
            "Saved labels and reused-key chords become live without reconnecting or dispatching input.");
        QueueConfiguration(profile, oldTeam with { Buttons = [], Groups = [new("test-group", "Shared group", [new(edited[0].Value.Id, 1)], 2)] },
            edited.Select(b => b with { Value = b.Value with { Floating = false } }).ToArray());
        check(surfaces.Count == 1 && surfaces[0].Group is not null && surfaces[0].Members.Single().Column == 1,
            "A group-only button and its explicit column update live.");
        QueueConfiguration(profile, oldTeam, oldButtons);
    }

    internal async Task ConfigurationRetrySelfTest(string profile, Action<bool, string> check)
    {
        var originalTeam = live.Team; var originalButtons = appliedButtons;
        var originalFrameReader = ReadFrame; var originalClock = ConfigurationClock;
        var originalSurfaces = surfaces.ToArray(); var originalBounds = surfaces.Select(s => s.Bounds).ToArray();
        nint originalHandle = Handle; long originalSequence = sequence;
        string buttonPath = originalButtons[0].Path;
        byte[] profileBytes = File.ReadAllBytes(profile);
        long now = 10000; int preparations = 0; bool fail = true;
        ConfigurationClock = () => now;
        ReadFrame = _ =>
        {
            preparations++;
            if (fail) throw new IOException("Synthetic saved surface preparation failure");
            return new("configuration-fixture", "Fixture", Screen.PrimaryScreen!.WorkingArea);
        };
        SavedButton[] Save(string label, string key)
        {
            var first = originalButtons[0];
            var value = first.Value with { Label = label, FollowCharacterId = first.Value.Characters[0].Id,
                Rules = [new(new(CharacterId: first.Value.Characters[0].Id), key)] };
            byte[] bytes = StandaloneButtons.Save(buttonPath, value, File.ReadAllBytes(buttonPath));
            return [first with { Value = value, Bytes = bytes }, .. originalButtons.Skip(1)];
        }
        async Task Until(Func<bool> done)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
            while (!done()) await Task.Delay(20, timeout.Token);
        }
        try
        {
            var first = Save("Committed first update", "Alt+E");
            var firstStamp = new DateTime(2001, 2, 3, 4, 5, 6, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(buttonPath, firstStamp);
            busy = true; QueueConfiguration(profile, originalTeam, first);
            check(preparations == 0 && pendingConfiguration is not null, "A committed workspace refresh waits for native input to become idle.");
            busy = false; ApplyPendingConfiguration();
            check(preparations == 1 && pendingConfiguration is not null && Ready && Handle == originalHandle
                && surfaces.SequenceEqual(originalSurfaces) && surfaces.Select(s => s.Bounds).SequenceEqual(originalBounds)
                && appliedButtons == originalButtons && status.StartsWith("Changes saved.", StringComparison.Ordinal),
                "Failed surface preparation rolls back to the previous controls and keeps the committed update pending on the same HWND.");
            check(File.ReadAllBytes(buttonPath).SequenceEqual(first[0].Bytes) && File.GetLastWriteTimeUtc(buttonPath) == firstStamp,
                "A failed live workspace refresh neither loses nor rewrites its successfully saved button.");
            now += 499;
            for (int i = 0; i < 5; i++) ApplyPendingConfiguration();
            check(preparations == 1, "Workspace refresh failures do not spin on the placement pulse before their retry deadline.");
            now++;
            await Until(() => preparations == 2);
            check(configurationRetryMilliseconds == 2000 && nextConfigurationAttempt == now + 1000,
                "The existing placement pulse retries automatically with increasing backoff.");
            for (int i = 0; i < 4; i++) { now = nextConfigurationAttempt; ApplyPendingConfiguration(); }
            check(configurationRetryMilliseconds == 5000 && nextConfigurationAttempt == now + 5000,
                "Workspace retry backoff remains capped at five seconds.");
            var latest = Save("Committed latest update", "Ctrl+H");
            var latestStamp = new DateTime(2002, 3, 4, 5, 6, 7, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(buttonPath, latestStamp);
            int beforeLatest = preparations;
            QueueConfiguration(profile, originalTeam, latest);
            check(preparations == beforeLatest + 1 && configurationRetryMilliseconds == 1000
                && RecoverySnapshot().Buttons[0].Value.Label == "Committed latest update",
                "A newer committed update supersedes an older retry immediately and is preserved for reconnect recovery.");
            fail = false;
            using (var action = BeginRecoveryActionFixture())
            {
                await Until(() => action.AcceptedCount == 1);
                now = nextConfigurationAttempt;
                await Task.Delay(250);
                check(preparations == beforeLatest + 1 && appliedButtons == originalButtons && action.Pending,
                    "An automatic retry still waits while a scheduled action is awaiting its native release.");
                action.Release();
                await Until(() => pendingConfiguration is null);
                check(action.AcceptedCount == 1 && action.CompletedCount == 1 && action.CompletedByScheduler,
                    "One native release permits the pending display refresh without another acceptance or replay.");
            }
            check(appliedButtons[0].Value.Label == "Committed latest update"
                && surfaces.Single(s => s.Condition is not null).Taps.Single().Single().Key == "Ctrl+H"
                && Ready && Handle == originalHandle && sequence == originalSequence + 1 && !busy && !tapInFlight,
                "The latest saved workspace refreshes after recovery without reconnecting, replaying a tap or applying the superseded update.");
            check(File.ReadAllBytes(buttonPath).SequenceEqual(latest[0].Bytes) && File.GetLastWriteTimeUtc(buttonPath) == latestStamp
                && File.ReadAllBytes(profile).SequenceEqual(profileBytes),
                "Automatic workspace recovery leaves the committed button and team files unchanged.");
        }
        finally
        {
            busy = false; ReadFrame = originalFrameReader; ConfigurationClock = originalClock;
            StandaloneButtons.Save(buttonPath, originalButtons[0].Value, File.ReadAllBytes(buttonPath));
            QueueConfiguration(profile, originalTeam, originalButtons);
        }
    }
}
