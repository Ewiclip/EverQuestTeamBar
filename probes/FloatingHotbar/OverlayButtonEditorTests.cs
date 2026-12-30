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
        var catalog = new AbilitySnapshot([
            new(76, "Fixture spell", 1, null, "", 0), new(76, "Fixture AA", 0, null, "", 9),
            new(76, "Fixture item", -1, null, "", 30), new(76, "Fixture item", -1, null, "", 30)]);
        check(ButtonCooldownFields.Matches("Oak", catalog, "fiXT", null).Length == 3 &&
            ButtonCooldownFields.Matches("Oak", catalog, "fixture", SpellTargetKind.Item)
                is [{ Character: "Oak", Target: SpellTargetKind.Item, Name: "Fixture item", Id: 76 }] &&
            ButtonCooldownFields.Matches("Oak", catalog, "AA", SpellTargetKind.Cooldown).Length == 0,
            "Timer search keeps spell, item and AA IDs distinct, filters by source and lists duplicate items once.");
        CharacterProfile[] characters = [new("oak", "Oak"), new("birch", "Birch")];
        PersonaProfile[] personas = [new("oak-shaman", "oak", "Shaman")];
        var value = new StandaloneButton(1, "assist", "Assist & Attack", characters, personas,
            [new(new(CharacterId: "birch"), "Ctrl+Shift+Y") { PauseAfterMilliseconds = 5000 }, new(new(PersonaId: "oak-shaman"), "Alt+3")],
            [new(Class: "Shaman")], FollowCharacterId: "oak", Floating: false)
        { View = OverlayButtonView.SpellList, Icon = "swords", TargetRequirement = TargetRequirement.Beneficial, StopOnTargetChange = true, RepeatInterval = new(1500, 2500) };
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

        InlineSequenceRow Persona(OverlayButtonEditor panel)
        {
            Layout(panel);
            var editor = Descendants(panel.PanelRoot).OfType<ButtonSequenceEditor>().Single();
            editor.SelectPage(editor.RecipientRows.Single(v => v.Recipient.Target.PersonaId == "oak-shaman"));
            Layout(panel);
            return Descendants(panel.PanelRoot).OfType<InlineSequenceRow>().Single(v => v.Recipient.Target.PersonaId == "oak-shaman");
        }
        InlineSequenceRow EditPersona(OverlayButtonEditor panel)
        {
            var view = Persona(panel);
            view.Edit(view.Actions.Single());
            Layout(panel);
            return view;
        }
        void Press(C.Button button) => button.RaiseEvent(new W.RoutedEventArgs(C.Button.ClickEvent, button));

        SavedButton? picked = null;
        ReusableAction[] Options() => saved.Select(b => ReusableAction.ForButton(b.Value,
            b.Value.Id == "assist" ? ["Oak · Quick actions"] : [], () => picked = b)).ToArray();
        var picker = AddActions(theme);
        picker.HostPicker(new AddActionPicker("Quick actions", Options(), _ => { }, null, _ => [], picker.Close));
        try
        {
            check(!picker.IsShortcutEditor && picker.HeaderGrip.Visibility == W.Visibility.Collapsed
                && picker.EditorOutline.Visibility == W.Visibility.Collapsed,
                "The saved-button picker keeps its anchored header and ordinary border.");
            Click(picker, "Use existing");
            Click(picker, "Assist & Attack");
            check(picked?.Value.Id == "assist", "A saved button opens its configuration immediately.");
            GroupEditorTests.Screenshot(picker.PanelRoot, output + ".button-picker.png");
            Find<C.TextBox>(picker, "Search saved actions").Text = "follow";
            check(Find<C.Button>(picker, "Follow Oak").IsEnabled
                && !Descendants(picker.PanelRoot).OfType<C.Button>().Any(b => W.Automation.AutomationProperties.GetName(b) == "Assist & Attack"),
                "Typing in the overlay picker filters saved buttons.");
            Click(picker, "Follow Oak");
            check(picked == saved[1], "The filtered result passes its original definition to the editor without placing it.");
        }
        finally { picker.Close(); }

        var library = AddActions(theme, "Action library");
        bool canceled = false;
        GroupCommand? created = null;
        picked = null;
        var groups = GroupCommand.All.Select(command => new SavedButton(command.Name,
            new StandaloneButton(1, command.Name, "Saved " + command.Name, characters, personas, [], [])
                { GroupAction = command.Trigger, Icon = command.ButtonIcon, AllowRepeat = false }, [])).ToArray();
        saved = [.. saved, .. groups];
        library.HostPicker(new AddActionPicker("", Options(), command => created = command,
            null, _ => [], () => canceled = true, manageLibrary: true));
        try
        {
            var filter = Find<C.ComboBox>(library, "Action type");
            filter.SelectedIndex = 1;
            Layout(library);
            check(!Descendants(library.PanelRoot).OfType<C.Button>().Any(b => W.Automation.AutomationProperties.GetName(b) == "Follow Oak"),
                "The library starts on saved actions and can filter sequences out of spell results.");
            filter.SelectedIndex = 3;
            var search = Find<C.TextBox>(library, "Search saved actions");
            search.Text = "follow";
            Click(library, "Follow Oak");
            check(picked == saved[1], "Managing a saved action opens its definition directly without placing it.");
            search.Clear();
            filter.SelectedItem = "Group commands";
            Layout(library);
            check(Descendants(library.PanelRoot).OfType<C.Button>().Count(b => b.Tag is ReusableAction) == groups.Length,
                "The group filter excludes key sequences with Follow or Assist in their names.");
            foreach (var group in groups)
            {
                Click(library, group.Value.Label);
                check(picked == group, $"The group filter opens the saved {group.Value.Preset!.Name} action.");
            }
            Click(library, "Create new");
            foreach (var command in GroupCommand.All)
            {
                Click(library, command.ButtonLabel);
                check(created == command, $"The library can create a {command.Name} action.");
            }
            var source = Interop.HwndSource.FromHwnd(new Interop.WindowInteropHelper(library).EnsureHandle());
            var escape = new I.KeyEventArgs(I.Keyboard.PrimaryDevice, source, 0, I.Key.Escape) { RoutedEvent = I.Keyboard.KeyDownEvent };
            search.RaiseEvent(escape);
            check(escape.Handled && canceled, "Escape cancels the shared picker from the search field.");
        }
        finally { library.Close(); }

        bool HasPlacementOptions(OverlayButtonEditor panel) => Descendants(panel.PanelRoot).Any(element =>
        {
            var label = element is C.TextBlock text ? text.Text : W.Automation.AutomationProperties.GetName(element);
            return label is "Overlay display" or "Show as a floating button" or "Floating button placement" or "Follow character"
                || label.StartsWith("Auto-show for ", StringComparison.Ordinal);
        });

        void CheckPresetDetails(OverlayButtonEditor panel, GroupCommand command)
        {
            Layout(panel);
            var details = Descendants(panel.PanelRoot).OfType<GroupActionDetails>().Single();
            var fields = Descendants(details);
            var labels = fields.OfType<C.TextBlock>().Where(t => t.Visibility == W.Visibility.Visible)
                .Select(t => t.Text).ToArray();
            check(details.Visibility == W.Visibility.Visible && labels.Contains("When clicked") &&
                labels.Any(t => t.Contains(command.DeliveryHint)) &&
                labels.Any(t => t.Contains("Settings → Keyboard Shortcuts → " + command.Title)) &&
                !fields.OfType<C.Button>().Any(b => b.Visibility == W.Visibility.Visible),
                "The pencil explains the group action and points to its shared settings without navigating away.");
            check(labels.Any(t => t.Contains("Return to previous target")) == (command == GroupCommand.Follow)
                && !HasPlacementOptions(panel), "Only Follow shows target restoration. Attached presets hide standalone placement.");
            var keys = fields.OfType<C.Expander>().Single();
            var rows = (C.StackPanel)keys.Content;
            check(!keys.IsExpanded && rows.Children.Count == 0, "Opening a preset does not look up EQ keys.");
            if (command == GroupCommand.Invite)
            {
                check(keys.Visibility == W.Visibility.Collapsed, "Invite hides social detection and overrides in the pencil.");
                return;
            }
            keys.IsExpanded = true;
            Layout(panel);
            check(rows.Children.OfType<C.TextBlock>().Any(t => t.Text.Contains("Connect a Live character")),
                "The offline pencil explains why it cannot show character bindings.");
        }

        var preset = value with { Rules = [], AllowRepeat = false,
            TargetRequirement = TargetRequirement.Any, StopOnTargetChange = false, RepeatInterval = null };
        foreach (var command in new[] { GroupCommand.Follow, GroupCommand.Invite })
        {
            var singlePreset = preset with { GroupAction = command.Trigger, Label = command.ButtonLabel, Icon = command.ButtonIcon };
            StandaloneButtons.Validate(singlePreset);
            StandaloneButton? groupSaved = null;
            var groupEditor = (OverlayButtonEditor)CreateEditor(theme, singlePreset, false, 1, b => groupSaved = b,
                advanced: _ => new C.TextBlock { Text = "Fixture shortcuts" });
            try
            {
                Find<C.TextBox>(groupEditor, "Button name").Text = "Gather up";
                CheckPresetDetails(groupEditor, command);
                var fields = Descendants(groupEditor.PanelRoot).OfType<SequenceActionEditor>().Single();
                check(fields is { Repeat: null, Advanced: null } && !Descendants(groupEditor.PanelRoot).OfType<ButtonSequenceEditor>().Any(),
                    $"The {command.Name} pencil omits repeat, saved-button shortcuts and custom sequences.");
                check(groupSaved is null, $"Inspecting {command.Name} keeps the edited label pending.");
                Click(groupEditor, "Done");
                check(groupSaved is { Label: "Gather up", Rules.Length: 0, CanRepeat: false } && groupSaved.Preset == command,
                    $"A renamed pencil preset retains the {command.Name} command.");
            }
            finally { groupEditor.Close(); }
        }
        var assistPreset = preset with { GroupAction = GroupCommand.Assist.Trigger, Label = "Assist me", AllowRepeat = true };
        StandaloneButton? assistSaved = null;
        var assistEditor = (OverlayButtonEditor)CreateEditor(theme, assistPreset, false, 1, b => assistSaved = b,
            advanced: _ => new C.TextBlock { Text = "Fixture shortcuts" });
        try
        {
            CheckPresetDetails(assistEditor, GroupCommand.Assist);
            var assist = Descendants(assistEditor.PanelRoot).OfType<SequenceActionEditor>().Single();
            check(assistSaved is null && assist.Advanced is not null && assist.Repeat is ActionRepeatFields &&
                assist.Capture() is { RepeatAssistLeader: null, RepeatAssistCharacters: null, RepeatInterval: null },
                "An unchanged Assist shows repeat and shortcut controls while retaining absent defaults.");
            var skip = Find<C.CheckBox>(assistEditor,"Repeat Assist for Birch");
            skip.IsChecked = false;
            skip.RaiseEvent(new W.RoutedEventArgs(C.Primitives.ButtonBase.ClickEvent, skip));
            Find<C.ComboBox>(assistEditor, "Repeat Assist leader").SelectedItem = "Birch";
            Find<C.TextBox>(assistEditor, "Maximum repeat seconds").Text = "5";
            Click(assistEditor, "Done");
            check(assistSaved is { Rules.Length: 0, RepeatAssistLeader: "Birch", RepeatAssistCharacters: ["Oak"], RepeatInterval.MaximumMilliseconds: 5000 }
                && assistSaved.Preset == GroupCommand.Assist,
                "The pencil saves repeat leader, recipients and timing while retaining the group action.");
        }
        finally { assistEditor.Close(); }
        StandaloneButton? targetSaved = null;
        var groupTargetEditor = (OverlayButtonEditor)CreateEditor(theme, value with
        {
            Characters = [.. characters, new("cypress", "Cypress")]
        }, false, 1, b => targetSaved = b);
        try
        {
            var recipient = Persona(groupTargetEditor);
            Press(recipient.Add); Press(recipient.NewTarget);
            Layout(groupTargetEditor);
            C.TextBox MemberField() => (C.TextBox)recipient.Member.Template.FindName("PART_EditableTextBox", recipient.Member);
            check(recipient.Member.Text == "Birch" && !recipient.Member.Items.Contains("Oak") && MemberField() is
                { Text: "Birch", Visibility: W.Visibility.Visible, ActualWidth: > 0, ActualHeight: > 0 },
                "The group target picker displays its initial name and excludes the acting character.");
            MemberField().Text = "Another";
            check(recipient.Member.Text == "Another", "The visible text field accepts an unlisted group member.");
            recipient.Member.SelectedItem = "Cypress";
            Layout(groupTargetEditor);
            check(MemberField().Text == "Cypress", "The chosen name replaces typed text in the visible field.");
            GroupEditorTests.Screenshot(groupTargetEditor.PanelRoot, output + ".target-member.png");
            Press(recipient.UseMember);
            recipient = Persona(groupTargetEditor);
            recipient.Edit(recipient.Actions.Last());
            Press(recipient.Retarget);
            Layout(groupTargetEditor);
            check(MemberField().Text == "Cypress", "The saved group member remains visible when editing the step.");
            Press(recipient.UseMember);
            var timer = new ButtonCooldown("Oak", SpellTargetKind.AlternateAbility, 99, "Fixture AA");
            Descendants(groupTargetEditor.PanelRoot).OfType<ButtonCooldownFields>().Single().Choose(timer);
            Click(groupTargetEditor, "Done");
            check(targetSaved?.Cooldown == timer, "The pencil saves an AA timer without requiring a column or target effect.");
            check(targetSaved?.Rules.Any(r => r.Key == "Target Cypress") == true,
                "The overlay pencil saves a named group member instead of a physical slot.");
        }
        finally { groupTargetEditor.Close(); }

        StandaloneButton? pageSaved = null;
        var pageEditor = (OverlayButtonEditor)CreateEditor(theme, value with
        {
            RestoreHotbarPages = true,
            Rules = [new(new(CharacterId: "birch"), new HotbarPageStep(2, 3).Key), .. value.Rules]
        }, false, 1, b => pageSaved = b);
        try
        {
            Layout(pageEditor);
            var sequence = Descendants(pageEditor.PanelRoot).OfType<ButtonSequenceEditor>().Single();
            check(sequence.RestorePages.Visibility == W.Visibility.Visible && sequence.RestoreHotbarPages,
                "The pencil opens with the saved hotbar return option selected.");
            sequence.RestorePages.IsChecked = false;
            sequence.RestorePages.RaiseEvent(new W.RoutedEventArgs(C.Primitives.ButtonBase.ClickEvent, sequence.RestorePages));
            Click(pageEditor, "Done");
            check(pageSaved is { RestoreHotbarPages: false } && pageSaved.Rules[0].Key == new HotbarPageStep(2, 3).Key,
                "Turning off automatic return in the pencil keeps the actual page switch.");
        }
        finally { pageEditor.Close(); }

        StandaloneButton? result = null;
        var editor = (OverlayButtonEditor)CreateEditor(theme, value, false, 2, b => result = b);
        editor.currentArtwork = () => new EqIconArtwork(Path.GetFullPath(output) + ".no-eq-install");
        editor.readIconCatalog = _ => EqIconCatalog.FromNames([], []);
        try
        {
            Layout(editor);
            check(!HasPlacementOptions(editor), "The attached-button editor omits display, floating, placement and auto-show sections.");
            check(editor.IsShortcutEditor && editor.HeaderGrip.Visibility == W.Visibility.Visible
                && OverlayButtonEditorTests.ShowsFavoriteGold(editor.EditorOutline),
                "Editing an existing button exposes its movable header and steady DKP favorite gold rim and glow.");
            check(Descendants(editor.PanelRoot).OfType<C.TextBlock>().Any(t => t.Text == "Shared across 2 placements")
                && !Descendants(editor.PanelRoot).OfType<C.Button>().Any(b => W.Automation.AutomationProperties.GetName(b) is "Make independent" or "Keep synced"),
                "The editor shows how many placements share a button without a switch to detach it.");
            var targetChoice = Find<C.ComboBox>(editor, "Target requirement");
            var targetOptions = Find<C.StackPanel>(editor, "Target stop options");
            targetChoice.SelectedIndex = (int)TargetRequirement.Any;
            check(targetOptions.Visibility == W.Visibility.Collapsed && Find<C.CheckBox>(editor, "Stop when target changes or dies").IsChecked == value.StopOnTargetChange,
                "Any target hides the grouped stop options without discarding the saved checkbox preference.");
            targetChoice.SelectedIndex = (int)value.TargetRequirement;
            check(targetOptions.Visibility == W.Visibility.Visible && ReferenceEquals(targetOptions.Parent, targetChoice.Parent),
                "Filtered targets show the stop option grouped with the target dropdown.");
            var stopCheck=Find<C.CheckBox>(editor,"Stop when target changes or dies");
            stopCheck.ApplyTemplate();
            check(stopCheck.Template.FindName("Box",stopCheck) is C.Border && stopCheck.Template.FindName("Tick",stopCheck) is C.TextBlock,
                "Pencil target settings use the same rounded checkbox as the inline editor.");
            Press(EditPersona(editor).Record);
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
                && result.FollowCharacterId == value.FollowCharacterId && !result.Floating && value.Rules[1].Key == "Alt+3"
                && result.TargetRequirement == value.TargetRequirement && result.StopOnTargetChange == value.StopOnTargetChange
                && result.Rules[0].PauseAfterMilliseconds == 5000 && result.RepeatInterval == value.RepeatInterval
                && result.View == OverlayButtonView.SpellList,
                "An icon-only edit keeps the saved button ID, other recipients, visibility, anchor, pauses, repeat range and target guards.");
            foreach (string key in InputKeys.Names)
            {
                string chord = "";
                editor.BeginRecording(new C.Button(), key => chord = key);
                int scan = InputKeys.Scan(key);
                long detail = ((long)(scan & 0x7f) << 16) | ((scan & 0x80) != 0 ? 1L << 24 : 0);
                // All physical inputs are synthetic and addressed only to the recorder.
                editor.ConsumeKey(0x100, 0, detail, I.ModifierKeys.None);
                editor.ConsumeKey(0x101, 0, detail, I.ModifierKeys.None);
                if (chord != key || editor.Recording) throw new InvalidDataException("Recorder lost key " + key);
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
            Layout(creating);
            var sequences = Descendants(creating.PanelRoot).OfType<ButtonSequenceEditor>().Single();
            check(sequences.FindName("ClassKeyDefaults") == null && sequences.choices.Count == 3 &&
                sequences.choices.All(c => c.Target.PersonaId != null || c.Target.CharacterId != null),
                "The pencil offers individual character and persona overrides without class-wide choices.");
            var shared = (InlineSequenceRow)sequences.AllEditor.Content;
            sequences.SelectPage(shared);
            Layout(creating);
            shared.EnabledKey.IsChecked = true;
            shared.EnabledKey.RaiseEvent(new W.RoutedEventArgs(C.Primitives.ButtonBase.ClickEvent, shared.EnabledKey));
            check(!creating.Recording && sequences.Capture().Length == 0 && shared.Add.Visibility == W.Visibility.Visible,
                "Checking All characters exposes + without recording or changing recipients.");
            Press(shared.Add); Press(shared.NewKey);
            long endScan = ((long)(InputKeys.Scan("End") & 0x7f) << 16) | (1L << 24);
            check(creating.Recording && creating.ConsumeKey(0x100, 0x23, endScan, I.ModifierKeys.None)
                && creating.ConsumeKey(0x101, 0x23, endScan, I.ModifierKeys.None)
                && sequences.Capture().Single() is { Target.Audience: TeamAudience.AllCharacters, Key: "End" },
                "Recording End creates exactly one shared step in the pencil.");
            sequences.SkipActive.IsChecked = true;
            sequences.SkipActive.RaiseEvent(new W.RoutedEventArgs(C.Primitives.ButtonBase.ClickEvent, sequences.SkipActive));
            var captured = sequences.Capture();
            sequences.LoadButton(value.AsTeam(), value.Id, captured);
            check(sequences.SkipActive.IsChecked == true && captured.Single().Target.Audience == TeamAudience.AllOtherCharacters
                && sequences.Capture().SequenceEqual(captured) && Persona(creating).SequenceStatus.Text == "Uses all characters",
                "All other characters reloads with muted inherited persona steps.");
            shared = (InlineSequenceRow)sequences.AllEditor.Content;
            Press(shared.Add); Press(shared.NewPage);
            shared.HotbarNumber.SelectedItem = 11;
            shared.HotbarStepNumber.SelectedItem = 10;
            Press(shared.CancelHotbar);
            check(sequences.Capture().SequenceEqual(captured) && !creating.Recording,
                "Canceling a page choice leaves the pencil sequence intact.");
            Press(shared.Add); Press(shared.NewPage);
            shared.HotbarNumber.SelectedItem = 11;
            shared.HotbarStepNumber.SelectedItem = 10;
            Press(shared.UseHotbar);
            shared = (InlineSequenceRow)sequences.AllEditor.Content;
            shared.Edit(shared.Actions.Last());
            check(shared.ChangeHotbar.Visibility == W.Visibility.Visible && shared.Record.Visibility == W.Visibility.Collapsed,
                "A page switch opens its own editor without a key recorder.");
            Press(shared.Add);
            Press(shared.NewDelay);
            shared.Pause.Text = "2";
            shared.Edit(shared.Actions.Last());
            Press(shared.ChangeHotbar);
            check(shared.HotbarNumber.SelectedItem is 11 && shared.HotbarStepNumber.SelectedItem is 10,
                "The pencil reopens on the stored hotbar and page.");
            shared.HotbarNumber.SelectedItem = 2;
            shared.HotbarStepNumber.SelectedItem = 3;
            Press(shared.UseHotbar);
            shared = (InlineSequenceRow)sequences.AllEditor.Content;
            Press(shared.Add); Press(shared.NewHotbarButton);
            shared.HotbarNumber.SelectedItem = 2;
            shared.HotbarStepNumber.SelectedItem = 12;
            Press(shared.UseHotbar);
            var steps = sequences.Capture();
            check(steps.Length == 3 && steps[1].Key == new HotbarPageStep(2, 3).Key && steps[1].PauseAfterMilliseconds == 2000 &&
                steps[2].Key == new HotbarButtonStep(2, 12).Key && steps.All(r => r.Target.Audience == TeamAudience.AllOtherCharacters),
                "The pencil preserves the pause and recipients when editing a page switch and appending a hotbar button.");
            shared = (InlineSequenceRow)sequences.AllEditor.Content;
            Press(shared.Add); Press(shared.NewText);
            shared.TextEntry.Text = TypeTextStepTests.Example;
            Layout(creating);
            check(shared.TextPicker.Visibility == W.Visibility.Visible && !creating.Recording &&
                shared.PressEnter.IsChecked == false && shared.UseText.IsEnabled,
                "The pencil supports typed keys without capturing a shortcut or adding Enter.");
            GroupEditorTests.Screenshot(shared.TextPicker, output + ".type-text.png");
            shared.PressEnter.IsChecked = true;
            Press(shared.UseText);
            check(sequences.Capture().Last() is { Target.Audience: TeamAudience.AllOtherCharacters } typed &&
                TypeTextStep.Parse(typed.Key) == new TypeTextStep(TypeTextStepTests.Example, true),
                "The pencil retains the exact text, explicit Enter and recipient choice.");
            sequences.RestorePages.IsChecked = true;
            shared = (InlineSequenceRow)sequences.AllEditor.Content;
            shared.EnabledKey.IsChecked = false;
            shared.EnabledKey.RaiseEvent(new W.RoutedEventArgs(C.Primitives.ButtonBase.ClickEvent, shared.EnabledKey));
            check(sequences.Capture().Length == 0 && sequences.SkipActive.IsChecked == false &&
                !sequences.RestoreHotbarPages && sequences.RestorePages.Visibility == W.Visibility.Collapsed,
                "Removing the last shared page sequence clears both skip and hotbar return options.");
            Click(creating, "Add to bar"); Find<C.TextBox>(creating, "Button name").Text = "Test";
            Click(creating, "Add to bar");
            check(saves == 0 && creating.ErrorMessage.Text.Contains("add a key, text, group target or hotbar action"), "Incomplete in-overlay drafts stay open and never reach persistence.");
        }
        finally { creating.Close(); }

        var defaults = value with
        {
            Personas = [.. personas, new("oak-ranger", "oak", "Ranger")],
            Rules = [new(new(CharacterId: "oak"), "1") { PauseAfterMilliseconds = 5000 },
                new(new(CharacterId: "oak"), "2"), new(new(PersonaId: "oak-ranger"), "Alt+4")]
        };
        StandaloneButton? savedDefaults = null;
        var inline = (OverlayButtonEditor)CreateEditor(theme, defaults, false, 2, b => savedDefaults = b);
        try
        {
            void SelectPersona(bool enabled)
            {
                var box = Persona(inline).EnabledKey;
                box.IsChecked = enabled;
                box.RaiseEvent(new W.RoutedEventArgs(C.Primitives.ButtonBase.ClickEvent, box));
            }
            int Inherited() => Persona(inline).Steps.Children.OfType<C.Border>().Count(b => b.Visibility == W.Visibility.Visible && b.Child is not C.Button && b.ToolTip is C.TextBlock);
            check(Inherited() == 3 && Persona(inline).SequenceStatus.Text == "Uses default",
                "The pencil shows two muted inherited keys and their clock beside another persona's override.");
            GroupEditorTests.Screenshot(inline.PanelRoot, output + ".pencil-defaults.png");
            SelectPersona(true);
            check(!inline.Recording && Inherited() == 3 && Persona(inline).Add.Visibility == W.Visibility.Visible,
                "Checking a persona only reveals + and keeps the default active.");
            Press(Persona(inline).Add); Press(Persona(inline).NewKey);
            long scan = InputKeys.Scan("3") << 16;
            check(inline.Recording && inline.ConsumeKey(0x100, '3', scan, I.ModifierKeys.Alt)
                && inline.ConsumeKey(0x101, '3', scan, I.ModifierKeys.None)
                && Persona(inline).Actions.Single().Chord == "Alt+3" && Inherited() == 0
                && Persona(inline).SequenceStatus.Text == "Override" && savedDefaults is null,
                "The first key replaces the whole inherited sequence in the draft only.");
            SelectPersona(false);
            check(Inherited() == 3 && savedDefaults is null, "Clearing the override immediately restores the default.");
            Click(inline, "Done");
            check(savedDefaults?.Rules.SequenceEqual(defaults.Rules) == true,
                "The pencil saves only real steps without duplicating inherited keys or changing other personas.");
        }
        finally { inline.Close(); }

        StandaloneButton? sequenceResult = null;
        var sequenceEditor = (OverlayButtonEditor)CreateEditor(theme, value with { Floating = true }, false, 1, edited => sequenceResult = edited);
        try
        {
            Layout(sequenceEditor);
            var birch = Descendants(sequenceEditor.PanelRoot).OfType<InlineSequenceRow>()
                .Single(v => v.Recipient.Target.CharacterId == "birch");
            birch.EditDelay(birch.Actions.Single());
            check(birch.Pause.Text == "5", "The first key retains its saved pause.");
            var activePersona = Persona(sequenceEditor);
            Press(activePersona.Add);
            Press(activePersona.NewDelay);
            var pause = activePersona.Pause;
            check(pause.Text == "0" && birch.Editing == null, "Opening another step moves the pause editor to that step.");
            foreach (string invalid in new[] { "", "-1", "NaN", "Infinity", "601", ActionSequenceSettings.FormatPauseSeconds(600001) })
            {
                pause.Text = invalid; Click(sequenceEditor, "Done");
                check(sequenceResult is null && sequenceEditor.ErrorMessage.Text.Contains("pause", StringComparison.OrdinalIgnoreCase),
                    "The popup refuses an invalid pause before persistence: " + invalid);
            }
            pause.Text = ActionSequenceSettings.FormatPauseSeconds(4250);
            Find<C.ComboBox>(sequenceEditor, "Target requirement").SelectedIndex = (int)TargetRequirement.Detrimental;
            Find<C.CheckBox>(sequenceEditor, "Stop when target changes or dies").IsChecked = false;
            Click(sequenceEditor, "Done");
            check(sequenceResult?.Rules[0].PauseAfterMilliseconds == 5000 && sequenceResult.Rules[1].PauseAfterMilliseconds == 4250
                && sequenceResult.TargetRequirement == TargetRequirement.Detrimental && !sequenceResult.StopOnTargetChange
                && sequenceResult.Rules.Select(rule => rule.Key).SequenceEqual(value.Rules.Select(rule => rule.Key)),
                "The popup edits fractional pauses and target guards while preserving keypress order.");
            check(sequenceResult is { View: OverlayButtonView.SpellList, Floating: true, FollowCharacterId: "oak" }
                && sequenceResult.ShowFor == value.ShowFor,
                "Editing attached actions preserves the saved display, floating state, placement and visibility without exposing those options.");
            var draft = new ButtonDraft(value.AsTeam().Buttons.Single()) { Document = sequenceResult };
            draft.View = OverlayButtonView.Compact;
            check(draft.Document!.View == OverlayButtonView.Compact, "The main button editor still owns the saved display preference.");
        }
        finally { sequenceEditor.Close(); }

        StandaloneButton? repeatResult = null;
        var repeatEditor = (OverlayButtonEditor)CreateEditor(theme, value with { RepeatInterval = null }, false, 1, b => repeatResult = b);
        try
        {
            var minimum = Find<C.TextBox>(repeatEditor, "Minimum repeat seconds");
            var maximum = Find<C.TextBox>(repeatEditor, "Maximum repeat seconds");
            var allow = Find<C.CheckBox>(repeatEditor, "Allow repeat on long press");
            var fields = Descendants(repeatEditor.PanelRoot).OfType<SequenceActionEditor>().Single();
            var timing = ((ActionRepeatFields)fields.Repeat!).Timing;
            check(minimum.Text == "1" && maximum.Text == "2" && allow.IsChecked == true
                && timing.Visibility == W.Visibility.Visible && fields.Behavior is ButtonSequenceEditor behavior
                && ReferenceEquals(behavior.Parent, ((ActionRepeatFields)fields.Repeat!).Parent),
                "The pencil groups existing sequences with the same enabled long-press option and timing.");
            minimum.Text = "0";
            allow.IsChecked = false;
            check(timing.Visibility == W.Visibility.Collapsed && fields.Capture() is { AllowRepeat: false, RepeatInterval: null },
                "An invalid pencil interval is discarded when long press is switched off.");
            allow.IsChecked = true;
            check(timing.Visibility == W.Visibility.Visible && minimum.Text == "1", "Rechecking shows the saved delay.");
            foreach (var invalid in new[] { ("", "2"), ("0", "2"), ("-1", "2"), ("NaN", "2"), ("3", "2"), ("1", "601") })
            {
                minimum.Text = invalid.Item1; maximum.Text = invalid.Item2; Click(repeatEditor, "Done");
                check(repeatResult is null && repeatEditor.ErrorMessage.Visibility == W.Visibility.Visible,
                    "The popup refuses an invalid repeat range before persistence: " + invalid);
            }
            minimum.Text = ActionSequenceSettings.FormatPauseSeconds(1250);
            maximum.Text = ActionSequenceSettings.FormatPauseSeconds(2250); Click(repeatEditor, "Done");
            check(repeatResult?.RepeatInterval == new RepeatInterval(1250, 2250)
                && repeatResult.Rules.SequenceEqual(value.Rules) && repeatResult.TargetRequirement == value.TargetRequirement
                && repeatResult.StopOnTargetChange == value.StopOnTargetChange,
                "A fractional repeat range saves without changing action order, pauses or target guards.");
        }
        finally { repeatEditor.Close(); }
        var repeatDefault = (OverlayButtonEditor)CreateEditor(theme, value with { RepeatInterval = null }, false, 1, b => repeatResult = b);
        try
        {
            repeatResult = null;
            Click(repeatDefault, "Done");
            check(repeatResult is null, "Closing an untouched button does not rewrite its saved revision.");
            Find<C.TextBox>(repeatDefault, "Button name").Text = "Default repeat";
            Click(repeatDefault, "Done");
            check(repeatResult?.RepeatInterval is null && repeatResult?.Rules.SequenceEqual(value.Rules) == true,
                "Saving a default interval preserves absent legacy configuration and all existing actions.");
        }
        finally { repeatDefault.Close(); }

        var sizes = new List<OverlayButtonView?>();
        int writes = 0;
        var resizing = (OverlayButtonEditor)CreateEditor(theme, value, false, 1, _ => writes++,
            view: OverlayButtonView.Compact, setView: sizes.Add);
        try
        {
            var size = Find<C.ComboBox>(resizing, "Button size in this column");
            size.SelectedIndex = (int)OverlayButtonView.SpellList;
            check(resizing.FlushButtonEdit(), "A pencil size change can be flushed before navigation.");
            size.SelectedIndex = (int)OverlayButtonView.Compact;
            check(resizing.FlushButtonEdit(), "The original size can be restored without reopening the pencil.");
            Click(resizing, "Done");
            check(writes == 2 && sizes is [OverlayButtonView.SpellList, OverlayButtonView.Compact],
                "Each size edit uses the latest placement and Done never duplicates an autosave.");
        }
        finally { resizing.Close(); }

        var single = (OverlayButtonEditor)CreateEditor(theme, value with { AllowRepeat = false }, false, 1, b => repeatResult = b);
        try
        {
            var allow = Find<C.CheckBox>(single, "Allow repeat on long press");
            var repeat = Descendants(single.PanelRoot).OfType<ActionRepeatFields>().Single();
            check(allow.IsChecked == false && repeat.Timing.Visibility == W.Visibility.Collapsed,
                "An opted-out button opens with no timing fields in the pencil.");
            allow.IsChecked = true;
            repeat.Maximum.Text = "4";
            allow.IsChecked = false;
            repeatResult = null;
            Click(single, "Done");
            check(repeatResult is { AllowRepeat: false, RepeatInterval: { MinimumMilliseconds: 1500, MaximumMilliseconds: 4000 } },
                "The pencil saves a new range even when long press is turned off before Done.");
        }
        finally { single.Close(); }

        var sequenceExample = value with
        {
            Label = "DoT sequence", TargetRequirement = TargetRequirement.Detrimental, StopOnTargetChange = true, RepeatInterval = null,
            Rules = [new(new(PersonaId: "oak-shaman"), "Alt+H") { PauseAfterMilliseconds = 5000 },
                new(new(PersonaId: "oak-shaman"), "Ctrl+Shift+F10") { PauseAfterMilliseconds = 4000 }]
        };
        static ButtonSequenceEditor.RuleHit Hit(SequenceActionStrip strip, W.FrameworkElement element) =>
            ButtonSequenceEditor.HitRule(strip, element.TranslatePoint(new(element.ActualWidth / 2, element.ActualHeight / 2), strip))
                ?? throw new InvalidOperationException("No draggable icon at " + element.GetType().Name);
        var sequencePreview = (OverlayButtonEditor)CreateEditor(theme, sequenceExample, false, 1, _ => { });
        try
        {
            var strip = Persona(sequencePreview).Steps;
            var buttons = Descendants(strip).OfType<C.Button>().Where(b => b.Content is KeyboardGraphic).ToArray();
            string[] Captions() => buttons.SelectMany(b => Descendants(b).OfType<C.TextBlock>())
                .Where(t => t.Visibility == W.Visibility.Visible && t.FontFamily.Source != "Segoe MDL2 Assets")
                .Select(t => t.Text).ToArray();
            check(Captions().SequenceEqual(["Alt+H", "Ctrl+Shift+F10"]),
                "Wide pencil rows show full shortcuts, including multiple modifiers and long keys.");
            GroupEditorTests.Screenshot(sequencePreview.PanelRoot, output + ".sequence-editor.png");
            strip.Width = 236;
            Layout(sequencePreview);
            check(Captions().Length == 0 && buttons.All(b => b.ActualWidth >= 30) &&
                Descendants(strip).OfType<C.TextBlock>().Any(t => t.Visibility == W.Visibility.Visible && t.Text == "5 s") &&
                buttons.Select(b => ((C.TextBlock)b.ToolTip).Text).SequenceEqual(["Press Alt+H", "Press Ctrl+Shift+F10"]),
                "Crowded rows keep the icons, waits and full tooltip for each shortcut.");
            GroupEditorTests.Screenshot(sequencePreview.PanelRoot, output + ".compact-shortcuts.png");
            var tip = (C.TextBlock)buttons[0].ToolTip;
            var popup = new C.ToolTip { Content = tip, Background = M.Brushes.White, Foreground = M.Brushes.Black };
            popup.Resources["Surface"] = M.Brushes.White;
            popup.Measure(new W.Size(320, 100));
            popup.Arrange(new W.Rect(popup.DesiredSize));
            popup.UpdateLayout();
            check(tip.ActualWidth > 0 && tip.ActualHeight > 0 && tip.Foreground == popup.Foreground,
                "The shortcut tooltip uses the popup's text color on a light background.");
            GroupEditorTests.Screenshot(popup, output + ".shortcut-tip.png");
            popup.Content = null;
            strip.Width = double.NaN;
            Layout(sequencePreview);
            check(Captions().SequenceEqual(["Alt+H", "Ctrl+Shift+F10"]),
                "Widening the row restores both shortcut labels without rebuilding the editor.");
            var owner = Descendants(sequencePreview.PanelRoot).OfType<ButtonSequenceEditor>().Single();
            var tiles = strip.Children.OfType<C.Border>().ToArray();
            var left = Hit(strip, tiles[0]);
            var right = Hit(strip, tiles[2]);
            check(!owner.DropRule(left, left) && owner.DropRule(left, right) &&
                owner.Capture().Select(r => (r.Key, r.PauseAfterMilliseconds)).SequenceEqual([("Ctrl+Shift+F10", 4000), ("Alt+H", 5000)]),
                "Dropping a shortcut onto a later step carries the wait, while a self-drop does nothing.");
            strip = Persona(sequencePreview).Steps;
            tiles = strip.Children.OfType<C.Border>().ToArray();
            check(owner.DropRule(Hit(strip, tiles[3]), Hit(strip, tiles[0])) &&
                owner.Capture().Select(r => r.PauseAfterMilliseconds).SequenceEqual([5000,4000]),
                "Dragging a clock to an occupied step swaps delays without overwriting either one.");
        }
        finally { sequencePreview.Close(); }
        var repeatPreview = (OverlayButtonEditor)CreateEditor(theme, sequenceExample with
        {
            Label = "Spam 1 & 2", RepeatInterval = new(1000, 2000),
            Rules = [new(new(PersonaId: "oak-shaman"), "1"), new(new(PersonaId: "oak-shaman"), "2")]
        }, false, 1, _ => { });
        try
        {
            Layout(repeatPreview);
            GroupEditorTests.Screenshot(repeatPreview.PanelRoot, output + ".repeat-editor.png");
        }
        finally { repeatPreview.Close(); }

        C.WrapPanel PriorityGroup(InlineSequenceRow view)
        {
            var button = Descendants(view.Steps).OfType<C.Button>().Single(b => b.Content is C.WrapPanel);
            return (C.WrapPanel)button.Content;
        }
        string[] HoverNames(C.WrapPanel group) => group.Children.OfType<C.Border>().Select(b => ((C.TextBlock)b.ToolTip).Text).ToArray();
        foreach (int count in new[] { 3, AbilityStep.Limit })
        {
            string[] samples = ["Chaotic Venom VI", "Curse XVII Rk. II", "Maniadry's Curse Rk. II"];
            var spells = new AbilityStep(AbilityMode.FirstMissing, Enumerable.Range(0, count)
                .Select(i => new AbilityEntry(SpellTargetKind.Cooldown, i + 1, i < samples.Length ? samples[i] : $"Spell {i+1}")).ToArray());
            var preview = (OverlayButtonEditor)CreateEditor(theme, value with { Label = "Shaman DoTs",
                Rules = [value.Rules[1] with { Key = spells.Key }], TargetRequirement = TargetRequirement.Detrimental,
                AllowRepeat = false }, false, 1, _ => { });
            try
            {
                var recipient = Persona(preview);
                if (count > 3) recipient.Steps.Width = 220;
                Layout(preview);
                var group = PriorityGroup(recipient);
                var books = Descendants(group).OfType<C.TextBlock>().Where(b => b.Text == "\uE736").ToArray();
                check(books.Length == count && books.All(b => b.FontFamily.Source == "Segoe MDL2 Assets" &&
                    b.FontSize == 16 && b.ActualWidth > 0 && Equals(b.Foreground, b.FindResource("Accent"))) &&
                    HoverNames(group).SequenceEqual(spells.Entries.Select((e,i) => $"{i+1} of {count} · Spell · {e.Name}")),
                    $"All {count} spells have individual books and ordered hover names in one action.");
                if (count > 3) check(group.ActualHeight > 24 && group.ActualWidth <= 220,
                    "A full list wraps inside its container in a narrow editor.");
                GroupEditorTests.Screenshot(preview.PanelRoot, output + $".priority-books-{count}.png");
                var owner = Descendants(preview.PanelRoot).OfType<ButtonSequenceEditor>().Single();
                var first = Hit(recipient.Steps, books[0]);
                var last = Hit(recipient.Steps, books[^1]);
                check(owner.DropRule(first, last) && recipient.Editing == null &&
                    AbilityStep.Parse(owner.Capture().Single().Key)!.Entries.SequenceEqual(spells.Entries.Skip(1).Append(spells.Entries[0])) &&
                    HoverNames(PriorityGroup(recipient)).Last() == $"{count} of {count} · Spell · {spells.Entries[0].Name}",
                    $"Dragging the first book to position {count} updates the priority and tooltip without opening the editor.");
            }
            finally { preview.Close(); }
        }

        var dragList = new AbilityStep(AbilityMode.FirstMissing,
            [new(SpellTargetKind.Cooldown, 86, "One", ManualKey: "Alt+1"), new(SpellTargetKind.Cooldown, 87, "Two")],
            RefreshSeconds: 4);
        var dragExample = value with { Rules = [value.Rules[0], value.Rules[1] with { Key = "Alt+H" },
            value.Rules[1] with { Key = dragList.Key, PauseAfterMilliseconds = 750 }] };
        StandaloneButton? dragged = null;
        var dragEditor = (OverlayButtonEditor)CreateEditor(theme, dragExample, false, 1, b => dragged = b);
        try
        {
            var row = Persona(dragEditor);
            var owner = Descendants(dragEditor.PanelRoot).OfType<ButtonSequenceEditor>().Single();
            var group = PriorityGroup(row);
            var last = Hit(row.Steps, (C.Border)group.Children[2]);
            var first = Hit(row.Steps, (C.Border)group.Children[1]);
            check(owner.DropRule(last, first), "A book can move earlier in a multi-step sequence.");
            Layout(dragEditor);
            var grip = Hit(row.Steps, (C.TextBlock)PriorityGroup(row).Children[0]);
            var key = Hit(row.Steps, row.Steps.Children.OfType<C.Border>().First());
            check(owner.DropRule(grip, key), "Dragging the grip onto a shortcut moves the entire list.");
            row = Persona(dragEditor);
            var tiles = row.Steps.Children.OfType<C.Border>().ToArray();
            check(owner.DropRule(Hit(row.Steps, tiles[1]), Hit(row.Steps, tiles[2])),
                "The clock can be moved to an action without a delay.");
            Click(dragEditor, "Done");
            var reordered = dragList with { Entries = [dragList.Entries[1], dragList.Entries[0]] };
            check(dragged?.Rules is [var untouched, var priority, var shortcut] && untouched == dragExample.Rules[0] &&
                priority.Key == reordered.Key && priority.PauseAfterMilliseconds == 0 &&
                shortcut.Key == "Alt+H" && shortcut.PauseAfterMilliseconds == 750,
                "Drag changes persist with manual bindings, refresh settings and the other recipient intact.");
        }
        finally { dragEditor.Close(); }

        AbilityEntry aa = new(SpellTargetKind.AlternateAbility, 100, "Fixture AA", ManualKey: "Alt+4");
        AbilityEntry item = new(SpellTargetKind.Item, 101, "Fixture item");
        var ready = new AbilityStep(AbilityMode.FirstReady, [aa, item]);
        var transferExample = value with { Rules = [value.Rules[0],
            value.Rules[1] with { Key = dragList.Key, PauseAfterMilliseconds = 650 },
            value.Rules[1] with { Key = ready.Key },
            value.Rules[1] with { Key = new AbilityStep(AbilityMode.Single, [item]).Key }] };
        StandaloneButton? savedTransfers = null;
        var transfer = (OverlayButtonEditor)CreateEditor(theme, transferExample, false, 1, b => savedTransfers = b);
        try
        {
            var row = Persona(transfer);
            var owner = Descendants(transfer.PanelRoot).OfType<ButtonSequenceEditor>().Single();
            C.Button Step(int i) => (C.Button)row.Steps.Children.OfType<C.Border>().ElementAt(2*i).Child;
            C.Border Entry(int i, int n) => ((C.WrapPanel)Step(i).Content).Children.OfType<C.Border>().ElementAt(n);
            ButtonSequenceEditor.RuleHit Pick(int i, int n) => Hit(row.Steps, Entry(i,n));
            var old = owner.Capture();
            check(!owner.TestTransfer(Pick(1,0), Entry(0,0)) &&
                !owner.TestTransfer(Hit(row.Steps, Step(2)), Entry(1,0)) &&
                owner.Capture().SequenceEqual(old), "Untracked AAs and duplicate items have no invalid drop target.");
            owner.TestTransfer(Pick(0,0), Entry(1,1), () =>
            {
                Layout(transfer);
                check(row.DragHint.Text.Contains(dragList.Entries[0].Name) && row.Trash.Visibility == W.Visibility.Visible,
                    "The compact drop row keeps the dragged spell name and removal target.");
                GroupEditorTests.Screenshot(transfer.PanelRoot, output + ".drop-guides.png");
            });
            check(row.DragTray.Visibility == W.Visibility.Collapsed && owner.Capture().SequenceEqual(old),
                "Cancel hides drop hints and preserves both lists.");
            check(owner.TestTransfer(Pick(0,0), Entry(1,1)), "A spell moves to the indicated priority in the second list.");
            row = Persona(transfer);
            var moved = AbilityStep.Parse(row.Actions[1].Chord)!;
            check(moved.Entries.SequenceEqual([aa, dragList.Entries[0], item]) &&
                row.Actions[0].PauseAfterMilliseconds == 650 && AbilityStep.Parse(row.Actions[0].Chord)!.RefreshSeconds == 4,
                "Both lists retain their own tracking and wait settings.");
            var beforeRejectedDrops = owner.Capture();
            check(!owner.DropRule(Pick(1,0), Hit(row.Steps, Step(2))) &&
                !owner.DropRule(Pick(0,0), Hit(row.Steps, Step(2))) &&
                !owner.DropRule(Pick(1,1), Hit(row.Steps, (C.TextBlock)((C.WrapPanel)Step(0).Content).Children[0])) &&
                !owner.DropRule(Pick(1,1), Hit(row.Steps, row.Steps.Children.OfType<C.Border>().ElementAt(1))) &&
                owner.Capture().SequenceEqual(beforeRejectedDrops),
                "Dropping a priority entry on a step, grip or delay cannot create a standalone step, even for the last entry.");
            check(owner.TestTransfer(Pick(1,0), row.Trash), "Remove only the AA under the pointer.");
            owner.AddRow(row.Recipient, new AbilityStep(AbilityMode.Single, [aa]).Key);
            owner.FinishSequenceChange();
            row = Persona(transfer);
            check(AbilityStep.Parse(row.Actions[3].Chord) is { Mode: AbilityMode.Single, Entries: [var addedAA] } && addedAA == aa &&
                owner.TestTransfer(Hit(row.Steps, Step(3)), Entry(1,1), after: true),
                "An AA added as a standalone step can be dragged to the end of a priority list.");
            row = Persona(transfer);
            check(owner.TestTransfer(Pick(1,1), row.Trash), "Remove only the item under the pointer.");
            row = Persona(transfer);
            check(owner.TestTransfer(Hit(row.Steps, Step(2)), Entry(1,0)), "A standalone item can fill the first priority.");
            Click(transfer, "Done");
            check(savedTransfers?.Rules is [var untouchedRule, var one, var two] && untouchedRule == old[0] &&
                one.PauseAfterMilliseconds == 650 && AbilityStep.Parse(one.Key) is { Mode: AbilityMode.FirstMissing, Entries: [var remaining] } &&
                remaining == dragList.Entries[1] && AbilityStep.Parse(two.Key)!.Entries.SequenceEqual([item, dragList.Entries[0], aa]),
                "Saving after transfers and removal preserves the single-entry list, other recipient and manual ability keys.");
        }
        finally { transfer.Close(); }

        var full = ready with { Entries = Enumerable.Range(1, AbilityStep.Limit)
            .Select(i => new AbilityEntry(SpellTargetKind.Cooldown, i, $"Spell {i}")).ToArray() };
        var limits = (OverlayButtonEditor)CreateEditor(theme, value with { Rules = [
            value.Rules[1] with { Key = new AbilityStep(AbilityMode.Single, [item]).Key, PauseAfterMilliseconds = 150 },
            value.Rules[1] with { Key = (ready with { Entries = [aa] }).Key, PauseAfterMilliseconds = 300 },
            value.Rules[1] with { Key = full.Key }] }, false, 1, _ => { });
        try
        {
            var row = Persona(limits);
            var owner = Descendants(limits.PanelRoot).OfType<ButtonSequenceEditor>().Single();
            var limitGroups = Descendants(row.Steps).OfType<C.Button>().Where(b => b.Content is C.WrapPanel)
                .Select(b => (C.WrapPanel)b.Content).ToArray();
            var itemHit = Hit(row.Steps, row.Steps.Children.OfType<C.Border>().First());
            var before = owner.Capture();
            check(!owner.TestTransfer(itemHit, limitGroups[0].Children.OfType<C.Border>().First()) &&
                !owner.TestTransfer(itemHit, limitGroups[1].Children.OfType<C.Border>().First()) &&
                owner.Capture().SequenceEqual(before), "A full list or two existing waits cannot absorb a step.");
            row.Actions[1].PauseSeconds = "0";
            Layout(limits);
            check(owner.TestTransfer(itemHit, limitGroups[0].Children.OfType<C.Border>().First()) &&
                owner.Capture()[0].PauseAfterMilliseconds == 150, "A standalone wait moves to a list without its own wait.");
        }
        finally { limits.Close(); }

        var mixed = new AbilityStep(AbilityMode.FirstReady,
            [new(SpellTargetKind.Cooldown, 76, "Gem"), new(SpellTargetKind.Item, 77, "Item")]);
        var withList = value with { Rules = [value.Rules[0], value.Rules[1] with { Key = mixed.Key }] };
        StandaloneButton? listResult = null;
        var listEditor = (OverlayButtonEditor)CreateEditor(theme, withList, false, 1, b => listResult = b);
        try
        {
            var recipient = Persona(listEditor);
            var initial = PriorityGroup(recipient);
            check(HoverNames(initial).SequenceEqual(["1 of 2 · Spell · Gem", "2 of 2 · Item · Item"]),
                "Mixed priorities keep their individual action types and hover names.");
            Press((C.Button)initial.Parent);
            Press(recipient.ChangeAbility);
            Layout(listEditor);
            var list = (AbilityStepEditor)recipient.AbilityPicker.Child;
            var navigator = Descendants(listEditor.PanelRoot).OfType<ButtonSequenceEditor>().Single();
            check(navigator.Recipients.Visibility == W.Visibility.Collapsed && navigator.PersonaTabs.Visibility == W.Visibility.Collapsed,
                "The priority editor temporarily uses the recipient pane.");
            GroupEditorTests.Screenshot(listEditor.PanelRoot, output + ".priority-editor.png");
            var controls = Descendants(list).OfType<C.Button>().ToArray();
            Press(controls.First(b => Equals(b.Content, "↓")));
            Press(controls.Single(b => Equals(b.Content, "Use step")));
            Layout(listEditor);
            check(navigator.Recipients.Visibility == W.Visibility.Visible && navigator.ContextTitle.Text.Contains("Shaman"),
                "Use step returns to the edited character and persona.");
            check(HoverNames(PriorityGroup(Persona(listEditor))).SequenceEqual(["1 of 2 · Item · Item", "2 of 2 · Spell · Gem"]),
                "Reordering refreshes both priority numbers and hover names.");
            var include = Descendants(navigator.Recipients).OfType<C.CheckBox>().Single(c => W.Automation.AutomationProperties.GetName(c) == "Include Birch");
            include.IsChecked = false;
            include.RaiseEvent(new W.RoutedEventArgs(C.Primitives.ButtonBase.ClickEvent, include));
            Click(listEditor, "Done");
            check(listResult?.DisabledCharacterIds is ["birch"] && listResult.Rules[0] == value.Rules[0] &&
                AbilityStep.Parse(listResult.Rules[1].Key)?.Entries.Select(e => e.Id).SequenceEqual([77, 76]) == true,
                "Editing priority order through the pencil editor preserves other recipients and commits one step.");
        }
        finally { listEditor.Close(); }
        // Exercise the real HWND-scoped WPF filter with messages raised only in
        // this fixture dispatcher. These messages never enter the OS input queue.
        StandaloneButton? recorded = null;
        var shown = (OverlayButtonEditor)CreateEditor(theme, value, false, 1, b => recorded = b);
        // The synthetic HWND messages below have no modifiers, independently
        // of the keyboard state inherited by a hidden desktop from Windows.
        shown.fixtureModifiers = I.ModifierKeys.None;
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
            var active = EditPersona(shown);
            Press(active.Record);
            bool Raise(nint hwnd, int message, int key, int scan)
            {
                var msg = new Interop.MSG { hwnd = hwnd, message = message, wParam = key, lParam = scan << 16 };
                return Interop.ComponentDispatcher.RaiseThreadMessage(ref msg);
            }
            Raise(otherHandle, 0x0100, 'X', InputKeys.Scan("X"));
            check(shown.Recording && active.Actions.Single().Chord == "Alt+3", "An unrelated window's message cannot update the selected overlay recipient.");
            nint editorHwnd = new Interop.WindowInteropHelper(shown).Handle;
            active.ChooseKey.IsOpen = true; shown.UpdateLayout(); active.ChooseKey.Key.Focus();
            check(!shown.Recording && !Raise(editorHwnd, 0x0100, 'H', InputKeys.Scan("H")) && active.Actions.Single().Chord == "Alt+3",
                "Typing in Choose a key stops recording and leaves the step unchanged.");
            Press(active.Record); active.ChooseKey.Key.Focus();
            check(!shown.Recording && active.Actions.Single().Chord == "Alt+3", "Recording started with the picker open stops when the picker takes focus.");
            active.ChooseKey.IsOpen = false; Press(active.Record);
            bool down = Raise(editorHwnd, 0x0100, 'Y', InputKeys.Scan("Y"));
            bool up = Raise(editorHwnd, 0x0101, 'Y', InputKeys.Scan("Y"));
            Click(shown, "Done");
            check(down && up && recorded?.Rules[1].Key == "Y" && recorded.Rules[1].Target == value.Rules[1].Target
                && recorded.Rules[0] == value.Rules[0] && !shown.IsVisible,
                $"A focused editor consumes its own key messages and saves the recorded shortcut only on the selected recipient. Down={down}, up={up}, saved={recorded?.Rules[1].Key}, visible={shown.IsVisible}, active={shown.IsActive}.");
        }
        finally { if (shown.IsVisible) shown.Close(); other.Close(); }
        TestIconGallery(theme, value, check, output);
    }
}
