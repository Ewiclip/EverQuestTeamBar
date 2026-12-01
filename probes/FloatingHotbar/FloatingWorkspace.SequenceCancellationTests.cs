using System.Text.Json;
using TeamBar;

internal sealed partial class FloatingWorkspace
{
    internal void TimedCancellationSelfTest(string scenario)
    {
        static void Check(bool value, string reason) => StandaloneTests.Check(value, reason);
        using var permissions = TeamBar.GameDataAccess.FixtureScope(true);
        long now = 10000;
        TapClock = ControlClock = () => now;
        Start(); EditionWait(() => Ready);
        // Native work is represented by explicit replies below. The fixture
        // controller receives cancel only, so it cannot race an automatic tap
        // completion against the ordering that this regression is exercising.
        deliveryTimer.Stop(); timer.Stop(); placementTimer.Stop();
        var first = surfaces[0].Taps[0][0] with { PauseAfterMilliseconds = 5000 };
        remainingTaps = new([first, first with { Key = "Alt+2", Scan = InputKeys.Scan("2"), Modifiers = 4 }]);
        Check(remainingTaps.TakeReady(now).Length == 1, "The cancellation fixture created exactly one pending recipient.");
        busy = tapInFlight = true; pendingSpellTap = false; pendingSince = now; sequence = 17;
        void Complete(long id, bool cancelled = true) => Receive(JsonSerializer.SerializeToElement(new
        {
            type = "complete", id, ok = !cancelled,
            targets = new[] { new { pid = first.ProcessId, result = cancelled ? 4 : 1 } }
        }));
        void TryClick()
        {
            var surface = surfaces[0];
            var action = FloatingPainter.ActionBounds(0, MovementHandle(surface));
            var point = PointToClient(new(surface.Bounds.Left + (int)((action.Left + action.Width / 2) * scale),
                surface.Bounds.Top + (int)((action.Top + action.Height / 2) * scale)));
            nint packed = (nint)((point.Y << 16) | (point.X & 0xffff));
            Native.SendMessageW(Handle, 0x201, 1, packed);
            Native.SendMessageW(Handle, 0x202, 0, packed);
        }

        if (scenario == "read-before-release")
        {
            var guarded = first with { PauseAfterMilliseconds = 0, StopOnTargetChange = true };
            remainingTaps = new([guarded, guarded]);
            remainingTaps.TakeReady(now);
            var client = current.Single(c => c.ProcessId == guarded.ProcessId);
            var target = new ObservedTarget(12, "Original target", 130, 1, "NPC");
            var capture = new TargetCapture(1, Guid.NewGuid(), DateTimeOffset.UtcNow, client.ClientChannel, client.BuildSha256,
                "fixture", "selected-target", client.ProcessId, client.StartedUtcTicks, client.Character.Name, client.Character.Class,
                new(1, "fixture", "Fixture"), target, "fixture");
            originalSequenceTargets[client.ProcessId] = capture;
            using var entered = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            ReadActionTarget = (_, _) =>
            {
                var beforeRelease = capture;
                entered.Set();
                if (!release.Wait(TimeSpan.FromSeconds(5))) throw new IOException("The blocked target fixture was not released.");
                return beforeRelease with { ObservedAtUtc = DateTimeOffset.UtcNow };
            };
            var reading = AdvanceSequence();
            try
            {
                EditionWait(() => entered.IsSet);
                Complete(17, cancelled: false);
                capture = capture with { Target = target with { SpawnId = 13, Name = "New target" } };
                release.Set();
                EditionWait(() => reading.IsCompleted);
                reading.GetAwaiter().GetResult();
                Check(busy && !tapInFlight && sequence == 17 && remainingTaps.Count == 1 && !Failed,
                    "A target reading started before native release cannot authorize the next action after that release.");
                ReadActionTarget = (_, _) => capture with { ObservedAtUtc = DateTimeOffset.UtcNow };
                now += 100; CheckDelivery(); EditionWait(() => !busy);
                Check(!tapInFlight && sequence == 17 && remainingTaps.Count == 0 && !Failed,
                    "The fresh reading after release detects the changed target and discards the next action.");
            }
            finally { release.Set(); }
        }
        else if (scenario == "duplicate-release-in-pause")
        {
            Complete(17, cancelled: false);
            Check(busy && !tapInFlight && remainingTaps.Count == 1 && sequence == 17,
                "A successful release starts the pause without dispatching the next action.");
            Complete(17, cancelled: false);
            Complete(17);
            now += 4999; CheckDelivery();
            Check(busy && !tapInFlight && remainingTaps.Count == 1 && sequence == 17 && !Failed,
                "Duplicate success or cancellation replies cannot advance or abort an acknowledged pause.");
            CancelPendingInput("Pause cancellation fixture");
            Check(!busy && !tapInFlight && cancelInFlight && remainingTaps.Count == 0,
                "Cancelling during a pause discards all future actions without waiting for a nonexistent tap release.");
            ReceiveCancelled();
            now += 60000; CheckDelivery();
            Check(!busy && !cancelInFlight && !Failed && sequence == 17,
                "A cancelled pause never resumes when its deadline passes.");
        }
        else
        {
            CancelPendingInput("In-flight sequence cancellation fixture");
            Check(busy && tapInFlight && cancelInFlight && remainingTaps.Count == 0,
                "Cancelling queued actions retains the separate pending native-release state.");
            Complete(16);
            Check(busy && tapInFlight, "A stale tap completion cannot release the current cancellation gate.");
            if (scenario is "ack-before-release" or "missing-release")
            {
                ReceiveCancelled();
                Check(busy && tapInFlight && !cancelInFlight,
                    "Cancellation acceptance alone cannot pretend the native keys have been released.");
                TryClick();
                Check(busy && tapInFlight && sequence == 17 && remainingTaps.Count == 0,
                    "A new button click is ignored until the cancelled native tap actually finishes.");
                if (scenario == "missing-release")
                {
                    now += 2999; CheckDelivery();
                    Check(!Failed && busy && tapInFlight, "The native-release deadline is not shortened by cancellation acceptance.");
                    now++; CheckDelivery();
                    Check(Failed && !Ready && !connected && !Visible,
                        "Missing native release acknowledgement still times out after cancellation was accepted.");
                }
                else Complete(17);
            }
            else if (scenario == "release-before-ack")
            {
                Complete(17);
                Check(!busy && !tapInFlight && cancelInFlight && !Failed,
                    "Native release may finish first while the cancellation acknowledgement is still outstanding.");
                TryClick();
                Check(sequence == 17 && cancelInFlight && remainingTaps.Count == 0,
                    "A new click is ignored until the outstanding cancellation acknowledgement arrives.");
                ReceiveCancelled();
            }
            else throw new InvalidOperationException("Unknown sequence cancellation fixture.");
            if (scenario != "missing-release")
            {
                Complete(17); Complete(16, cancelled: false);
                now += 60000; CheckDelivery();
                Check(!busy && !tapInFlight && !cancelInFlight && !Failed && sequence == 17 && remainingTaps.Count == 0,
                    "Either cancellation reply order finishes cleanly, ignores duplicates, and never replays cancelled actions.");
            }
        }
        Write("sequence_cancellation_test_pass", new { scenario, gameInput = false, nativeTapCommands = 0 });
        if (!IsDisposed) Close();
    }
}
