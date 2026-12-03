using System.Runtime.CompilerServices;
using System.Text.Json;

// HP is optional display data. Resolve independently so a changed health layout
// cannot disable identity, target-change protection, or target spell reading.
internal static class TargetHealthReader
{
    internal sealed record Layout(uint Current, uint Maximum, IdentityResolver.Evidence[] Evidence);
    private static readonly ConditionalWeakTable<TargetLayoutResolver.Resolved, Lazy<Layout>> Cached = new();
    internal static Layout Resolve(TargetLayoutResolver.Resolved target)
    {
        using var stream = typeof(TargetHealthReader).Assembly.GetManifestResourceStream("TeamBar.TargetHealthPatterns.json")
            ?? throw new InvalidDataException("Target HP patterns are missing.");
        var patterns = JsonSerializer.Deserialize<TargetLayoutResolver.Definition[]>(stream, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        var image = target.Image; var fields = new Dictionary<string, uint>(); var evidence = new List<IdentityResolver.Evidence>();
        foreach (var pattern in patterns)
        {
            var tokens = pattern.Pattern.Split(' '); var bytes = tokens.Select(t => t == "??" ? (byte)0 : Convert.ToByte(t, 16)).ToArray();
            var hits = new List<(uint Rva, byte[] Bytes, Dictionary<string, uint> Fields)>();
            foreach (var section in image.Sections.Where(s => s.Code && s.Readable && !s.Writable))
                for (int offset = 0; offset <= section.RawSize - bytes.Length; offset++)
                {
                    int at = section.Raw + offset; bool matches = true;
                    for (int j = 0; j < bytes.Length; j++) if (tokens[j] != "??" && image.Image[at + j] != bytes[j]) { matches = false; break; }
                    if (!matches) continue;
                    uint rva = section.Rva + (uint)offset; var values = new Dictionary<string, uint>();
                    foreach (var pair in pattern.Fields)
                    {
                        long value = BitConverter.ToInt32(image.Image, at + pair.Value[0]);
                        if (pair.Value[1] != 0) value += rva + pair.Value[1];
                        if (value is < 0 or > uint.MaxValue) { matches = false; break; }
                        values[pair.Key] = (uint)value;
                    }
                    if (matches && values["TargetRoot"] == target.Fields["TargetRoot"])
                        hits.Add((rva, image.Image.AsSpan(at, bytes.Length).ToArray(), values));
                }
            if (hits.Count != 1) throw new InvalidDataException($"Target HP layout unavailable: {pattern.Id} has {hits.Count} matches.");
            var hit = hits[0]; evidence.Add(new(pattern.Id, hit.Rva, hit.Bytes));
            foreach (var pair in hit.Fields)
            {
                if (fields.TryGetValue(pair.Key, out uint existing) && existing != pair.Value)
                    throw new InvalidDataException("Target HP code paths disagree.");
                fields[pair.Key] = pair.Value;
            }
        }
        uint current = fields["Current"], maximum = fields["Maximum"], hundred = fields["Hundred"];
        if (current is < 0x180 or > 0x2000 || maximum is < 0x180 or > 0x2000 || (current & 7) != 0 || (maximum & 7) != 0
            || current == maximum || fields["PlayerRoot"] != target.Fields["PlayerRoot"]
            || !image.Contains(hundred, 4, s => s.Readable && !s.Writable && !s.Code)
            || BitConverter.ToSingle(image.FileBytes(hundred, 4)) != 100f)
            throw new InvalidDataException("Target HP fields failed validation.");
        evidence.Add(new("target-health-percent-multiplier", hundred, image.FileBytes(hundred, 4)));
        return new(current, maximum, evidence.ToArray());
    }
    internal static double? Read(Func<ulong, int, byte[]> read, ulong image, TargetMemoryLayout targetLayout, TargetState expected, Layout layout)
    {
        if (expected.Target is not { RawType: 0 or 1 }) return null;
        foreach (var code in layout.Evidence)
            if (!read(image + code.Rva, code.Bytes.Length).AsSpan().SequenceEqual(code.Bytes))
                throw new InvalidDataException("Target HP instructions differ from the verified client.");
        if (TargetDecoder.Decode(read, image, targetLayout) != expected) throw new InvalidDataException("Target changed before HP reading.");
        ulong target = BitConverter.ToUInt64(read(image + targetLayout.TargetRoot, 8));
        ObservedSurfaceReader.Pointer(target);
        long current = BitConverter.ToInt64(read(target + layout.Current, 8));
        long maximum = BitConverter.ToInt64(read(target + layout.Maximum, 8));
        if (maximum <= 0 || current < 0 || current > maximum
            || current != BitConverter.ToInt64(read(target + layout.Current, 8))
            || maximum != BitConverter.ToInt64(read(target + layout.Maximum, 8))
            || BitConverter.ToUInt64(read(image + targetLayout.TargetRoot, 8)) != target
            || TargetDecoder.Decode(read, image, targetLayout) != expected)
            throw new InvalidDataException("Target HP reading changed or is unavailable.");
        return 100.0 * current / maximum;
    }
    internal static (double? Percent, string? Error) Capture(TargetLayoutResolver.Session session, TargetState target)
    {
        if (target.Target is not { RawType: 0 or 1 }) return (null, null);
        try
        {
            var layout = Cached.GetValue(session.Resolved, key => new(() => Resolve(key))).Value;
            return (Read(session.Memory.Read, session.Memory.Base, session.Target, target, layout), null);
        }
        catch (Exception e) when (e is InvalidDataException or IOException or System.ComponentModel.Win32Exception)
        { return (null, e.Message); }
    }
}
