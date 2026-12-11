using W = System.Windows;
using D = System.Drawing;
namespace TeamBar;

internal sealed partial class SpellOverlayWindow
{
    internal static void TestCharacterFocusBadge(Action<bool, string> check)
    {
        var fixture = SpellOverlayTests.Fixture();
        var definition = fixture.Definition with { Character = "Alder", PersonaClass = null, Spells = [], DockGroups = [],
            Locked = true, Width = 320, Scale = .7, X = 0, Y = 0 };
        var now = DateTimeOffset.UtcNow;
        var capture = fixture.Capture with { ProcessId = 101, ProcessStartedUtcTicks = 1001, CharacterName = "Alder",
            CharacterClass = "Berserker", Target = null, Buffs = null, ObservedAtUtc = now };
        var client = new DetectedClient(101, 1001, 11, 0, new("Alder", 16, 130), BuildSha256: capture.BuildSha256);
        var focused = new List<DetectedClient>(); int sent = 0;
        nint foreground = 123;
        var display = new SpellOverlayWindow(FloatingThemes.Presets[1]);
        display.CharacterFocusClock = () => now;
        display.CharacterFocusForeground = () => foreground;
        display.FocusCharacter = (_, destination) => { focused.Add(destination); return Task.FromResult<string?>(null); };
        try
        {
            var area = System.Windows.Forms.Screen.PrimaryScreen!.WorkingArea;
            display.ReadDesktopAreas = () => [area];
            display.Render(definition, SpellOverlayRules.Evaluate(definition, capture));
            display.Place(definition, new GameFrame("focus-fixture", "Fixture", new(area.Left + 5, area.Top + 5, 700, 500)));
            display.UpdateLayout();
            Task<SpellClickReply?> Send(SpellClickRequest _) { sent++; return Task.FromResult<SpellClickReply?>(new(true, "Fixture", false)); }
            display.SetClickConnection(false, true, "Sender disconnected", Send);
            void Refresh() => display.SetCharacterFocusClient(client, capture with { ObservedAtUtc = now });
            D.Point Center()
            {
                var bounds = display.CharacterFocusBounds();
                return new((int)(bounds.Left + bounds.Width / 2), (int)(bounds.Top + bounds.Height / 2));
            }
            void Edge(int message, D.Point? point = null) => display.characterFocusWindow?.TestNativePointer(message, point ?? Center());
            void Click() { Edge(0x201); Edge(0x202); }
            Refresh();
            var center = Center();
            var outside = display.PointToScreen(new(8, display.ActualHeight - 8));
            var outsidePoint = new D.Point((int)outside.X, (int)outside.Y);
            check(display.CharacterFocusSurface && !display.ClickSurface && display.characterFocusWindow is { IsVisible: true, InputHealthy: true },
                "A locked badge is interactive with no target, no key mappings, and a disconnected sender.");
            var displayHandle = new System.Windows.Interop.WindowInteropHelper(display).Handle;
            check(display.clickShield is null && !display.IsHitTestVisible && (GetWindowLongPtrW(displayHandle, -20).ToInt64() & 0x20) != 0
                && display.characterFocusWindow!.ScreenBounds.Contains(center) && !display.characterFocusWindow.ScreenBounds.Contains(outsidePoint),
                "Focus-only input occupies a separate badge HWND while the entire display keeps native cross-process transparency.");
            nint Hit(W.Window window, D.Point point) => CharacterFocusTestMessage(new System.Windows.Interop.WindowInteropHelper(window).Handle, 0x84, 0,
                (nint)((uint)(ushort)point.X | ((uint)(ushort)point.Y << 16)));
            check(Hit(display.characterFocusWindow!, center) == 1 && Hit(display, outsidePoint) == -1,
                "The auxiliary badge accepts native hit tests while the display remains transparent.");
            var originalForeground = Native.GetForegroundWindow();
            display.RoutedSpellMouse(0x201, center); display.RoutedSpellMouse(0x202, center);
            check(focused.Count == 0 && sent == 0 && display.characterFocusPress is null,
                "Intercepted spell-hook messages at the badge cannot attempt foreground activation.");
            Edge(0x201);
            check(focused.Count == 0 && sent == 0 && display.classBadge.Opacity == .7,
                "Badge mouse-down gives pressed feedback without focusing or sending a key.");
            Edge(0x202);
            check(focused.Count == 1 && focused[0] == client && sent == 0 && display.classBadge.Opacity == 1
                && !display.clickConnected && display.classBadge.ToolTip!.ToString()!.Contains("Bring Alder to front"),
                "The native badge receiver routes release to only its verified client independently of the sender.");
            Edge(0x202); check(focused.Count == 1, "A release without a new badge press does not focus again.");

            Edge(0x201); Edge(0x202, outsidePoint);
            check(focused.Count == 1, "Releasing outside the badge cancels focus.");
            Edge(0x201); Edge(0x200, outsidePoint); Edge(0x202);
            check(focused.Count == 1, "Leaving the badge during a press cancels focus even if release returns inside.");
            Edge(0x201); display.Left += 10; Edge(0x202);
            check(focused.Count == 1, "Moving the overlay during a press cancels focus.");
            center = Center();
            check(display.characterFocusWindow!.ScreenBounds.Contains(center) && !display.characterFocusWindow.ScreenBounds.Contains(center.X - 1000, center.Y),
                "The auxiliary badge HWND follows window movement immediately.");
            Edge(0x201); foreground++; Edge(0x202);
            check(focused.Count == 1, "An unrelated foreground change during a press cancels focus.");
            Edge(0x201); now += TimeSpan.FromSeconds(2); Edge(0x202);
            check(focused.Count == 1, "A reading that becomes two seconds old during the press cannot focus a stale client.");
            Refresh(); Edge(0x201); display.SetCharacterFocusClient(null, null);
            check(display.characterFocusWindow is { IsVisible: false },
                "Without native mouse capture, invalidating character data hides the badge immediately rather than waiting for a possibly lost mouse-up.");
            Edge(0x202);
            check(focused.Count == 1 && !display.CharacterFocusSurface && display.characterFocusWindow is { IsVisible: false, InputHealthy: true },
                "Losing the verified client cancels focus and leaves no stale badge input surface.");
            foreach (var invalid in new[] { capture with { ProcessId = 202 }, capture with { ProcessStartedUtcTicks = 2002 },
                capture with { CharacterName = "Runa" }, capture with { CharacterClass = "Unknown" },
                capture with { ClientChannel = "Beta" }, capture with { BuildSha256 = "different-build" } })
            {
                display.SetCharacterFocusClient(client, invalid with { ObservedAtUtc = now });
                check(!display.CharacterFocusSurface, "A mismatched process, session, name, class, channel or build cannot enable character focus.");
            }
            display.SetCharacterFocusClient(client with { UserAssigned = true }, capture with { ObservedAtUtc = now });
            check(!display.CharacterFocusSurface, "A manually assigned identity cannot bypass verified focus context.");
            Refresh(); Edge(0x201);
            display.SetCharacterFocusClient(client with { ProcessId = 202, StartedUtcTicks = 2002, Window = 22 },
                capture with { ProcessId = 202, ProcessStartedUtcTicks = 2002, ObservedAtUtc = now });
            Edge(0x202);
            check(focused.Count == 1, "Relogging during a held badge gesture cannot redirect its release to the new process.");

            Refresh(); Edge(0x201); Refresh(); Edge(0x202);
            check(focused.Count == 2, "Refreshing the same verified character during a press preserves a valid gesture.");
            display.SetCharacterFocusClient(client, capture with { CharacterClass = "Bard", ObservedAtUtc = now });
            Click();
            check(focused.Count == 3 && focused[^1].Character.Class == "Bard",
                "A current persona reading supplies the class even before the discovery roster refreshes.");
            display.Render(definition with { PersonaClass = "Berserker" }, SpellOverlayRules.Evaluate(definition, capture));
            Click();
            check(focused.Count == 3 && !display.CharacterFocusSurface, "A configured persona mismatch disables badge focus.");
            display.Render(definition, SpellOverlayRules.Evaluate(definition, capture)); Refresh();
            Edge(0x201);
            display.Render(definition with { Id = definition.Id + "-changed" }, SpellOverlayRules.Evaluate(definition, capture));
            Edge(0x202);
            check(focused.Count == 3, "Changing the assigned bar during a held gesture cancels focus.");
            display.Render(definition, SpellOverlayRules.Evaluate(definition, capture)); Refresh();
            display.editingButtons = true; display.UpdateInputMode(); Click();
            check(focused.Count == 3 && !display.CharacterFocusSurface, "Pencil mode cannot focus a character through the badge.");
            display.editingButtons = false;
            display.Render(definition with { Locked = false }, SpellOverlayRules.Evaluate(definition, capture)); Click();
            check(focused.Count == 3 && !display.CharacterFocusSurface, "An unlocked layout cannot focus a character through the badge.");
            display.Render(definition, SpellOverlayRules.Evaluate(definition, capture)); Refresh();

            display.SetClickConnection(true, false, "Connected", Send, "fixture-repeat");
            display.FocusCharacter = (_, _) => Task.FromResult<string?>("Fixture could not focus this window");
            Click();
            check(display.clickConnected && display.repeatingActionKey == "fixture-repeat" && sent == 0
                && display.classBadge.ToolTip!.ToString()!.Contains("Fixture could not focus"),
                "Focus errors stay on the badge and do not disconnect the sender, cancel repeat, or send game input.");
            display.FocusCharacter = (_, _) => throw new IOException("Fixture focus failure");
            Click();
            check(display.clickConnected && display.repeatingActionKey == "fixture-repeat" && sent == 0
                && display.classBadge.ToolTip!.ToString()!.Contains("Fixture focus failure"),
                "Unexpected focus exceptions remain isolated from existing input and repeat state.");
            check(Native.GetForegroundWindow() == originalForeground,
                "Focus gesture tests use an injected callback and leave the real foreground unchanged.");
        }
        finally { display.Close(); }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint CharacterFocusTestMessage(nint window, uint message, nint w, nint l);
}

internal sealed partial class CharacterFocusBadgeWindow
{
    // Exercise the receiver-to-gesture path without taking the user's real mouse
    // capture. Actual foreground eligibility is checked in the interactive fixture.
    internal void TestNativePointer(int message, D.Point screen) => ReceivePointer(message, screen, captureMouse: false);
}
