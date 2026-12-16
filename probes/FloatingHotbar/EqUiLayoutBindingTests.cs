using System.Text.Json;

namespace TeamBar;

internal static class EqUiLayoutBindingTests
{
    internal static void Run(string output)
    {
        string folder = Path.GetFullPath(output) + ".fixtures";
        if (File.Exists(output) || Directory.Exists(folder)) throw new IOException("Use a new UI binding test output.");
        Directory.CreateDirectory(folder);
        var checks = new List<string>();
        void Check(bool ok, string message) { if (!ok) throw new InvalidOperationException(message); checks.Add(message); }
        void Reject(Action action, string message)
        {
            try { action(); }
            catch (InvalidDataException) { checks.Add(message); return; }
            throw new InvalidOperationException(message);
        }
        const string id = "0123456789abcdef0123456789abcdef";
        var binding = new EqUiLayoutBinding(id, "Windowed", 1920, 1080);
        string profile = Path.Combine(folder, "team.json");
        var display = new GameViewMonitor("Fixture", new(0, 0, 1920, 1080), new(0, 0, 1920, 1040));
        var legacy = new GameViewLayout("Original", GameViewKind.EqualSplit, display.Device, false, ["Caster"]);
        GameViewLayouts.Save(profile, legacy);
        Check(GameViewLayouts.FileVersion(GameViewLayouts.Load(profile)) == 2,
            "Screen presets without UI selections retain their existing file version.");
        var selected = legacy with { UiLayouts = [binding] };
        GameViewLayouts.Save(profile, selected);
        var loaded = GameViewLayouts.Load(profile).Single();
        using (var json = JsonDocument.Parse(File.ReadAllText(GameViewLayouts.PathFor(profile))))
            Check(json.RootElement.GetProperty("Version").GetInt32() == 5 && loaded.UiLayouts!.SequenceEqual([binding]),
                "Saved UI selection, geometry key and preview size survive the version-five round trip.");
        var draft = new GameViewInlineDraft(loaded, [display]);
        draft.HideTitleBars = true;
        draft.Assign(draft.Screens.Single(), 0, "Other");
        var edited = draft.Build("Copy");
        Check(edited.UiLayouts!.SequenceEqual([binding]) && !ReferenceEquals(edited.UiLayouts, loaded.UiLayouts) &&
            edited.HideTitleBars && loaded.Characters.Single() == "Caster",
            "Inline arrangement edits and saved copies retain immutable UI selections independently of seat assignments.");
        var sizeBinding = binding with { LayoutKey = "1920x1080" };
        Check(GameViewLayouts.Normalize(selected with { UiLayouts = [binding, sizeBinding] }).UiLayouts!.Length == 2,
            "Different geometry sets from one snapshot remain independently selectable.");
        Reject(() => GameViewLayouts.Normalize(selected with { UiLayouts = [binding, binding with { Width = 1600 }] }),
            "Duplicate selections of one snapshot geometry set are rejected even if their preview size differs.");
        foreach (var invalid in new[]
        {
            binding with { SnapshotId = "../" + id }, binding with { SnapshotId = id.ToUpperInvariant() },
            binding with { SnapshotId = "" }, binding with { SnapshotId = null! }, binding with { LayoutKey = null! },
            binding with { LayoutKey = "Unknown" }, binding with { LayoutKey = "windowed" },
            binding with { LayoutKey = "1920x1080\n" }, binding with { LayoutKey = "0320x240" },
            binding with { LayoutKey = "0x1080" }, binding with { LayoutKey = "99999x1080" },
            binding with { Width = 0 }, binding with { Height = 32769 }
        }) Reject(() => GameViewLayouts.Normalize(selected with { UiLayouts = [invalid] }),
            $"Invalid UI selection is rejected: {JsonSerializer.Serialize(invalid)}");
        Reject(() => GameViewLayouts.Normalize(selected with { UiLayouts = [null!] }),
            "Null UI selections cannot survive metadata deserialization.");
        Reject(() => GameViewLayouts.Normalize(selected with { UiLayouts = Enumerable.Repeat(binding, 65).ToArray() }),
            "An oversized UI selection list is rejected.");
        Reject(() => GameViewLayouts.Normalize(selected, 4), "Older layout versions cannot silently retain unknown UI selections.");
        byte[] good = File.ReadAllBytes(GameViewLayouts.PathFor(profile));
        Reject(() => GameViewLayouts.Save(profile, selected with { UiLayouts = [binding with { Width = -1 }] }),
            "Invalid binding saves fail before replacing the existing screen preset.");
        Check(File.ReadAllBytes(GameViewLayouts.PathFor(profile)).SequenceEqual(good),
            "The valid screen preset remains byte-identical after a rejected selection save.");
        GameViewLayouts.Save(profile, selected with { UiLayouts = [] });
        Check(GameViewLayouts.Load(profile).Single().UiLayouts is null && GameViewLayouts.FileVersion(GameViewLayouts.Load(profile)) == 2,
            "Clearing the final UI selection removes the optional field and no longer requires version five.");
        CollectorFormat.WriteNew(output, new { passed = true, checks, gameInputSent = false,
            scope = "Temporary screen-preset files only; no EQ files or desktop windows changed." });
    }
}
