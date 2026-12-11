using W = System.Windows;
using C = System.Windows.Controls;
using D = System.Windows.Threading;

namespace TeamBar;

public partial class SetupWindow
{
    private void TestSettingsButtonIcons(string directory, Action<bool, string> check)
    {
        var original = selected!;
        var other = standaloneDrafts.Single(d => d.Id == "alternate");
        var originalBytes = File.ReadAllBytes(StandaloneButtons.PathFor(profilePath, original.Id));
        string alternatePath = StandaloneButtons.PathFor(profilePath, other.Id);
        string art = Path.Combine(directory, "spell-artwork");
        string ui = Directory.CreateDirectory(Path.Combine(art, "uifiles", "default")).FullName;
        File.WriteAllText(Path.Combine(ui, "EQUI_SpellIcons.xml"), """
            <XML><Ui2DAnimation item="A_SpellIcons"><Grid>true</Grid><Vertical>false</Vertical>
            <CellWidth>40</CellWidth><CellHeight>40</CellHeight><Frames><Texture>Spells01.tga</Texture>
            <Location><X>0</X><Y>0</Y></Location><Size><CX>256</CX><CY>256</CY></Size></Frames></Ui2DAnimation></XML>
            """);
        var pixels = new byte[18 + 256 * 256 * 4];
        pixels[2] = 2; pixels[13] = 1; pixels[15] = 1; pixels[16] = 32; pixels[17] = 0x28;
        Array.Fill(pixels, (byte)255, 18, pixels.Length - 18);
        File.WriteAllBytes(Path.Combine(ui, "Spells01.tga"), pixels);

        T RowPart<T>(string name) where T : W.FrameworkElement
        {
            var row = (C.ListBoxItem)ButtonList.ItemContainerGenerator.ContainerFromItem(other);
            return SettingsDescendants(row).OfType<T>().Single(c => c.Name == name);
        }
        C.ContentControl LibraryIcon() => RowPart<C.ContentControl>("LibraryButtonIcon");
        C.TextBlock LibraryCaption() => RowPart<C.TextBlock>("LibraryButtonName");
        StandaloneButton Saved() => StandaloneButtons.Load(profilePath).Single(b => b.Value.Id == other.Id).Value;
        static void Click(OverlayButtonEditor picker, string name, bool allowIconName = false)
        {
            picker.UpdateLayout();
            var button = SettingsDescendants(picker).OfType<C.Button>()
                .Single(b => b.IsVisible && (W.Automation.AutomationProperties.GetName(b) == name
                    || allowIconName && W.Automation.AutomationProperties.GetName(b).StartsWith(name + " · ", StringComparison.Ordinal)));
            if (!button.IsEnabled) throw new InvalidOperationException($"The {name} button is disabled.");
            button.RaiseEvent(new W.RoutedEventArgs(C.Button.ClickEvent));
        }
        void Browse(Action<OverlayButtonEditor> interact)
        {
            Exception? failure = null;
            var invoke = Dispatcher.BeginInvoke(D.DispatcherPriority.ApplicationIdle, (Action)(() =>
            {
                var picker = OwnedWindows.OfType<OverlayButtonEditor>().Single();
                try { interact(picker); }
                catch (Exception ex) { failure = ex; }
                finally { if (picker.IsVisible) picker.Close(); }
            }));
            ChooseButtonIcon.RaiseEvent(new W.RoutedEventArgs(C.Button.ClickEvent));
            if (invoke.Status != D.DispatcherOperationStatus.Completed)
            {
                invoke.Abort();
                throw new InvalidOperationException("The Buttons editor did not open its icon picker.");
            }
            if (failure is not null) throw new InvalidOperationException("The Settings icon picker did not complete.", failure);
            Settle();
        }

        string previousArtwork = EqIconArtwork.Shared.GameDirectory;
        try
        {
            BarLibraryMode.IsChecked = true;
            EqIconArtwork.UseDirectory(art);
            StandaloneLibraryMode.IsChecked = true;
            ButtonList.SelectedItem = other;
            Settle();
            var expected = EqIconArtwork.Shared.Get("eq:spell:18");
            check(expected is not null && ChooseButtonIcon.Content is C.Image editorImage && editorImage.Source == expected
                && LibraryIcon().Content is C.Image listImage && listImage.Source == expected && NameField.Text == "",
                "A saved, untitled spell-icon button shows the actual tile in the Buttons editor and its library row.");
            var caption = LibraryCaption();
            check(!caption.IsVisible || string.IsNullOrWhiteSpace(caption.Text), "An untitled spell-icon row shows no caption beside the artwork.");
            NameField.Text = "Healing spell"; Settle();
            check(LibraryCaption() is { IsVisible: true, Text: "Healing spell" } && LibraryIcon().Content is C.Image,
                "A named spell-icon row shows its configured name alongside the artwork.");
            NameField.Text = ""; Settle();

            Browse(picker => { Click(picker, "Symbols"); Click(picker, "Melody"); });
            check(FlushAutoSave() && Saved() is { Icon: "melody", Label: "" } && Saved().Rules.Single().Key == "Alt+E"
                && ChooseButtonIcon.Content is C.TextBlock symbol && symbol.Text == OverlayButtonIcons.Glyph("melody")
                && LibraryIcon().Content is C.TextBlock rowGlyph && rowGlyph.Text == symbol.Text,
                "Choosing a symbol from Settings updates both previews and saves the original empty name and key mapping.");
            var beforeCancel = File.ReadAllBytes(alternatePath);
            Browse(picker => picker.Close());
            check(FlushAutoSave() && File.ReadAllBytes(alternatePath).SequenceEqual(beforeCancel), "Dismissing the picker preserves the saved icon.");
            Browse(picker => Click(picker, "No icon"));
            check(FlushAutoSave() && Saved().Icon is null, "No icon clears the saved selection.");
            check(LibraryCaption() is { IsVisible: true, Text: "Alt+E" },
                "Clearing the icon from an untitled button restores its shortcut as the visible library caption.");
            Browse(picker =>
            {
                EqIconArtwork.UseDirectory(art);
                Click(picker, "Spells");
                picker.IconSearch.Text = "18";
                long deadline = Environment.TickCount64 + 10000;
                while (!picker.IconTiles.IsEnabled && Environment.TickCount64 < deadline)
                {
                    Dispatcher.Invoke(() => { }, D.DispatcherPriority.ApplicationIdle);
                    Thread.Sleep(5);
                }
                if (!picker.IconTiles.IsEnabled)
                    throw new TimeoutException("Settings icon search did not finish: " + picker.IconStatus.Text);
                // Bundled or installed spell names extend the numeric ID label.
                // Include the separator so Spell #180 cannot match Spell #18.
                Click(picker, "Spell #18", allowIconName: true);
            });
            check(FlushAutoSave() && Saved().Icon == "eq:spell:18" && ChooseButtonIcon.Content is C.Image && LibraryIcon().Content is C.Image,
                "Selecting EQ artwork by ID from Settings restores both image previews and persists the shared icon key.");
            check(File.ReadAllBytes(StandaloneButtons.PathFor(profilePath, original.Id)).SequenceEqual(originalBytes),
                "Editing the icon of one button preserves the other saved button.");
        }
        finally
        {
            ButtonList.SelectedItem = original;
            EqIconArtwork.UseDirectory(previousArtwork);
        }
    }
}
