using W = System.Windows;
using C = System.Windows.Controls;
using M = System.Windows.Media;
namespace TeamBar;

internal sealed partial class SpellOverlayWindow
{
    private readonly C.Border nameplate = new() { CornerRadius = new(6), BorderThickness = new(1) };
    private readonly CharacterNameplateResources nameplateResources = new();
    private readonly C.Border classBadge = new() { CornerRadius = new(10), BorderThickness = new(1), Padding = new(8, 2, 8, 2),
        Margin = new(8, 0, 0, 0), VerticalAlignment = W.VerticalAlignment.Center };
    private readonly C.TextBlock classBadgeText = new() { FontSize = 11, FontWeight = W.FontWeights.Bold,
        VerticalAlignment = W.VerticalAlignment.Center, TextAlignment = W.TextAlignment.Center };
    private void InitializeNameplate()
    {
        var row = new C.Grid { Margin = new(10, 7, 10, 7) };
        row.ColumnDefinitions.Add(new() { Width = new(1, W.GridUnitType.Star) });
        row.ColumnDefinitions.Add(new() { Width = W.GridLength.Auto });
        heading.FontSize = 16; heading.FontWeight = W.FontWeights.SemiBold;
        heading.VerticalAlignment = W.VerticalAlignment.Center; heading.TextTrimming = W.TextTrimming.CharacterEllipsis;
        row.Children.Add(heading); classBadge.Child = classBadgeText;
        C.Grid.SetColumn(classBadge, 1); row.Children.Add(classBadge);
        var plate = new C.Grid();
        plate.Children.Add(nameplateResources); plate.Children.Add(row); nameplate.Child = plate;
        InitializeCharacterFocus();
        UpdateNameplateTheme();
    }
    private void UpdateNameplateTheme()
    {
        nameplate.Background = Brush(theme.Button); nameplate.BorderBrush = Brush(theme.ButtonBorder);
        nameplateResources.SetTheme(theme);
        heading.Foreground = Brush(theme.Text); classBadgeText.Foreground = Brush(theme.Accent);
        UpdateCharacterFocusAppearance();
    }
    private void UpdateNameplate(SpellOverlayDefinition definition, SpellOverlayState state)
    {
        string? characterClass = state.CharacterClass ?? definition.PersonaClass;
        string badge = SpellColumnLayout.ClassBadge(characterClass);
        if (heading.Text != definition.Character || classBadgeText.Text != badge) measureNeeded = true;
        heading.Text = definition.Character;
        // Only the live class decides whether to draw mana. A saved persona is
        // useful for the badge while disconnected, but is not a resource reading.
        nameplateResources.SetValues(state.CharacterHealthPercent, state.CharacterManaPercent,
            state.CharacterEndurancePercent, state.CharacterClass);
        string resourceHint = nameplateResources.Description;
        heading.ToolTip = definition.Character + "\n" + resourceHint;
        nameplate.ToolTip = heading.ToolTip;
        if (classBadgeText.Text != badge)
        {
            classBadgeText.Text = badge;
            classBadgeText.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
            classBadge.Width = 2 * (classBadgeText.DesiredSize.Width + classBadge.Padding.Left + classBadge.Padding.Right
                + classBadge.BorderThickness.Left + classBadge.BorderThickness.Right);
        }
        characterBadgeClassName = characterClass ?? "Class unavailable";
        UpdateCharacterFocusAppearance();
        W.Automation.AutomationProperties.SetName(nameplate, definition.Character + " · " + (characterClass ?? "Class unavailable"));
        W.Automation.AutomationProperties.SetHelpText(nameplate, resourceHint);
        W.Automation.AutomationProperties.SetName(classBadge, characterClass ?? "Class unavailable");
    }
}
