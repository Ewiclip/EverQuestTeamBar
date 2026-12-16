using System.Text;

namespace TeamBar;

internal static class EqUiNamedCopyTests
{
    internal static void Run(string output)
    {
        var checks = new List<string>();
        var skipped = new List<string>();
        void Check(bool value, string description)
        {
            if (!value) throw new InvalidOperationException(description);
            checks.Add(description);
        }
        static bool Rejected(Action action)
        {
            try { action(); return false; }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException) { return true; }
        }

        string root = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(output))!,
            "named-ui-fixture-" + Guid.NewGuid().ToString("N"))).FullName;
        string install = Directory.CreateDirectory(Path.Combine(root, "custom game folder")).FullName;
        string source = Path.Combine(install, "UI_Caster_Example_SHM.ini");
        byte[] bytes = [.. Encoding.UTF8.Preamble, .. Encoding.UTF8.GetBytes(
            "[Main]\r\nUISkin=dark\r\n[PlayerWindow]\r\nXPosWindowed=25\r\nYPosWindowed=40\r\nWidthWindowed=180\r\nHeightWindowed=90\r\nShow=1\r\n; café\r\n")];
        File.WriteAllBytes(source, bytes);
        var store = new EqUiProfileStore(Path.Combine(root, "profiles"), Path.GetFullPath);
        var inspected = store.Inspect(source);
        var owner = inspected.Identity;
        const string name = "Caster · SHM · 3-box switched-as-shm";
        var metadata = store.Save(name, inspected, 1200, 800).Metadata;
        string expected = EqUiNamedCopy.FileName(name, owner);
        Check(expected == "UI_TeamBarCasterSHM3BoxSwitchedAsShmV1_Example_SHM.ini" &&
            EqUiNamedCopy.Matches(expected, name, owner) && EqUiNamedCopy.IsGenerated(expected.ToLowerInvariant()),
            "The native layout name keeps the preset label, server and persona in EQ's filename format.");
        var legacy = EqUiProfileStore.Identify("UI_Caster_Example.ini");
        Check(EqUiNamedCopy.FileName("Raid · café", legacy) == "UI_TeamBarCasterRaidCafeV1_Example.ini" &&
            !EqUiNamedCopy.Matches(expected, name, legacy) && !EqUiNamedCopy.Matches(expected, "other", owner) &&
            !EqUiNamedCopy.Matches(expected, name, EqUiProfileStore.Identify("UI_Warden_Example_SHM.ini")),
            "Legacy filenames omit the persona and named choices distinguish different owners.");
        Check(!EqUiNamedCopy.IsGenerated(owner.FileName) && !EqUiNamedCopy.IsGenerated("UI_TeamBar_Example.ini") &&
            !EqUiNamedCopy.Matches("../" + expected, name, owner) && !EqUiNamedCopy.Matches(expected + ":stream", name, owner) &&
            !EqUiNamedCopy.Matches(expected.Replace("V1_", "V01_"), name, owner),
            "A persisted association must be the exact generated basename with a canonical version.");
        string unusual = EqUiNamedCopy.FileName(@"..\..\file:stream/👁", owner);
        Check(unusual == Path.GetFileName(unusual) && EqUiNamedCopy.IsGenerated(unusual) &&
            EqUiNamedCopy.FileName("畫面", owner) != EqUiNamedCopy.FileName("画面", owner) &&
            EqUiNamedCopy.FileName(new string('z', 90) + "1", owner) != EqUiNamedCopy.FileName(new string('z', 90) + "2", owner),
            "Punctuation cannot create paths. Long and non-Latin labels have distinct bounded filenames.");
        Check(Rejected(() => EqUiNamedCopy.FileName("Bad\nname", owner)) &&
            Rejected(() => EqUiNamedCopy.FileName(name, owner with { Server = ".." })) &&
            Rejected(() => EqUiNamedCopy.FileName(name, owner, 0)) &&
            Rejected(() => EqUiNamedCopy.Publish(metadata with { Persona = "BER" }, bytes)) &&
            Rejected(() => EqUiNamedCopy.Publish(metadata with { Installation = ".." }, bytes)) &&
            Rejected(() => EqUiNamedCopy.Publish(metadata, [1, 2])) && Directory.GetFiles(install).Length == 1,
            "Invalid names, source identity, path or contents are refused before staging.");

        string occupied = Path.Combine(install, expected);
        File.WriteAllText(occupied, "Another file");
        Check(store.ExportName(metadata) is null, "A Team Bar backup alone does not register a picker entry.");
        string exported = store.ExportNamed(metadata.Id);
        Check(exported == EqUiNamedCopy.FileName(name, owner, 2) && EqUiNamedCopy.Matches(exported, name, owner) &&
            File.ReadAllBytes(Path.Combine(install, exported)).SequenceEqual(bytes) && File.ReadAllText(occupied) == "Another file" &&
            File.ReadAllBytes(source).SequenceEqual(bytes) && store.Load(metadata.Id).Metadata == metadata,
            "A collision adds a new version with the exact saved bytes and preserves both the active UI and the existing file.");
        Check(store.ExportName(metadata) == exported && store.ExportNamed(metadata.Id) == exported &&
            Directory.GetFiles(install).Length == 3 && Rejected(() => store.Inspect(Path.Combine(install, exported))),
            "Repeated exports reuse the verified receipt. Picker copies cannot be mistaken for character sources.");
        string exportedPath = Path.Combine(install, exported);
        File.WriteAllText(exportedPath, "New user data");
        Check(Rejected(() => store.ExportNamed(metadata.Id)) && File.ReadAllText(exportedPath) == "New user data",
            "An edited native copy is left intact and a new save is required.");
        string receipt = Path.Combine(store.RootDirectory, metadata.Id, "eq-copy.txt");
        File.WriteAllText(receipt, "../other.ini");
        Check(Rejected(() => store.ExportNamed(metadata.Id)) && Directory.GetFiles(install).Length == 3,
            "Invalid persisted names cannot redirect an export.");
        File.WriteAllText(receipt, exported);
        string[] versions = Enumerable.Range(0, 4).AsParallel().Select(_ => EqUiNamedCopy.Publish(metadata, bytes)).ToArray();
        Check(versions.Distinct(StringComparer.OrdinalIgnoreCase).Count() == versions.Length &&
            versions.All(file => EqUiNamedCopy.Matches(file, name, owner) && File.ReadAllBytes(Path.Combine(install, file)).SequenceEqual(bytes)),
            "Concurrent saves create independent, complete files without replacing a previous version.");

        var linked = metadata with { Name = "Linked export" };
        string target = Path.Combine(root, "unrelated.ini");
        File.WriteAllText(target, "Unrelated");
        string link = Path.Combine(install, EqUiNamedCopy.FileName(linked.Name, owner));
        try { File.CreateSymbolicLink(link, target); }
        catch (Exception error) when (error is UnauthorizedAccessException or IOException or PlatformNotSupportedException)
        { skipped.Add("Symbolic link fixture unavailable. " + error.GetType().Name); }
        if (File.Exists(link))
            Check(Rejected(() => EqUiNamedCopy.Publish(linked, bytes)) && File.ReadAllText(target) == "Unrelated",
                "A linked destination is refused without affecting the link target.");
        Check(!Directory.EnumerateFiles(install, "*.tmp").Any(), "No temporary exports remain after publication or failure.");
        CollectorFormat.WriteNew(output, new { passed = true, checks, skipped, gameInputSent = false, processMemoryRead = false });
    }
}
