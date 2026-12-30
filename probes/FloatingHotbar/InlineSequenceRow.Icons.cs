using System.Windows.Automation;
using System.Windows.Data;
using C = System.Windows.Controls;
using W = System.Windows;
using M = System.Windows.Media;

namespace TeamBar;

// Only key captions are optional. Include the other tiles, delays, status and
// add button in the fit decision, and let WrapPanel wrap even the icons if needed.
public sealed class SequenceActionStrip : C.WrapPanel
{
    protected override W.Size MeasureOverride(W.Size constraint)
    {
        var measured = base.MeasureOverride(constraint);
        double fullWidth = 0;
        foreach (W.UIElement tile in InternalChildren)
        {
            if (tile.Visibility == W.Visibility.Collapsed) continue;
            fullWidth += tile.DesiredSize.Width;
            if (Keyboard(tile) is { } key) fullWidth += key.HiddenWidth;
        }
        bool compact = fullWidth > constraint.Width;
        bool changed = false;
        foreach (W.UIElement tile in InternalChildren)
            if (Keyboard(tile) is { } key) changed |= key.SetCompact(compact);
        return changed ? base.MeasureOverride(constraint) : measured;
    }

    private static KeyboardGraphic? Keyboard(W.UIElement tile) => tile switch
    {
        C.Border { Child: C.Button { Content: KeyboardGraphic key } } => key,
        C.Border { Child: KeyboardGraphic key } => key,
        _ => null
    };
}

internal sealed class KeyboardGraphic : C.StackPanel
{
    // A horizontal stack measures even a hidden caption at its natural width.
    // This lets the row expand again without toggling the text on every layout.
    private W.UIElement Caption => Children[1];
    internal double HiddenWidth => Caption.Visibility == W.Visibility.Hidden ? Caption.DesiredSize.Width : 0;

    internal bool SetCompact(bool compact)
    {
        var visibility = compact ? W.Visibility.Hidden : W.Visibility.Visible;
        if (Caption.Visibility == visibility) return false;
        Caption.Visibility = visibility;
        Width = compact ? Children[0].DesiredSize.Width : double.NaN;
        return true;
    }
}

public partial class InlineSequenceRow
{
    private readonly Dictionary<(RuleRow, string), Action> redraw = [];
    private void RedrawIcon(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (sender is RuleRow row && e.PropertyName is { } name && redraw.TryGetValue((row, name), out var paint)) paint();
    }

    private sealed record Symbol(string Glyph, string Title, string Badge = "", string? Detail = null,
        bool Keyboard = false, AbilityStep? Priority = null);

    private static string AbilityGlyph(AbilityEntry entry) => entry.Kind switch
    {
        SpellTargetKind.Item => "\uE7B8",
        SpellTargetKind.AlternateAbility => "\uE945",
        _ => "\uE736" // Open book
    };

    private static Symbol Describe(string chord)
    {
        if (AbilityStep.Parse(chord) is { } ability)
        {
            if (ability.Mode != AbilityMode.Single)
                return new("", ability.Summary, Priority: ability);
            var first = ability.Entries[0];
            return new(AbilityGlyph(first),
                $"{first.Label} · {first.Name}", "", first.ManualKey ?? "Automatic shortcut");
        }
        if (TypeTextStep.Parse(chord) is { } typed)
            return new("\uE8D2", typed.PressEnter ? "Type text and press Enter" : "Type text", "", typed.Text);
        if (MemberTarget.Name(chord) is { } name) return new("\uE77B", "Target " + name);
        if (HotbarPageStep.Parse(chord) is { } page) return new("\uE8A5", chord, page.Page.ToString());
        if (HotbarButtonStep.Parse(chord) is { } key) return new("\uECA5", chord, key.Button.ToString());
        return new("\uE765", "Press " + chord, chord, Keyboard: true);
    }

    private static C.WrapPanel PriorityGraphic(AbilityStep priority, bool inherited)
    {
        var group = new C.WrapPanel { VerticalAlignment = W.VerticalAlignment.Center };
        if (!inherited)
        {
            var grip = new C.TextBlock { Text = "⠿", FontSize = 16, Padding = new(2,2,4,2),
                Cursor = System.Windows.Input.Cursors.SizeAll, VerticalAlignment = W.VerticalAlignment.Center };
            grip.SetResourceReference(ForegroundProperty, "Muted");
            SetHint(grip, "Drag to move the entire list", "Move priority list");
            group.Children.Add(grip);
        }
        for (int i = 0; i < priority.Entries.Length; i++)
        {
            var entry = priority.Entries[i];
            var row = new C.StackPanel { Orientation = C.Orientation.Horizontal, IsHitTestVisible = false };
            var number = new C.TextBlock { Text = (i + 1).ToString(), FontSize = 11, FontWeight = W.FontWeights.SemiBold,
                VerticalAlignment = W.VerticalAlignment.Center, Margin = new(0,0,3,0) };
            number.SetResourceReference(ForegroundProperty, inherited ? "Muted" : "Accent");
            row.Children.Add(number);
            row.Children.Add(Graphic(new(AbilityGlyph(entry), entry.Name), inherited));

            // A tile is an individual drag source. Clicks still edit the whole step.
            var tile = new C.Border { Child = row, Padding = new(4,1,4,1), MinHeight = 24, CornerRadius = new(4),
                Background = M.Brushes.Transparent };
            tile.MouseEnter += (_, _) => tile.SetResourceReference(C.Border.BackgroundProperty, "HoverSurface");
            tile.MouseLeave += (_, _) => tile.Background = M.Brushes.Transparent;
            string detail = $"{i + 1} of {priority.Entries.Length} · {entry.Label} · {entry.Name}";
            SetHint(tile, detail, detail);
            group.Children.Add(tile);
        }
        return group;
    }

    private static C.StackPanel Graphic(Symbol symbol, bool inherited)
    {
        C.StackPanel panel = symbol.Keyboard ? new KeyboardGraphic() : new C.StackPanel();
        panel.Orientation = C.Orientation.Horizontal;
        panel.VerticalAlignment = W.VerticalAlignment.Center;
        panel.HorizontalAlignment = W.HorizontalAlignment.Center;
        var icon = new C.TextBlock { FontFamily = new("Segoe MDL2 Assets"), FontSize = 16, Text = symbol.Glyph,
            VerticalAlignment = W.VerticalAlignment.Center };
        icon.SetResourceReference(ForegroundProperty, inherited ? "Muted" : "Accent");
        panel.Children.Add(icon);
        if (symbol.Keyboard || symbol.Badge.Length > 0)
        {
            var badge = new C.TextBlock { Text = symbol.Badge, TextWrapping = W.TextWrapping.NoWrap, Margin = new(4,0,0,0), FontSize = 11,
                FontWeight = W.FontWeights.SemiBold, VerticalAlignment = W.VerticalAlignment.Center };
            badge.SetResourceReference(ForegroundProperty, inherited ? "Muted" : "Text");
            panel.Children.Add(badge);
        }
        return panel;
    }

    private C.Border Chip(bool inherited, Action click)
    {
        var frame = new C.Border { CornerRadius = new(6), Margin = new(0,2,5,2), Padding = new(0), MinHeight = 34 };
        if (inherited)
        {
            frame.BorderThickness = new(1);
            frame.Padding = new(8,4,8,4);
            frame.SetResourceReference(C.Border.BackgroundProperty, "Field");
            frame.SetResourceReference(C.Border.BorderBrushProperty, "PanelLine");
        }
        else
        {
            var button = new C.Button { Padding = new(8,4,8,4), MinWidth = 34, MinHeight = 34 };
            button.SetResourceReference(BackgroundProperty, "KeySurface");
            button.SetResourceReference(BorderBrushProperty, "KeyBorder");
            button.Click += (_, _) => click();
            frame.Child = button;
        }
        return frame;
    }

    private static void SetIcon(C.Border frame, Symbol symbol, string name)
    {
        var button = frame.Child as C.Button;
        W.FrameworkElement content;
        if (symbol.Priority is { } priority)
        {
            content = PriorityGraphic(priority, button == null);
            if (button != null)
            {
                button.Padding = new(4,3,4,3);
                button.SetResourceReference(BorderBrushProperty, "Accent");
            }
        }
        else content = Graphic(symbol, button == null);
        var host = (W.FrameworkElement?)button ?? frame;
        if (button != null) button.Content = content;
        else frame.Child = content;
        var description = symbol.Title + (symbol.Detail == null ? "" : "\n" + symbol.Detail);
        var accessible = name + " · " + description;
        if (symbol.Priority != null)
            accessible += " · " + string.Join(", ", symbol.Priority.Entries.Select((e,i) => $"{i+1}. {e.Name}"));
        SetHint(host, description, accessible);
    }

    private static void SetHint(W.FrameworkElement host, string description, string accessible)
    {
        // The pencil editor styles TextBlocks for a dark surface. Use the
        // tooltip's own foreground so a light Windows popup stays legible.
        var tip = new C.TextBlock { Style = null, Text = description, MaxWidth = 320, TextWrapping = W.TextWrapping.Wrap };
        tip.SetBinding(C.TextBlock.ForegroundProperty, new System.Windows.Data.Binding(nameof(C.ToolTip.Foreground))
            { RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(C.ToolTip), 1) });
        host.ToolTip = tip;
        C.ToolTipService.SetInitialShowDelay(host, 250);
        AutomationProperties.SetName(host, accessible);
    }

    private C.Border ActionIcon(RuleRow step, int index, bool inherited)
    {
        var frame = Chip(inherited, () => Edit(step));
        if (!inherited)
        {
            frame.Name = "MappingRule";
            frame.DataContext = step;
            frame.SetResourceReference(StyleProperty, "SequenceStepBorder");
        }
        string name = $"{(inherited ? "Inherited" : "Edit")} {Recipient.Label} step {index + 1}";
        void Paint()
        {
            var symbol = Describe(step.Chord);
            SetIcon(frame, symbol, name);
            if (Editing == step) StepName.Text = symbol.Title;
        }
        Paint();
        redraw[(step, nameof(step.Chord))] = Paint;
        System.ComponentModel.PropertyChangedEventManager.AddHandler(step, RedrawIcon, nameof(step.Chord));
        return frame;
    }

    // A wait is a separate editable tile. Keep the saved millisecond value on
    // its preceding action so it still starts after confirmation or the last typed key.
    private C.Border DelayIcon(RuleRow step, int index, bool inherited)
    {
        var frame = Chip(inherited, () => EditDelay(step));
        if (!inherited) frame.Tag = step;
        void Paint()
        {
            int ms = step.PauseAfterMilliseconds;
            frame.Visibility = ms == 0 ? W.Visibility.Collapsed : W.Visibility.Visible;
            if (ms == 0) return;
            string duration = ms < 0 ? "Check delay" : ActionSequenceSettings.FormatPauseSeconds(ms) + " s";
            SetIcon(frame, new("\uE823", $"Delay · {duration}", duration), $"Delay after step {index + 1}");
        }
        Paint();
        redraw[(step, nameof(step.PauseSeconds))] = Paint;
        System.ComponentModel.PropertyChangedEventManager.AddHandler(step, RedrawIcon, nameof(step.PauseSeconds));
        return frame;
    }

    internal void EditDelay(RuleRow row)
    {
        CloseDetails();
        OpeningDetails?.Invoke(this);
        DelayPosition.ItemsSource = Actions.Select((a,i) => $"{i + 1}. {Describe(a.Chord).Title}").ToArray();
        DelayPicker.Visibility = W.Visibility.Visible;
        DelayPosition.SelectedIndex = Array.IndexOf(Actions, row);
        DelayPicker.BringIntoView();
        Pause.Focus();
        Pause.SelectAll();
    }

    private void BindDelay(RuleRow row)
    {
        Pause.SetBinding(C.TextBox.TextProperty, new System.Windows.Data.Binding(nameof(RuleRow.PauseSeconds))
            { Source = row, Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
    }
}
