using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

// Optional, passive display data. Each resource resolves and fails independently;
// neither a missing resource nor a changing value can disable target/action data.
internal static class CharacterResourceReader
{
    internal sealed record Layout(uint Current, uint Maximum, uint? ProfileCurrent, int Size,
        IdentityResolver.Evidence[] Evidence);
    private sealed record Resolvers(Lazy<Layout> Health, Lazy<Layout> Mana, Lazy<Layout> Endurance);
    private static readonly ConditionalWeakTable<TargetLayoutResolver.Resolved, Resolvers> Cached = new();

    internal static Layout Resolve(TargetLayoutResolver.Resolved target, string resource)
    {
        if (resource == "Health")
        {
            var health = TargetHealthReader.Resolve(target);
            return new(health.Current, health.Maximum, null, 8, health.Evidence);
        }
        string label = resource switch
        {
            "Mana" => "%s%scur_mana=%d\n\0",
            "Endurance" => "%s%sm_iCurEndurance=%d\n\0",
            _ => throw new ArgumentOutOfRangeException(nameof(resource))
        };
        using var stream = typeof(CharacterResourceReader).Assembly.GetManifestResourceStream("TeamBar.CharacterResourcePatterns.json")
            ?? throw new InvalidDataException("Character resource patterns are missing.");
        var definitions = JsonSerializer.Deserialize<TargetLayoutResolver.Definition[]>(stream,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        var image = target.Image;
        var fields = new Dictionary<string, uint>();
        var evidence = new List<IdentityResolver.Evidence>();
        byte[] labelBytes = Encoding.ASCII.GetBytes(label);
        foreach (var definition in definitions)
        {
            var tokens = definition.Pattern.Split(' ');
            var pattern = tokens.Select(t => t == "??" ? (byte?)null : Convert.ToByte(t, 16)).ToArray();
            var hits = new List<(uint Rva, byte[] Bytes, Dictionary<string, uint> Fields)>();
            foreach (var section in image.Sections.Where(s => s.Code && s.Readable && !s.Writable))
            {
                int end = section.Raw + section.RawSize - pattern.Length;
                for (int at = section.Raw; at <= end; at++)
                {
                    int next = image.Image.AsSpan(at, end - at + 1).IndexOf(pattern[0]!.Value);
                    if (next < 0) break;
                    at += next;
                    bool matches = true;
                    for (int i = 1; i < pattern.Length; i++)
                        if (pattern[i] is byte expected && image.Image[at + i] != expected) { matches = false; break; }
                    if (!matches) continue;
                    uint rva = section.Rva + (uint)(at - section.Raw);
                    var values = new Dictionary<string, uint>();
                    foreach (var (name, operand) in definition.Fields)
                    {
                        long value = BitConverter.ToInt32(image.Image, at + operand[0]);
                        if (operand[1] != 0) value += rva + operand[1];
                        if (value is < 0 or > uint.MaxValue) { matches = false; break; }
                        values[name] = (uint)value;
                        if (fields.TryGetValue(name, out uint previous) && previous != value) { matches = false; break; }
                    }
                    if (!matches) continue;
                    if (values.TryGetValue("Label", out uint text)
                        && (!image.Contains(text, (uint)labelBytes.Length, s => s.Readable && !s.Writable && !s.Code)
                            || !image.FileBytes(text, labelBytes.Length).AsSpan().SequenceEqual(labelBytes))) continue;
                    if (values.TryGetValue("PlayerRoot", out uint root) && root != target.Fields["PlayerRoot"]) continue;
                    if (values.TryGetValue("PcRoot", out uint pc) && pc != target.Fields["PcRoot"]) continue;
                    hits.Add((rva, image.Image.AsSpan(at, pattern.Length).ToArray(), values));
                    if (hits.Count > 1) break;
                }
                if (hits.Count > 1) break;
            }
            if (hits.Count != 1) throw new InvalidDataException($"{resource} layout unavailable: {definition.Id} has {hits.Count} matches.");
            var hit = hits[0];
            evidence.Add(new(resource + "-" + definition.Id, hit.Rva, hit.Bytes));
            foreach (var pair in hit.Fields) fields[pair.Key] = pair.Value;
        }
        uint current = fields["Current"], maximum = fields["Maximum"], profile = fields["ProfileCurrent"], hundred = fields["Hundred"];
        if (new[] { "CurrentAgain", "CurrentNegative", "CurrentZero", "CurrentPercent", "CurrentMinimum" }.Any(f => fields[f] != current)
            || fields["MaximumPercent"] != maximum || fields["PlayerType"] != target.Fields["PlayerType"] || current == maximum
            || current is < 0x180 or > 0x2000 || maximum is < 0x180 or > 0x2000
            || profile is < 0x100 or > 0x10000 || ((current | maximum | profile) & 3) != 0
            || fields["GetProfile"] != target.Fields["ProfileHelper"]
            || !image.Contains(fields["GetProfile"], 1, s => s.Code && s.Readable && !s.Writable)
            || !image.Contains(hundred, 4, s => s.Readable && !s.Writable && !s.Code)
            || BitConverter.ToSingle(image.FileBytes(hundred, 4)) != 100f)
            throw new InvalidDataException($"{resource} code paths disagree or fields failed validation.");
        evidence.Add(new(resource + "-profile-label", fields["Label"], labelBytes));
        evidence.Add(new(resource + "-percent-multiplier", hundred, image.FileBytes(hundred, 4)));
        return new(current, maximum, profile, 4, evidence.ToArray());
    }

    internal static double? Read(Func<ulong, int, byte[]> read, ulong image, TargetMemoryLayout target,
        CharacterIdentity expected, Layout layout, bool allowAbsent = false)
    {
        foreach (var code in layout.Evidence)
            if (!read(image + code.Rva, code.Bytes.Length).AsSpan().SequenceEqual(code.Bytes))
                throw new InvalidDataException("Character resource instructions differ from the verified client.");
        var identity = Identity.Decode(read, image, target.Identity);
        void CheckIdentity()
        {
            if (identity.Character != expected || Identity.Decode(read, image, target.Identity) != identity
                || BitConverter.ToUInt64(read(identity.Player, 8)) != image + target.SpawnVtable)
                throw new InvalidDataException("Local character changed during resource reading.");
        }
        CheckIdentity();
        long Value(ulong address) => layout.Size == 8 ? BitConverter.ToInt64(read(address, 8)) : BitConverter.ToInt32(read(address, 4));
        // The local mana/endurance getters read the active profile. Its value
        // can change before the network-updated spawn cache catches up. Requiring
        // those two currents to match blanks a valid meter during normal costs.
        ulong currentAddress = layout.ProfileCurrent is uint field ? identity.Profile + field : identity.Player + layout.Current;
        long current = Value(currentAddress), maximum = Value(identity.Player + layout.Maximum);
        if (current != Value(currentAddress) || maximum != Value(identity.Player + layout.Maximum))
            throw new InvalidDataException("Character resource reading changed during capture.");
        CheckIdentity();
        if (allowAbsent && current == 0 && maximum == 0) return null;
        if (maximum <= 0 || current < 0 || current > maximum)
            throw new InvalidDataException("Character resource value is unavailable or outside its range.");
        return 100.0 * current / maximum;
    }

    internal static (CharacterResources? Resources, string? Error) Capture(TargetLayoutResolver.Session session, TargetState target)
    {
        var layouts = Cached.GetValue(session.Resolved, resolved => new(
            new(() => Resolve(resolved, "Health")), new(() => Resolve(resolved, "Mana")), new(() => Resolve(resolved, "Endurance"))));
        return CaptureIndependent(
            () => Read(session.Memory.Read, session.Memory.Base, session.Target, target.Character, layouts.Health.Value),
            () => Read(session.Memory.Read, session.Memory.Base, session.Target, target.Character, layouts.Mana.Value, allowAbsent: true),
            () => Read(session.Memory.Read, session.Memory.Base, session.Target, target.Character, layouts.Endurance.Value));
    }

    internal static (CharacterResources? Resources, string? Error) CaptureIndependent(Func<double?> health, Func<double?> mana, Func<double?> endurance)
    {
        var errors = new List<string>();
        double? Optional(Func<double?> capture, string name)
        {
            try { return capture(); }
            catch (Exception e) when (e is InvalidDataException or IOException or System.ComponentModel.Win32Exception)
            { errors.Add(name + ": " + e.Message); return null; }
        }
        var result = new CharacterResources(Optional(health, "HP"), Optional(mana, "Mana"), Optional(endurance, "Endurance"));
        return (result.HealthPercent is null && result.ManaPercent is null && result.EndurancePercent is null ? null : result,
            errors.Count == 0 ? null : string.Join(" ", errors));
    }
}
