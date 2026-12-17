using C = System.Windows.Controls;
using I = System.Windows.Input;
using Interop = System.Windows.Interop;
using W = System.Windows;

namespace TeamBar;

public partial class SetupWindow
{
    private readonly HashSet<int> shortcutRecordedKeys = [];
    private (ShortcutChoice Choice, C.Button Button, Action? Restore)? shortcutRecording;
    internal bool IsRecordingKeyboardShortcut => shortcutRecording is not null || shortcutRecordedKeys.Count > 0;

    private void InitializeKeyboardShortcuts()
    {
        Interop.ComponentDispatcher.ThreadFilterMessage += FilterShortcutRecording;
        Deactivated += (_, _) => { StopShortcutRecording(); shortcutRecordedKeys.Clear(); };
        Closed += (_, _) => Interop.ComponentDispatcher.ThreadFilterMessage -= FilterShortcutRecording;
        try { if (!review) TeamBarApplication.Current?.SetKeyboardBindings(settings.KeyboardBindings); }
        catch (System.ComponentModel.Win32Exception error) { ShortcutStatus.Text = error.Message; }
    }

    private void ShortcutPreferences_Click(object sender, W.RoutedEventArgs e)
    {
        FlushAutoSave();
        ShowPreferencePage(PreferencePage.Shortcuts);
        try
        {
            settings = settingsStore.Load();
            ShowKeyboardShortcutStatus(TeamBarApplication.Current?.KeyboardShortcutStatus ?? "Configure keyboard shortcuts");
            ShowFollowShortcutStatus(TeamBarApplication.Current?.FollowStatus ?? "");
            ShowShortcutRows();
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException)
        { SettingsFeedback.Text = error.Message; }
    }

    internal void ShowKeyboardShortcutStatus(string status) => ShortcutStatus.Text = status;

    internal void ShowFollowShortcutStatus(string status)
    {
        FollowShortcutStatus.Text = status;
        FollowShortcutStatus.Visibility = status.Length == 0 ? W.Visibility.Collapsed : W.Visibility.Visible;
    }

    private async void RefreshFollow_Click(object sender, W.RoutedEventArgs e)
    {
        await RefreshClients(background: true);
        if (!closed && ShortcutPreferencePanel.IsVisible) ShowFollowRows();
    }

    private void ShowShortcutRows()
    {
        StopShortcutRecording();
        ShortcutRows.Children.Clear();
        FollowTrigger.Children.Clear();
        foreach (var choice in KeyboardShortcuts.PageChoices)
            AddKeyRow(choice.Id == KeyboardShortcuts.FollowSender ? FollowTrigger : ShortcutRows, choice);
        ShowFollowRows();
    }

    private sealed record FollowDisplay(string Character, string Class, string Name, string Caption,
        string Bar, string Position, string? Key, string Source, string? Issue)
    {
        internal static FollowDisplay For(CharacterIdentity character, FollowHotbutton detected, string? manual)
        {
            var slot = detected.Slot;
            string caption = slot is { Lines: > 1 } ? $"Runs all {slot.Lines} lines" : "";
            if (slot is not null && detected.SocialName is { } social && social != slot.Label)
                caption = string.IsNullOrEmpty(caption) ? $"Social · {social}" : $"{social} · {caption}";
            string source = manual is null ? "" : "Manual override";
            if (manual is not null && detected.Key is not null && detected.Key != manual)
                source += $"\nEQ · {detected.Key}";
            return new(character.Name, character.Class, slot?.Label ?? detected.SocialName ?? "—", caption,
                slot is null ? "—" : $"Hotbar {slot.Bar}", slot is null ? "" : $"Page {slot.Page} · Button {slot.Button}",
                manual ?? detected.Key, source, detected.Key is null && manual is null ? detected.Detail : null);
        }
    }

    private void ShowFollowRows()
    {
        if (shortcutRecording is { } recording && KeyboardShortcuts.IsFollowKey(recording.Choice.Id))
            StopShortcutRecording();
        var expanded = FollowKeyRows.Children.OfType<PersonaKeyAccordion>().Where(row => row.IsExpanded)
            .Select(row => row.Character).ToHashSet(StringComparer.OrdinalIgnoreCase);
        FollowKeyRows.Children.Clear();
        var connected = clients.Select(c => c.Client).Concat(AppInputSession.Current?.ShortcutClients ?? [])
            .Where(c => !c.UserAssigned).DistinctBy(c => c.ProcessId).ToArray();
        FollowDetections.ItemsSource = connected.OrderBy(c => c.Character.Name)
            .Select(c => FollowDisplay.For(c.Character, FollowHotbutton.Find(c),
                KeyboardShortcuts.FollowKey(settings.KeyboardBindings, c.Character))).ToArray();
        var known = connected.Select(c => (c.Character.Name, Class: (string?)c.Character.Class));
        var profiles = team.Characters.SelectMany(character =>
            team.Personas.Where(p => p.CharacterId == character.Id).Select(p => p.Class).Append(null)
                .Select(persona => (character.Name, Class: persona)));
        var saved = settings.KeyboardBindings.Where(b => KeyboardShortcuts.IsFollowKey(b.Action))
            .Select(b => b.Action.Split(':')).Where(parts => parts.Length == 3)
            .Select(parts => (Name: parts[1], Class: parts[2] == "*" ? null : parts[2]));
        foreach (var character in known.Concat(profiles).Concat(saved).GroupBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
                     .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase))
        {
            string name = character.Key;
            ShortcutChoice Choice(string? persona) => new(KeyboardShortcuts.FollowKeyId(name, persona),
                name + " · " + (persona ?? "Any class"));
            FollowKeyRows.Children.Add(new PersonaKeyAccordion(name, character.Select(c => c.Class).OfType<string>(),
                persona => settings.KeyboardBindings.FirstOrDefault(b => b.Action == Choice(persona).Id)?.Chord,
                (persona, button, restore) => RecordShortcut(Choice(persona), button, restore),
                persona => SaveKeyboardShortcut(Choice(persona), ""), "Automatic")
                { IsExpanded = expanded.Contains(name) });
        }
        if (FollowKeyRows.Children.Count == 0)
            FollowKeyRows.Children.Add(new C.TextBlock { Text = "Connect characters in Hot Keys to assign their Follow keys." });
    }

    private void AddKeyRow(C.StackPanel panel, ShortcutChoice choice)
    {
        var binding = settings.KeyboardBindings.SingleOrDefault(b => b.Action == choice.Id);
        var row = new C.DockPanel { Margin = new(0, 0, 0, 6) };
        var clear = new C.Button { Content = "Clear", IsEnabled = binding is not null, Margin = new(8, 0, 0, 0),
            MinHeight = 32, Padding = new(15, 5, 15, 5) };
        C.DockPanel.SetDock(clear, C.Dock.Right);
        clear.Click += (_, _) => SaveKeyboardShortcut(choice, "");
        row.Children.Add(clear);
        var key = new C.Button { Content = binding?.Chord ?? "Record", MinWidth = 125, MinHeight = 32, Padding = new(15, 5, 15, 5) };
        C.DockPanel.SetDock(key, C.Dock.Right);
        key.Click += (_, _) => RecordShortcut(choice, key);
        W.Automation.AutomationProperties.SetName(key, "Record " + choice.Label);
        W.Automation.AutomationProperties.SetName(clear, "Clear " + choice.Label);
        row.Children.Add(key);
        var description = new C.StackPanel { VerticalAlignment = W.VerticalAlignment.Center, Margin = new(0, 0, 12, 0) };
        var label = new C.TextBlock { Text = choice.Label, TextWrapping = W.TextWrapping.Wrap };
        if (choice.Id == KeyboardShortcuts.FollowSender)
        {
            label.FontSize = 18;
            label.FontWeight = W.FontWeights.SemiBold;
            label.SetResourceReference(C.TextBlock.ForegroundProperty, "Accent");
        }
        description.Children.Add(label);
        row.Children.Add(description);
        panel.Children.Add(row);
    }

    private void RecordShortcut(ShortcutChoice choice, C.Button button, Action? restore = null)
    {
        bool cancel = shortcutRecording?.Button == button;
        StopShortcutRecording();
        if (cancel) return;
        shortcutRecording = (choice, button, restore);
        button.IsVisibleChanged += RecordingVisibilityChanged;
        button.Content = "Press shortcut…";
        button.Focus();
    }

    private void RecordingVisibilityChanged(object sender, W.DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is false) StopShortcutRecording();
    }

    private void StopShortcutRecording()
    {
        if (shortcutRecording is not { } recording) return;
        shortcutRecording = null;
        recording.Button.IsVisibleChanged -= RecordingVisibilityChanged;
        recording.Button.Content = settings.KeyboardBindings.SingleOrDefault(b => b.Action == recording.Choice.Id)?.Chord ?? "Record";
        recording.Restore?.Invoke();
    }

    private void FilterShortcutRecording(ref Interop.MSG message, ref bool handled)
    {
        if (handled || !IsActive || !IsRecordingKeyboardShortcut ||
            message.hwnd != new Interop.WindowInteropHelper(this).Handle) return;
        if (message.message is not (0x100 or 0x101 or 0x104 or 0x105)) return;
        long detail = message.lParam.ToInt64();
        int scan = (int)(detail >> 16 & 255);
        if ((detail & (1L << 24)) != 0) scan |= 128;
        if (message.message is 0x101 or 0x105)
        {
            handled = shortcutRecordedKeys.Remove(scan) || shortcutRecording is not null;
            return;
        }
        if (shortcutRecording is not { } recording) { handled = shortcutRecordedKeys.Contains(scan); return; }
        handled = true;
        shortcutRecordedKeys.Add(scan);
        int vk = (int)message.wParam;
        if (vk is 0x10 or 0x11 or 0x12 or >= 0xa0 and <= 0xa5 || (detail & (1L << 30)) != 0) return;
        var mods = I.Keyboard.Modifiers;
        if (!KeyboardShortcuts.KeysByScan.TryGetValue(scan, out var key) || mods.HasFlag(I.ModifierKeys.Windows))
        { SettingsFeedback.Text = "Choose a supported key with Ctrl, Alt, or Shift as needed."; return; }
        int mask = (mods.HasFlag(I.ModifierKeys.Shift) ? 1 : 0) | (mods.HasFlag(I.ModifierKeys.Control) ? 2 : 0)
            | (mods.HasFlag(I.ModifierKeys.Alt) ? 4 : 0);
        StopShortcutRecording();
        SaveKeyboardShortcut(recording.Choice, SpellOverlayKey.Format(key, mask));
    }

    private void SaveKeyboardShortcut(ShortcutChoice choice, string chord)
    {
        try
        {
            string prefix = KeyboardShortcuts.ProfilePrefix(profilePath);
            var bindings = settingsStore.UpdateKeyboardBindings(existing => KeyboardShortcuts.Change(
                existing, prefix, new(choice.Id, chord), KeyboardShortcuts.PageChoices));
            settings = settings with { KeyboardBindings = bindings };
            if (!review) TeamBarApplication.Current?.SetKeyboardBindings(bindings);
            SettingsState.Text = "Shortcut saved";
            SettingsState.SetResourceReference(C.TextBlock.ForegroundProperty, "Success");
            SettingsFeedback.Text = "";
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or
            System.Text.Json.JsonException or System.ComponentModel.Win32Exception)
        {
            SettingsState.Text = "Check the shortcut";
            SettingsState.SetResourceReference(C.TextBlock.ForegroundProperty, "Error");
            SettingsFeedback.Text = error.Message;
        }
        ShowShortcutRows();
    }
}
