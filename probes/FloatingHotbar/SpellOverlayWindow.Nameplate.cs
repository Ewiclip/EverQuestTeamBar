using W = System.Windows;
using C = System.Windows.Controls;
using M = System.Windows.Media;
namespace TeamBar;

internal sealed partial class SpellOverlayWindow
{
    private readonly C.Border nameplate = new() { CornerRadius = new(6), BorderThickness = new(1), Padding = new(10, 7, 10, 7) };
    private readonly C.Border classBadge = new() { CornerRadius = new(10), BorderThickness = new(1), Padding = new(8, 2, 8, 2),
        Margin = new(8, 0, 0, 0), VerticalAlignment = W.VerticalAlignment.Center };
    private readonly C.TextBlock classBadgeText = new() { FontSize = 11, FontWeight = W.FontWeights.Bold,
        VerticalAlignment = W.VerticalAlignment.Center, TextAlignment = W.TextAlignment.Center };
    private void InitializeNameplate()
    {
        var row = new C.Grid();
        row.ColumnDefinitions.Add(new() { Width = new(1, W.GridUnitType.Star) });
        row.ColumnDefinitions.Add(new() { Width = W.GridLength.Auto });
        heading.FontSize = 16; heading.FontWeight = W.FontWeights.SemiBold;
        heading.VerticalAlignment = W.VerticalAlignment.Center; heading.TextTrimming = W.TextTrimming.CharacterEllipsis;
        row.Children.Add(heading); classBadge.Child = classBadgeText;
        C.Grid.SetColumn(classBadge, 1); row.Children.Add(classBadge); nameplate.Child = row;
        UpdateNameplateTheme();
    }
    private void UpdateNameplateTheme()
    {
        nameplate.Background = Brush(theme.Button); nameplate.BorderBrush = Brush(theme.ButtonBorder);
        heading.Foreground = Brush(theme.Text); classBadgeText.Foreground = Brush(theme.Accent);
        var accent = (M.Color)M.ColorConverter.ConvertFromString(theme.Accent);
        classBadge.Background = new M.SolidColorBrush(M.Color.FromArgb(28, accent.R, accent.G, accent.B));
        classBadge.BorderBrush = new M.SolidColorBrush(M.Color.FromArgb(120, accent.R, accent.G, accent.B));
    }
    private void UpdateNameplate(SpellOverlayDefinition definition, SpellOverlayState state)
    {
        string? characterClass = state.CharacterClass ?? definition.PersonaClass;
        string badge = SpellColumnLayout.ClassBadge(characterClass);
        if (heading.Text != definition.Character || classBadgeText.Text != badge) measureNeeded = true;
        heading.Text = definition.Character; heading.ToolTip = definition.Character;
        classBadgeText.Text = badge; classBadge.ToolTip = characterClass ?? "Class unavailable";
        W.Automation.AutomationProperties.SetName(nameplate, definition.Character + " · " + (characterClass ?? "Class unavailable"));
        W.Automation.AutomationProperties.SetName(classBadge, characterClass ?? "Class unavailable");
    }
}
