using C = System.Windows.Controls;
using W = System.Windows;

namespace TeamBar;

// Both the configuration window and the pencil editor commit the entire
// step together. A half-edited list never replaces a working button.
internal sealed class AbilityStepEditor : C.StackPanel
{
    private readonly List<AbilityEntry> entries;
    private readonly C.StackPanel rows = new();
    private readonly C.Grid workspace = new();
    private readonly C.StackPanel library = new();
    private readonly C.StackPanel order = new();
    private readonly C.ScrollViewer orderScroll = new() { VerticalScrollBarVisibility = C.ScrollBarVisibility.Auto,
        MaxHeight = 274, HorizontalScrollBarVisibility = C.ScrollBarVisibility.Disabled };
    private readonly C.Button addMore, back;
    private bool exploring;
    private readonly C.ComboBox mode = new() { ItemsSource = new[] { "First ready", "First missing" } };
    private readonly C.ComboBox caster = new() { ItemsSource = new[] { "My casts", "Anyone’s casts" } };
    private readonly C.TextBox refresh = new() { Width = 56, MaxLength = 3, Margin = new(6,0,6,0) };
    private readonly C.TextBlock help = Label(""), problem = Label("");
    private readonly C.StackPanel conditions = new();
    private readonly ButtonCooldownFields picker;
    private readonly Action<C.Button, Action<string>> record;
    private readonly bool single;
    private SpellNames? names;
    private AbilitySnapshot? snapshot;
    private AbilityMode Mode => single ? AbilityMode.Single : mode.SelectedIndex == 1 ? AbilityMode.FirstMissing : AbilityMode.FirstReady;
    private sealed record Move(AbilityStepEditor Owner, int From);

    private static C.TextBlock Label(string text) => new() { Text = text, TextWrapping = W.TextWrapping.Wrap,
        VerticalAlignment = W.VerticalAlignment.Center, Margin = new(0,3,0,4) };
    private static C.Button Button(string text, Action action, string? hint = null)
    {
        var button = new C.Button { Content = text, MinHeight = 28, MinWidth = 27, Padding = new(6,3,6,3),
            Margin = new(2,1,0,1), ToolTip = hint ?? text };
        W.Automation.AutomationProperties.SetName(button, hint ?? text);
        button.Click += (_, _) => action();
        return button;
    }

    internal AbilityStepEditor(AbilityStep draft, string? recipient, Action<C.Button, Action<string>> record,
        Action<string> save, Action cancel, bool review)
    {
        this.record = record;
        entries = [.. draft.Entries];
        single = draft.Mode == AbilityMode.Single;
        var title = Label(single ? "Spell, AA or item" : "Priority list");
        title.SetResourceReference(C.TextBlock.ForegroundProperty, "Accent");
        title.FontWeight = W.FontWeights.SemiBold;
        Children.Add(title);
        mode.SelectedIndex = draft.Mode == AbilityMode.FirstMissing ? 1 : 0;
        caster.SelectedIndex = (int)draft.Caster;
        refresh.Text = draft.RefreshSeconds.ToString();
        W.Automation.AutomationProperties.SetName(mode, "Priority mode");
        W.Automation.AutomationProperties.SetName(caster, "Count effects from");
        W.Automation.AutomationProperties.SetName(refresh, "Refresh below seconds");
        var rules = new C.WrapPanel();
        mode.MinWidth = caster.MinWidth = 120;
        mode.Margin = caster.Margin = new(0,2,6,2);
        if (!single) rules.Children.Add(mode);
        conditions.Orientation = C.Orientation.Horizontal;
        rules.Children.Add(conditions);
        Children.Add(rules);
        help.SetResourceReference(C.TextBlock.ForegroundProperty, "Muted");
        help.FontSize = 12;
        Children.Add(help);
        conditions.Children.Add(caster);
        conditions.Children.Add(new C.WrapPanel { Children = { Label("Refresh"), refresh, Label("sec") } });
        workspace.ColumnDefinitions.Add(new());
        workspace.ColumnDefinitions.Add(new());
        orderScroll.Content = rows;
        order.Children.Add(orderScroll);
        addMore = Button(single ? "Change ability" : "+ Add ability", () => { exploring = true; picker!.Browse(); ArrangePanes(); });
        addMore.Margin = new(0,7,0,0);
        order.Children.Add(addMore);
        back = Button("‹ Back to list", () => { exploring = false; ArrangePanes(); });
        library.Children.Add(back);
        workspace.Children.Add(order);
        workspace.Children.Add(library);
        Children.Add(workspace);
        picker = new(recipient, true) { AddAbility = Add, OnCatalog = (live, installed) =>
        {
            snapshot = live;
            names = installed;
            if (Mode == AbilityMode.FirstMissing && entries.Count > 0) Render();
        } };
        if (review) picker.Load(null, _ => { }, true);
        library.Children.Add(picker);
        var note = Label("Automatic uses the EQ shortcut. For an unbound AA or item, Team Bar can type the command and press Enter if chat is clear.");
        note.SetResourceReference(C.TextBlock.ForegroundProperty, "Muted");
        note.FontSize = 12;
        library.Children.Add(note);
        problem.SetResourceReference(C.TextBlock.ForegroundProperty, "Error");
        Children.Add(problem);
        var done = Button("Use step", () =>
        {
            try
            {
                int seconds = 0;
                if (Mode == AbilityMode.FirstMissing && (!int.TryParse(refresh.Text, out seconds) || seconds is < 0 or > 600))
                    throw new InvalidDataException("Enter 0 to 600 seconds. Zero waits for the effect to expire.");
                save(new AbilityStep(Mode, entries.ToArray(), (SpellCasterKind)caster.SelectedIndex, seconds).Key);
            }
            catch (InvalidDataException e) { problem.Text = e.Message; }
        });
        done.SetResourceReference(StyleProperty, "Primary");
        Children.Add(new C.WrapPanel { Children = { done, Button("Cancel", cancel) } });
        mode.SelectionChanged += (_, _) => Render();
        workspace.SizeChanged += (_, e) => { if (e.WidthChanged) ArrangePanes(); };
        Render();
        if (entries.Count == 0 || Mode == AbilityMode.FirstMissing) picker.Browse();
    }

    private void ArrangePanes()
    {
        bool split = workspace.ActualWidth >= 570;
        order.Visibility = split || entries.Count > 0 && !exploring ? W.Visibility.Visible : W.Visibility.Collapsed;
        library.Visibility = split || entries.Count == 0 || exploring ? W.Visibility.Visible : W.Visibility.Collapsed;
        back.Visibility = !split && entries.Count > 0 ? W.Visibility.Visible : W.Visibility.Collapsed;
        addMore.Visibility = split ? W.Visibility.Collapsed : W.Visibility.Visible;
        order.Margin = split ? new(0,0,10,0) : new(0);
        C.Grid.SetColumn(library, split ? 1 : 0);
        C.Grid.SetColumnSpan(library, split ? 1 : 2);
        C.Grid.SetColumnSpan(order, split ? 1 : 2);
        if (split) picker.Browse();
    }

    private void Add(ButtonCooldown value, AbilitySnapshot live, SpellNames? installed)
    {
        if (!single && entries.Count >= AbilityStep.Limit) { problem.Text = "A list holds up to 24 abilities."; return; }
        if (entries.Any(e => e.Kind == value.Target && e.Id == value.Id)) { problem.Text = "Already selected."; return; }
        if (single) entries.Clear();
        names = installed;
        snapshot = live;
        var entry = new AbilityEntry(value.Target, value.Id, value.Name);
        if (!single && entry.Kind == SpellTargetKind.AlternateAbility && names != null)
        {
            var catalog = SpellOverlayClickRules.Catalog(names);
            lock (catalog)
                if (catalog.SlowEffect(entry.Watch) != null) entry = entry with { Slow = SlowTracking.Slow };
        }
        entries.Add(entry);
        exploring = false;
        Render();
        orderScroll.ScrollToBottom();
    }

    private void Render()
    {
        problem.Text = "";
        bool missing = Mode == AbilityMode.FirstMissing;
        conditions.Visibility = missing ? W.Visibility.Visible : W.Visibility.Collapsed;
        help.Text = single ? "Use this ability when ready." : missing
            ? "First ready ability with a missing or expiring NPC effect."
            : "First ready ability in order, once per press.";
        help.ToolTip = "Drag a name to reorder. If nothing qualifies, skip this recipient’s remaining steps for this pass.";
        ArrangePanes();
        rows.Children.Clear();
        for (int index = 0; index < entries.Count; index++) Row(index, missing);
    }

    private void Reorder(int from, int to)
    {
        if (AbilityStep.MoveEntry(entries, from, to)) Render();
    }

    private void Row(int i, bool missing)
    {
        var entry = entries[i];
        var panel = new C.StackPanel();
        var frame = new C.Border { CornerRadius = new(5), BorderThickness = new(1), Padding = new(6),
            Margin = new(0,4,0,0), Child = panel, AllowDrop = !single };
        frame.SetResourceReference(C.Border.BorderBrushProperty, "Line");
        rows.Children.Add(frame);
        var heading = new C.DockPanel();
        var tools = new C.WrapPanel();
        C.DockPanel.SetDock(tools, C.Dock.Right);
        if (!single)
        {
            var up = Button("↑", () => Reorder(i, i-1), "Move earlier"); up.IsEnabled = i > 0; tools.Children.Add(up);
            var down = Button("↓", () => Reorder(i, i+1), "Move later"); down.IsEnabled = i+1 < entries.Count; tools.Children.Add(down);
        }
        tools.Children.Add(Button("×", () => { entries.RemoveAt(i); Render(); }, "Remove " + entry.Name));
        var title = Label((single ? "" : $"{i+1}. ") + entry.Name);
        title.FontWeight = W.FontWeights.SemiBold;
        heading.Children.Add(tools); heading.Children.Add(title); panel.Children.Add(heading);
        if (!single)
        {
            title.Cursor = System.Windows.Input.Cursors.SizeAll;
            W.Point? start = null;
            title.PreviewMouseLeftButtonDown += (_, e) => start = e.GetPosition(this);
            title.MouseMove += (_, e) =>
            {
                if (e.LeftButton != System.Windows.Input.MouseButtonState.Pressed) { start = null; return; }
                if (start is not { } origin || (origin - e.GetPosition(this)).Length < 5) return;
                start = null;
                W.DragDrop.DoDragDrop(title, new W.DataObject(typeof(Move), new Move(this, i)), W.DragDropEffects.Move);
            };
            frame.Drop += (_, e) =>
            {
                if (e.Data.GetData(typeof(Move)) is Move drag && drag.Owner == this)
                { Reorder(drag.From, i); e.Handled = true; }
            };
        }
        var options = new C.Expander { Header = entry.Label + " · " + (entry.ManualKey ?? "Automatic") };
        options.SetResourceReference(C.Control.ForegroundProperty, "Text");
        var body = new C.StackPanel();
        options.Content = body;
        panel.Children.Add(options);
        var manual = new C.Button { Content = "Record key", Padding = new(6,3,6,3) };
        manual.Click += (_, _) => record(manual, key =>
        {
            if (i >= entries.Count || entries[i].Kind != entry.Kind || entries[i].Id != entry.Id) return;
            entries[i] = entries[i] with { ManualKey = key }; Render();
        });
        body.Children.Add(new C.WrapPanel { Children = { manual, Button("Automatic", () =>
            { entries[i] = entries[i] with { ManualKey = null }; Render(); }) } });
        if (!missing) return;
        bool slow = entry.Slow != null, bleed = entry.Slow == SlowTracking.LanguidBite;
        if (names != null && entry.Kind != SpellTargetKind.Item)
        {
            var catalog = SpellOverlayClickRules.Catalog(names);
            lock (catalog)
            {
                slow |= catalog.SlowEffect(entry.Watch) != null;
                bleed |= slow && snapshot?.HasLanguidBite == true && catalog.LanguidBiteEffect() != null;
            }
        }
        if (slow)
        {
            var choices = new C.WrapPanel();
            choices.Children.Add(Button("Slow", () => { entries[i] = entries[i] with { Slow = SlowTracking.Slow, Effect = null }; Render(); }));
            if (bleed) choices.Children.Add(Button("Languid Bite", () =>
                { entries[i] = entries[i] with { Slow = SlowTracking.LanguidBite, Effect = null }; Render(); }));
            body.Children.Add(choices);
        }
        bool required = entry.Kind != SpellTargetKind.Cooldown && entry.Slow == null && entry.Effect == null;
        options.IsExpanded = required;
        var tracked = Label("");
        body.Children.Add(tracked);
        void Update()
        {
            var selected = entries[i];
            tracked.Text = selected.Effect?.Name ?? (selected.Slow switch
            {
                SlowTracking.LanguidBite => "Languid Bite Bleed", SlowTracking.Slow => "Slow",
                _ => entry.Kind == SpellTargetKind.Cooldown ? "Automatic spell effects" : "Choose a target effect"
            });
            tracked.SetResourceReference(C.TextBlock.ForegroundProperty, "Muted");
        }
        Update();
        var effects = new TrackedEffectFields();
        effects.Load(entry.Effect, () => (names ?? SpellNameCatalog.ReadForClient(null)).Names,
            e => { entries[i] = entries[i] with { Effect = e, Slow = e == null ? entry.Slow : null }; Update(); });
        body.Children.Add(effects);
    }
}
