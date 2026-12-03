using W = System.Windows;
using C = System.Windows.Controls;
namespace TeamBar;

internal sealed partial class SpellOverlayWindow
{
    private readonly C.Grid targetHealth = new() { Height = 18, Margin = new(0, 0, 0, 10) };
    private readonly C.ProgressBar targetHealthFill = new() { Minimum = 0, Maximum = 100, IsHitTestVisible = false };
    private readonly C.TextBlock targetHealthText = new() { FontSize = 11, HorizontalAlignment = W.HorizontalAlignment.Center, VerticalAlignment = W.VerticalAlignment.Center, IsHitTestVisible = false };
    internal Action<string, int, SpellTargetKind>? OpenSpellSettings;
    private void InitializeTargetHealth()
    { targetHealth.Children.Add(targetHealthFill); targetHealth.Children.Add(targetHealthText); }
    private void UpdateTargetHealth(SpellOverlayDefinition definition, SpellOverlayState state)
    {
        var visibility = definition.ShowTargetHealth ? W.Visibility.Visible : W.Visibility.Collapsed;
        if (targetHealth.Visibility != visibility) { targetHealth.Visibility = visibility; measureNeeded = true; }
        double? hp = state.TargetHealthPercent is >= 0 and <= 100 ? state.TargetHealthPercent : null;
        targetHealthFill.Value = hp ?? 0;
        targetHealthFill.Foreground = Brush(hp is < 25 ? "#D3656C" : theme.Accent);
        targetHealthFill.Background = Brush(theme.Button); targetHealthFill.BorderThickness = new(0);
        targetHealthText.Foreground = Brush(theme.Text);
        targetHealthText.Background = Brush(theme.Bar); targetHealthText.Padding = new(4, 0, 4, 0);
        targetHealthText.Text = hp is { } value ? $"{value:0}% HP" : "HP unavailable";
        targetHealth.ToolTip = hp is null ? "A verified target HP reading is not available." : "Current target health";
    }
}
