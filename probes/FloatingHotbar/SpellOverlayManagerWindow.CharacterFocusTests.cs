using W = System.Windows;
using T = System.Windows.Threading;
namespace TeamBar;

public partial class SpellOverlayManagerWindow
{
    internal static void TestCharacterFocus(Action<bool, string> check)
    {
        using var permissions = GameDataAccess.FixtureScope(true);
        string folder = Path.Combine(Path.GetTempPath(), "TeamBar-character-focus-" + Guid.NewGuid().ToString("N"));
        var previousManager = current;
        var previousContext = SynchronizationContext.Current;
        var dispatcher = T.Dispatcher.CurrentDispatcher;
        SynchronizationContext.SetSynchronizationContext(new T.DispatcherSynchronizationContext(dispatcher));
        var manager = new SpellOverlayManagerWindow(Path.Combine(folder, "overlays.json"), userSettings: new MemoryUserSettingsStore());
        manager.ReleaseLifetime();
        try
        {
            var definition = SpellOverlayTests.Fixture().Definition with
            { Id = "focus-fixture", Character = "Alder", PersonaClass = "Berserker", Spells = [], DockGroups = [] };
            var expected = new DetectedClient(123, 456, 789, 0, new("Alder", 16, 130))
            { ExecutablePath = @"D:\Games\Custom EQ\eqgame.exe" };
            int verified = 0, activated = 0;
            int uiThread = Environment.CurrentManagedThreadId;
            bool verifiedOffUi = false, activatedOnUi = false;
            long focusClock = 1000;
            nint foreground = 999;
            void Reset()
            {
                manager.applied = [definition]; manager.detected = [expected]; manager.closed = manager.exiting = false;
                GameDataAccess.SetEnabled(MemoryFeature.SpellBarData, true);
                focusClock = 1000; foreground = 999;
                manager.CharacterFocusClock = () => focusClock;
                manager.ReadCharacterFocusForeground = () => foreground;
                manager.VerifyCharacterFocusClient = client =>
                { Interlocked.Increment(ref verified); verifiedOffUi = Environment.CurrentManagedThreadId != uiThread; return client; };
                manager.ActivateCharacterFocusWindow = (window, pid) =>
                { activated++; activatedOnUi = Environment.CurrentManagedThreadId == uiThread; return window == expected.Window && pid == expected.ProcessId; };
            }
            string? Complete(Task<string?> task)
            {
                if (!task.IsCompleted)
                {
                    var frame = new T.DispatcherFrame();
                    var timeout = new T.DispatcherTimer(T.DispatcherPriority.Send) { Interval = TimeSpan.FromSeconds(5) };
                    timeout.Tick += (_, _) => frame.Continue = false;
                    _ = task.ContinueWith(_ => dispatcher.BeginInvoke(new Action(() => frame.Continue = false)), TaskScheduler.Default);
                    timeout.Start();
                    try { T.Dispatcher.PushFrame(frame); }
                    finally { timeout.Stop(); }
                    if (!task.IsCompleted) throw new TimeoutException("Character-focus fixture did not finish.");
                }
                return task.GetAwaiter().GetResult();
            }
            void Rejected(Task<string?> task, string reason)
            {
                int before = activated;
                check(Complete(task) is not null && activated == before, reason);
            }
            Reset();
            check(Complete(manager.FocusCharacterWindow(definition, expected)) is null && activated == 1
                && verifiedOffUi && activatedOnUi,
                "A class-badge request verifies the custom-folder character off the UI thread and activates its exact window without a target or sender.");
            foreground = (nint)expected.Window;
            check(Complete(manager.FocusCharacterWindow(definition, expected)) is null,
                "The already-foreground character still accepts a verified class-badge request.");
            foreach (var changed in new[]
            {
                expected with { ProcessId = expected.ProcessId + 1 }, expected with { StartedUtcTicks = expected.StartedUtcTicks + 1 },
                expected with { Window = expected.Window + 1 }, expected with { Character = new("Other", 16, 130) },
                expected with { Character = new("Alder", 10, 130) }, expected with { ClientChannel = "Beta" }
            })
            {
                manager.VerifyCharacterFocusClient = _ => changed;
                Rejected(manager.FocusCharacterWindow(definition, expected),
                    "A replaced process, window, character, persona, or channel cannot receive the earlier badge request.");
            }
            Reset();
            var bardDefinition = definition with { PersonaClass = "Bard" };
            var currentBard = expected with { Character = new("Alder", 8, 130) };
            manager.applied = [bardDefinition];
            check(Complete(manager.FocusCharacterWindow(bardDefinition, currentBard)) is null,
                "A newly observed Bard persona can activate while discovery still lists the same session as Berserker.");
            manager.VerifyCharacterFocusClient = _ => expected;
            Rejected(manager.FocusCharacterWindow(bardDefinition, currentBard),
                "Accepting a stale discovery class still requires fresh verification to match the requested persona exactly.");
            Reset();
            manager.detected = [expected, expected with { ProcessId = 124, Window = 790 }];
            int beforeVerification = verified;
            Rejected(manager.FocusCharacterWindow(definition, expected), "Duplicate matching characters are rejected before focus.");
            check(verified == beforeVerification, "Ambiguous character selection does not start another identity read.");
            Reset();
            var manual = expected with { UserAssigned = true }; manager.detected = [manual];
            beforeVerification = verified;
            Rejected(manager.FocusCharacterWindow(definition, manual), "A manually assigned game window cannot substitute for a verified badge identity.");
            check(verified == beforeVerification, "Manual assignment rejection happens before the identity-verification callback.");
            Reset(); manager.applied = [definition with { Character = "Other" }];
            Rejected(manager.FocusCharacterWindow(definition, expected), "A changed configured character invalidates the original badge.");
            Reset(); manager.applied = [definition with { PersonaClass = "Shaman" }];
            Rejected(manager.FocusCharacterWindow(definition, expected), "A changed configured persona invalidates the original badge.");
            Reset(); manager.applied = [];
            Rejected(manager.FocusCharacterWindow(definition, expected), "A removed spell bar cannot switch characters.");
            Reset(); manager.VerifyCharacterFocusClient = _ => throw new IOException("Fixture unavailable");
            Rejected(manager.FocusCharacterWindow(definition, expected), "An unavailable character read reports failure without invoking focus.");
            Reset(); manager.ActivateCharacterFocusWindow = (_, _) => false;
            check(Complete(manager.FocusCharacterWindow(definition, expected))?.Contains("Windows could not activate") == true,
                "A denied native activation is reported rather than claiming the game is foreground.");

            foreach (var mutation in new (Action Change, string Reason)[]
            {
                (() => manager.generation++, "A layout generation change cancels an in-flight focus request."),
                (() => manager.detected = [], "A character disappearing during verification cancels focus."),
                (() => manager.closed = true, "Closing the manager cancels an in-flight focus request."),
                (() => GameDataAccess.SetEnabled(MemoryFeature.SpellBarData, false), "Revoking spell-bar reading cancels an in-flight focus request."),
                (() => foreground = 1001, "Switching to another foreground window during verification cancels focus."),
                (() => focusClock += 2000, "A verification result arriving two seconds later cannot activate a stale badge request.")
            })
            {
                Reset();
                using var started = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
                manager.VerifyCharacterFocusClient = client =>
                { started.Set(); if (!release.Wait(5000)) throw new TimeoutException("Focus fixture was not released."); return client; };
                var pending = manager.FocusCharacterWindow(definition, expected);
                try { check(started.Wait(2000), "The focus identity fixture started."); mutation.Change(); }
                finally { release.Set(); }
                Rejected(pending, mutation.Reason);
            }

            Reset();
            using (var started = new ManualResetEventSlim())
            using (var release = new ManualResetEventSlim())
            {
                int requests = 0;
                manager.VerifyCharacterFocusClient = client =>
                {
                    if (Interlocked.Increment(ref requests) == 1)
                    { started.Set(); if (!release.Wait(5000)) throw new TimeoutException("Focus fixture was not released."); }
                    return client;
                };
                var earlier = manager.FocusCharacterWindow(definition, expected);
                try
                {
                    check(started.Wait(2000), "The earlier focus fixture is awaiting identity verification.");
                    check(Complete(manager.FocusCharacterWindow(definition, expected)) is null,
                        "The latest badge click can complete while an earlier verification is waiting.");
                }
                finally { release.Set(); }
                Rejected(earlier, "A late result from an earlier badge click cannot steal focus again.");
            }
            Reset();
            var preview = new SpellOverlayManagerWindow(Path.Combine(folder, "preview.json"), true);
            try
            {
                preview.applied = [definition]; preview.detected = [expected];
                preview.VerifyCharacterFocusClient = _ => throw new Exception("Review must not verify a client.");
                check(Complete(preview.FocusCharacterWindow(definition, expected)) is not null,
                    "A saved-preview or review window cannot activate a game.");
            }
            finally { preview.Close(); }
        }
        finally
        {
            manager.closed = false; manager.exiting = true; manager.Close();
            current = previousManager; SynchronizationContext.SetSynchronizationContext(previousContext);
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }
    }
}
