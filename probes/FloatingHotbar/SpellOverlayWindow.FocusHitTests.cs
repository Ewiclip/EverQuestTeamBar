using W = System.Windows;
using D = System.Drawing;
using System.Windows.Interop;
namespace TeamBar;

internal sealed partial class SpellOverlayWindow
{
    internal static void TestCharacterFocusNativeHitTesting(Action<bool, string> check)
    {
        var area = System.Windows.Forms.Screen.PrimaryScreen!.WorkingArea;
        var originalForeground = Native.GetForegroundWindow();
        // Use an explicitly launched process, so same-thread HTTRANSPARENT
        // forwarding cannot accidentally make the passthrough test pass.
        using var underneath = new GameViewRuntimeTests.RendererProcess(new(area.Left + 20, area.Top + 20), showInactive: true);
        check(underneath.Pid != Environment.ProcessId && GameViewWindows.SameOwner(underneath.Window, underneath.Pid),
            "The focus hit-test underlay is an explicitly launched external process.");
        var underlay = new D.Rectangle(area.Left + 20, area.Top + 20, Math.Min(700, area.Width - 40), Math.Min(450, area.Height - 40));
        check(Native.SetWindowPos(underneath.Window, (nint)(-1), underlay.X, underlay.Y, underlay.Width, underlay.Height,
            0x0010 | 0x0200 | 0x0040), "The external fixture is positioned without another foreground activation.");
        var fixture = SpellOverlayTests.Fixture();
        var definition = fixture.Definition with { Character = "Alder", PersonaClass = null, Spells = [], DockGroups = [],
            Locked = true, Width = 320, Scale = .7, X = .05, Y = .1, FollowCharacterWindow = true };
        var now = DateTimeOffset.UtcNow;
        var capture = fixture.Capture with { ProcessId = underneath.Pid, ProcessStartedUtcTicks = 1001, CharacterName = "Alder",
            CharacterClass = "Berserker", Target = null, Buffs = null, ObservedAtUtc = now };
        var client = new DetectedClient(underneath.Pid, 1001, underneath.Window.ToInt64(), 0, new("Alder", 16, 130), BuildSha256: capture.BuildSha256);
        var display = new SpellOverlayWindow(FloatingThemes.Presets[1]);
        int focused = 0;
        display.CharacterFocusClock = () => now;
        display.FocusCharacter = (_, _) => { focused++; return Task.FromResult<string?>(null); };
        display.ReadDesktopAreas = () => [area];
        try
        {
            display.SetCharacterFocusClient(client, capture);
            display.Render(definition, SpellOverlayRules.Evaluate(definition, capture));
            display.Place(definition, new GameFrame("external-focus-fixture", "Fixture", underlay));
            void Settle()
            {
                display.UpdateLayout();
                display.RefreshCharacterFocusRegion();
                W.Threading.Dispatcher.CurrentDispatcher.Invoke(() => { }, W.Threading.DispatcherPriority.ContextIdle);
            }
            D.Point Center(W.Rect bounds) => new((int)(bounds.Left + bounds.Width / 2), (int)(bounds.Top + bounds.Height / 2));
            nint Hit(D.Point point) => Native.WindowFromPoint(new Native.Point { X = point.X, Y = point.Y });
            D.Point OutsideBadge()
            {
                var point = display.heading.PointToScreen(new(display.heading.ActualWidth / 2, display.heading.ActualHeight / 2));
                return new((int)point.X, (int)point.Y);
            }
            Settle();
            var parent = new WindowInteropHelper(display).Handle;
            var input = display.CharacterFocusInputWindow;
            check(input is { IsVisible: true } && display.CharacterFocusSurface && !display.ClickSurface,
                "A first-shown focus-only overlay creates its badge input surface without a sender or selected target.");
            nint inputHandle = new WindowInteropHelper(input!).Handle;
            var badge = Center(display.CharacterFocusBounds());
            var outside = OutsideBadge();
            check(underlay.Contains(badge) && underlay.Contains(outside) && !display.CharacterFocusBounds().Contains(new W.Point(outside.X, outside.Y)),
                "Both native hit-test points lie over the external fixture, and the outside point is outside the badge.");
            check((GetWindowLongPtrW(parent, -20).ToInt64() & 0x20) != 0 && Hit(outside) == underneath.Window,
                "The opaque nameplate passes native hit testing through its transparent parent to the other process.");
            check(Hit(badge) == inputHandle && inputHandle != parent,
                "Native hit testing reaches only the small auxiliary badge window at the badge position.");

            var mapped = definition with { Spells = [fixture.Definition.Spells[0] with { ClickKey = "Alt+1" }] };
            display.Render(mapped, SpellOverlayRules.Evaluate(mapped, capture));
            display.SetClickConnection(true, false, "Connected", _ => Task.FromResult<SpellClickReply?>(new(true, "Fixture", false)));
            Settle();
            check(display.ClickSurface && display.clickShield is not null && display.CharacterFocusInputWindow is { IsVisible: true }
                && Hit(Center(display.CharacterFocusBounds())) == inputHandle,
                "With connected spell mappings, the badge still receives native input in its own HWND while the spell shield remains on the parent.");
            display.SetClickConnection(false, true, "Disconnected", _ => Task.FromResult<SpellClickReply?>(null));
            display.Render(definition, SpellOverlayRules.Evaluate(definition, capture)); Settle();

            var oldBadge = badge;
            display.Left += 110; display.Top += 12; Settle();
            badge = Center(display.CharacterFocusBounds()); outside = OutsideBadge();
            check(Hit(oldBadge) == underneath.Window && Hit(badge) == inputHandle && Hit(outside) == underneath.Window,
                "Moving the overlay immediately moves the badge HWND while releasing its old position to the other process.");

            display.Hide(); Settle();
            check(Hit(badge) == underneath.Window && display.CharacterFocusInputWindow is not { IsVisible: true },
                "Hiding the overlay removes its badge from native hit testing.");
            display.Show(); Settle();
            check(Hit(Center(display.CharacterFocusBounds())) == new WindowInteropHelper(display.CharacterFocusInputWindow!).Handle,
                "Showing the same verified overlay restores the auxiliary badge hit surface.");
            badge = Center(display.CharacterFocusBounds());
            display.SetCharacterFocusClient(null, null); Settle();
            check(Hit(badge) == underneath.Window && display.CharacterFocusInputWindow is not { IsVisible: true },
                "Losing verified character data releases the badge position to the other process.");
            check(focused == 0 && Native.GetForegroundWindow() == originalForeground,
                "Native hit tests send no mouse or keyboard input and do not invoke focus or change foreground.");
        }
        finally { display.Close(); }
    }
}
