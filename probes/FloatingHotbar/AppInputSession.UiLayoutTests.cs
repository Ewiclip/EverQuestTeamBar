using System.Diagnostics;
using System.Text.Json;
using System.Windows.Threading;
using TeamBar;
using W = System.Windows;

internal static partial class AppInputSessionTests
{
    internal static void RunUiLayoutPause(string output)
    {
        using var access = GameDataAccess.FixtureScope(true);
        string result = Path.GetFullPath(output), directory = result + ".fixtures";
        if (File.Exists(result) || Directory.Exists(directory)) throw new IOException("Choose a new UI input-pause test output.");
        if (W.Application.Current is not null || AppInputSession.Current is not null)
            throw new InvalidOperationException("Run the UI input-pause fixture in its own process.");
        string controller = Path.Combine(AppContext.BaseDirectory, "BarUiTestController.exe");
        if (!File.Exists(controller)) throw new FileNotFoundException("The input-free fixture controller is required.", controller);
        Directory.CreateDirectory(directory);
        var checks = new List<string>();
        void Check(bool ok, string message) { if (!ok) throw new InvalidOperationException(message); checks.Add(message); }
        using var process = Process.GetCurrentProcess();
        var client = new DetectedClient(process.Id, process.StartTime.ToUniversalTime().Ticks, 1, 0, new("Fixture", 10, 130));
        var team = new TeamDefinition(1, [new("fixture", "Fixture")], [new("fixture-shaman", "fixture", "Shaman")], []);
        var live = new LiveSetup(controller, team, TeamEditing.Bind(team, [client]), [client]);
        string profile = Path.Combine(directory, "team.json");
        TeamEditing.Save(profile, team, live.Clients);
        var button = new StandaloneButton(1, "single", "Fixture action", team.Characters, team.Personas,
            [new(new(CharacterId: "fixture"), "1")], []);
        StandaloneButtons.Save(StandaloneButtons.PathFor(profile, button.Id), button, null);
        var (definition, capture) = SpellOverlayTests.Fixture();
        definition = definition with { Character = client.Character.Name, Spells = [definition.Spells[0] with { ClickKey = "5" }] };
        capture = capture with { CharacterName = client.Character.Name, ProcessId = client.ProcessId, ProcessStartedUtcTicks = client.StartedUtcTicks };
        var app = new W.Application { ShutdownMode = W.ShutdownMode.OnExplicitShutdown };
        Exception? failure = null;
        app.Startup += async (_, _) =>
        {
            try
            {
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
                FloatingWorkspace? workspace = null;
                using var session = await AppInputSession.Start(live, StandaloneButtons.Load(profile), profile,
                    Path.Combine(directory, "session.jsonl"), new MemoryUserSettingsStore(), active =>
                    {
                        workspace = active;
                        active.ReadIdentity = expected => expected;
                        active.ReadFrame = _ => null;
                        active.ReadSpellLibrary = () => new(1, [definition]);
                        active.ReadSpellTarget = (_, _) => capture with { ObservedAtUtc = DateTimeOffset.UtcNow };
                        active.SpellPipeName = "TeamBar-UiPauseFixture-" + Guid.NewGuid().ToString("N");
                    });
                await workspace!.UiLayoutPauseFixture(Check, definition, capture);
            }
            catch (Exception error) { failure = error; }
            finally
            {
                try { AppInputSession.Stop(); }
                catch (Exception cleanup) { failure ??= cleanup; }
                app.Shutdown();
            }
        };
        app.Run();
        if (failure is not null) throw new InvalidOperationException("UI input-pause fixture failed.", failure);
        CollectorFormat.WriteNew(result, new { passed = true, checks, gameInputSent = false, processMemoryRead = false,
            scope = "Synthetic identities and the input-free fake controller; no game bridge loaded." });
    }
}

internal sealed partial class FloatingWorkspace
{
    private static async Task UiPauseWait(Func<bool> ready)
    {
        long until = Environment.TickCount64 + 5000;
        while (!ready())
        {
            if (Environment.TickCount64 >= until) throw new TimeoutException("The UI input-pause fixture did not settle.");
            await Task.Delay(10);
        }
    }

    internal async Task UiLayoutPauseFixture(Action<bool, string> check, SpellOverlayDefinition definition, TargetCapture capture)
    {
        if (backend is null || Path.GetFileName(live.Controller) != "BarUiTestController.exe")
            throw new InvalidOperationException("This fixture requires the input-free controller.");
        timer.Stop(); placementTimer.Stop(); deliveryTimer.Stop();
        long now = 10000; TapClock = ControlClock = () => now;
        var surface = surfaces.Single(s => s.Condition is not null);
        var first = surface.Taps[0][0];
        surface.Taps[0] = [first with { RepeatInterval = new(1000, 2000) }, first with { Key = "2", Scan = InputKeys.Scan("2") }];
        int accepted = 0, completed = 0, cancelled = 0;
        void Observe(JsonElement message)
        {
            switch (message.GetProperty("type").GetString())
            {
                case "accepted": Interlocked.Increment(ref accepted); break;
                case "complete": Interlocked.Increment(ref completed); break;
                case "cancelled": Interlocked.Increment(ref cancelled); break;
            }
        }
        void Click(int hold = 0)
        {
            var bounds = FloatingPainter.ActionBounds(0, MovementHandle(surface));
            var point = PointToClient(new(surface.Bounds.Left + (int)((bounds.Left + bounds.Width / 2) * scale),
                surface.Bounds.Top + (int)((bounds.Top + bounds.Height / 2) * scale)));
            OnMouseDown(new(MouseButtons.Left, 1, point.X, point.Y, 0));
            now += hold;
            OnMouseUp(new(MouseButtons.Left, 1, point.X, point.Y, 0));
        }
        var client = current.Single();
        var request = new SpellClickRequest("tap", Handle.ToInt64(), definition.Id, definition.Spells[0].SpellId,
            Foreground: Native.GetForegroundWindow().ToInt64(), ProcessId: client.ProcessId, Started: client.StartedUtcTicks,
            TargetId: capture.Target!.SpawnId, TargetName: capture.Target.Name, Class: client.Character.Class, ZoneId: capture.Zone.Id, Key: "5");
        check((await HandleSpellRequest(new("register", Handle.ToInt64(), definition.Id), Environment.ProcessId)).Ok,
            "The spell fixture registers through the actual controller acknowledgment.");
        backend.Message += Observe;
        IDisposable? lease = null;
        try
        {
            backend.Send("hold-completions");
            Click(RepeatActionKeys.LongClickMilliseconds);
            await UiPauseWait(() => Volatile.Read(ref accepted) == 1);
            check(sequence == 1 && busy && tapInFlight && repeatingActionKey is not null && remainingTaps.Count == 1,
                "A real repeat enters the scheduler with an accepted pending key and another queued action.");
            var pausing = AppInputSession.PauseForUiLayout(CancellationToken.None);
            check(EqUiInputPause.Active && !pausing.IsCompleted && tapInFlight && cancelInFlight && repeatingActionKey is null && remainingTaps.Count == 0,
                "The pause clears future repeat steps immediately and waits for native release and cancellation acknowledgments.");
            Click();
            var blocked = await HandleSpellRequest(request, Environment.ProcessId);
            check(sequence == 1 && pressed is null && !Capture && !blocked.Ok && blocked.Message.Contains("Loading saved EQ UI", StringComparison.Ordinal),
                "Standalone and registered spell clicks cannot send or capture a new action while cancellation drains.");
            lease = await pausing.WaitAsync(TimeSpan.FromSeconds(5));
            check(Volatile.Read(ref completed) == 1 && Volatile.Read(ref cancelled) == 1 && QuietForUiLayout && Ready,
                "The load lease is granted only after the fake controller confirms key completion and cancellation.");
            now += 60000; CheckDelivery(); Click();
            blocked = await HandleSpellRequest(request, Environment.ProcessId);
            check(sequence == 1 && !busy && !CanReconnect && !blocked.Ok && blocked.Message.Contains("Loading saved EQ UI", StringComparison.Ordinal),
                "The settled lease still blocks new standalone/spell actions and reconnection without replaying the repeat.");
            lease.Dispose(); lease.Dispose(); lease = null;
            now += 60000; CheckDelivery();
            check(!EqUiInputPause.Active && CanReconnect && sequence == 1 && !busy,
                "Releasing the load lease restores normal availability without restarting discarded actions.");
            surface.Taps[0] = [first];
            Click(); await UiPauseWait(() => QuietForUiLayout);
            check(sequence == 2 && Volatile.Read(ref accepted) == 2 && Volatile.Read(ref completed) == 2 && !Failed,
                "A fresh standalone click after loading completes exactly once through the real fake-controller protocol.");
            now += 60000; CheckDelivery();
            check(sequence == 2 && !busy && repeatingActionKey is null,
                "Time passing after the fresh click cannot replay the original repeat or queued key.");
        }
        finally { lease?.Dispose(); backend.Message -= Observe; }
    }
}
