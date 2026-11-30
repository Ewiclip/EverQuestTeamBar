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
        CollectorFormat.WriteNew(output, new { passed = true, tests, gameInputSent = false, processMemoryRead = false });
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
