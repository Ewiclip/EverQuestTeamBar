using C = System.Windows.Controls;
using W = System.Windows;
using A = System.Windows.Automation.AutomationProperties;

namespace TeamBar;

public partial class ButtonSequenceEditor
{
    private sealed record RecipientPage(CharacterProfile? Character, W.FrameworkElement Container,
        List<InlineSequenceRow> Rows)
    {
        internal string Key => Rows[0].Recipient.Id;
        internal string Name => Character?.Name ?? Rows[0].Recipient.Label;
    }
    private readonly List<RecipientPage> pages = [];
    internal IEnumerable<InlineSequenceRow> RecipientRows => pages.SelectMany(p => p.Rows);
    internal event Action<bool>? StepFocusChanged;
    private readonly Dictionary<string,string> lastTab = [];
    private readonly HashSet<string> disabled = new(StringComparer.OrdinalIgnoreCase);
    internal string[]? DisabledCharacterIds => disabled.Count == 0 ? null : disabled.Order().ToArray();
    private string? selectedPage;
    private bool showingAbility;

    private void ClickHeader_SizeChanged(object sender, W.SizeChangedEventArgs e)
    {
        bool wrap = e.NewSize.Width < 302;
        C.Grid.SetRow(RepeatSwitch, wrap ? 1 : 0);
        RepeatSwitch.HorizontalAlignment = wrap ? W.HorizontalAlignment.Left : W.HorizontalAlignment.Right;
        RepeatSwitch.Margin = wrap ? new(0,6,0,0) : new(0);
    }

    private void ClearNavigation()
    {
        selectedPage = null;
        lastTab.Clear();
        disabled.Clear();
        BeginNavigation();
    }

    private void BeginNavigation()
    {
        pages.Clear();
        Recipients.Children.Clear();
        PersonaTabs.Children.Clear();
        ContextTitle.Text = "";
        FocusStep(false);
    }

    private void FocusStep(bool active)
    {
        if (active == showingAbility) return;
        showingAbility = active;
        StepFocusChanged?.Invoke(active);
        ClickHeader.Visibility = active ? W.Visibility.Collapsed : W.Visibility.Visible;
        for (W.DependencyObject? node = this; node != null; node = W.Media.VisualTreeHelper.GetParent(node))
        {
            if (node is not ButtonSettingsEditor owner) continue;
            owner.FocusBehavior(active);
            break;
        }
    }

    private void AddNavigation(CharacterProfile? character, W.FrameworkElement container, List<InlineSequenceRow> views)
    {
        var page = new RecipientPage(character, container, views);
        pages.Add(page);
        if (!views.Any(v => v.Recipient.Id == lastTab.GetValueOrDefault(page.Key)))
            lastTab[page.Key] = (views.FirstOrDefault(v => v.EnabledKey.IsChecked == true) ?? views[0]).Recipient.Id;
    }

    internal void SelectPage(InlineSequenceRow view)
    {
        var page = pages.FirstOrDefault(p => p.Rows.Contains(view));
        if (page == null || selectedPage == page.Key && lastTab[page.Key] == view.Recipient.Id) return;
        CancelRecording?.Invoke();
        if (openSequence != view) openSequence?.CloseDetails();
        selectedPage = page.Key;
        lastTab[page.Key] = view.Recipient.Id;
        RenderNavigation();
    }

    private static string Short(string chord) => AbilityStep.Parse(chord)?.Summary ??
        TypeTextStep.Parse(chord)?.Summary ?? chord;

    // Checking enables a mapping. Clicking its name only changes the editor.
    private C.Border Tab(string label, bool selected, InlineSequenceRow row, C.CheckBox? toggle,
        string hint, bool persona = false)
    {
        var holder = new C.DockPanel();
        if (toggle != null)
        {
            if (toggle.Parent is C.Panel previous) previous.Children.Remove(toggle);
            toggle.SetResourceReference(StyleProperty, "FloatingToggle");
            toggle.VerticalAlignment = W.VerticalAlignment.Center;
            toggle.Margin = new(6,0,-6,0);
            holder.Children.Add(toggle);
        }
        var choose = new C.Button { Content = label, Padding = new(4,5,7,5), MinHeight = 30,
            FontSize = 12, FontWeight = selected ? W.FontWeights.SemiBold : W.FontWeights.Normal,
            Background = W.Media.Brushes.Transparent, BorderBrush = W.Media.Brushes.Transparent, ToolTip = hint };
        A.SetName(choose, label);
        choose.Click += (_, _) => SelectPage(row);
        holder.Children.Add(choose);
        var frame = new C.Border { Child = holder, Margin = new(0,2,3,0),
            CornerRadius = persona ? new(0) : new(5,5,0,0),
            BorderThickness = persona ? new(0,0,0,2) : new(1) };
        if (selected || !persona)
            frame.SetResourceReference(C.Border.BorderBrushProperty, selected ? "Accent" : "PanelLine");
        if (!persona) frame.SetResourceReference(C.Border.BackgroundProperty, selected ? "KeySurface" : "Field");
        return frame;
    }

    private void RenderNavigation()
    {
        if (pages.Count == 0) return;
        var current = pages.FirstOrDefault(p => p.Key == selectedPage)
            ?? pages.FirstOrDefault(p => p.Rows.Any(v => v.EnabledKey.IsChecked == true))
            ?? pages.FirstOrDefault(p => p.Character != null) ?? pages[0];
        selectedPage = current.Key;
        Recipients.Visibility = PersonaTabs.Visibility = showingAbility ? W.Visibility.Collapsed : W.Visibility.Visible;
        ContextTitle.Visibility = showingAbility ? W.Visibility.Visible : W.Visibility.Collapsed;
        Recipients.Children.Clear();
        PersonaTabs.Children.Clear();
        var button = new TeamButton(buttonId, "", Capture());
        foreach (var page in pages)
        {
            bool active = page == current;
            bool off = page.Character != null && disabled.Contains(page.Character.Id);
            var tab = page.Rows.First(v => v.Recipient.Id == lastTab[page.Key]);
            var summaryRow = tab.Actions.Length == 0 ? page.Rows.FirstOrDefault(v => v.Actions.Length > 0) ?? tab : tab;
            var first = summaryRow.Actions.FirstOrDefault();
            var status = off ? "Off" : first == null ? tab.SequenceStatus.Text :
                Short(first.Chord) + (summaryRow.Actions.Length > 1 ? $" +{summaryRow.Actions.Length - 1}" : "");
            string scope = page.Character == null ? "" : summaryRow.Label + " · ";
            if (status.Length == 0) status = tab.EnabledKey.IsChecked == true ? "Add steps" : "No steps";
            C.CheckBox? toggle = tab.Recipient == AllChoice ? tab.EnabledKey : null;
            if (page.Character is { } character)
            {
                var include = new C.CheckBox { IsChecked = !off && (page.Rows.Any(v => v.EnabledKey.IsChecked == true)
                    || rows.Any(r => r.Target == AllChoice) || team.Personas.Where(p => p.CharacterId == character.Id)
                        .Any(p => Routing.WinningRules(button, p).Length > 0)),
                    ToolTip = "Include " + page.Name + " in this button. Turning off keeps saved steps." };
                A.SetName(include, "Include " + page.Name);
                include.Click += (_, _) =>
                {
                    bool enable = include.IsChecked == true;
                    bool changed = enable ? disabled.Remove(character.Id) : disabled.Add(character.Id);
                    SelectPage(tab);
                    if (enable && !page.Rows.Any(v => v.Actions.Length > 0) && !rows.Any(r => r.Target == AllChoice)
                        && tab.SequenceStatus.Text is "" or "Off")
                    {
                        pendingRecipients.Add(tab.Recipient.Id);
                        tab.ShowAddKey(true);
                    }
                    RenderNavigation();
                    if (changed) Changed?.Invoke();
                };
                toggle = include;
            }
            Recipients.Children.Add(Tab(page.Name, active, tab, toggle, scope + status));
            page.Container.Visibility = active ? W.Visibility.Visible : W.Visibility.Collapsed;
            if (!active) continue;
            ContextTitle.Text = page.Name + (page.Character == null ? "" : "  ›  " + tab.Label)
                + (off ? "  ·  Off" : "");
            EditNotice.Text = off ? "Recipient off. Check " + page.Name + " to include these steps." :
                tab.EnabledKey.IsChecked == false && tab.EnabledKey.Visibility == W.Visibility.Visible ?
                $"Check {(tab.Recipient == AllChoice ? page.Name : tab.Label)} to add actions." : "";
            EditNotice.Visibility = !showingAbility && EditNotice.Text != "" ? W.Visibility.Visible : W.Visibility.Collapsed;
            foreach (var view in page.Rows)
            {
                bool selected = view == tab;
                view.Visibility = selected ? W.Visibility.Visible : W.Visibility.Collapsed;
                if (view.Parent is C.Border border) border.Visibility = view.Visibility;
                if (page.Character == null) continue;
                string hint = view.Actions.Length > 0 ? string.Join(" → ", view.Actions.Select(a => Short(a.Chord))) : view.SequenceStatus.Text;
                PersonaTabs.Children.Add(Tab(view.Label, selected, view, view.EnabledKey, hint, persona: true));
            }
        }
    }
}
