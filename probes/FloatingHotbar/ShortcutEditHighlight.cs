using C = System.Windows.Controls;
using M = System.Windows.Media;
using W = System.Windows;
using System.Windows.Media.Effects;

namespace TeamBar;

internal static class ShortcutEditHighlight
{
    // Same steady rim, bright gold, and amber halo as a favorited DKP item.
    internal static readonly M.Color Rim = M.Color.FromRgb(0xFF, 0xE5, 0x8F);
    internal static readonly M.Color Gold = M.Color.FromRgb(0xF3, 0xCC, 0x49);
    internal static readonly M.Color Amber = M.Color.FromRgb(0xDA, 0xA4, 0x1B);
    internal static readonly M.SolidColorBrush GoldBrush = FrozenBrush(Gold);
    private static readonly M.SolidColorBrush rimBrush = FrozenBrush(Rim);
    private static readonly DropShadowEffect glow = CreateGlow();

    internal static void Apply(C.Border outline, W.UIElement? badge = null)
    {
        outline.BorderBrush = rimBrush;
        outline.BorderThickness = new(2);
        outline.Effect = glow;
        outline.IsHitTestVisible = false;
        var inside = new C.Grid();
        var ring = new C.Border
        {
            BorderBrush = GoldBrush, BorderThickness = new(1), CornerRadius = new(Math.Max(0, outline.CornerRadius.TopLeft - 2))
        };
        inside.Children.Add(ring);
        if (badge is not null) inside.Children.Add(badge);
        outline.Child = inside;
    }

    private static M.SolidColorBrush FrozenBrush(M.Color color)
    {
        var brush = new M.SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static DropShadowEffect CreateGlow()
    {
        var shadow = new DropShadowEffect { Color = Amber, BlurRadius = 9, ShadowDepth = 0, Opacity = 0.95 };
        shadow.Freeze();
        return shadow;
    }
}
