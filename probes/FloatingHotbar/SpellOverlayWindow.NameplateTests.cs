using W = System.Windows;
using C = System.Windows.Controls;
using M = System.Windows.Media;
using B = System.Windows.Media.Imaging;
namespace TeamBar;

internal sealed partial class SpellOverlayWindow
{
    internal static void TestCharacterResourceNameplates(Action<bool, string> check)
    {
        foreach (string name in Identity.Classes)
            check(CharacterNameplateResources.ClassHasMana(name) == (name is not ("Warrior" or "Monk" or "Rogue" or "Berserker")),
                name + ": the nameplate shows mana only for a class that uses it.");
        check(!CharacterNameplateResources.ClassHasMana(null) && !CharacterNameplateResources.ClassHasMana("Unknown")
            && CharacterNameplateResources.ClassHasMana("bard"), "Unknown classes do not acquire a mana track, while class matching is case-insensitive.");

        var resources = new CharacterNameplateResources();
        foreach (var mode in Enum.GetValues<AppearanceTheme>())
        {
            resources.SetTheme(FloatingThemes.ForAppTheme(mode));
            foreach (int width in new[] { 120, 240, 360 })
            {
                resources.SetValues(60, 25, 40, "Shaman");
                var pixels = RenderResourcePixels(resources, width, 40);
                M.Color At(int x, int y) => ResourcePixel(pixels, width, x, y);
                check(At(width / 2, 20).A > 0 && At(width * 7 / 10, 20).A == 0
                    && At(width / 2, 20).R > At(width / 2, 20).G,
                    mode + $": at {width}px the pale HP fill occupies the reported fraction of the whole plate.");
                var endurance = At(width / 5, 1); var mana = At(width / 5, 38);
                check(endurance.R > endurance.B && mana.B > mana.R
                    && At(width / 2, 1) != endurance && At(width / 2, 38) != mana,
                    mode + $": at {width}px the thin upper endurance and lower mana tracks keep independent lengths and colors.");
                check(At(0, 0).A == 0 && At(width - 1, 39).A == 0,
                    mode + ": resource paint stays within the nameplate's rounded corners.");
            }
        }

        resources.SetValues(100, 100, 100, "Shaman"); RenderResourcePixels(resources, 200, 40);
        bool measured = resources.IsMeasureValid;
        resources.SetValues(38, 42, 16, "Shaman");
        check(measured && resources.IsMeasureValid && !resources.IsHitTestVisible && !resources.Focusable,
            "Changing resource values does not invalidate measure or add a clickable or focusable surface.");
        resources.SetValues(null, null, null, "Shaman");
        var missing = RenderResourcePixels(resources, 200, 40);
        check(ResourcePixel(missing, 200, 50, 20).A == 0 && resources.Description.Contains("HP unavailable")
            && resources.Description.Contains("Mana unavailable") && resources.Description.Contains("Endurance unavailable"),
            "Missing readings clear all previous fills instead of retaining a last-known or full value.");
        foreach (double invalid in new[] { double.NaN, double.PositiveInfinity, -1, 101 })
        {
            resources.SetValues(invalid, invalid, invalid, "Shaman");
            var pixels = RenderResourcePixels(resources, 200, 40);
            check(ResourcePixel(pixels, 200, 50, 20).A == 0 && !resources.Description.Contains('%'),
                "Invalid resource percentage " + invalid + " stays unavailable.");
        }
        resources.SetValues(0, 0, 0, "Shaman");
        check(resources.Description == "HP 0% · Endurance 0% · Mana 0%", "Zero remains a real empty reading in the resource description.");
        resources.SetValues(60, 100, 40, "Berserker");
        var melee = RenderResourcePixels(resources, 200, 40);
        check(ResourcePixel(melee, 200, 150, 38).A == 0 && !resources.Description.Contains("Mana"),
            "Switching to Berserker removes the mana track and its stale value.");

        var fixture = SpellOverlayTests.Fixture();
        var definition = fixture.Definition with { Character = "Alder", PersonaClass = "Shaman" };
        var state = new SpellOverlayState("No target", "", []) { CharacterClass = "Shaman",
            CharacterHealthPercent = 60, CharacterManaPercent = 25, CharacterEndurancePercent = 40 };
        var window = new SpellOverlayWindow(FloatingThemes.ForAppTheme(AppearanceTheme.Dark));
        try
        {
            window.UpdateNameplate(definition, state);
            double? height = null;
            foreach (int width in new[] { 200, 320, 440 })
            {
                window.nameplate.Measure(new(width, double.PositiveInfinity));
                window.nameplate.Arrange(new(0, 0, width, window.nameplate.DesiredSize.Height));
                window.nameplate.UpdateLayout();
                height ??= window.nameplate.ActualHeight;
                check(window.nameplateResources.ActualWidth == width - 2 && window.nameplate.ActualHeight == height,
                    $"Resizing the column to {width}px resizes the full resource plate without changing its height.");
            }
            check(window.heading.Text == "Alder" && window.classBadgeText.Text == "SHM"
                && window.classBadge.ToolTip?.ToString() == "Shaman" && window.heading.ToolTip?.ToString()?.Contains("HP 60%") == true,
                "The character name and class badge stay above the resource fills, with separate class and resource hover details.");
            window.measureNeeded = false;
            window.UpdateNameplate(definition, state with { CharacterHealthPercent = null, CharacterManaPercent = null, CharacterEndurancePercent = null });
            check(!window.measureNeeded && window.nameplateResources.Description.Contains("HP unavailable"),
                "An unavailable refresh clears the integrated nameplate without scheduling column measurement.");
            window.UpdateNameplate(definition, state with { CharacterClass = null });
            check(!window.nameplateResources.Description.Contains("Mana") && window.classBadgeText.Text == "SHM",
                "A saved persona can label a disconnected character without inventing live mana capability.");
            window.currentDefinition = definition with { Spells = [fixture.Definition.Spells[0] with { ClickKey = "Alt+1" }] };
            window.unifiedContainer = true;
            window.UpdateNameplate(definition, state);
            window.UpdateClickHint();
            check(window.heading.ToolTip?.ToString()?.Contains("HP 60%") == true
                && window.heading.ToolTip?.ToString()?.Contains("Mana 25%") == true,
                "Container sender status leaves the character's resource hover details intact.");
        }
        finally { window.Close(); }
    }

    private static byte[] RenderResourcePixels(CharacterNameplateResources element, int width, int height)
    {
        var size = new W.Size(width, height);
        element.Measure(size); element.Arrange(new W.Rect(size)); element.UpdateLayout();
        var bitmap = new B.RenderTargetBitmap(width, height, 96, 96, M.PixelFormats.Pbgra32);
        bitmap.Render(element);
        var pixels = new byte[width * height * 4]; bitmap.CopyPixels(pixels, width * 4, 0); return pixels;
    }

    private static M.Color ResourcePixel(byte[] pixels, int width, int x, int y)
    {
        int index = (y * width + x) * 4;
        return M.Color.FromArgb(pixels[index + 3], pixels[index + 2], pixels[index + 1], pixels[index]);
    }
}
