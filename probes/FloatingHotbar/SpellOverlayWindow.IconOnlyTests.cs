using W = System.Windows;
using C = System.Windows.Controls;
using M = System.Windows.Media;
namespace TeamBar;

internal sealed partial class SpellOverlayWindow
{
    internal static void TestIconOnlySpellButtons(Action<bool, string> check)
    {
        var (original, capture) = SpellOverlayTests.Fixture();
        SpellOverlayDefinition With(params OverlayButtonView[] views) => original with
        {
            Spells = original.Spells.Select((s, i) => s with { View = views[i], ClickKey = i == 1 ? "Alt+1" : null }).ToArray()
        };
        static bool Colored(M.Brush brush, string color) =>
            brush is M.SolidColorBrush solid && solid.Color == (M.Color)M.ColorConverter.ConvertFromString(color);
        var window = new SpellOverlayWindow(FloatingThemes.Presets[1]);
        try
        {
            var definition = With(OverlayButtonView.IconOnly, OverlayButtonView.IconOnly, OverlayButtonView.IconOnly, OverlayButtonView.SpellList);
            window.Render(definition, SpellOverlayRules.Evaluate(definition, capture));
            var packed = (C.Grid)window.body.Children[0];
            var run = packed.Children.OfType<C.WrapPanel>().Single();
            var cells = run.Children.OfType<C.Border>().ToArray();
            var list = packed.Children.OfType<C.Border>().Single();
            check(cells.Length == 3 && C.Grid.GetRow(run) == 0 && C.Grid.GetColumnSpan(run) == 3
                && C.Grid.GetRow(list) == 1 && C.Grid.GetColumnSpan(list) == 3,
                "Consecutive icon-only spells share one wrapping row, and a spell-list row follows on the next row.");
            var iconRows = window.rows.Where(p => !p.Key.Item3 && definition.Spells[p.Key.Item1 - 1].View == OverlayButtonView.IconOnly).ToArray();
            check(iconRows.Length == 3 && iconRows.All(p => p.Value.Time.Visibility == W.Visibility.Collapsed
                && ((C.Grid)p.Value.Border.Child).Children.OfType<C.StackPanel>().Single().Visibility == W.Visibility.Collapsed
                && p.Value.Icon.Visibility == W.Visibility.Visible),
                "Icon-only spells show the icon without a name, status text or timer.");
            var applied = window.rows[(1, 100, false)].Border; var missing = window.rows[(2, 101, false)].Border;
            check(Colored(applied.BorderBrush, AppliedBorder) && Colored(applied.Background, AppliedBackground)
                && Colored(missing.BorderBrush, "#BB5862") && Colored(missing.Background, "#531F29"),
                "An icon-only spell is green while it is on the target and red while it is missing.");
            check(missing.ToolTip?.ToString() == "Sample resistance debuff  [Alt + 1]" && applied.ToolTip?.ToString() == "Sample slow",
                "Icon-only tooltips keep the spell name and bracketed shortcut.");

            var faded = capture with { Buffs = capture.Buffs! with { Effects = capture.Buffs.Effects.Where(e => e.SpellId != 100).ToArray() } };
            window.Render(definition, SpellOverlayRules.Evaluate(definition, faded));
            applied = window.rows[(1, 100, false)].Border;
            check(Colored(applied.BorderBrush, "#BB5862") && Colored(applied.Background, "#531F29"),
                "An icon-only spell turns red when its effect leaves the target.");

            var mixed = With(OverlayButtonView.Compact, OverlayButtonView.IconOnly, OverlayButtonView.IconOnly, OverlayButtonView.SpellList);
            window.Render(mixed, SpellOverlayRules.Evaluate(mixed, capture));
            packed = (C.Grid)window.body.Children[0];
            run = packed.Children.OfType<C.WrapPanel>().Single();
            var borders = packed.Children.OfType<C.Border>().ToArray();
            check(borders.Length == 2 && C.Grid.GetRow(borders[0]) == 0 && C.Grid.GetColumnSpan(borders[0]) == 1
                && C.Grid.GetRow(run) == 1 && run.Children.Count == 2 && C.Grid.GetRow(borders[1]) == 2,
                "A compact spell keeps its own row before an icon-only run, and later rows stay below it.");
        }
        finally { window.Close(); }
    }
}
