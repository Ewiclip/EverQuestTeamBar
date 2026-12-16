#if !TEAMBAR_PUBLIC_RELEASE
using System.Text;

namespace TeamBar;

internal static class EqUiSyncTests
{
    internal static void Run(string output)
    {
        var checks = new List<string> { "Explicit exit guards passed." };
        void Check(bool passed, string message) { if (!passed) throw new InvalidOperationException(message); checks.Add(message); }
        static bool Rejected(Action action)
        {
            try { action(); return false; }
            catch (Exception error) when (error is IOException or InvalidDataException or ArgumentException) { return true; }
        }
        string root = Directory.CreateDirectory(Path.GetFullPath(output) + ".fixtures").FullName;
        string installation = Directory.CreateDirectory(Path.Combine(root, "game")).FullName;
        var store = new EqUiProfileStore(Path.Combine(root, "profiles"), Path.GetFullPath);
        string file = Path.Combine(installation, "UI_Example_Test_BER.ini");
        const string header = "[Main]\r\nUISkin=dark\r\n; Test – untouched\r\n[HotButtonWnd6]\r\nShow=1\r\n";
        const string restored = "XPosWindowed=3432\r\nYPosWindowed=3970\r\nWidthWindowed=661\r\nHeightWindowed=63\r\n";
        const string zoomed = "XPos3440x1369=1045\r\nYPos3440x1369=827\r\nWidth3440x1369=661\r\nHeight3440x1369=63\r\n";
        const string inventory = "[InventoryWindow]\r\nShow=0\r\nLabel=Windowed 1024x768\r\n";
        const string inventoryRestored = "XPosWindowed=2800\r\nYPosWindowed=11\r\nJS.RestoredIniState=0.4|0.1|200|300\r\n";
        const string inventoryZoomed = "RestoreXPos3440x1369=150\r\nJS.Maximized3440x1369IniState=0.6|0.2|200|300\r\n";
        const string inventoryText = inventory + inventoryRestored + inventoryZoomed +
            "Minimized1024x768=1\r\nJS.Maximized1024x768IniState=0.3|0.4|200|300\r\n";
        const string text = header + restored + zoomed + inventoryText;
        const string windowedOnly = header + restored + inventory + inventoryRestored;
        const string maximizedOnly = header + zoomed + inventory + inventoryZoomed;
        string ReadExport(string name) => EqUiProfileStore.Decode(File.ReadAllBytes(Path.Combine(installation, name)));
        var sync = new EqUiSyncSettings(3440,1369,3438,1360);
        foreach (Encoding encoding in new Encoding[] { new UTF8Encoding(false), Encoding.UTF8, Encoding.Unicode,
            Encoding.BigEndianUnicode, CodePagesEncodingProvider.Instance.GetEncoding(1252)! })
        {
            File.WriteAllText(file, text, encoding);
            var source = store.Inspect(file);
            var saved = store.Save("Three boxes", source, 3438,1360, sync, namedBackup: true);
            var meta = saved.Metadata;
            var folder = Path.Combine(store.RootDirectory, meta.Id);
            var exported = store.ExportNamed(meta.Id);
            var payload = File.ReadAllBytes(Path.Combine(installation, exported));
            var windowed = EqUiProfileCoordinator.ValidatePreview(saved, sync.ForMode(meta.Id, false));
            var maximized = EqUiProfileCoordinator.ValidatePreview(saved, sync.ForMode(meta.Id, true));
            Check(meta.Sync == sync && store.ExportName(meta) == exported &&
                windowed.Windows.Single().Bounds == new Rectangle(2774,1234,661,63) &&
                maximized.Windows.Single().Bounds == new Rectangle(2776,1243,661,63),
                $"Both reviewed modes use the same edge gaps and panel size ({encoding.WebName}).");
            Check(File.ReadAllBytes(file).SequenceEqual(source.Bytes) &&
                File.ReadAllBytes(Path.Combine(folder, EqUiProfileStore.BackupName(meta))).SequenceEqual(source.Bytes) &&
                File.ReadAllBytes(Path.Combine(folder, "layout.ini")).SequenceEqual(encoding.GetPreamble().Concat(encoding.GetBytes(saved.Text))) &&
                saved.Text.EndsWith(inventoryText, StringComparison.Ordinal),
                $"Original, sync data and unrelated fields remain intact ({encoding.WebName}).");
            Check(payload.SequenceEqual(encoding.GetPreamble().Concat(encoding.GetBytes(windowedOnly))) &&
                store.ExportNamed(meta.Id, "3440x1369") == exported,
                $"The EQ copy keeps only the windowed source, shared fields and original encoding ({encoding.WebName}).");
        }
        var stale = store.Inspect(file);
        File.AppendAllText(file, "; Changed");
        bool rejected = false;
        try { store.Save("Stale", stale, 3438,1360,sync); }
        catch (IOException) { rejected = true; }
        Check(rejected && store.List().Length == 5, "An on-disk change since preview prevents a stale sync.");
        File.WriteAllBytes(file, stale.Bytes);
        var reverse = store.Save("From maximized", stale, 3440, 1369, sync with { SourceMaximized = true }, namedBackup: true);
        Check(ReadExport(store.ExportNamed(reverse.Metadata.Id, "Windowed")) == maximizedOnly &&
            EqUiProfileCoordinator.ValidatePreview(reverse, sync.ForMode(reverse.Metadata.Id, false)).HasUsableWindows,
            "Sync from maximized keeps its numeric source in EQ and its windowed destination in Team Bar.");

        var single = store.Save("Numeric only", stale, 3438, 1360, namedBackup: true, exportLayoutKey: "3440x1369");
        string backup = Path.Combine(store.RootDirectory, single.Metadata.Id, EqUiProfileStore.BackupName(single.Metadata));
        Check(store.Load(single.Metadata.Id).Metadata.ExportLayoutKey == "3440x1369" &&
            Path.GetFileName(backup).Contains("NumericOnly", StringComparison.Ordinal) && File.ReadAllBytes(backup).SequenceEqual(stale.Bytes) &&
            ReadExport(store.ExportNamed(single.Metadata.Id, "Windowed")) == maximizedOnly,
            "An unsynced selection survives reload and takes priority over client dimensions and a later preview.");

        var legacy = store.Save("Old layout", stale, 3440, 1369, namedBackup: true).Metadata;
        string alias = EqUiNamedCopy.Publish(legacy, stale.Bytes);
        string path = Path.Combine(installation, alias);
        File.WriteAllText(Path.Combine(store.RootDirectory, legacy.Id, "eq-copy.txt"), alias);
        int fileCount = Directory.GetFiles(installation).Length;
        Check(Rejected(() => store.ExportNamed(legacy.Id, "1920x1080")) && File.ReadAllBytes(path).SequenceEqual(stale.Bytes),
            "A missing selection cannot silently export a different layout.");
        Check(store.ExportNamed(legacy.Id, "Windowed") == alias && ReadExport(alias) == windowedOnly &&
            store.ExportNamed(legacy.Id, "Windowed") == alias && Directory.GetFiles(installation).Length == fileCount &&
            store.Load(legacy.Id).Text == text && File.ReadAllBytes(file).SequenceEqual(stale.Bytes),
            "Explicit export narrows a verified legacy copy in place, preserving its receipt, source and backup.");
        byte[] changed = [.. stale.Bytes, .. Encoding.ASCII.GetBytes("; user change")];
        File.WriteAllBytes(path, changed);
        Check(Rejected(() => store.ExportNamed(legacy.Id, "Windowed")) && File.ReadAllBytes(path).SequenceEqual(changed) &&
            Directory.GetFiles(installation).Length == fileCount, "An edited legacy file is never replaced or duplicated.");
        CollectorFormat.WriteNew(output, new { passed=true, checks, gameInputSent=false });
    }
}
#endif
