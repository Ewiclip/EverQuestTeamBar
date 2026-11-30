using System.Text.Json;
using Image = System.Windows.Controls.Image;

namespace TeamBar;

internal static class BundledEqIconTests
{
    internal static void Run(Action<bool, string> check, string output)
    {
        string missing = Path.GetFullPath(output) + ".no-everquest-installation";
        check(!Directory.Exists(missing), "Bundled artwork checks use a machine path with no EverQuest installation.");
        var unbundled = new EqIconArtwork(missing);
        check(unbundled.Keys().Count == 0, "The isolated missing-folder fixture cannot provide local artwork.");
        var artwork = new EqIconArtwork(missing, includeBundled: true);
        using var manifestStream = BundledEqIcons.Open("manifest.json") ?? throw new InvalidDataException("The bundled icon manifest is missing.");
        using var manifest = JsonDocument.Parse(manifestStream);
        check(manifest.RootElement.GetProperty("schemaVersion").GetInt32() == 1,
            "The embedded artwork uses the supported icon-pack format.");
        var keys = artwork.Keys();
        check(keys.Count(key => key.StartsWith("eq:item:", StringComparison.Ordinal)) > 10000 &&
            keys.Count(key => key.StartsWith("eq:spell:", StringComparison.Ordinal)) > 2000,
            "Thousands of item and spell icons are listed without selecting or installing EverQuest.");
        foreach (string key in new[] { "eq:item:500", "eq:item:584", "eq:spell:0", "eq:spell:45" })
        {
            var bitmap = artwork.Get(key);
            check(bitmap is { IsFrozen: true, PixelWidth: 40, PixelHeight: 40 }, "Bundled artwork renders " + key + " without local game files.");
            check(OverlayButtonEditor.IconPreview(key, 28, "?", artwork) is Image,
                "The picker preview displays bundled artwork for " + key + ".");
        }
        check(artwork.Get("eq:item:499") is null && artwork.Get("eq:spell:999999") is null,
            "Bundled artwork preserves invalid-ID fallback.");
        using var namesStream = BundledEqIcons.Open("spell-names.tsv") ?? throw new InvalidDataException("The bundled spell names are missing.");
        using var names = new StreamReader(namesStream);
        var example = names.ReadLine()?.Split('\t', 2) ?? throw new InvalidDataException("The bundled spell-name index is empty.");
        var catalog = EqIconCatalog.Load(missing, keys, includeBundled: true);
        check(catalog.Search(example[1], "spell").Any(entry => entry.Key == "eq:spell:" + example[0]),
            "Spell-name search works from the built-in catalog without spells_us.txt.");
        check(EqIconCatalog.Load(missing, keys).Search(example[1], "spell").Count == 0,
            "The spell-name check cannot accidentally use a local installation or a previous catalog.");

        // The existing atlas fixtures cover external overrides. Check the actual
        // packaged bytes across every atlas here; transparent unused slots are valid.
        int itemImages = 0, spellImages = 0;
        foreach (string key in keys)
        {
            if (artwork.Get(key) is null) continue;
            if (key.StartsWith("eq:item:", StringComparison.Ordinal)) itemImages++;
            else spellImages++;
        }
        check(itemImages > 10000 && spellImages > 1000,
            $"The complete embedded pack decodes {itemImages:N0} item images and {spellImages:N0} spell images.");
    }
}
