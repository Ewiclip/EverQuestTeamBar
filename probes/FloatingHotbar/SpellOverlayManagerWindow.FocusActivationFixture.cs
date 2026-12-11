using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Interop;
using W = System.Windows;
using T = System.Windows.Threading;

namespace TeamBar;

// An explicitly launched, interactive development fixture. It never discovers
// an EQ process and never synthesizes input. The operator supplies both clicks.
public partial class SpellOverlayManagerWindow
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool SetWindowTextW(nint window, string title);

    internal static void RunCharacterFocusActivationFixture(string output)
    {
        output = Path.GetFullPath(output);
        Directory.CreateDirectory(output);
        string events = Path.Combine(output, "events.jsonl"), statePath = Path.Combine(output, "state.json");
        if (File.Exists(events) || File.Exists(statePath)) throw new IOException("Choose a fresh activation-fixture directory.");
        object logLock = new();
        void Log(string kind, object? detail = null)
        {
            lock (logLock) File.AppendAllText(events, JsonSerializer.Serialize(new
            { time = DateTimeOffset.UtcNow, kind, foreground = Native.GetForegroundWindow().ToInt64(),
                thread = Environment.CurrentManagedThreadId, detail }) + Environment.NewLine);
        }
        using var permission = GameDataAccess.FixtureScope(true);
        var app = new W.Application { ShutdownMode = W.ShutdownMode.OnExplicitShutdown };
        var area = System.Windows.Forms.Screen.PrimaryScreen!.WorkingArea;
        var rectangle = new System.Drawing.Rectangle(area.Left + 80, area.Top + 80,
            Math.Min(760, area.Width - 160), Math.Min(500, area.Height - 160));
        using var target = new GameViewRuntimeTests.RendererProcess(rectangle.Location, showInactive: true, taskbarEntry: true);
        using var source = new GameViewRuntimeTests.RendererProcess(rectangle.Location, showInactive: true, taskbarEntry: true);
        SetWindowTextW(target.Window, "TARGET - class badge should activate this window");
        SetWindowTextW(source.Window, "SOURCE - click the blue area first, then the BER badge");
        foreach (var window in new[] { target.Window, source.Window })
            if (!Native.SetWindowPos(window, 0, rectangle.X, rectangle.Y, rectangle.Width, rectangle.Height, 0x0010 | 0x0040))
                throw new InvalidOperationException("Could not position the explicit fixture window.");
        var previousManager = current;
        var previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new T.DispatcherSynchronizationContext(T.Dispatcher.CurrentDispatcher));
        var manager = new SpellOverlayManagerWindow(Path.Combine(output, "overlays.json"), userSettings: new MemoryUserSettingsStore());
        manager.ReleaseLifetime();
        using var targetProcess = Process.GetProcessById(target.Pid);
        var fixture = SpellOverlayTests.Fixture();
        var definition = fixture.Definition with { Id = "activation-fixture", Name = "Activation fixture", Character = "FocusTarget",
            PersonaClass = null, Spells = [], DockGroups = [], Enabled = true, Locked = true, Width = 320, Scale = 1,
            FollowCharacterWindow = false, FreePosition = new(rectangle.X + 160, rectangle.Y + 120) };
        var capture = fixture.Capture with { ProcessId = target.Pid, ProcessStartedUtcTicks = targetProcess.StartTime.ToUniversalTime().Ticks,
            CharacterName = "FocusTarget", CharacterClass = "Berserker", Target = null, Buffs = null, ObservedAtUtc = DateTimeOffset.UtcNow };
        var client = new DetectedClient(target.Pid, capture.ProcessStartedUtcTicks, target.Window.ToInt64(), 0,
            new("FocusTarget", 16, 130), BuildSha256: capture.BuildSha256);
        manager.applied = [definition]; manager.detected = [client]; manager.closed = manager.exiting = false;
        manager.VerifyCharacterFocusClient = expected => { Log("identity-fixture", new { expected.ProcessId }); return expected; };
        manager.ActivateCharacterFocusWindow = (window, pid) =>
        {
            Log("native-activation-start", new { window = window.ToInt64(), pid });
            bool result = GameViewWindows.FocusForPreviewClick(window, pid);
            Log("native-activation-result", new { success = result, targetForeground = Native.GetForegroundWindow() == window });
            return result;
        };
        var display = new SpellOverlayWindow(FloatingThemes.Presets[1]) { Title = "Team Bar - activation fixture badge" };
        display.ReadDesktopAreas = () => [area];
        DateTimeOffset started = DateTimeOffset.UtcNow;
        DateTimeOffset? completed = null;
        nint downForeground = 0;
        int downCount = 0, attempts = 0;
        string? error = null;
        bool? success = null;
        long lastForeground = Native.GetForegroundWindow().ToInt64();
        W.Rect lastBadgeBounds = new(0, 0, 0, 0);
        var timer = new T.DispatcherTimer(T.DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(250) };
        void WriteState(string phase)
        {
            var bounds = display.ActivationFixtureBadgeBounds;
            if (bounds.IsEmpty) bounds = lastBadgeBounds; else lastBadgeBounds = bounds;
            var parentHandle = new WindowInteropHelper(display).Handle;
            var auxiliary = display.CharacterFocusInputWindow;
            var auxiliaryHandle = auxiliary is null ? 0 : new WindowInteropHelper(auxiliary).Handle.ToInt64();
            var value = new { phase, started, completed, timeoutSeconds = 300, fixturePid = Environment.ProcessId,
                source = new { pid = source.Pid, window = source.Window.ToInt64() },
                target = new { pid = target.Pid, window = target.Window.ToInt64() },
                overlay = new { window = parentHandle.ToInt64(), badgeWindow = auxiliaryHandle },
                rectangle = new { x = rectangle.X, y = rectangle.Y, width = rectangle.Width, height = rectangle.Height },
                badge = new { x = bounds.X, y = bounds.Y, width = bounds.Width, height = bounds.Height,
                    clickX = bounds.Left + bounds.Width / 2, clickY = bounds.Top + bounds.Height / 2 },
                sourceClick = new { x = rectangle.Left + 60, y = rectangle.Top + rectangle.Height - 80 },
                foreground = Native.GetForegroundWindow().ToInt64(), downCount, attempts, success, error,
                sourceForegroundAtBadgeDown = downCount > 0 && downForeground == source.Window,
                validPhysicalActivation = success == true && downCount > 0 && downForeground == source.Window,
                gameInputSent = false, processMemoryRead = false, processMemoryWritten = false };
            string temporary = statePath + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(value, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temporary, statePath, true);
        }
        display.FocusCharacter = async (selected, expected) =>
        {
            attempts++;
            Log("focus-request", new { attempts, sourceForegroundAtBadgeDown = downCount > 0 && downForeground == source.Window });
            error = await manager.FocusCharacterWindow(selected, expected);
            success = error is null && Native.GetForegroundWindow() == target.Window;
            completed = DateTimeOffset.UtcNow;
            Log("focus-completed", new { success, error });
            WriteState("completed");
            return error;
        };
        void ObserveMessage(ref MSG message, ref bool handled)
        {
            var parentHandle = new WindowInteropHelper(display).Handle;
            var auxiliary = display.CharacterFocusInputWindow;
            var auxiliaryHandle = auxiliary is null ? 0 : new WindowInteropHelper(auxiliary).Handle;
            if (message.hwnd != parentHandle && message.hwnd != auxiliaryHandle) return;
            int code = message.message == 0x8000 + 77 ? (int)message.wParam : message.message;
            if (code is not (0x0201 or 0x0202)) return;
            if (code == 0x0201) { downForeground = Native.GetForegroundWindow(); downCount++; }
            Log(code == 0x0201 ? "badge-down" : "badge-up", new { message = message.message,
                window = message.hwnd.ToInt64(), sourceForeground = Native.GetForegroundWindow() == source.Window });
        }
        ComponentDispatcher.ThreadFilterMessage += ObserveMessage;
        try
        {
            display.SetCharacterFocusClient(client, capture);
            display.Render(definition, SpellOverlayRules.Evaluate(definition, capture));
            display.Place(definition, new GameFrame("activation-fixture", "Fixture", rectangle));
            display.UpdateLayout();
            Log("ready", new { sourcePid = source.Pid, targetPid = target.Pid });
            WriteState("ready");
            timer.Tick += (_, _) =>
            {
                long foreground = Native.GetForegroundWindow().ToInt64();
                if (foreground != lastForeground) { Log("foreground-changed", new { previous = lastForeground }); lastForeground = foreground; }
                capture = capture with { ObservedAtUtc = DateTimeOffset.UtcNow };
                display.SetCharacterFocusClient(client, capture);
                WriteState(completed is null ? "ready" : "completed");
                if (DateTimeOffset.UtcNow - started > TimeSpan.FromMinutes(5)
                    || completed is { } end && DateTimeOffset.UtcNow - end > TimeSpan.FromSeconds(20)) app.Shutdown();
            };
            timer.Start();
            app.Run();
        }
        finally
        {
            timer.Stop();
            ComponentDispatcher.ThreadFilterMessage -= ObserveMessage;
            Log("closed");
            WriteState("closed");
            display.Close(); manager.Close(); current = previousManager;
            SynchronizationContext.SetSynchronizationContext(previousContext);
        }
    }
}

internal sealed partial class SpellOverlayWindow
{
    internal W.Rect ActivationFixtureBadgeBounds => CharacterFocusBounds();
}
