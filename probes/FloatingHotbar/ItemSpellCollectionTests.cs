using System.Text;
using System.Text.Json;
using System.Security.Cryptography;
namespace TeamBar;

internal static class ItemSpellCollectionTests
{
    internal static void Run(string output)
    {
        var tests = new List<string>();
        void Check(bool ok, string name) { if (!ok) throw new InvalidOperationException(name); tests.Add(name); }
        var slots = new byte[7 * 0x64];
        BitConverter.GetBytes(20525).CopyTo(slots, 0);
        BitConverter.GetBytes(32015).CopyTo(slots, 3 * 0x64);
        Encoding.ASCII.GetBytes("Radiant Resurgence").CopyTo(slots, 3 * 0x64 + 0x20);
        var refs = InspectionDecoder.DecodeEffects(slots);
        Check(refs.Length == 2 && refs[1] == new ItemSpellReference("Focus", 32015, "Radiant Resurgence"), "intrinsic slots preserve display alias and numeric spell identity");
        // A child augment pointer/name cannot enter a fixed-size definition array.
        Check(!refs.Any(r => r.Kind == "Augment"), "item reference projection never traverses augment containers");
        BitConverter.GetBytes(-2).CopyTo(slots, 0);
        bool rejected = false; try { InspectionDecoder.DecodeEffects(slots); } catch (InvalidDataException) { rejected = true; }
        Check(rejected, "invalid spell IDs fail closed");
        string[] f = Enumerable.Repeat("0", 166).ToArray(); f[0] = "1"; f[1] = "Fixture"; f[165] = "1|125|155|180|100|0$2|134|130|5|100|0";
        string raw = string.Join('^', f);
        Check(InstalledSpellDescriptions.Render("Heals #1 to $1%; above level #2.", raw) == "Heals 155 to 180%; above level 130.", "native constant base/limit description placeholders resolve");
        foreach (string template in new[] { "Scales @1", "For %z", "Unknown #32", "Bad #100", "Syntax #1|a", "<b>Markup</b>" })
            Check(InstalledSpellDescriptions.Render(template, raw) is null, "unresolved template omitted: " + template);
        Check(InstalledSpellDescriptions.Render("Value #1", raw.Replace("|100|", "|101|")) is null, "level-dependent formulas are not guessed");
        var source = new ContributionSource("Team Bar", "Live");
        var details = new CandidateDetails("", 1, 0, 0, 0, 0, 0, false, false, true, false, false, 0, 0, 0, 0, 0, 0, 0, 0, 1);
        var item = new ItemData(123, "Fixture item", details);
        var plain = ContributionPayload.Items([item], source).Single();
        var enriched = ContributionPayload.Items([item], source, effects: new Dictionary<int, ItemSpellReference[]> { [123] = refs }).Single();
        Check(!plain.Payload.TryGetProperty("effects", out _) && plain.Fingerprint != enriched.Fingerprint, "old wire identity remains stable; new intrinsic references are independently reviewed");
        Check(enriched.Payload.GetProperty("effects")[1].GetProperty("name").GetString() == "Radiant Resurgence", "wire retains item alias separately from spell definition name");
        Check(ContributionPayload.GenericV1(enriched).Fingerprint == plain.Fingerprint, "generic receiver retains its existing v1 item payload and queue identity");
        var records = ContributionPayload.Spells([1], new SpellNames(new Dictionary<int, string>(), null, null, RawLines: new Dictionary<int, string> { [1] = raw }),
            source, descriptions: new Dictionary<int, string> { [1] = "Resolved fixture description" });
        Check(records[0].Payload.GetProperty("detail").GetString() == "Resolved fixture description", "approved detail and original raw definition travel together");
        string customRoot = Path.GetFullPath(output) + ".installations";
        var paths = new List<string>();
        DateTime sourceTime = new(2026, 10, 15, 12, 0, 0, DateTimeKind.Utc);
        foreach (string folder in new[] { "First Live", "Second Live" })
        {
            string directory = Directory.CreateDirectory(Path.Combine(customRoot, folder)).FullName;
            string executable = Path.Combine(directory, "eqgame.exe"); paths.Add(executable);
            File.WriteAllBytes(executable, [1, 2, 3, 4]);
            File.WriteAllText(Path.Combine(directory, "LaunchPad.ini"), "[Settings]\nid=eq\nappName=EverQuest\n");
            f[1] = folder == "First Live" ? "First spell" : "Other spell"; f[85] = "7";
            File.WriteAllText(Path.Combine(directory, "spells_us.txt"), string.Join('^', f));
            File.WriteAllText(Path.Combine(directory, "dbstr_us.txt"), "7^6^" + (folder == "First Live" ? "First detail" : "Other detail") + "^0\n");
            File.SetLastWriteTimeUtc(Path.Combine(directory, "spells_us.txt"), sourceTime);
            File.SetLastWriteTimeUtc(Path.Combine(directory, "dbstr_us.txt"), sourceTime);
        }
        string executableHash = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(paths[0])));
        var inspection = new InspectionCapture(1, Guid.NewGuid(), DateTimeOffset.UtcNow, "Live", executableHash,
            "live-item-display-effects-3", "item-display", CollectorFormat.DetailStatus, "Fixture", "Cleric",
            [new(0, item, [new("Click", 1)])], "Synthetic custom-folder capture");
        var firstSpell = ContributionPayload.InspectedItems(inspection, paths[0]).Single(r => r.Kind == "spell");
        var secondSpell = ContributionPayload.InspectedItems(inspection, paths[1]).Single(r => r.Kind == "spell");
        var firstAgain = ContributionPayload.InspectedItems(inspection, paths[0]).Single(r => r.Kind == "spell");
        Check(firstSpell.Payload.GetProperty("name").GetString() == "First spell" && firstSpell.Payload.GetProperty("detail").GetString() == "First detail" &&
            secondSpell.Payload.GetProperty("name").GetString() == "Other spell" && secondSpell.Payload.GetProperty("detail").GetString() == "Other detail" &&
            firstAgain.Fingerprint == firstSpell.Fingerprint,
            "Inspection contributions use each custom client's spell and description files even with equal file sizes and timestamps.");
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(paths[1])!, "LaunchPad.ini"), "[Settings]\nid=eq\nappName=EverQuest\nenvironment=Beta\n");
        rejected = false;
        try { ContributionPayload.InspectedItems(inspection, paths[1]); } catch (InvalidDataException) { rejected = true; }
        Check(rejected, "A changed installation channel cannot supply Live inspection contributions.");
        TestReferencedSpellDescriptions(customRoot, source, Check);
        CollectorFormat.WriteNew(output, new { passed = true, tests, gameInputSent = false, processMemoryRead = false });
    }
    private static void TestReferencedSpellDescriptions(string directory, ContributionSource source, Action<bool, string> check)
    {
        static string Line(int id, string name, int description, string effects)
        {
            string[] fields = Enumerable.Repeat("0", LocalSpellRecord.FieldCount).ToArray();
            fields[0] = id.ToString(); fields[1] = name; fields[85] = description.ToString(); fields[165] = effects;
            return string.Join('^', fields);
        }
        const string template = "Procs *$1%N when you cast spells.";
        string root = Line(75253, "Fixture casting focus", 47117, "1|383|100|47650|100|0");
        string child = Line(47650, "Strike of Ice III", 23759, "1|0|-7000|0|100|7000$2|383|100|47651|100|0");
        var childRecord = LocalSpellRecord.Parse(child)!;
        var references = new Dictionary<int, LocalSpellRecord> { [47650] = childRecord };
        check(InstalledSpellDescriptions.Render(template, root, references) == "Procs Strike of Ice III when you cast spells.",
            "cast-proc description resolves the explicit referenced spell name without inventing an intrinsic item Proc slot");
        check(InstalledSpellDescriptions.Render(template, root) is null
            && InstalledSpellDescriptions.Render(template, root, new Dictionary<int, LocalSpellRecord>()) is null,
            "an unavailable referenced spell leaves its description unresolved");
        foreach (string unsupported in new[] { "1|0|100|47650|100|0", "1|383|100|47650|101|0", "1|383|100|47650|100|1" })
            check(InstalledSpellDescriptions.Render(template, Line(75253, "Fixture casting focus", 47117, unsupported), references) is null,
                "only the verified cast-proc field/formula supplies a spell-name reference: " + unsupported);
        foreach (string invalid in new[] { "Procs *$2%N", "Procs *$100%N", "Procs *$1%N for %z", "Procs **$1%N" })
            check(InstalledSpellDescriptions.Render(invalid, root, references) is null,
                "malformed or partially unresolved referenced descriptions are omitted: " + invalid);
        check(InstalledSpellDescriptions.Render(template, root,
            new Dictionary<int, LocalSpellRecord> { [47650] = childRecord with { Name = "Unsafe #1" } }) is null,
            "a referenced name cannot inject another description directive");
        check(InstalledSpellDescriptions.Render("Strikes for #1 damage.", child) is null,
            "negative damage formulas remain raw evidence instead of guessed description prose");

        string first = Directory.CreateDirectory(Path.Combine(directory, "Referenced First Live")).FullName;
        string spellPath = Path.Combine(first, "spells_us.txt");
        string dbPath = Path.Combine(first, "dbstr_us.txt");
        File.WriteAllText(spellPath, string.Join('\n', root, child,
            Line(47651, "Nested fixture", 7, "1|383|100|75253|100|0"), Line(888, "Unrelated fixture", 8, "")));
        File.WriteAllText(dbPath, "47117^6^" + template + "^0^\n23759^6^Strikes for #1 damage.^0^\n");
        var observed = SpellNameCatalog.ReadObserved([75253], spellPath);
        var expanded = InstalledSpellDescriptions.ExpandReferencedSpells(observed, spellPath);
        check(expanded.RawLines!.Keys.Order().SequenceEqual(new[] { 47650, 75253 })
            && expanded.Sha256 == observed.Sha256,
            "reference collection adds exactly one hop and excludes nested, cyclic and unrelated catalog records");
        var rendered = InstalledSpellDescriptions.Read(expanded, dbPath);
        check(rendered.GetValueOrDefault(75253) == "Procs Strike of Ice III when you cast spells."
            && !rendered.ContainsKey(47650),
            "installed descriptions resolve the focus while preserving unsupported child damage text as unavailable");
        var contributions = ContributionPayload.Spells(expanded.RawLines.Keys, expanded, source, descriptions: rendered);
        check(contributions.Length == 2 && contributions.Single(r => r.EntityId == 75253).Payload.GetProperty("detail").GetString()
                == "Procs Strike of Ice III when you cast spells."
            && contributions.Single(r => r.EntityId == 47650).Payload.GetProperty("rawLine").GetString() == child,
            "focus description and referenced proc definition both fit the existing spell contribution contract");
        var collected = ContributionPayload.ObservedSpells([75253], source, spellPath: spellPath);
        check(collected.Select(record => record.EntityId).Order().SequenceEqual(new[] { 47650, 75253 })
            && collected.Single(record => record.EntityId == 75253).Payload.GetProperty("detail").GetString() == rendered[75253],
            "the production observed-spell path collects the proc and resolved focus description without a separately targeted child");

        string other = Directory.CreateDirectory(Path.Combine(directory, "Referenced Other Live")).FullName;
        string otherPath = Path.Combine(other, "spells_us.txt");
        File.WriteAllText(otherPath, root + "\n" + child.Replace("Strike of Ice III", "Other Spell Name"));
        check(ReferenceEquals(observed, InstalledSpellDescriptions.ExpandReferencedSpells(observed, otherPath)),
            "another installation's spell data cannot supply a referenced definition for this observed file");
        File.AppendAllText(spellPath, "\n" + Line(999, "New patch fixture", 9, ""));
        check(ReferenceEquals(observed, InstalledSpellDescriptions.ExpandReferencedSpells(observed, spellPath)),
            "a patched spell file cannot mix its child definitions with roots captured before the patch");
        File.WriteAllText(otherPath, root + "\n47650^Invalid record\n");
        var missing = SpellNameCatalog.ReadObserved([75253], otherPath);
        var absent = InstalledSpellDescriptions.ExpandReferencedSpells(missing, otherPath);
        check(absent.RawLines!.Keys.SequenceEqual(new[] { 75253 })
            && InstalledSpellDescriptions.Render(template, root, absent.Records) is null,
            "an unsupported child record does not fabricate a proc definition or resolved description");
        var many = new Dictionary<int, string>();
        for (int id = 1; id <= 1000; id++) many[id] = Line(id, "Bounded fixture", 7, "1|383|100|47650|100|0");
        var bounded = new SpellNames(new Dictionary<int, string>(), observed.Sha256, null, RawLines: many);
        check(ReferenceEquals(bounded, InstalledSpellDescriptions.ExpandReferencedSpells(bounded, Path.Combine(directory, "does-not-exist"))),
            "reference expansion stops at its total-record bound before reading another catalog");
    }
    internal static void ExportCapture(string capturePath, string output)
    {
        var capture = JsonSerializer.Deserialize<InspectionCapture>(File.ReadAllText(capturePath), CollectorFormat.Json) ?? throw new InvalidDataException("Missing capture");
        var records = ContributionPayload.InspectedItems(capture,
            capture.ClientChannel == "Live" ? CollectorBuild.Live.ExecutablePath : CollectorBuild.Beta.ExecutablePath);
        Directory.CreateDirectory(output);
        int index = 0;
        foreach (var batch in ContributionPayload.Batches(records))
            File.WriteAllBytes(Path.Combine(output, $"batch-{++index}.json"), batch.Body);
        CollectorFormat.WriteNew(Path.Combine(output, "records.json"), records);
    }
}
