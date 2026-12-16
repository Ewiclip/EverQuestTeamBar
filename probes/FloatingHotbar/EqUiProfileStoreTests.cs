using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TeamBar;

internal static class EqUiProfileStoreTests
{
    internal static void Run(string output)
    {
        var checks = new List<string>();
        var skipped = new List<string>();
        void Check(bool passed, string name) { if (!passed) throw new InvalidOperationException(name); checks.Add(name); }
        bool Rejected(Action action)
        {
            try { action(); return false; }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or ArgumentException) { return true; }
        }
        string root = Directory.CreateDirectory(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(output))!,
            "ui-store-fixture-" + Guid.NewGuid().ToString("N"))).FullName;
        string install = Directory.CreateDirectory(System.IO.Path.Combine(root, "custom game folder")).FullName;
        string source = System.IO.Path.Combine(install, "UI_Caster_Example_SHM.ini");
        string originalClient = System.IO.Path.Combine(install, "eqclient.ini");
        File.WriteAllText(originalClient, "[VideoMode]\r\nWindowedWidth=1200\r\nWindowedHeight=800\r\n");
        const string content = "[Main]\r\nUISkin=dark_custom\r\n[PlayerWindow]\r\nXPosWindowed=25\r\nYPosWindowed=40\r\nWidthWindowed=180\r\nHeightWindowed=90\r\nShow=1\r\n";
        byte[] original = Encoding.UTF8.GetBytes(content);
        File.WriteAllBytes(source, original);
        DateTime saveTime = new(2026, 10, 1, 12, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(source, saveTime);
        string storage = System.IO.Path.Combine(root, "snapshots");
        var store = new EqUiProfileStore(storage, System.IO.Path.GetFullPath);
        var inspected = store.Inspect(source);
        Check(inspected.Identity is { Character: "Caster", Server: "Example", Persona: "SHM" } &&
            inspected.UiSkin == "dark_custom" && inspected.Text == content && inspected.Bytes.SequenceEqual(original),
            "A custom-folder source keeps its character, server, persona, skin and exact INI bytes.");
        Check(inspected.LastWriteUtc.UtcDateTime == saveTime,
            "Source file save time is preserved separately from capture time.");
        var first = store.Save("  Main screen  ", inspected, 1200, 800);
        Check(first.Metadata is { Version: 1, Name: "Main screen", Character: "Caster", Persona: "SHM", ClientWidth: 1200, ClientHeight: 800 } &&
            first.Metadata.SourceLastWriteUtc.UtcDateTime == saveTime && first.Metadata.CapturedAtUtc > first.Metadata.SourceLastWriteUtc,
            "A named snapshot records the chosen client size and does not claim the old disk save was a fresh EQ flush.");
        Check(first.Text == content && store.Load(first.Metadata.Id).Metadata == first.Metadata,
            "Snapshot metadata and content round-trip through verified storage.");
        string firstIni = System.IO.Path.Combine(storage, first.Metadata.Id, "layout.ini");
        var second = store.Save("Main screen", source, 1200, 800);
        Check(first.Metadata.Id != second.Metadata.Id && store.List().Length == 2 && File.ReadAllBytes(firstIni).SequenceEqual(original),
            "Saving the same display name creates a new immutable version without overwriting the earlier snapshot.");
        var prepared = store.Prepare(first.Metadata.Id, install);
        Check(prepared.FileName == $"UI_TeamBar_{first.Metadata.Id}_Example.ini" &&
            File.ReadAllBytes(prepared.Path).SequenceEqual(original) && prepared.Metadata == first.Metadata,
            "Preparing a load writes only the generated snapshot filename with byte-identical data.");
        Check(store.Prepare(first.Metadata.Id, install).Path == prepared.Path,
            "Preparing the same unmodified snapshot is idempotent.");
        Check(File.ReadAllBytes(source).SequenceEqual(original) && File.ReadAllText(originalClient).Contains("WindowedWidth=1200", StringComparison.Ordinal),
            "Preparing a UI load leaves the active character UI and general EQ settings untouched.");
        File.WriteAllText(prepared.Path, "Different data owned by somebody else");
        Check(Rejected(() => store.Prepare(first.Metadata.Id, install)) &&
            File.ReadAllText(prepared.Path) == "Different data owned by somebody else",
            "A colliding prepared filename is rejected without replacing its contents.");
        string otherInstall = Directory.CreateDirectory(System.IO.Path.Combine(root, "another game copy")).FullName;
        Check(Rejected(() => store.Prepare(first.Metadata.Id, otherInstall)) && Directory.GetFiles(otherInstall).Length == 0,
            "A profile cannot be staged into another installation by an accidental directory selection.");
        foreach (string name in new[] { "eqclient.ini", "UI_Caster_Example_BAD.ini", "UI_Caster_Example_SHM_shrd.ini",
                     "../UI_Caster_Example_SHM.ini", "UI_Caster_Example_SHM.ini:stream", "UI_Caster_Example_SHM.ini\n" })
            Check(Rejected(() => EqUiProfileStore.Identify(name)), "Invalid or non-character source filename is rejected: " + name.Replace('\n', ' '));
        Check(EqUiProfileStore.Identify("ui_Caster_Example.ini").Persona is null &&
            EqUiProfileStore.Identify("UI_Caster_Example_ber.ini").Persona == "BER",
            "Legacy source names and case-insensitive class suffixes retain distinct persona identities.");
        foreach (string id in new[] { "../outside", first.Metadata.Id + "/..", first.Metadata.Id.ToUpperInvariant(), "" })
            Check(Rejected(() => store.Load(id)), "Invalid snapshot identifiers cannot escape the store.");
        Check(Rejected(() => store.Save("Bad\nname", source)) && Rejected(() => store.Save(new string('A', 101), source)) &&
            Rejected(() => store.Save("Dimensions", source, 1200, null)) && Rejected(() => store.Save("Dimensions", source, 40000, 800)),
            "Profile names and client dimensions are bounded and validated before a snapshot is created.");
        var oldPreview = store.Inspect(source);
        File.WriteAllText(source, content.Replace("XPosWindowed=25", "XPosWindowed=85", StringComparison.Ordinal));
        Check(Rejected(() => store.Save("Stale preview", oldPreview)),
            "Saving an inspected preview fails if EQ has written different bytes since inspection.");
        File.WriteAllBytes(source, original);
        using (File.Open(source, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Check(Rejected(() => store.Inspect(source)), "An INI held by a writer is rejected instead of capturing partially saved data.");
        File.WriteAllBytes(firstIni, Encoding.UTF8.GetBytes(content.Replace("XPosWindowed=25", "XPosWindowed=900", StringComparison.Ordinal)));
        Check(Rejected(() => store.Load(first.Metadata.Id)) && Rejected(() => store.Prepare(first.Metadata.Id, install)),
            "A modified snapshot fails its integrity check during both preview and preparation.");
        Check(store.List().Any(p => p.Id == first.Metadata.Id),
            "A damaged payload remains identifiable in the list so its preview can explain the integrity failure.");
        string secondMeta = System.IO.Path.Combine(storage, second.Metadata.Id, "profile.json");
        string validMetadata = File.ReadAllText(secondMeta);
        File.WriteAllText(secondMeta, validMetadata.Insert(validMetadata.IndexOf('{') + 1, "\n\"Name\":\"Duplicate\","));
        Check(Rejected(() => store.Load(second.Metadata.Id)), "Duplicate metadata fields are rejected rather than allowing a later value to win.");
        Check(store.List().Length == 1 && store.ListWarnings.Length == 1,
            "Unreadable metadata does not prevent listing other snapshots and produces an explicit warning.");
        File.WriteAllText(secondMeta, validMetadata);
        var metadataObject = JsonNode.Parse(validMetadata)!.AsObject();
        metadataObject["SourceFileName"] = "../UI_Caster_Example_SHM.ini";
        File.WriteAllText(secondMeta, metadataObject.ToJsonString());
        Check(Rejected(() => store.Load(second.Metadata.Id)), "Metadata cannot introduce a source filename with path traversal.");
        File.WriteAllText(secondMeta, validMetadata);
        Directory.CreateDirectory(System.IO.Path.Combine(storage, ".creating-" + Guid.NewGuid().ToString("N")));
        Check(store.List().Length == 2 && store.ListWarnings.Any(w => w.Contains("incomplete", StringComparison.Ordinal)),
            "An interrupted uncommitted snapshot is preserved but cannot be offered for loading.");

        int encodingNumber = 0;
        foreach (var encoding in new Encoding[] { new UTF8Encoding(true), new UnicodeEncoding(false, true), new UnicodeEncoding(true, true) })
        {
            byte[] bytes = [.. encoding.GetPreamble(), .. encoding.GetBytes(content + "; café\r\n")];
            File.WriteAllBytes(source, bytes);
            var saved = store.Save("Encoding " + ++encodingNumber, source);
            var stage = store.Prepare(saved.Metadata.Id, install);
            Check(saved.Text.Contains("café", StringComparison.Ordinal) && File.ReadAllBytes(stage.Path).SequenceEqual(bytes),
                "UTF byte order marks and original encoding bytes survive capture and preparation: " + encoding.WebName);
        }
        byte[] ansi = [.. original, .. new byte[] { 0x3b, 0x20, 0x93, 0x63, 0x61, 0x66, 0xe9, 0x94, 0x0d, 0x0a }];
        File.WriteAllBytes(source, ansi);
        var ansiSaved = store.Save("Windows text", source);
        Check(ansiSaved.Text.Contains("“café”", StringComparison.Ordinal) &&
            File.ReadAllBytes(store.Prepare(ansiSaved.Metadata.Id, install).Path).SequenceEqual(ansi),
            "Windows-1252 punctuation is readable in previews while the original ANSI bytes stay unchanged.");
        Check(Rejected(() => EqUiProfileStore.Decode([0xff, 0xfe, 0x41])) &&
            Rejected(() => EqUiProfileStore.Decode([0x41, 0, 0x42])) && Rejected(() => EqUiProfileStore.Decode([])),
            "Truncated UTF-16, binary NUL content and empty files are rejected.");
        File.WriteAllBytes(source, new byte[EqUiProfileStore.MaximumIniBytes + 1]);
        Check(Rejected(() => store.Inspect(source)), "Source reads enforce the four-MiB limit before allocation.");
        File.WriteAllBytes(source, original);
        TestLinks(root, storage, first.Metadata.Id, store, Check, skipped);
        CollectorFormat.WriteNew(output, new { passed = true, checks, skipped, gameInputSent = false, processMemoryRead = false,
            scope = "Temporary fixture directories only; no installed app settings or real EQ files were changed." });
    }

    private static void TestLinks(string root, string storage, string id, EqUiProfileStore store,
        Action<bool, string> check, List<string> skipped)
    {
        string outside = Directory.CreateDirectory(System.IO.Path.Combine(root, "linked target")).FullName;
        string link = System.IO.Path.Combine(root, "linked store");
        try { Directory.CreateSymbolicLink(link, outside); }
        catch (Exception error) when (error is UnauthorizedAccessException or IOException or PlatformNotSupportedException)
        { skipped.Add("Symbolic-link fixture creation was unavailable: " + error.GetType().Name); return; }
        bool refused = false;
        try { _ = new EqUiProfileStore(link, System.IO.Path.GetFullPath); }
        catch (InvalidDataException) { refused = true; }
        check(refused, "A linked store directory is rejected before reading or writing snapshots.");
        string linkedId = Guid.NewGuid().ToString("N");
        Directory.CreateSymbolicLink(System.IO.Path.Combine(storage, linkedId), System.IO.Path.Combine(storage, id));
        refused = false;
        try { _ = store.Load(linkedId); }
        catch (InvalidDataException) { refused = true; }
        check(refused, "A linked profile child cannot redirect a snapshot lookup.");
    }
}
