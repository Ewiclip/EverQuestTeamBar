using W = System.Windows;
using C = System.Windows.Controls;
using I = System.Windows.Input;
using M = System.Windows.Media;
using Interop = System.Windows.Interop;

namespace TeamBar;

internal static class OverlayButtonEditorTests
{
    internal static void Run(Action<bool, string> check, string output) => OverlayButtonEditor.TestOverlayEditor(check, output);

    internal static bool ShowsFavoriteGold(C.Border? border) =>
        border is { Visibility: W.Visibility.Visible, BorderBrush: M.SolidColorBrush rim,
            Effect: M.Effects.DropShadowEffect { BlurRadius: > 0, Opacity: > 0 } glow }
        && border.BorderThickness.Left > 0 && rim.Color == M.Color.FromRgb(0xFF, 0xE5, 0x8F)
        && glow.Color == M.Color.FromRgb(0xDA, 0xA4, 0x1B);
}

internal partial class OverlayButtonEditor
{
    internal void MoveHeaderFixture(Action moveWindow) => DragShortcutEditor(moveWindow);

    internal static void TestOverlayEditor(Action<bool, string> check, string output)
    {
        var theme = FloatingThemes.Presets.Single(p => p.Id == "dark");
        CharacterProfile[] characters = [new("oak", "Oak"), new("birch", "Birch")];
        PersonaProfile[] personas = [new("oak-shaman", "oak", "Shaman")];
        var value = new StandaloneButton(1, "assist", "Assist & Attack", characters, personas,
            [new(new(CharacterId: "birch"), "Ctrl+Shift+Y"), new(new(PersonaId: "oak-shaman"), "Alt+3")],
            [new(Class: "Shaman")], FollowCharacterId: "oak", Floating: false) { Icon = "swords" };
        SavedButton[] saved = [new("fixture", value, []), new("fixture2", value with { Id = "follow", Label = "Follow Oak", Icon = "follow" }, [])];
        List<W.DependencyObject> Descendants(W.DependencyObject root)
        {
            var result = new List<W.DependencyObject> { root };
            for (int i = 0; i < M.VisualTreeHelper.GetChildrenCount(root); i++)
                result.AddRange(Descendants(M.VisualTreeHelper.GetChild(root, i)));
            return result;
        }
        void Layout(OverlayButtonEditor panel)
        {
            var root = (W.FrameworkElement)panel.Content;
            root.Measure(new W.Size(panel.Width, double.PositiveInfinity));
            root.Arrange(new W.Rect(0, 0, panel.Width, root.DesiredSize.Height));
            root.UpdateLayout();
        }
        T Find<T>(OverlayButtonEditor panel, string name) where T : W.UIElement
        {
            Layout(panel);
            return Descendants(panel.PanelRoot).OfType<T>().Single(c => W.Automation.AutomationProperties.GetName(c) == name);
        }
        void Click(OverlayButtonEditor panel, string name) =>
            Find<C.Button>(panel, name).RaiseEvent(new W.RoutedEventArgs(C.Primitives.ButtonBase.ClickEvent));

        SavedButton? picked = null;
        var picker = (OverlayButtonEditor)CreatePicker(theme, saved, ["assist"], b => picked = b, () => { });
        try
        {
            check(!picker.IsShortcutEditor && picker.HeaderGrip.Visibility == W.Visibility.Collapsed
                && picker.EditorOutline.Visibility == W.Visibility.Collapsed,
                "The saved-button picker keeps its anchored header and ordinary border.");
            check(!Find<C.Button>(picker, "Assist & Attack").IsEnabled
                && !Descendants(picker.PanelRoot).OfType<C.Button>().Any(b => W.Automation.AutomationProperties.GetName(b) is "Keep synced" or "Independent copy"),
                "The picker offers saved buttons directly and disables a button already in this group.");
            GroupEditorTests.Screenshot(picker.PanelRoot, output + ".button-picker.png");
            Find<C.TextBox>(picker, "Search saved buttons").Text = "follow";
            check(Find<C.Button>(picker, "Follow Oak").IsEnabled
                && !Descendants(picker.PanelRoot).OfType<C.Button>().Any(b => W.Automation.AutomationProperties.GetName(b) == "Assist & Attack"),
                "Typing in the overlay picker filters saved buttons.");
            Click(picker, "Follow Oak");
            check(picked == saved[1], "Selecting a saved button passes its original definition directly to placement storage.");
        }
        finally { picker.Close(); }

        StandaloneButton? result = null;
        var editor = (OverlayButtonEditor)CreateEditor(theme, value, false, 2, b => result = b);
        editor.currentArtwork = () => new EqIconArtwork(Path.GetFullPath(output) + ".no-eq-install");
        editor.readIconCatalog = _ => EqIconCatalog.FromNames([], []);
        try
        {
            Layout(editor);
            check(editor.IsShortcutEditor && editor.HeaderGrip.Visibility == W.Visibility.Visible
                && OverlayButtonEditorTests.ShowsFavoriteGold(editor.EditorOutline),
                "Editing an existing button exposes its movable header and steady DKP favorite gold rim and glow.");
            check(Descendants(editor.PanelRoot).OfType<C.TextBlock>().Any(t => t.Text == "Shared across 2 placements")
                && !Descendants(editor.PanelRoot).OfType<C.Button>().Any(b => W.Automation.AutomationProperties.GetName(b) is "Make independent" or "Keep synced"),
                "The editor shows how many placements share a button without a switch to detach it.");
            Click(editor, "Record shortcut · Alt+3");
            var modifiers = I.ModifierKeys.Control | I.ModifierKeys.Shift | I.ModifierKeys.Alt;
            long scanY = InputKeys.Scan("Y") << 16;
            check(editor.ConsumeKey(0x104, 0x12, 0x38 << 16, modifiers) && editor.Recording,
                "Holding a modifier leaves the selected recipient listening for its main key.");
            check(editor.ConsumeKey(0x104, 0x59, scanY, modifiers) && !editor.Recording
                && editor.ConsumeKey(0x104, 0x59, scanY | (1L << 30), modifiers)
                && editor.ConsumeKey(0x105, 0x59, scanY, modifiers),
                "Recording a three-modifier shortcut consumes the chord, repeat and release without creating a second action.");
            check(!editor.ConsumeKey(0x100, 0x59, scanY, I.ModifierKeys.None), "Ordinary typing remains available outside shortcut recording.");
            Click(editor, "Choose button icon"); Click(editor, "Symbols"); Click(editor, "Melody");
            Find<C.TextBox>(editor, "Button name").Text = " ";
            Click(editor, "Done");
            check(result?.Rules[1].Key == "Ctrl+Shift+Alt+Y" && result.Id == value.Id && result.Rules[0] == value.Rules[0]
                && result.Rules[1].Target == value.Rules[1].Target && result.Icon == "melody" && result.Label == "" && result.ShowFor == value.ShowFor
                && result.FollowCharacterId == value.FollowCharacterId && !result.Floating && value.Rules[1].Key == "Alt+3",
                "An icon-only edit keeps the saved button ID, other recipients, visibility and anchor.");
            foreach (string key in InputKeys.Names)
            {
                var row = new EditRow(new(new(Class: "Shaman"), "")) { Record = new() };
                editor.BeginRecording(row);
                int scan = InputKeys.Scan(key);
                long detail = ((long)(scan & 0x7f) << 16) | ((scan & 0x80) != 0 ? 1L << 24 : 0);
                // All physical inputs are synthetic and addressed only to the recorder.
                editor.ConsumeKey(0x100, 0, detail, I.ModifierKeys.None);
                editor.ConsumeKey(0x101, 0, detail, I.ModifierKeys.None);
                if (row.Chord != key || editor.Recording) throw new InvalidDataException("Recorder lost key " + key);
            }
            check(true, "All supported physical keys round-trip through the overlay recorder, including keypad Enter, Escape, Tab and extended navigation.");
        }
        finally { editor.Close(); }
        int saves = 0;
        var creating = (OverlayButtonEditor)CreateEditor(theme, value with { Label = "", Rules = [new(new(CharacterId: "oak"), "")] },
            true, 0, _ => saves++);
        try
        {
            check(!creating.IsShortcutEditor && creating.HeaderGrip.Visibility == W.Visibility.Collapsed
                && creating.EditorOutline.Visibility == W.Visibility.Collapsed,
                "The new-button editor stays anchored with its ordinary border.");
            Click(creating, "Add to bar"); Find<C.TextBox>(creating, "Button name").Text = "Test";
            Click(creating, "Add to bar");
            check(saves == 0 && creating.ErrorMessage.Text.Contains("shortcut"), "Incomplete in-overlay drafts stay open and never reach persistence.");
        }
        finally { creating.Close(); }

        // Exercise the real HWND-scoped WPF filter with messages raised only in
        // this fixture dispatcher. These messages never enter the OS input queue.
        StandaloneButton? recorded = null;
        var shown = (OverlayButtonEditor)CreateEditor(theme, value, false, 1, b => recorded = b);
        var other = new W.Window { ShowInTaskbar = false };
        try
        {
            nint otherHandle = new Interop.WindowInteropHelper(other).EnsureHandle();
            shown.Left = -10000; shown.Top = -10000; shown.Show(); shown.Activate();
            shown.Dispatcher.Invoke(() => { }, W.Threading.DispatcherPriority.ApplicationIdle);
            check(shown.IsActive, "Shown fixture editor can activate and take keyboard focus for shortcut recording.");
            var image = new M.Imaging.RenderTargetBitmap((int)Math.Ceiling(shown.ActualWidth), (int)Math.Ceiling(shown.ActualHeight),
                96, 96, M.PixelFormats.Pbgra32);
            image.Render(shown);
            var encoder = new M.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(M.Imaging.BitmapFrame.Create(image));
            using (var file = File.Create(output + ".button-shortcuts.png")) encoder.Save(file);
            var strip = new byte[24 * 4];
            image.CopyPixels(new W.Int32Rect(image.PixelWidth / 2, 0, 1, strip.Length / 4), strip, 4, 0);
            bool halo = false, rimAfterHalo = false;
            for (int i = 0; i < strip.Length; i += 4)
            {
                int b = strip[i], g = strip[i + 1], r = strip[i + 2], a = strip[i + 3];
                if (a is > 8 and < 235 && r > g && g > b) halo = true;
                else if (halo && a >= 245 && r > 230 && g > 195 && b is > 80 and < 180) rimAfterHalo = true;
            }
            check(rimAfterHalo, "The rendered editor has visible amber pixels outside its solid gold rim.");
            Click(shown, "Record shortcut · Alt+3");
            bool Raise(nint hwnd, int message, int key, int scan)
            {
                var msg = new Interop.MSG { hwnd = hwnd, message = message, wParam = key, lParam = scan << 16 };
                return Interop.ComponentDispatcher.RaiseThreadMessage(ref msg);
            }
            Raise(otherHandle, 0x0100, 'X', InputKeys.Scan("X"));
            check(shown.Recording && shown.recording!.Chord == "Alt+3", "An unrelated window's message cannot update the selected overlay recipient.");
            nint editorHwnd = new Interop.WindowInteropHelper(shown).Handle;
            bool down = Raise(editorHwnd, 0x0100, 'Y', InputKeys.Scan("Y"));
            bool up = Raise(editorHwnd, 0x0101, 'Y', InputKeys.Scan("Y"));
            Click(shown, "Done");
            check(down && up && recorded?.Rules[1].Key == "Y" && recorded.Rules[1].Target == value.Rules[1].Target
                && recorded.Rules[0] == value.Rules[0] && !shown.IsVisible,
                "A focused editor consumes its own key messages and saves the recorded shortcut only on the selected recipient.");
        }
        finally { if (shown.IsVisible) shown.Close(); other.Close(); }
        TestIconGallery(theme, value, check, output);
    }
}
