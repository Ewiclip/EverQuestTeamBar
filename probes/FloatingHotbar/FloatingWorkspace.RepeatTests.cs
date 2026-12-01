using TeamBar;

internal sealed partial class FloatingWorkspace
{
    internal void RepeatSelfTest(string scenario)
    {
        static void Check(bool ok, string message) => StandaloneTests.Check(ok, message);
        using var permissions = GameDataAccess.FixtureScope(true);
        Start(); EditionWait(() => Ready);
        timer.Stop(); placementTimer.Stop(); deliveryTimer.Stop();
        long now = 10000; TapClock = ControlClock = () => now;
        int choices = 0; ChooseRepeatDelay = range => ++choices % 2 == 1 ? range.MinimumMilliseconds : range.MaximumMilliseconds;
        var surface = surfaces[0];
        var first = surface.Taps[0][0];
        surface.Taps[0] = [first with { RepeatInterval = new(1000, 2000) }];
        void Down(int index = 0)
        {
            var bounds = FloatingPainter.ActionBounds(index, MovementHandle(surface));
            var point = PointToClient(new(surface.Bounds.Left + (int)((bounds.Left + bounds.Width / 2) * scale),
                surface.Bounds.Top + (int)((bounds.Top + bounds.Height / 2) * scale)));
            OnMouseDown(new(MouseButtons.Left, 1, point.X, point.Y, 0));
        }
        void Up(int index = 0)
        {
            var bounds = FloatingPainter.ActionBounds(index, MovementHandle(surface));
            var point = PointToClient(new(surface.Bounds.Left + (int)((bounds.Left + bounds.Width / 2) * scale),
                surface.Bounds.Top + (int)((bounds.Top + bounds.Height / 2) * scale)));
            OnMouseUp(new(MouseButtons.Left, 1, point.X, point.Y, 0));
        }
        void Click(int duration) { Down(); now += duration; Up(); }
        string key = ActionKey(surface, 0);
        if (scenario == "gesture")
        {
            Click(599); EditionWait(() => !busy);
            Check(sequence == 1 && choices == 0 && repeatingActionKey is null,
                "A short click remains one-shot even with a saved repeat interval.");
            Down(); now += 600; CheckDelivery();
            EditionWait(() => !tapInFlight);
            Check(sequence == 2 && busy && repeatingActionKey == key && heldRepeatStarted,
                "Holding starts repeat and its visible indicator before mouse release.");
            Up(); EditionWait(() => !tapInFlight);
            Check(sequence == 2 && busy && repeatingActionKey == key && choices == 1,
                "Releasing a hold that already started does not stop or duplicate its cycle.");
            now += 999; CheckDelivery(); Check(sequence == 2, "The fastest repeat cannot fire in less than one second.");
            now++; CheckDelivery(); EditionWait(() => !tapInFlight);
            Check(sequence == 3 && choices == 2, "A repeat runs after its first interval and chooses a fresh next delay.");
            now += 1999; CheckDelivery(); Check(sequence == 3, "The independently sampled second delay must be respected.");
            now++; CheckDelivery(); EditionWait(() => !tapInFlight);
            Check(sequence == 4 && choices == 3, "The complete button runs on each subsequent repeat.");
            Click(0); EditionWait(() => !cancelInFlight && !busy);
            now += 60000; CheckDelivery();
            Check(sequence == 4 && repeatingActionKey is null && !Failed, "A second click stops repeat without sending another action or replaying it.");
        }
        else if (scenario == "held-cancel")
        {
            Down(); now += 1000; ClearCapturedClick(); Up(); CheckDelivery();
            Check(sequence == 0 && repeatingActionKey is null, "A cancelled captured long click cannot start a repeat.");
        }
        else if (scenario == "stop-in-flight")
        {
            Click(600);
            Check(tapInFlight && busy, "The first native tap is pending before the stop gesture.");
            Click(0); Check(repeatingActionKey is null && remainingTaps.Count == 0, "Stop clears future repeat cycles immediately.");
            EditionWait(() => !busy && !cancelInFlight);
            now += 10000; CheckDelivery(); Check(sequence == 1 && !Failed, "An in-flight stop drains release acknowledgements without another cycle.");
        }
        else if (scenario == "configuration")
        {
            Click(600); EditionWait(() => !tapInFlight);
            QueueConfiguration(surface.Path + ".repeat", live.Team, appliedButtons);
            Check(repeatingActionKey is null && remainingTaps.Count == 0, "Editing configuration cancels a repeat instead of waiting forever to apply.");
            EditionWait(() => !cancelInFlight && !busy);
            now += 10000; CheckDelivery(); Check(sequence == 1, "Applying configuration never restarts repetition.");
        }
        else if (scenario == "target-change" || scenario == "target-unavailable")
        {
            var client = current[0];
            var capture = new TargetCapture(1, Guid.NewGuid(), DateTimeOffset.UtcNow, client.ClientChannel, client.BuildSha256,
                "fixture", "selected-target", client.ProcessId, client.StartedUtcTicks, client.Character.Name, client.Character.Class,
                new(1, "fixture", "Fixture"), new(12, "Target", 130, 1, "NPC"), "fixture");
            bool unavailable = false;
            ReadActionTarget = (_, _) => unavailable ? throw new IOException("Fixture unavailable") : capture with { ObservedAtUtc = DateTimeOffset.UtcNow };
            surface.Taps[0] = [surface.Taps[0][0] with { StopOnTargetChange = true }];
            Click(600); EditionWait(() => sequence == 1 && !tapInFlight);
            now += 1000; CheckDelivery(); EditionWait(() => sequence == 2 && !tapInFlight);
            if (scenario == "target-change") capture = capture with { Target = capture.Target! with { SpawnId = 13 } };
            else unavailable = true;
            now += 100; CheckDelivery(); EditionWait(() => !busy);
            Check(sequence == 2 && repeatingActionKey is null, "Target invalidation stops repeat between cycles using the original target baseline.");
            unavailable = false; now += 10000; CheckDelivery(); Check(sequence == 2, "Recovered target data does not restart a stopped repeat.");
        }
        else if (scenario.StartsWith("manual-", StringComparison.Ordinal))
        {
            var client = current[0];
            var capture = new TargetCapture(1, Guid.NewGuid(), DateTimeOffset.UtcNow, client.ClientChannel, client.BuildSha256,
                "fixture", "selected-target", client.ProcessId, client.StartedUtcTicks, client.Character.Name, client.Character.Class,
                new(1, "fixture", "Fixture"), new(12, "Target", 130, 1, "NPC"), "fixture");
            if (scenario == "manual-target-change") surface.Taps[0] = [first with { StopOnTargetChange = true }];
            ReadActionTarget = (_, _) => capture with { ObservedAtUtc = DateTimeOffset.UtcNow };
            var manual = surface.Taps[1][0] with { PauseAfterMilliseconds = 5000 };
            surface.Taps[1] = [manual, manual with { Key = "3", Scan = InputKeys.Scan("3"), PauseAfterMilliseconds = 0 }];
            Check(manual.ProcessId != first.ProcessId, "Manual fixture addresses a different character.");
            Click(600);
            if (scenario != "manual-in-flight") EditionWait(() => sequence == 1 && !tapInFlight);
            else Check(tapInFlight, "The repeat key is still awaiting its release acknowledgement.");
            Down(1); Up(1);
            EditionWait(() => sequence == 2 && !tapInFlight && !sequenceReadPending);
            Check(repeatingActionKey == key && sequenceRuns.Count == 2 && activeRun.Plan.ActiveRecipients.Single().ProcessId == manual.ProcessId,
                "A normal other-character click runs during repeat without losing either sequence.");
            if (scenario == "manual-stop")
            {
                Click(0);
                Check(repeatingActionKey is null && busy && !cancelInFlight && sequenceRuns.Count == 1,
                    "Stopping repeat leaves the manually requested sequence running.");
            }
            else if (scenario == "manual-target-change")
            {
                capture = capture with { Target = capture.Target! with { SpawnId = 13 } };
                now += 100; CheckDelivery(); EditionWait(() => !sequenceReadPending);
                Check(repeatingActionKey is null && busy && sequenceRuns.Count == 1,
                    "Repeat target changes are monitored while another character's manual sequence is paused.");
                capture = capture with { Target = capture.Target! with { SpawnId = 12 } };
            }
            else if (scenario == "manual-cancel")
            {
                CancelPendingInput("Interleaved cancellation fixture"); EditionWait(() => !cancelInFlight && !busy);
                now += 10000; CheckDelivery();
                Check(sequence == 2 && sequenceRuns.Count == 0 && repeatingActionKey is null,
                    "Cancellation drops all queued and repeating work without automatic replay.");
                Close(); return;
            }
            else
            {
                now += 1000; CheckDelivery(); EditionWait(() => sequence == 3 && !tapInFlight);
                Check(repeatingActionKey == key, "Repeat continues while another character's sequence is paused.");
            }
            long before = sequence;
            now += 5000; CheckDelivery(); EditionWait(() => sequence >= before + 1 && !tapInFlight && !sequenceReadPending);
            Check(sequenceRuns.All(r => r == repeatRun), "The manual sequence completes in order without becoming a repeat.");
            if (repeatingActionKey is not null) { Click(0); EditionWait(() => !busy && !cancelInFlight); }
            long stopped = sequence;
            now += 10000; CheckDelivery(); Check(sequence == stopped && !busy && !Failed,
                "Stopped repeat and finished manual actions cannot restart.");
        }
        else if (scenario is "source-pending" or "source-read-error")
        {
            bool unavailable = false;
            bool SourceValid()
            {
                if (!unavailable) return true;
                if (scenario == "source-pending") throw new InputSettingsPendingException();
                throw new InputSettingsReadException(new InvalidDataException("Fixture invalid saved settings"));
            }
            busy = true; BeginTapSequence(surface.Taps[0], actionKey: key, repeat: true, sourceValid: SourceValid);
            EditionWait(() => !tapInFlight); unavailable = true;
            now += 1000; CheckDelivery();
            Check(sequence == 1 && !Failed && connected, "Settings refresh problems cannot fail the native sender.");
            if (scenario == "source-pending")
            {
                Check(busy && repeatingActionKey == key, "A pending save keeps repeat enabled without sending from a stale snapshot.");
                unavailable = false; now += 100; CheckDelivery(); EditionWait(() => sequence == 2 && !tapInFlight);
                Check(repeatingActionKey == key, "The same repeat continues when an unchanged settings snapshot is ready.");
                StopRepeating(key); EditionWait(() => !busy);
            }
            else
            {
                EditionWait(() => !busy && !cancelInFlight);
                unavailable = false; now += 10000; CheckDelivery();
                Check(sequence == 1 && repeatingActionKey is null && !Failed,
                    "Invalid saved mappings stop the old repeat without disconnecting or replaying input.");
            }
        }
        else if (scenario == "source-change")
        {
            bool valid = true;
            busy = true; BeginTapSequence(surface.Taps[0], actionKey: key, repeat: true, sourceValid: () => valid);
            EditionWait(() => !tapInFlight); valid = false;
            now += 1000; CheckDelivery(); EditionWait(() => !busy && !cancelInFlight);
            Check(sequence == 1 && repeatingActionKey is null, "A changed source definition cannot continue a repeated action.");
        }
        else throw new InvalidOperationException("Unknown repeat fixture.");
        Write("repeat_test_pass", new { scenario, gameInput = false }); Close();
    }
}
